#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Jobs/GoldSettle.Ocr.Jobs.csproj
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Storage;
using Npgsql;

// OCR-07A runnable durable job store E2E (synthetic data only; disposable PostgreSQL database goldsettle_ocr_test_ocr07a).
// Single owned file: run with `dotnet run tests/ocr/JobStoreTests.cs`.
// Uses GOLDSETTLE_OCR_TEST_PG / GOLDSETTLE_TEST_PG when set (disposable PostgreSQL with CREATE DATABASE permission);
// otherwise starts its own isolated disposable postgres:18-alpine container on a fixed free loopback port and removes
// it in finally. Never connects to or modifies the GoldSettle application database or any other
// project's database. Deterministic fake clock drives every JobStore timestamp.
return await JobStoreE2E.RunAsync();

internal sealed class CheckFailure : Exception
{
    public CheckFailure(string message) : base(message)
    {
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailure(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailure($"{message}: expected '{expected}' got '{actual}'");
        }
    }

    public static void Null(object? value, string message)
    {
        if (value is not null)
        {
            throw new CheckFailure($"{message}: expected null");
        }
    }

    public static void NoLeak(string text, string label, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret) && text.Contains(secret, StringComparison.Ordinal))
            {
                throw new CheckFailure($"{label} contains forbidden secret material");
            }
        }
    }
}

internal sealed class CheckRunner
{
    private readonly List<string> _sink;
    private int _passed;
    private int _failed;

    public CheckRunner(List<string> sink)
    {
        _sink = sink;
    }

    public int Passed => _passed;
    public int Failed => _failed;

    public async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Emit($"PASS {name}");
        }
        catch (CheckFailure ex)
        {
            _failed++;
            Emit($"FAIL {name}: {ex.Message}");
        }
        catch (NpgsqlException ex)
        {
            _failed++;
            var sqlState = ex.SqlState is null ? string.Empty : $" sqlstate={ex.SqlState}";
            Emit($"FAIL {name}: unexpected database error {ex.GetType().Name}{sqlState}");
        }
        catch (Exception ex)
        {
            _failed++;
            Emit($"FAIL {name}: unexpected {ex.GetType().Name}");
        }
    }

    private void Emit(string line)
    {
        _sink.Add(line);
        Console.WriteLine(line);
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FakeTimeProvider(DateTimeOffset start)
    {
        _now = start.ToUniversalTime();
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

internal sealed class JobStoreE2E
{
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr07a";
    private const string SyntheticMarker = "SYNTHETIC_SECRET_MARKER_7f3a";
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly Regex JobIdRegex = new(@"^job:[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled);
    private static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(30);

    private readonly List<string> _output = new();
    private readonly List<string> _secrets = new();
    private readonly CheckRunner _runner;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private string _adminConnectionString = string.Empty;
    private string _targetConnectionString = string.Empty;
    private string _tempDir = string.Empty;
    private string _containerName = string.Empty;
    private int _containerPort;
    private bool _containerStarted;
    private bool _containerRemoved;
    private bool _databaseCreated;
    private bool _databaseDropped;
    private OcrStorageSettings? _settings;
    private JobStore? _store;
    private int _idSequence;
    private List<string> _goldsettleFingerprint = new();

    private JobStoreE2E()
    {
        _runner = new CheckRunner(_output);
        _secrets.Add(SyntheticMarker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new JobStoreE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db", SetupAsync);
            await _runner.RunAsync("enqueue-created-queued-atomic", EnqueueCreatedAsync);
            await _runner.RunAsync("duplicate-enqueue-same-job-no-mutation", DuplicateEnqueueAsync);
            await _runner.RunAsync("idempotency-conflict-different-request", ConflictAsync);
            await _runner.RunAsync("validation-fail-closed-no-partial-state", ValidationNoPartialStateAsync);
            await _runner.RunAsync("claim-lease-and-queue-order", ClaimOrderAsync);
            await _runner.RunAsync("concurrent-claims-never-double-assign", ConcurrentClaimsAsync);
            await _runner.RunAsync("heartbeat-extends-lease-and-owner-checks", HeartbeatAsync);
            await _runner.RunAsync("expired-lease-requeued-and-reclaimed", ExpiredLeaseRequeueAsync);
            await _runner.RunAsync("restart-requeue-and-claim-auto-requeue", RestartRequeueAsync);
            await _runner.RunAsync("complete-succeeded-terminal-state", CompleteAsync);
            await _runner.RunAsync("fail-terminal-state-with-failure-class", FailAsync);
            await _runner.RunAsync("db-state-invariants", InvariantsAsync);
            await _runner.RunAsync("goldsettle-schema-and-schema-isolation", SchemaIsolationAsync);
            await _runner.RunAsync("no-secret-material-in-output", () => { CheckNoSecrets(); return Task.CompletedTask; });
        }
        finally
        {
            if ((_databaseCreated && !_databaseDropped) || (_containerStarted && !_containerRemoved))
            {
                await _runner.RunAsync("cleanup-disposable-db", CleanupAsync);
            }

            TryDeleteTempDir();
        }

        var verdict = _runner.Failed == 0 ? "PASS" : "FAIL";
        Console.WriteLine($"OCR_JOBSTORE_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    private JobStore CreateStore() => new(
        () => new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true)),
        _clock,
        RetentionWindow,
        () => $"job:synthetic-{Interlocked.Increment(ref _idSequence):D6}");

    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr-jobs-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var env = Environment.GetEnvironmentVariable("GOLDSETTLE_OCR_TEST_PG");
        if (string.IsNullOrWhiteSpace(env))
        {
            env = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        }

        if (!string.IsNullOrWhiteSpace(env))
        {
            var envBuilder = new NpgsqlConnectionStringBuilder(env);
            Check.True(!string.Equals(envBuilder.Database, ForbiddenAppDatabase, StringComparison.OrdinalIgnoreCase), "env connection string must not target the application database");
            if (!string.IsNullOrEmpty(envBuilder.Password))
            {
                _secrets.Add(envBuilder.Password);
            }

            _adminConnectionString = new NpgsqlConnectionStringBuilder(env)
            {
                Database = "postgres",
                Pooling = false,
                Timeout = 10,
                CommandTimeout = 120,
            }.ConnectionString;
            _targetConnectionString = new NpgsqlConnectionStringBuilder(env)
            {
                Database = TargetDatabaseName,
                Pooling = false,
                Timeout = 5,
                CommandTimeout = 15,
            }.ConnectionString;
            _secrets.Add(_adminConnectionString);
            _secrets.Add(_targetConnectionString);
        }
        else
        {
            await StartDisposableContainerAsync();
        }

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            Check.Equal("postgres", (string?)await ScalarAsync(admin, "SELECT current_database()"), "admin connection uses the postgres maintenance database");
            await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
            await ExecuteAsync(admin, $"CREATE DATABASE \"{TargetDatabaseName}\"");
            _databaseCreated = true;
        }

        await using (var target = new NpgsqlConnection(_targetConnectionString))
        {
            await target.OpenAsync();
            Check.Equal(TargetDatabaseName, (string?)await ScalarAsync(target, "SELECT current_database()"), "connected to the disposable OCR test database");
            await ExecuteAsync(target, "CREATE SCHEMA goldsettle");
            await ExecuteAsync(target, "CREATE TABLE goldsettle.\"Sentinel\" (id integer PRIMARY KEY, note text NOT NULL)");
            await ExecuteAsync(target, "INSERT INTO goldsettle.\"Sentinel\" (id, note) VALUES (1, 'synthetic-sentinel')");
            _goldsettleFingerprint = await ReadGoldsettleFingerprintAsync(target);
            Check.True(_goldsettleFingerprint.Count > 0, "goldsettle sentinel fingerprint captured");
        }

        var configJson = BuildStorageConfigJson(_targetConnectionString);
        Check.True(OcrStorageSettings.TryParseJson(configJson, out var settings, out var errors) && settings is not null, "storage config parses for migration");
        Check.Equal(0, errors.Count, "storage config has no errors");
        _settings = settings!;
        var migration = await OcrSchemaMigration.ApplyInitAsync(settings!);
        Check.Equal(33, migration.StatementCount, "OCR migration 001 statement count");
        Check.True(new OcrStoreReadinessProbe(settings!).IsReady(), "ocr store ready after migration");

        await using (var check = new NpgsqlConnection(_targetConnectionString))
        {
            await check.OpenAsync();
            var jobsTableExists = await ScalarAsync(check, "SELECT to_regclass('ocr.\"Jobs\"') IS NOT NULL");
            Check.Equal(true, jobsTableExists is bool present && present, "ocr Jobs table exists after migration");
        }

        _store = CreateStore();
    }

    private async Task StartDisposableContainerAsync()
    {
        _containerName = "gs-ocr07a-job-e2e-" + Guid.NewGuid().ToString("N")[..10];
        var password = RandomKey();
        _secrets.Add(password);

        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _containerPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var run = await RunProcessAsync(
            "docker",
            new[]
            {
                "run", "-d", "--name", _containerName,
                "-e", "POSTGRES_USER=ocr_test_admin",
                "-e", "POSTGRES_PASSWORD=" + password,
                "-e", "POSTGRES_DB=postgres",
                "-p", $"127.0.0.1:{_containerPort}:5432",
                "postgres:18-alpine",
            },
            _tempDir,
            120);
        Check.Equal(0, run.ExitCode, "disposable PostgreSQL container start exit code");
        _containerStarted = true;

        var deadline = DateTime.UtcNow.AddSeconds(300);
        while (DateTime.UtcNow < deadline && await CountReadyLogsAsync() < 2)
        {
            await Task.Delay(500);
        }

        Check.True(await CountReadyLogsAsync() >= 2, "disposable PostgreSQL is accepting TCP connections");

        _adminConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database=postgres;Username=ocr_test_admin;Password={password};Timeout=10;Pooling=false";
        _targetConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database={TargetDatabaseName};Username=ocr_test_admin;Password={password};Timeout=5;Pooling=false";
        _secrets.Add(_adminConnectionString);
        _secrets.Add(_targetConnectionString);
    }

    private async Task<int> CountReadyLogsAsync()
    {
        if (!_containerStarted)
        {
            return 0;
        }

        var logs = await RunProcessAsync("docker", new[] { "logs", _containerName }, _tempDir, 30);
        return Regex.Matches(logs.Output, "database system is ready to accept connections").Count;
    }

    private async Task EnqueueCreatedAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();
        var t0 = _clock.GetUtcNow();
        var request = Request("idem-synthetic-0001");

        var result = await store.EnqueueAsync(request);
        Check.Equal(EnqueueStatus.Created, result.Status, "new key creates a job");
        Check.True(result.IsCreated && !result.IsDuplicate && !result.IsConflict, "result flags reflect created");
        Check.True(result.Job is not null, "created result carries the job");
        var job = result.Job!;
        Check.True(JobIdRegex.IsMatch(job.JobId), "jobId matches contract format");
        Check.Equal(request.IdempotencyKey, job.IdempotencyKey, "idempotency key persisted");
        Check.Equal(request.AttachmentId, job.AttachmentId, "attachment id persisted");
        Check.Equal(request.OriginalDigest, job.OriginalDigest, "digest persisted");
        Check.Equal(request.SourceRevision, job.SourceRevision, "source revision persisted");
        Check.Equal(request.Mime, job.Mime, "mime persisted");
        Check.Equal(request.ByteLength, job.ByteLength, "byte length persisted");
        Check.Equal(request.AssociationId, job.AssociationId, "association id persisted");
        Check.Equal(request.ConfigVersion, job.ConfigVersion, "config version persisted");
        Check.Equal(request.ReaderVersion, job.ReaderVersion, "reader version persisted");
        Check.Equal(JobState.Queued, job.State, "new job is queued");
        Check.Equal((short)0, job.Priority, "default priority is 0");
        Check.Equal(0, job.Attempts, "new job has zero attempts");
        Check.Null(job.FailureClass, "new job has no failure class");
        Check.Null(job.LeaseOwner, "new job has no lease owner");
        Check.Null(job.LeaseExpiresAt, "new job has no lease expiry");
        Check.Null(job.HeartbeatAt, "new job has no heartbeat");
        Check.Equal(t0, job.CreatedAt, "created_at comes from the fake clock");
        Check.Null(job.StartedAt, "new job is not started");
        Check.Null(job.FinishedAt, "new job is not finished");
        Check.Null(job.RetentionStart, "new job has no retention start");
        Check.Null(job.ExpiresAt, "new job has no expiry");

        var reloaded = await store.GetAsync(job.JobId);
        Check.True(reloaded == job, "fresh read returns the identical persisted job");
        Check.Equal(1, await CountJobsAsync(), "exactly one job row exists");
        Check.Null(await store.GetAsync("job:synthetic-missing"), "unknown job id returns null");
    }

    private async Task DuplicateEnqueueAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();
        var t0 = _clock.GetUtcNow();
        var request = Request("idem-synthetic-dup");
        var created = (await store.EnqueueAsync(request)).Job ?? throw new CheckFailure("initial enqueue did not create a job");

        _clock.Advance(TimeSpan.FromSeconds(5));
        // Same key + same canonical client fields, but a changed active readerVersion and internal priority:
        // the contract keeps the saved canonical readerVersion and returns the existing job unchanged.
        var retry = Request("idem-synthetic-dup", readerVersion: "reader-v2", priority: 7);
        var duplicate = await store.EnqueueAsync(retry);
        Check.Equal(EnqueueStatus.Duplicate, duplicate.Status, "same key and canonical request returns duplicate");
        Check.True(duplicate.IsDuplicate && !duplicate.IsCreated && !duplicate.IsConflict, "duplicate result flags");
        Check.True(duplicate.Job == created, "duplicate returns the identical existing job");
        Check.Equal("reader-v1", duplicate.Job!.ReaderVersion, "saved readerVersion is preserved on retry");
        Check.Equal((short)0, duplicate.Job.Priority, "duplicate does not re-prioritise the saved job");
        Check.Equal(t0, duplicate.Job.CreatedAt, "duplicate does not touch created_at");

        _clock.Advance(TimeSpan.FromSeconds(1));
        var exact = await store.EnqueueAsync(request);
        Check.Equal(EnqueueStatus.Duplicate, exact.Status, "exact repeat returns duplicate");
        Check.True(exact.Job == created, "exact repeat returns same job id and state");

        var reloaded = await store.GetAsync(created.JobId);
        Check.True(reloaded == created, "duplicate enqueue leaves the persisted row byte-for-byte unchanged");
        Check.Equal(1, await CountJobsAsync(), "duplicate enqueue creates no extra job or partial row");
    }

    private async Task ConflictAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();
        const string key = "idem-synthetic-conflict";
        var original = (await store.EnqueueAsync(Request(key))).Job ?? throw new CheckFailure("initial enqueue failed");
        _clock.Advance(TimeSpan.FromSeconds(10));

        var mutations = new (string Label, EnqueueRequest Request)[]
        {
            ("attachmentId", Request(key, attachmentId: 9002)),
            ("originalDigest", Request(key, digest: Digest('b'))),
            ("sourceRevision", Request(key, sourceRevision: 4)),
            ("mime", Request(key, mime: "image/png")),
            ("byteLength", Request(key, byteLength: 81235)),
            ("associationId-changed", Request(key, associationId: "assoc:9002")),
            ("associationId-null", Request(key, associationId: null)),
            ("configVersion", Request(key, configVersion: "ocr-config-v2")),
        };

        foreach (var (label, request) in mutations)
        {
            var result = await store.EnqueueAsync(request);
            Check.Equal(EnqueueStatus.Conflict, result.Status, $"changed {label} with same key conflicts");
            Check.True(result.IsConflict && !result.IsCreated && !result.IsDuplicate && result.Job is null, $"conflict result flags for {label}");
            var reloaded = await store.GetAsync(original.JobId);
            Check.True(reloaded == original, $"conflict leaves the existing job untouched for {label}");
        }

        Check.Equal(1, await CountJobsAsync(), "idempotency conflicts created no rows");

        // A new key with changed metadata is new work, not a conflict.
        var fresh = await store.EnqueueAsync(Request("idem-synthetic-conflict-2", attachmentId: 9002));
        Check.Equal(EnqueueStatus.Created, fresh.Status, "new key with changed request creates a new job");
        Check.Equal(2, await CountJobsAsync(), "new key adds exactly one job");
    }

    private async Task ValidationNoPartialStateAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var invalidRequests = new (string Label, EnqueueRequest? Request)[]
        {
            ("null-request", null),
            ("empty-key", Request(string.Empty)),
            ("whitespace-key", Request("   ")),
            ("overlong-key", Request(new string('k', 201))),
            ("zero-attachment", Request("idem-v-1", attachmentId: 0)),
            ("negative-attachment", Request("idem-v-2", attachmentId: -1)),
            ("uppercase-digest", Request("idem-v-3", digest: "sha256:" + new string('A', 64))),
            ("short-digest", Request("idem-v-4", digest: "sha256:" + new string('a', 63))),
            ("wrong-digest-prefix", Request("idem-v-5", digest: "md5:" + new string('a', 64))),
            ("negative-source-revision", Request("idem-v-6", sourceRevision: -1)),
            ("unsupported-mime", Request("idem-v-7", mime: "image/gif")),
            ("empty-mime", Request("idem-v-8", mime: string.Empty)),
            ("negative-byte-length", Request("idem-v-9", byteLength: -1)),
            ("empty-association", Request("idem-v-10", associationId: string.Empty)),
            ("whitespace-association", Request("idem-v-11", associationId: "   ")),
            ("empty-config-version", Request("idem-v-12", configVersion: string.Empty)),
            ("whitespace-config-version", Request("idem-v-13", configVersion: "   ")),
            ("null-reader-version", Request("idem-v-14", readerVersion: null)),
            ("empty-reader-version", Request("idem-v-15", readerVersion: string.Empty)),
            ("whitespace-reader-version", Request("idem-v-16", readerVersion: "   ")),
            ("non-null-callback-url", Request("idem-v-17", callbackUrl: "https://synthetic.invalid/" + SyntheticMarker)),
        };

        foreach (var (label, request) in invalidRequests)
        {
            await ExpectValidationAsync(() => store.EnqueueAsync(request!), $"invalid input rejected: {label}");
        }

        await ExpectValidationAsync(() => store.GetAsync(string.Empty), "empty job id rejected by GetAsync");
        await ExpectValidationAsync(() => store.GetAsync("   "), "whitespace job id rejected by GetAsync");

        Check.Equal(0, await CountJobsAsync(), "rejected requests left no partial job rows");
        var callbackError = await CaptureValidationMessageAsync(() => store.EnqueueAsync(Request("idem-v-18", callbackUrl: "https://synthetic.invalid/" + SyntheticMarker)));
        Check.NoLeak(callbackError, "validation error message", _secrets.ToArray());
        Check.True(!callbackError.Contains("https://", StringComparison.Ordinal), "validation error message does not echo callback URL");

        // Boundary: the maximum allowed idempotency key length is accepted.
        var boundary = await store.EnqueueAsync(Request(new string('k', 200)));
        Check.Equal(EnqueueStatus.Created, boundary.Status, "200-character idempotency key accepted");
        Check.Equal(1, await CountJobsAsync(), "boundary request created exactly one row");
    }

    private async Task ClaimOrderAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var a = (await store.EnqueueAsync(Request("idem-order-a", priority: 0))).Job ?? throw new CheckFailure("enqueue a failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var b = (await store.EnqueueAsync(Request("idem-order-b", priority: 0))).Job ?? throw new CheckFailure("enqueue b failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var c = (await store.EnqueueAsync(Request("idem-order-c", priority: 5))).Job ?? throw new CheckFailure("enqueue c failed");

        var claimTime = _clock.GetUtcNow();
        var lease = TimeSpan.FromSeconds(30);
        var first = await store.ClaimNextAsync("worker-1", lease);
        Check.True(first is not null, "first claim returns a job");
        Check.Equal(c.JobId, first!.JobId, "highest priority job is claimed first");
        Check.Equal(JobState.Running, first.State, "claimed job is running");
        Check.Equal("worker-1", first.LeaseOwner, "lease owner set");
        Check.Equal<DateTimeOffset?>(claimTime.Add(lease), first.LeaseExpiresAt, "lease expiry is clock + duration");
        Check.Equal<DateTimeOffset?>(claimTime, first.HeartbeatAt, "heartbeat set at claim");
        Check.Equal(1, first.Attempts, "attempts incremented on claim");
        Check.Equal<DateTimeOffset?>(claimTime, first.StartedAt, "started_at set on first claim");
        Check.Null(first.FinishedAt, "claimed job is not finished");
        Check.Null(first.RetentionStart, "claimed job has no retention start");
        Check.Null(first.ExpiresAt, "claimed job has no expiry");

        var second = await store.ClaimNextAsync("worker-2", lease);
        Check.Equal(a.JobId, second!.JobId, "same priority claims the oldest created job first");
        var third = await store.ClaimNextAsync("worker-3", lease);
        Check.Equal(b.JobId, third!.JobId, "next oldest queued job is claimed");
        Check.Null(await store.ClaimNextAsync("worker-4", lease), "empty queue claim returns null");

        var queued = (await store.EnqueueAsync(Request("idem-order-d"))).Job ?? throw new CheckFailure("enqueue d failed");
        await ExpectValidationAsync(() => store.ClaimNextAsync(string.Empty, lease), "empty lease owner rejected");
        await ExpectValidationAsync(() => store.ClaimNextAsync("   ", lease), "whitespace lease owner rejected");
        await ExpectValidationAsync(() => store.ClaimNextAsync("worker-5", TimeSpan.Zero), "zero lease duration rejected");
        await ExpectValidationAsync(() => store.ClaimNextAsync("worker-5", TimeSpan.FromSeconds(-1)), "negative lease duration rejected");
        var stillQueued = await store.GetAsync(queued.JobId);
        Check.True(stillQueued == queued, "invalid claim arguments leave the queued job untouched");
    }

    private async Task ConcurrentClaimsAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();
        const int jobCount = 12;
        for (var i = 0; i < jobCount; i++)
        {
            var enqueued = await store.EnqueueAsync(Request($"idem-conc-{i:D2}"));
            Check.True(enqueued.IsCreated, "enqueue concurrent job");
        }

        var lease = TimeSpan.FromMinutes(5);
        var tasks = Enumerable.Range(0, jobCount + 4)
            .Select(i => store.ClaimNextAsync($"worker-{i:D2}", lease))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        var claimed = results.Where(job => job is not null).Select(job => job!).ToArray();
        Check.Equal(jobCount, claimed.Length, "exactly one claim per queued job under concurrency");
        Check.Equal(jobCount, claimed.Select(job => job.JobId).Distinct(StringComparer.Ordinal).Count(), "no job claimed twice concurrently");
        Check.True(claimed.All(job => job.State == JobState.Running && job.Attempts == 1), "all claimed jobs are running with one attempt");
        Check.Equal(jobCount, claimed.Select(job => job.LeaseOwner!).Distinct(StringComparer.Ordinal).Count(), "each concurrent claim holds its own lease owner");

        await using var conn = await OpenTargetAsync();
        var running = Convert.ToInt32(await ScalarAsync(conn, "SELECT count(*)::int FROM ocr.\"Jobs\" WHERE state = 'running'"), CultureInfo.InvariantCulture);
        var queued = Convert.ToInt32(await ScalarAsync(conn, "SELECT count(*)::int FROM ocr.\"Jobs\" WHERE state = 'queued'"), CultureInfo.InvariantCulture);
        Check.Equal(jobCount, running, "database shows all concurrent jobs running");
        Check.Equal(0, queued, "database shows no concurrent jobs left queued");
    }

    private async Task HeartbeatAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var job = (await store.EnqueueAsync(Request("idem-hb-1"))).Job ?? throw new CheckFailure("enqueue hb-1 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var queued = (await store.EnqueueAsync(Request("idem-hb-2"))).Job ?? throw new CheckFailure("enqueue hb-2 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));

        var claimed = (await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(30)))!;
        Check.Equal(job.JobId, claimed.JobId, "older job is claimed before the queued one");
        var claimTime = _clock.GetUtcNow();
        Check.Equal<DateTimeOffset?>(claimTime.AddSeconds(30), claimed.LeaseExpiresAt, "initial lease expiry");

        _clock.Advance(TimeSpan.FromSeconds(10));
        await ExpectTransitionAsync(() => store.HeartbeatAsync(job.JobId, "worker-b", TimeSpan.FromSeconds(30)), JobTransitionReason.LeaseOwnerMismatch, "non-owner heartbeat rejected");
        var afterWrongOwner = await store.GetAsync(job.JobId);
        Check.True(afterWrongOwner == claimed, "rejected heartbeat does not mutate the running job");

        await ExpectTransitionAsync(() => store.HeartbeatAsync(queued.JobId, "worker-a", TimeSpan.FromSeconds(30)), JobTransitionReason.InvalidState, "heartbeat on queued job rejected");
        var afterQueued = await store.GetAsync(queued.JobId);
        Check.True(afterQueued == queued, "queued job unchanged after rejected heartbeat");
        await ExpectNotFoundAsync(() => store.HeartbeatAsync("job:synthetic-missing", "worker-a", TimeSpan.FromSeconds(30)), "heartbeat unknown job is not found");
        await ExpectValidationAsync(() => store.HeartbeatAsync(string.Empty, "worker-a", TimeSpan.FromSeconds(30)), "heartbeat empty job id rejected");
        await ExpectValidationAsync(() => store.HeartbeatAsync(job.JobId, string.Empty, TimeSpan.FromSeconds(30)), "heartbeat empty owner rejected");
        await ExpectValidationAsync(() => store.HeartbeatAsync(job.JobId, "worker-a", TimeSpan.Zero), "heartbeat zero duration rejected");

        var extended = await store.HeartbeatAsync(job.JobId, "worker-a", TimeSpan.FromSeconds(45));
        var heartbeatTime = _clock.GetUtcNow();
        Check.Equal<DateTimeOffset?>(heartbeatTime, extended.HeartbeatAt, "heartbeat_at updated to the clock");
        Check.Equal<DateTimeOffset?>(heartbeatTime.AddSeconds(45), extended.LeaseExpiresAt, "lease extended to clock + duration");
        Check.Equal(JobState.Running, extended.State, "heartbeat keeps running state");
        Check.Equal(1, extended.Attempts, "heartbeat does not change attempts");
        Check.Equal<DateTimeOffset?>(claimTime, extended.StartedAt, "heartbeat preserves started_at");
        Check.Equal("worker-a", extended.LeaseOwner, "heartbeat preserves lease owner");
    }

    private async Task ExpiredLeaseRequeueAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var j1 = (await store.EnqueueAsync(Request("idem-exp-1"))).Job ?? throw new CheckFailure("enqueue exp-1 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var j2 = (await store.EnqueueAsync(Request("idem-exp-2"))).Job ?? throw new CheckFailure("enqueue exp-2 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));

        var claimedJ1 = (await store.ClaimNextAsync("worker-1", TimeSpan.FromSeconds(30)))!;
        Check.Equal(j1.JobId, claimedJ1.JobId, "first job claimed with a 30s lease");
        var j1ClaimTime = _clock.GetUtcNow();
        Check.Equal<DateTimeOffset?>(j1ClaimTime.AddSeconds(30), claimedJ1.LeaseExpiresAt, "j1 lease expiry");
        var claimedJ2 = (await store.ClaimNextAsync("worker-2", TimeSpan.FromSeconds(60)))!;
        Check.Equal(j2.JobId, claimedJ2.JobId, "second job claimed with a 60s lease");

        // Advance exactly to j1's lease expiry: at equality the lease is expired (fail closed).
        _clock.Advance(TimeSpan.FromSeconds(30));
        Check.Equal<DateTimeOffset?>(_clock.GetUtcNow(), claimedJ1.LeaseExpiresAt, "clock is at the exact lease expiry boundary");

        await ExpectTransitionAsync(() => store.HeartbeatAsync(j1.JobId, "worker-1", TimeSpan.FromSeconds(30)), JobTransitionReason.LeaseExpired, "heartbeat at lease expiry rejected");
        await ExpectTransitionAsync(() => store.CompleteAsync(j1.JobId, "worker-1"), JobTransitionReason.LeaseExpired, "complete at lease expiry rejected");
        await ExpectTransitionAsync(() => store.FailAsync(j1.JobId, "worker-1", FailureClasses.Internal), JobTransitionReason.LeaseExpired, "fail at lease expiry rejected");
        var afterRejected = await store.GetAsync(j1.JobId);
        Check.True(afterRejected == claimedJ1, "expired-lease rejections leave the running job unchanged (no partial terminal state)");

        var requeued = await store.RequeueExpiredAsync();
        Check.True(requeued.SequenceEqual(new[] { j1.JobId }), "only the expired running job is requeued");

        var r1 = await store.GetAsync(j1.JobId);
        Check.True(r1 is not null, "requeued j1 readable");
        Check.Equal(JobState.Queued, r1!.State, "expired job returned to queued");
        Check.Null(r1.LeaseOwner, "requeue clears lease owner");
        Check.Null(r1.LeaseExpiresAt, "requeue clears lease expiry");
        Check.Null(r1.HeartbeatAt, "requeue clears heartbeat");
        Check.Equal(1, r1.Attempts, "requeue preserves attempt count");
        Check.Equal<DateTimeOffset?>(j1ClaimTime, r1.StartedAt, "requeue preserves started_at");
        Check.Null(r1.FinishedAt, "requeue clears finished_at");
        Check.Null(r1.RetentionStart, "requeue clears retention_start");
        Check.Null(r1.ExpiresAt, "requeue clears expires_at");

        var r2 = await store.GetAsync(j2.JobId);
        Check.True(r2 == claimedJ2, "unexpired running job is untouched by requeue");
        Check.Equal(0, (await store.RequeueExpiredAsync()).Count, "second requeue at the same clock is a no-op");

        var reclaimed = (await store.ClaimNextAsync("worker-3", TimeSpan.FromSeconds(20)))!;
        Check.Equal(j1.JobId, reclaimed.JobId, "requeued job is claimable again");
        Check.Equal(JobState.Running, reclaimed.State, "reclaimed job is running");
        Check.Equal("worker-3", reclaimed.LeaseOwner, "reclaimed job gets the new lease owner");
        Check.Equal(2, reclaimed.Attempts, "reclaim increments attempts");
        Check.Equal<DateTimeOffset?>(j1ClaimTime, reclaimed.StartedAt, "reclaim preserves first started_at");
        Check.Equal<DateTimeOffset?>(_clock.GetUtcNow().AddSeconds(20), reclaimed.LeaseExpiresAt, "reclaim sets a fresh lease expiry");

        var succeeded = await store.CompleteAsync(j1.JobId, "worker-3");
        Check.Equal(JobState.Succeeded, succeeded.State, "reclaimed job completes under the new lease");
    }

    private async Task RestartRequeueAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var job = (await store.EnqueueAsync(Request("idem-restart-1"))).Job ?? throw new CheckFailure("enqueue restart job failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var claimed = (await store.ClaimNextAsync("old-process", TimeSpan.FromSeconds(15)))!;
        Check.Equal(job.JobId, claimed.JobId, "old process claims the job");
        var firstClaimTime = _clock.GetUtcNow();

        _clock.Advance(TimeSpan.FromSeconds(60));
        var restartedStore = CreateStore();
        var requeued = await restartedStore.RequeueExpiredAsync();
        Check.True(requeued.SequenceEqual(new[] { job.JobId }), "fresh store instance requeues the expired running job (restart recovery)");
        var afterRestart = await restartedStore.GetAsync(job.JobId);
        Check.Equal(JobState.Queued, afterRestart!.State, "job is queued after restart requeue");
        Check.Null(afterRestart.LeaseOwner, "restart requeue clears lease owner");
        Check.Equal(1, afterRestart.Attempts, "restart requeue preserves attempts");
        Check.Equal<DateTimeOffset?>(firstClaimTime, afterRestart.StartedAt, "restart requeue preserves started_at");
        Check.Equal(0, (await restartedStore.RequeueExpiredAsync()).Count, "restart requeue is idempotent");

        var reclaimed = (await restartedStore.ClaimNextAsync("new-process", TimeSpan.FromSeconds(10)))!;
        Check.Equal(job.JobId, reclaimed.JobId, "restarted process reclaims the job");
        Check.Equal(2, reclaimed.Attempts, "reclaim after restart increments attempts");
        Check.Equal("new-process", reclaimed.LeaseOwner, "new lease owner after restart");
        Check.Equal<DateTimeOffset?>(firstClaimTime, reclaimed.StartedAt, "started_at preserved across restart");

        // Abandon this claim; enqueue a newer job; ClaimNext must auto-requeue the expired running job and
        // prefer it over the newer queued job (older created_at).
        _clock.Advance(TimeSpan.FromSeconds(11));
        var newer = (await restartedStore.EnqueueAsync(Request("idem-restart-2"))).Job ?? throw new CheckFailure("enqueue newer job failed");
        var autoClaimed = (await restartedStore.ClaimNextAsync("worker-x", TimeSpan.FromSeconds(10)))!;
        Check.Equal(job.JobId, autoClaimed.JobId, "ClaimNext auto-requeues the expired running job before claiming");
        Check.Equal(3, autoClaimed.Attempts, "auto-requeued job attempt incremented on claim");
        Check.Equal(JobState.Queued, (await restartedStore.GetAsync(newer.JobId))!.State, "newer queued job remains queued");
    }

    private async Task CompleteAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        var job = (await store.EnqueueAsync(Request("idem-complete-1"))).Job ?? throw new CheckFailure("enqueue complete job failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var claimed = (await store.ClaimNextAsync("worker-a", TimeSpan.FromSeconds(30)))!;
        Check.Equal(job.JobId, claimed.JobId, "job claimed for completion");
        var claimTime = _clock.GetUtcNow();

        _clock.Advance(TimeSpan.FromSeconds(5));
        var finishTime = _clock.GetUtcNow();
        var done = await store.CompleteAsync(job.JobId, "worker-a");
        Check.Equal(JobState.Succeeded, done.State, "complete transitions running to succeeded");
        Check.Null(done.FailureClass, "succeeded job has no failure class");
        Check.Equal<DateTimeOffset?>(finishTime, done.FinishedAt, "finished_at recorded from clock");
        Check.Equal<DateTimeOffset?>(finishTime, done.RetentionStart, "retention_start recorded from clock");
        Check.Equal<DateTimeOffset?>(finishTime.Add(RetentionWindow), done.ExpiresAt, "expires_at is retention_start + 30 days");
        Check.Null(done.LeaseOwner, "terminal state clears lease owner");
        Check.Null(done.LeaseExpiresAt, "terminal state clears lease expiry");
        Check.Null(done.HeartbeatAt, "terminal state clears heartbeat");
        Check.Equal(1, done.Attempts, "attempts preserved on completion");
        Check.Equal<DateTimeOffset?>(claimTime, done.StartedAt, "started_at preserved on completion");
        Check.True(await store.GetAsync(job.JobId) == done, "completed job persisted");

        await ExpectTransitionAsync(() => store.CompleteAsync(job.JobId, "worker-a"), JobTransitionReason.InvalidState, "double complete rejected");
        await ExpectTransitionAsync(() => store.HeartbeatAsync(job.JobId, "worker-a", TimeSpan.FromSeconds(30)), JobTransitionReason.InvalidState, "heartbeat on terminal job rejected");
        await ExpectTransitionAsync(() => store.FailAsync(job.JobId, "worker-a", FailureClasses.Internal), JobTransitionReason.InvalidState, "fail on succeeded job rejected");
        Check.True(await store.GetAsync(job.JobId) == done, "rejected transitions after completion mutate nothing");
        Check.Null(await store.ClaimNextAsync("worker-b", TimeSpan.FromSeconds(30)), "terminal job is not claimable");
        Check.Equal(0, (await store.RequeueExpiredAsync()).Count, "terminal job is never requeued");

        var k = (await store.EnqueueAsync(Request("idem-complete-2"))).Job ?? throw new CheckFailure("enqueue complete-2 failed");
        var claimedK = (await store.ClaimNextAsync("worker-c", TimeSpan.FromSeconds(30)))!;
        Check.Equal(k.JobId, claimedK.JobId, "second job claimed for owner checks");
        await ExpectTransitionAsync(() => store.CompleteAsync(k.JobId, "worker-d"), JobTransitionReason.LeaseOwnerMismatch, "complete by wrong owner rejected");
        await ExpectNotFoundAsync(() => store.CompleteAsync("job:synthetic-missing", "worker-c"), "complete unknown job is not found");
        Check.True(await store.GetAsync(k.JobId) == claimedK, "wrong-owner completion leaves the running job untouched");

        var q = (await store.EnqueueAsync(Request("idem-complete-3"))).Job ?? throw new CheckFailure("enqueue complete-3 failed");
        await ExpectTransitionAsync(() => store.CompleteAsync(q.JobId, "worker-e"), JobTransitionReason.InvalidState, "complete on queued job rejected");
        Check.True(await store.GetAsync(q.JobId) == q, "queued job untouched by rejected complete");
    }

    private async Task FailAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        foreach (var failureClass in FailureClasses.All)
        {
            var job = (await store.EnqueueAsync(Request($"idem-fail-{failureClass}"))).Job ?? throw new CheckFailure("enqueue fail job failed");
            _clock.Advance(TimeSpan.FromSeconds(1));
            var claimed = (await store.ClaimNextAsync("worker-fail", TimeSpan.FromSeconds(30)))!;
            Check.Equal(job.JobId, claimed.JobId, $"claimed job for failure class {failureClass}");
            _clock.Advance(TimeSpan.FromSeconds(2));
            var failedAt = _clock.GetUtcNow();
            var failed = await store.FailAsync(job.JobId, "worker-fail", failureClass);
            Check.Equal(JobState.Failed, failed.State, $"failed state for {failureClass}");
            Check.Equal(failureClass, failed.FailureClass, $"failure class recorded for {failureClass}");
            Check.Equal<DateTimeOffset?>(failedAt, failed.FinishedAt, $"finished_at for {failureClass}");
            Check.Equal<DateTimeOffset?>(failedAt, failed.RetentionStart, $"retention_start for {failureClass}");
            Check.Equal<DateTimeOffset?>(failedAt.Add(RetentionWindow), failed.ExpiresAt, $"expires_at for {failureClass}");
            Check.Null(failed.LeaseOwner, $"lease owner cleared for {failureClass}");
            Check.Null(failed.LeaseExpiresAt, $"lease expiry cleared for {failureClass}");
            Check.Null(failed.HeartbeatAt, $"heartbeat cleared for {failureClass}");
            Check.Equal(1, failed.Attempts, $"attempts preserved for {failureClass}");
            Check.True(await store.GetAsync(job.JobId) == failed, $"failed job persisted for {failureClass}");
            await ExpectTransitionAsync(() => store.FailAsync(job.JobId, "worker-fail", failureClass), JobTransitionReason.InvalidState, $"fail on terminal job rejected for {failureClass}");
        }

        var x = (await store.EnqueueAsync(Request("idem-fail-invalid"))).Job ?? throw new CheckFailure("enqueue fail-invalid failed");
        var claimedX = (await store.ClaimNextAsync("worker-x", TimeSpan.FromSeconds(30)))!;
        Check.Equal(x.JobId, claimedX.JobId, "claimed job for invalid failure-class checks");
        await ExpectValidationAsync(() => store.FailAsync(x.JobId, "worker-x", "bogus-class"), "unknown failure class rejected");
        await ExpectValidationAsync(() => store.FailAsync(x.JobId, "worker-x", "INTERNAL"), "failure class is case-sensitive");
        await ExpectValidationAsync(() => store.FailAsync(x.JobId, "worker-x", string.Empty), "empty failure class rejected");
        await ExpectValidationAsync(() => store.FailAsync(x.JobId, "worker-x", null!), "null failure class rejected");
        Check.True(await store.GetAsync(x.JobId) == claimedX, "invalid failure class mutates nothing");

        await ExpectTransitionAsync(() => store.FailAsync(x.JobId, "worker-y", FailureClasses.Internal), JobTransitionReason.LeaseOwnerMismatch, "fail by wrong owner rejected");
        await ExpectNotFoundAsync(() => store.FailAsync("job:synthetic-missing", "worker-x", FailureClasses.Internal), "fail unknown job is not found");
        Check.True(await store.GetAsync(x.JobId) == claimedX, "rejected fail leaves the running job untouched");

        var q = (await store.EnqueueAsync(Request("idem-fail-queued"))).Job ?? throw new CheckFailure("enqueue fail-queued failed");
        await ExpectTransitionAsync(() => store.FailAsync(q.JobId, "worker-x", FailureClasses.Internal), JobTransitionReason.InvalidState, "fail on queued job rejected");
        Check.True(await store.GetAsync(q.JobId) == q, "queued job untouched by rejected fail");
    }

    private async Task InvariantsAsync()
    {
        var store = _store ?? throw new CheckFailure("store not initialised");
        await ResetJobsAsync();

        // Build exactly one row in each persisted state with the fake clock.
        var toSucceed = (await store.EnqueueAsync(Request("idem-inv-succeeded-source"))).Job ?? throw new CheckFailure("invariant enqueue 1 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var toRun = (await store.EnqueueAsync(Request("idem-inv-running"))).Job ?? throw new CheckFailure("invariant enqueue 2 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var toFail = (await store.EnqueueAsync(Request("idem-inv-failed-source"))).Job ?? throw new CheckFailure("invariant enqueue 3 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));
        var toQueue = (await store.EnqueueAsync(Request("idem-inv-queued"))).Job ?? throw new CheckFailure("invariant enqueue 4 failed");
        _clock.Advance(TimeSpan.FromSeconds(1));

        var succeeded = await store.CompleteAsync((await store.ClaimNextAsync("inv-w1", TimeSpan.FromSeconds(60)))!.JobId, "inv-w1");
        Check.Equal(toSucceed.JobId, succeeded.JobId, "first invariant claim is the oldest job and completes");
        var running = (await store.ClaimNextAsync("inv-w2", TimeSpan.FromSeconds(60)))!;
        Check.Equal(toRun.JobId, running.JobId, "second invariant claim stays running");
        var failed = await store.FailAsync((await store.ClaimNextAsync("inv-w3", TimeSpan.FromSeconds(60)))!.JobId, "inv-w3", FailureClasses.Internal);
        Check.Equal(toFail.JobId, failed.JobId, "third invariant claim fails with a contract failure class");
        Check.True(await store.GetAsync(toQueue.JobId) == toQueue, "fourth invariant job stays queued");

        await using var conn = await OpenTargetAsync();
        var violations = Convert.ToInt32(
            await ScalarAsync(
                conn,
                """
                SELECT count(*)::int FROM ocr."Jobs" WHERE
                  (state = 'queued' AND (lease_owner IS NOT NULL OR lease_expires_at IS NOT NULL OR heartbeat_at IS NOT NULL
                     OR finished_at IS NOT NULL OR retention_start IS NOT NULL OR expires_at IS NOT NULL OR failure_class IS NOT NULL))
                  OR (state = 'running' AND (lease_owner IS NULL OR lease_expires_at IS NULL OR heartbeat_at IS NULL
                     OR started_at IS NULL OR finished_at IS NOT NULL OR retention_start IS NOT NULL OR expires_at IS NOT NULL
                     OR failure_class IS NOT NULL OR attempts < 1))
                  OR (state = 'succeeded' AND (lease_owner IS NOT NULL OR lease_expires_at IS NOT NULL OR heartbeat_at IS NOT NULL
                     OR finished_at IS NULL OR retention_start IS NULL OR expires_at IS NULL OR failure_class IS NOT NULL
                     OR expires_at < retention_start))
                  OR (state = 'failed' AND (lease_owner IS NOT NULL OR lease_expires_at IS NOT NULL OR heartbeat_at IS NOT NULL
                     OR finished_at IS NULL OR retention_start IS NULL OR expires_at IS NULL OR failure_class IS NULL
                     OR expires_at < retention_start))
                """),
            CultureInfo.InvariantCulture);
        Check.Equal(0, violations, "no persisted row violates state/lease/retention invariants");

        foreach (var state in new[] { "queued", "running", "succeeded", "failed" })
        {
            var count = Convert.ToInt32(await ScalarAsync(conn, $"SELECT count(*)::int FROM ocr.\"Jobs\" WHERE state = '{state}'"), CultureInfo.InvariantCulture);
            Check.Equal(1, count, $"persisted jobs include exactly one row in state {state}");
        }

        Check.Equal(4, await CountJobsAsync(), "exactly four invariant rows persist across all states");
    }

    private async Task SchemaIsolationAsync()
    {
        await using var conn = await OpenTargetAsync();
        var fingerprint = await ReadGoldsettleFingerprintAsync(conn);
        Check.True(fingerprint.SequenceEqual(_goldsettleFingerprint), "goldsettle sentinel schema is untouched");
        var publicTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name");
        Check.Equal(0, publicTables.Count, "no objects created in the public schema");
        var otherSchemas = await ListStringsAsync(conn, "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema','pg_toast','ocr','goldsettle','public') ORDER BY schema_name");
        Check.Equal(0, otherSchemas.Count, "no other schemas created");
    }

    private void CheckNoSecrets()
    {
        var combined = string.Join("\n", _output);
        Check.NoLeak(combined, "E2E output", _secrets.ToArray());
    }

    private async Task CleanupAsync()
    {
        Exception? failure = null;

        if (_databaseCreated && !_databaseDropped && _adminConnectionString.Length > 0)
        {
            try
            {
                await using var admin = new NpgsqlConnection(_adminConnectionString);
                await admin.OpenAsync();
                await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
                _databaseDropped = true;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }

        if (_containerStarted && !_containerRemoved)
        {
            var remove = await RunProcessAsync("docker", new[] { "rm", "-f", _containerName }, _tempDir, 60);
            Check.Equal(0, remove.ExitCode, "disposable PostgreSQL remove exit code");
            _containerRemoved = true;
            var inspect = await RunProcessAsync("docker", new[] { "inspect", _containerName }, _tempDir, 30);
            Check.True(inspect.ExitCode != 0, "disposable PostgreSQL container removed");
        }

        if (failure is not null)
        {
            throw new CheckFailure("disposable database cleanup failed: " + failure.GetType().Name);
        }
    }

    private void TryDeleteTempDir()
    {
        if (_tempDir.Length == 0)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task ResetJobsAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(conn, "DELETE FROM ocr.\"Jobs\"");
    }

    private async Task<int> CountJobsAsync()
    {
        await using var conn = await OpenTargetAsync();
        return Convert.ToInt32(await ScalarAsync(conn, "SELECT count(*)::int FROM ocr.\"Jobs\""), CultureInfo.InvariantCulture);
    }

    private async Task<NpgsqlConnection> OpenTargetAsync()
    {
        var conn = new NpgsqlConnection(_targetConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<List<string>> ReadGoldsettleFingerprintAsync(NpgsqlConnection conn)
    {
        var fingerprint = new List<string>();
        await using (var command = new NpgsqlCommand("SELECT id::text || ':' || note FROM goldsettle.\"Sentinel\" ORDER BY id", conn))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                fingerprint.Add(reader.GetString(0));
            }
        }

        var tables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'goldsettle' ORDER BY table_name");
        fingerprint.Add("tables=" + string.Join(',', tables));
        return fingerprint;
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<List<string>> ListStringsAsync(NpgsqlConnection connection, string sql)
    {
        var values = new List<string>();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static EnqueueRequest Request(
        string key,
        long attachmentId = 9001,
        string? digest = null,
        int sourceRevision = 3,
        string mime = "image/jpeg",
        long byteLength = 81234,
        string? associationId = "assoc:9001",
        string configVersion = "ocr-config-v1",
        string? readerVersion = "reader-v1",
        string? callbackUrl = null,
        short priority = 0) => new(
            IdempotencyKey: key,
            AttachmentId: attachmentId,
            OriginalDigest: digest ?? Digest(),
            SourceRevision: sourceRevision,
            Mime: mime,
            ByteLength: byteLength,
            AssociationId: associationId,
            ConfigVersion: configVersion,
            ReaderVersion: readerVersion,
            CallbackUrl: callbackUrl,
            Priority: priority);

    private static string Digest(char fill = 'a') => "sha256:" + new string(fill, 64);

    private static string BuildStorageConfigJson(string connectionString) => new JsonObject
    {
        ["store"] = new JsonObject
        {
            ["connectionString"] = connectionString,
            ["connectTimeoutSeconds"] = 5,
            ["commandTimeoutSeconds"] = 15,
        },
        ["limits"] = new JsonObject
        {
            ["maxQueueDepth"] = 500,
            ["jobTimeoutSeconds"] = 20,
            ["maxPages"] = 8,
            ["maxImageDimensionPx"] = 2400,
            ["maxInputBytes"] = 1_048_576,
            ["maxArtifactBytes"] = 16_777_216,
        },
    }.ToJsonString();

    private static async Task ExpectValidationAsync(Func<Task> action, string message)
    {
        try
        {
            await action();
        }
        catch (JobStoreValidationException ex)
        {
            Check.Equal(JobStoreValidationException.ErrorCode, ex.Code, message + " (code)");
            return;
        }
        catch (Exception ex)
        {
            throw new CheckFailure($"{message}: expected validation exception got {ex.GetType().Name}");
        }

        throw new CheckFailure($"{message}: expected validation exception but call succeeded");
    }

    private static async Task<string> CaptureValidationMessageAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (JobStoreValidationException ex)
        {
            return ex.Message;
        }

        throw new CheckFailure("expected a validation exception");
    }

    private static async Task ExpectTransitionAsync(Func<Task> action, JobTransitionReason expected, string message)
    {
        try
        {
            await action();
        }
        catch (JobTransitionException ex)
        {
            Check.Equal(expected, ex.Reason, message + " (reason)");
            return;
        }
        catch (Exception ex)
        {
            throw new CheckFailure($"{message}: expected transition exception got {ex.GetType().Name}");
        }

        throw new CheckFailure($"{message}: expected transition exception but call succeeded");
    }

    private static async Task ExpectNotFoundAsync(Func<Task> action, string message)
    {
        try
        {
            await action();
        }
        catch (JobNotFoundException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new CheckFailure($"{message}: expected not-found exception got {ex.GetType().Name}");
        }

        throw new CheckFailure($"{message}: expected not-found exception but call succeeded");
    }

    private static string RandomKey()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        string fileName,
        string[] arguments,
        string workingDirectory,
        int timeoutSeconds)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            throw new CheckFailure($"Failed to start '{fileName}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            return (-1, "process timed out");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return (process.ExitCode, stdout + stderr);
    }
}