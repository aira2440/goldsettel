#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Jobs/GoldSettle.Ocr.Jobs.csproj
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj

using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Storage;
using Npgsql;

// OCR-07B runnable async worker E2E (synthetic data only; disposable PostgreSQL database goldsettle_ocr_test_ocr07b).
// Single owned file: run with `dotnet run tests/ocr/WorkerTests.cs`.
// Uses GOLDSETTLE_OCR_TEST_PG / GOLDSETTLE_TEST_PG when set (disposable PostgreSQL with CREATE DATABASE permission);
// otherwise starts its own isolated disposable postgres:18-alpine container on a fixed free loopback port and removes
// it in finally. Never connects to or modifies the GoldSettle application database or any other project's database.
// A deterministic fake clock drives job timeout, backoff, lease/heartbeat and poll timers; synthetic local child
// processes prove that per-job timeout and worker shutdown cancellation terminate the whole child process tree.
return await WorkerE2E.RunAsync();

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

/// <summary>Deterministic fake clock with manually advanced timers (Task.Delay/CancelAfter/CreateTimer).</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<FakeTimer> _timers = new();
    private DateTimeOffset _now;

    public FakeTimeProvider(DateTimeOffset start)
    {
        _now = start.ToUniversalTime();
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (callback is null)
        {
            throw new ArgumentNullException(nameof(callback));
        }

        var timer = new FakeTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
            timer.ScheduleLocked(_now, dueTime, period);
        }

        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta));
        }

        var due = new List<(TimerCallback Callback, object? State)>();
        lock (_gate)
        {
            _now = _now.Add(delta);
            foreach (var timer in _timers.ToArray())
            {
                if (timer.TryFireLocked(_now, out var callback, out var state))
                {
                    due.Add((callback, state));
                }
            }

            _timers.RemoveAll(static timer => timer.Disposed);
        }

        foreach (var (callback, state) in due)
        {
            callback(state);
        }
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly FakeTimeProvider _clock;
        private DateTimeOffset? _dueAt;
        private TimeSpan _period;

        public FakeTimer(FakeTimeProvider clock, TimerCallback callback, object? state)
        {
            _clock = clock;
            Callback = callback;
            State = state;
            _period = Timeout.InfiniteTimeSpan;
        }

        public TimerCallback Callback { get; }

        public object? State { get; }

        public bool Disposed { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_clock._gate)
            {
                if (Disposed)
                {
                    return false;
                }

                ScheduleLocked(_clock._now, dueTime, period);
                return true;
            }
        }

        public void Dispose()
        {
            lock (_clock._gate)
            {
                Disposed = true;
                _dueAt = null;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void ScheduleLocked(DateTimeOffset now, TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                _dueAt = null;
            }
            else
            {
                _dueAt = dueTime <= TimeSpan.Zero ? now : now.Add(dueTime);
            }
        }

        public bool TryFireLocked(DateTimeOffset now, out TimerCallback callback, out object? state)
        {
            callback = Callback;
            state = State;
            if (Disposed || _dueAt is null || _dueAt.Value > now)
            {
                return false;
            }

            _dueAt = _period > TimeSpan.Zero ? now.Add(_period) : null;
            return true;
        }
    }
}

/// <summary>
/// Synthetic processor output store. Processors write a staging (<c>.partial</c>) file and publish the result
/// only through an atomic temp-file move to <c>.result.json</c>; committed results are complete JSON payloads.
/// </summary>
internal sealed class SyntheticResultStore
{
    private readonly string _root;

    public SyntheticResultStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(_root);
    }

    public string ResultPath(string jobId) => Path.Combine(_root, FileName(jobId) + ".result.json");

    public string StagingPath(string jobId) => Path.Combine(_root, FileName(jobId) + ".partial");

    public void WriteStaging(OcrJob job, string marker) => File.WriteAllText(StagingPath(job.JobId), "partial:" + marker);

    public void Commit(OcrJob job, string marker)
    {
        var payload = new JsonObject
        {
            ["jobId"] = job.JobId,
            ["attachmentId"] = job.AttachmentId,
            ["originalDigest"] = job.OriginalDigest,
            ["marker"] = marker,
            ["complete"] = true,
        }.ToJsonString();
        var temp = ResultPath(job.JobId) + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, ResultPath(job.JobId), overwrite: true);
        try
        {
            File.Delete(StagingPath(job.JobId));
        }
        catch (IOException)
        {
        }
    }

    public IReadOnlyList<string> CommittedResultFiles() =>
        Directory.Exists(_root) ? Directory.GetFiles(_root, "*.result.json") : Array.Empty<string>();

    public IReadOnlyList<string> StagingFiles() =>
        Directory.Exists(_root) ? Directory.GetFiles(_root, "*.partial") : Array.Empty<string>();

    public void Reset()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(_root))
        {
            File.Delete(file);
        }
    }

    private static string FileName(string jobId) => jobId.Replace(':', '_');
}

internal sealed class WorkerE2E
{
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr07b";
    private const string SyntheticMarker = "SYNTHETIC_SECRET_MARKER_9c2e";
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(30);
    private static readonly TimeSpan DefaultLease = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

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
    private SyntheticResultStore? _results;
    private int _idSequence;
    private List<string> _goldsettleFingerprint = new();

    private WorkerE2E()
    {
        _runner = new CheckRunner(_output);
        _secrets.Add(SyntheticMarker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new WorkerE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db", SetupAsync);
            await _runner.RunAsync("backpressure-admission-and-original-preserved", BackpressureAsync);
            await _runner.RunAsync("bounded-concurrency-and-no-job-blocks-others", ConcurrencyAsync);
            await _runner.RunAsync("per-job-timeout-kills-child-tree-and-terminal-failure", TimeoutTreeAsync);
            await _runner.RunAsync("shutdown-cancel-kills-child-and-recovers-on-restart", ShutdownRecoveryAsync);
            await _runner.RunAsync("transient-retry-backoff-max-two-with-fake-clock", TransientBackoffAsync);
            await _runner.RunAsync("failure-class-routing-matrix", FailureClassMatrixAsync);
            await _runner.RunAsync("restart-recovery-crash-mid-job-no-partial-output", CrashRecoveryAsync);
            await _runner.RunAsync("lease-heartbeat-prevents-steal", HeartbeatAsync);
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
        Console.WriteLine($"OCR_WORKER_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    private JobStore CreateStore() => new(
        ConnectionFactory(),
        _clock,
        RetentionWindow,
        () => $"job:synthetic-{Interlocked.Increment(ref _idSequence):D6}");

    private Func<DbConnection> ConnectionFactory()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        return () => new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(settings.Store, pooling: true));
    }

    private OcrWorker CreateWorker(
        string workerId,
        JobProcessor processor,
        int maxConcurrency = 2,
        TimeSpan? leaseDuration = null,
        TimeSpan? heartbeatInterval = null,
        TimeSpan? pollInterval = null,
        RetryPolicy? retryPolicy = null,
        TimeSpan? jobTimeout = null)
    {
        var limits = _settings!.Limits;
        return new OcrWorker(
            _store!,
            ConnectionFactory(),
            new OcrWorkerOptions
            {
                WorkerId = workerId,
                MaxConcurrency = maxConcurrency,
                JobTimeout = jobTimeout ?? limits.JobTimeout,
                LeaseDuration = leaseDuration ?? DefaultLease,
                HeartbeatInterval = heartbeatInterval ?? DefaultHeartbeat,
                PollInterval = pollInterval ?? DefaultPoll,
                CanAcceptQueueDepth = limits.CanAcceptQueueDepth,
                RetryPolicy = retryPolicy ?? RetryPolicy.Default,
            },
            processor,
            _clock);
    }

    private async Task WithWorkerAsync(OcrWorker worker, Func<Task> body)
    {
        using var stop = new CancellationTokenSource();
        var runTask = worker.RunAsync(stop.Token);
        try
        {
            await body();
        }
        finally
        {
            stop.Cancel();
            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (TimeoutException)
            {
                throw new CheckFailure("worker did not stop promptly after cancellation");
            }
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string message, int timeoutMs = 20000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        if (await condition())
        {
            return;
        }

        throw new CheckFailure("timed out waiting for " + message);
    }

    /// <summary>
    /// Advances the fake clock in fixed steps until the condition holds. After each step the worker gets a short
    /// real-time window to observe the fired timer and finish its database round-trip at the frozen fake clock.
    /// </summary>
    private async Task AdvanceUntilAsync(TimeSpan step, Func<Task<bool>> condition, string message, TimeSpan limit)
    {
        var advanced = TimeSpan.Zero;
        while (true)
        {
            if (await condition())
            {
                return;
            }

            if (advanced >= limit)
            {
                throw new CheckFailure("fake clock limit reached waiting for " + message);
            }

            _clock.Advance(step);
            advanced += step;

            var settleUntil = DateTime.UtcNow.AddMilliseconds(150);
            while (DateTime.UtcNow < settleUntil)
            {
                await Task.Delay(5);
                if (await condition())
                {
                    return;
                }
            }
        }
    }

    private async Task AdvanceStepsAsync(TimeSpan step, int count)
    {
        for (var i = 0; i < count; i++)
        {
            _clock.Advance(step);
            await Task.Delay(60);
        }
    }

    /// <summary>
    /// Advances the fake clock in fixed steps to an exact instant and then stops, so timers due at or before the
    /// target fire while the worker can complete its round-trip at the frozen fake clock (no extra stepping).
    /// </summary>
    private async Task AdvanceToAsync(DateTimeOffset target)
    {
        while (_clock.GetUtcNow() < target)
        {
            var remaining = target - _clock.GetUtcNow();
            var delta = remaining < Step ? remaining : Step;
            _clock.Advance(delta);
            await Task.Delay(40);
        }
    }

    /// <summary>
    /// Advances to a lease-expiry instant and waits (without further clock movement) for the post-expiry effect.
    /// If the worker's poll timer drifted by a step, single steps are added until the effect is observed; the fake
    /// clock stays frozen at the boundary where the effect was recorded.
    /// </summary>
    private async Task WaitForExpiryEffectAsync(DateTimeOffset leaseExpiry, Func<Task<bool>> condition, string message)
    {
        await AdvanceToAsync(leaseExpiry);
        for (var round = 0; round < 8; round++)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(round == 0 ? 1500 : 600);
            while (DateTime.UtcNow < deadline)
            {
                if (await condition())
                {
                    return;
                }

                await Task.Delay(10);
            }

            _clock.Advance(Step);
        }

        if (await condition())
        {
            return;
        }

        throw new CheckFailure("timed out waiting for " + message);
    }

    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr-worker-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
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

        var limits = _settings.Limits;
        Check.Equal(2, limits.MaxQueueDepth, "configured bounded maxQueueDepth");
        Check.Equal(TimeSpan.FromSeconds(5), limits.JobTimeout, "configured per-job timeout");
        Check.True(limits.CanAcceptQueueDepth(0) && limits.CanAcceptQueueDepth(1), "limits accept queue depths below the cap");
        Check.True(!limits.CanAcceptQueueDepth(2) && !limits.CanAcceptQueueDepth(3), "limits reject queue depths at or above the cap");
        Check.True(!limits.CanAcceptQueueDepth(-1), "limits fail closed for a negative queue depth");

        _results = new SyntheticResultStore(Path.Combine(_tempDir, "results"));
        _store = CreateStore();
    }

    private async Task StartDisposableContainerAsync()
    {
        _containerName = "gs-ocr07b-worker-e2e-" + Guid.NewGuid().ToString("N")[..10];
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

    // ------------------------------------------------------------------------------------------------
    // Check: bounded queue backpressure rejects without dropping or mutating the original
    // ------------------------------------------------------------------------------------------------
    private async Task BackpressureAsync()
    {
        var store = _store!;
        await ResetAsync();
        var worker = CreateWorker("worker-backpressure", CreateOkProcessor());

        // Validation still fails closed before any write when capacity is available.
        await ExpectValidationAsync(
            () => worker.EnqueueWithBackpressureAsync(Request("idem-bp-bad", attachmentId: 0)),
            "invalid request rejected with validation error");
        Check.Equal(0L, await CountJobsAsync(), "invalid request writes no job row");

        var first = await worker.EnqueueWithBackpressureAsync(Request("idem-bp-1"));
        Check.True(first.IsCreated && first.Job is not null, "first job admitted at depth 0");
        var second = await worker.EnqueueWithBackpressureAsync(Request("idem-bp-2"));
        Check.True(second.IsCreated && second.Job is not null, "second job admitted at depth 1");
        Check.Equal(2L, await worker.GetQueueDepthAsync(), "pending queue depth is 2 (queued)");

        var beforeCount = await CountJobsAsync();
        var secondBefore = (await store.GetAsync(second.Job!.JobId))!;
        var rejected = Request("idem-bp-3", attachmentId: 9003);
        var snapshot = rejected;
        var third = await worker.EnqueueWithBackpressureAsync(rejected);
        Check.True(third.IsBackpressured && !third.IsCreated && third.Job is null, "third new job is rejected with backpressure at the cap");
        Check.True(ReferenceEquals(rejected, snapshot), "rejected request object is not mutated");
        Check.Equal("idem-bp-3", rejected.IdempotencyKey, "original idempotency key is preserved");
        Check.Equal(9003L, rejected.AttachmentId, "original attachment id is preserved");
        Check.Equal(beforeCount, await CountJobsAsync(), "backpressure writes no job row");
        Check.Equal(0L, await CountJobsWithKeyAsync("idem-bp-3"), "rejected job is not persisted");
        Check.True(await store.GetAsync(second.Job!.JobId) == secondBefore, "existing queued row is untouched by backpressure");

        // An existing idempotency key is not new work: duplicate/conflict resolution still applies while full.
        var duplicate = await worker.EnqueueWithBackpressureAsync(Request("idem-bp-1"));
        Check.True(duplicate.IsDuplicate && duplicate.Job is not null && duplicate.Job.JobId == first.Job!.JobId, "duplicate existing key returns the existing job while full, not backpressure");
        var conflict = await worker.EnqueueWithBackpressureAsync(Request("idem-bp-1", associationId: "assoc:changed"));
        Check.True(conflict.IsConflict && conflict.Job is null, "same key with changed canonical field conflicts while full");
        Check.Equal(beforeCount, await CountJobsAsync(), "duplicate and conflict while full write no rows");

        // Draining frees capacity and the exact rejected original is admitted (never dropped).
        await WithWorkerAsync(worker, async () =>
        {
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "both admitted jobs succeed");
            Check.Equal(0L, await worker.GetQueueDepthAsync(), "queue depth returns to 0 after drain");
            var retried = await worker.EnqueueWithBackpressureAsync(rejected);
            Check.True(retried.IsCreated && retried.Job is not null, "previously backpressured original is admitted after drain");
            Check.Equal("idem-bp-3", retried.Job!.IdempotencyKey, "original idempotency key preserved on retry");
            Check.Equal(9003L, retried.Job.AttachmentId, "original attachment id preserved on retry");
            await AdvanceUntilAsync(Step, async () => await CountByStateAsync("succeeded") == 3, "retried original succeeds as the worker polls again", TimeSpan.FromSeconds(10));
        });

        // Parallel admission is serialized: at cap 2 exactly two of eight new requests are admitted.
        await ResetAsync();
        var parallelWorker = CreateWorker("worker-backpressure-concurrent", CreateOkProcessor());
        var requests = Enumerable.Range(0, 8).Select(i => Request("idem-bp-par-" + i, attachmentId: 9200 + i)).ToArray();
        var results = await Task.WhenAll(requests.Select(request => parallelWorker.EnqueueWithBackpressureAsync(request)));
        Check.Equal(2, results.Count(result => result.IsCreated), "exactly two parallel new requests are admitted at the cap");
        Check.Equal(6, results.Count(result => result.IsBackpressured), "six parallel new requests are rejected with backpressure");
        Check.Equal(2L, await CountJobsAsync(), "exactly two rows persist for parallel admission");
        Check.Equal(2L, await parallelWorker.GetQueueDepthAsync(), "pending depth equals the admitted count");

        // Queue depth counts running jobs too: a running job plus a queued job still fills the cap of 2.
        await ResetAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatedWorker = CreateWorker(
            "worker-backpressure-running",
            async (job, ct) =>
            {
                await gate.Task.WaitAsync(ct);
                _results!.Commit(job, "running-counts");
                return JobExecutionOutcome.Success;
            },
            maxConcurrency: 1);
        var runningSeed = (await store.EnqueueAsync(Request("idem-bp-run-1"))).Job!;
        await WithWorkerAsync(gatedWorker, async () =>
        {
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(runningSeed.JobId);
                return row is not null && row.State == JobState.Running;
            }, "first job is claimed and running");
            var queuedSeed = await gatedWorker.EnqueueWithBackpressureAsync(Request("idem-bp-run-2"));
            Check.True(queuedSeed.IsCreated, "second job admitted while first is running (depth 1)");
            Check.Equal(2L, await gatedWorker.GetQueueDepthAsync(), "depth counts running plus queued jobs");
            var blocked = await gatedWorker.EnqueueWithBackpressureAsync(Request("idem-bp-run-3"));
            Check.True(blocked.IsBackpressured, "running plus queued fills the cap and rejects the third job");
            Check.Equal(2L, await CountJobsAsync(), "no row written for the rejected job while running is counted");
            gate.TrySetResult(true);
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "running and queued jobs complete");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: bounded concurrency semaphore; no job blocks others
    // ------------------------------------------------------------------------------------------------
    private async Task ConcurrencyAsync()
    {
        var store = _store!;
        await ResetAsync();

        // Five seeded jobs against a concurrency bound of 2: exactly two are in flight at any time.
        for (var i = 1; i <= 5; i++)
        {
            var seeded = await store.EnqueueAsync(Request("idem-gate-" + i, associationId: "assoc:gated"));
            Check.True(seeded.IsCreated, "seeded gated job " + i);
        }

        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;
        var sync = new object();
        JobProcessor gatedProcessor = async (job, ct) =>
        {
            var now = Interlocked.Increment(ref active);
            lock (sync)
            {
                if (now > maxActive)
                {
                    maxActive = now;
                }
            }

            try
            {
                await gate.Task.WaitAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }

            _results!.WriteStaging(job, "gated");
            _results.Commit(job, "gated");
            return JobExecutionOutcome.Success;
        };

        var worker = CreateWorker("worker-gate", gatedProcessor, maxConcurrency: 2);
        await WithWorkerAsync(worker, async () =>
        {
            await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref active) == 2), "two jobs in flight at the concurrency bound");
            await WaitUntilAsync(async () => await CountByStateAsync("running") == 2, "two running rows at the concurrency bound");
            Check.Equal(3L, await CountByStateAsync("queued"), "three jobs wait in the queue");
            await Task.Delay(400);
            Check.Equal(2, Volatile.Read(ref active), "a third job is not claimed while both slots are busy");
            lock (sync)
            {
                Check.Equal(2, maxActive, "observed concurrency never exceeds MaxConcurrency");
            }

            gate.TrySetResult(true);
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 5, "all five jobs succeed after release");
            lock (sync)
            {
                Check.Equal(2, maxActive, "concurrency bound held for the whole run");
            }

            Check.Equal(5L, await CountByStateAsync("succeeded"), "all five gated jobs succeeded");
            Check.Equal(0L, await CountByStateAsync("queued") + await CountByStateAsync("running"), "no queued or running jobs remain");
        });

        // A slow/timed-out job never blocks another job: the fast job completes while the slow child runs.
        await ResetAsync();
        var child = BuildSyntheticChild("noblock");
        var runner = new ChildProcessRunner();
        var results = _results!;
        var invocations = new ConcurrentQueue<(string JobId, int Attempt, DateTimeOffset At)>();
        JobProcessor handler = async (OcrJob job, CancellationToken ct) =>
        {
            invocations.Enqueue((job.JobId, job.Attempts, _clock.GetUtcNow()));
            results.WriteStaging(job, "attempt-" + job.Attempts);
            if (job.AssociationId == "assoc:child-once" && job.Attempts == 1)
            {
                await runner.RunAsync(child.Spec, ct);
                ct.ThrowIfCancellationRequested();
                return JobExecutionOutcome.Failed(FailureClasses.ToolCrash);
            }

            results.Commit(job, "rescued-attempt-" + job.Attempts);
            return JobExecutionOutcome.Success;
        };

        var slow = (await store.EnqueueAsync(Request("idem-noblock-slow", associationId: "assoc:child-once"))).Job!;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var fast = (await store.EnqueueAsync(Request("idem-noblock-fast", associationId: "assoc:ok"))).Job!;
        var startedFake = _clock.GetUtcNow();
        var parentPid = 0;
        var grandchildPid = 0;
        var blockingWorker = CreateWorker("worker-noblock", handler, maxConcurrency: 2);
        try
        {
            await WithWorkerAsync(blockingWorker, async () =>
            {
                await WaitUntilAsync(async () => (await store.GetAsync(fast.JobId))!.State == JobState.Succeeded, "fast job succeeds while the slow job runs");
                await WaitUntilAsync(() => Task.FromResult(invocations.Any(item => item.JobId == slow.JobId && item.Attempt == 1)), "slow job attempt 1 invoked");
                await WaitUntilAsync(() => Task.FromResult(File.Exists(child.GrandchildPidFile) && File.Exists(child.ParentPidFile)), "synthetic child tree started");
                parentPid = ReadPid(child.ParentPidFile);
                grandchildPid = ReadPid(child.GrandchildPidFile);

                var slowRow = (await store.GetAsync(slow.JobId))!;
                var slowStart = invocations.First(item => item.JobId == slow.JobId && item.Attempt == 1).At;
                Check.Equal(startedFake, slowStart, "slow job attempt 1 invoked at worker start");
                Check.Equal(JobState.Running, slowRow.State, "slow job is still running when the fast job succeeded");
                Check.Equal(1, slowRow.Attempts, "slow job is on its first attempt");
                Check.Equal<DateTimeOffset?>(startedFake, slowRow.StartedAt, "slow job was claimed at worker start");
                Check.True(IsProcessAlive(parentPid) && IsProcessAlive(grandchildPid), "synthetic child tree is alive during the attempt");
                Check.True(!File.Exists(results.ResultPath(slow.JobId)), "no committed result for the slow job yet");
                Check.True(File.Exists(results.ResultPath(fast.JobId)), "fast job committed its result");

                // Per-job timeout at the configured 5 s wall clock: child tree killed, 1 s backoff retry scheduled.
                var timeoutTarget = slowStart.AddSeconds(5);
                await AdvanceToAsync(timeoutTarget);
                await WaitUntilAsync(async () =>
                {
                    var row = await store.GetAsync(slow.JobId);
                    return row is not null && row.State == JobState.Running && row.Attempts == 1
                        && row.FailureClass is null && row.LeaseExpiresAt == timeoutTarget.AddSeconds(1);
                }, "timeout at 5 s kills the child tree and schedules a 1 s backoff retry");
                var timedOutAt = _clock.GetUtcNow();
                Check.Equal(timeoutTarget, timedOutAt, "per-job timeout fired at the exact 5 s wall clock");
                await WaitUntilAsync(() => Task.FromResult(!IsProcessAlive(grandchildPid) && !IsProcessAlive(parentPid)), "per-job timeout kills the child process tree", 10000);
                Check.True(!File.Exists(child.GrandchildDoneFile), "killed child never completed its work");
                Check.Equal(1, invocations.Count(item => item.JobId == slow.JobId), "timed-out attempt invoked once");

                // Backoff elapses: attempt 2 succeeds and completes without any extra clock advance.
                await AdvanceToAsync(timedOutAt.AddSeconds(1));
                await WaitUntilAsync(() => Task.FromResult(invocations.Count(item => item.JobId == slow.JobId && item.Attempt == 2) == 1), "attempt 2 invoked once the 1 s backoff lease expires", 10000);
                var attempt2 = invocations.First(item => item.JobId == slow.JobId && item.Attempt == 2).At;
                Check.True(attempt2 >= timedOutAt.AddSeconds(1), "attempt 2 claimed no earlier than the backoff expiry");
                Check.True(attempt2 <= timedOutAt.AddSeconds(2), "attempt 2 claimed promptly after the backoff expiry");
                await WaitUntilAsync(async () => (await store.GetAsync(slow.JobId))!.State == JobState.Succeeded, "rescued attempt completes");
                var finalRow = (await store.GetAsync(slow.JobId))!;
                Check.Equal(2, finalRow.Attempts, "timed-out job completed on attempt 2 (one bounded retry)");
                Check.Equal<DateTimeOffset?>(startedFake, finalRow.StartedAt, "first start timestamp preserved across the retry");
                Check.Equal<DateTimeOffset?>(attempt2, finalRow.FinishedAt, "attempt 2 completed at its frozen fake clock instant");
                Check.Null(finalRow.FailureClass, "successful retry leaves no failure class");
                Check.Null(finalRow.LeaseOwner, "terminal job lease cleared");
                Check.Equal(2, invocations.Count(item => item.JobId == slow.JobId), "slow job invoked twice in total");
                Check.Equal(1, results.CommittedResultFiles().Count(file => file == results.ResultPath(slow.JobId)), "exactly one committed result for the rescued job");
                Check.Equal(2L, await CountByStateAsync("succeeded"), "fast and rescued jobs both succeeded");
            });
        }
        finally
        {
            KillPidQuietly(parentPid);
            KillPidQuietly(grandchildPid);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: per-job timeout kills the child process tree and is retried; child runner normal path
    // ------------------------------------------------------------------------------------------------
    private async Task TimeoutTreeAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;

        // Normal (non-cancelled) child run capture still works for the placeholder tool invocation.
        var runner = new ChildProcessRunner();
        var quickScript = "Write-Output 'synthetic-child-ok'";
        var quickEncoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(quickScript));
        var quickFile = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh";
        var quickArgs = OperatingSystem.IsWindows()
            ? new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", quickEncoded }
            : new[] { "-c", "echo synthetic-child-ok" };
        var quick = await runner.RunAsync(new ChildProcessSpec(quickFile, quickArgs), CancellationToken.None);
        Check.Equal(0, quick.ExitCode, "synthetic quick child exit code");
        Check.True(!quick.Cancelled, "synthetic quick child was not cancelled");
        Check.True(quick.StandardOutput.Contains("synthetic-child-ok", StringComparison.Ordinal), "synthetic quick child stdout captured");

        var child = BuildSyntheticChild("timeout");
        var invocationFake = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        var cancelFake = new ConcurrentQueue<DateTimeOffset>();
        JobProcessor handler = async (OcrJob job, CancellationToken ct) =>
        {
            invocationFake.Enqueue((job.Attempts, _clock.GetUtcNow()));
            results.WriteStaging(job, "attempt-" + job.Attempts);
            try
            {
                if (job.Attempts == 1)
                {
                    await runner.RunAsync(child.Spec, ct);
                    ct.ThrowIfCancellationRequested();
                    return JobExecutionOutcome.Failed(FailureClasses.ToolCrash);
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return JobExecutionOutcome.Success;
            }
            catch (OperationCanceledException)
            {
                cancelFake.Enqueue(_clock.GetUtcNow());
                throw;
            }
        };

        var job = (await store.EnqueueAsync(Request("idem-timeout-exhaust", associationId: "assoc:timeout-always"))).Job!;
        var parentPid = 0;
        var grandchildPid = 0;
        var worker = CreateWorker("worker-timeout", handler, maxConcurrency: 1);
        try
        {
            await WithWorkerAsync(worker, async () =>
            {
                await WaitUntilAsync(() => Task.FromResult(invocationFake.Count >= 1), "attempt 1 invoked");
                var attempt1 = invocationFake.ToArray()[0];
                Check.Equal(1, attempt1.Attempt, "attempt 1 invoked");
                await WaitUntilAsync(() => Task.FromResult(File.Exists(child.GrandchildPidFile) && File.Exists(child.ParentPidFile)), "synthetic child tree started for attempt 1");
                parentPid = ReadPid(child.ParentPidFile);
                grandchildPid = ReadPid(child.GrandchildPidFile);

                // Attempt 1 times out at exactly 5 s after claim: child tree killed, transient retry with 1 s backoff.
                var timeout1 = attempt1.At.AddSeconds(5);
                await AdvanceToAsync(timeout1);
                await WaitUntilAsync(() => Task.FromResult(cancelFake.Count >= 1), "handler observed timeout cancellation on attempt 1", 10000);
                var firstCancel = cancelFake.ToArray()[0];
                Check.Equal(timeout1, firstCancel, "attempt 1 cancelled exactly at the 5 s per-job timeout");
                Check.Equal(TimeSpan.FromSeconds(5), firstCancel - attempt1.At, "attempt 1 timeout equals the configured job timeout");
                await WaitUntilAsync(() => Task.FromResult(!IsProcessAlive(grandchildPid) && !IsProcessAlive(parentPid)), "per-job timeout kills the child tree on attempt 1", 10000);
                Check.True(!File.Exists(child.GrandchildDoneFile), "killed child tree never completed");
                await WaitUntilAsync(async () =>
                {
                    var row = await store.GetAsync(job.JobId);
                    return row is not null && row.State == JobState.Running && row.Attempts == 1
                        && row.LeaseExpiresAt == firstCancel.AddSeconds(1) && row.FailureClass is null;
                }, "attempt 1 timeout recorded as a transient retry with 1 s backoff");

                // Attempt 2: claimed no earlier than the 1 s backoff expiry; times out again with 2 s backoff.
                await WaitForExpiryEffectAsync(firstCancel.AddSeconds(1), () => Task.FromResult(invocationFake.Count >= 2), "attempt 2 claimed after the 1 s backoff");
                var attempt2 = invocationFake.ToArray()[1];
                Check.Equal(2, attempt2.Attempt, "attempt 2 invoked");
                Check.True(attempt2.At >= firstCancel.AddSeconds(1), "attempt 2 claimed no earlier than the 1 s backoff expiry");
                var timeout2 = attempt2.At.AddSeconds(5);
                await AdvanceToAsync(timeout2);
                await WaitUntilAsync(() => Task.FromResult(cancelFake.Count >= 2), "attempt 2 times out at the per-job wall clock", 10000);
                var secondCancel = cancelFake.ToArray()[1];
                Check.Equal(timeout2, secondCancel, "attempt 2 cancelled exactly at its 5 s per-job timeout");
                await WaitUntilAsync(async () =>
                {
                    var row = await store.GetAsync(job.JobId);
                    return row is not null && row.State == JobState.Running && row.Attempts == 2
                        && row.LeaseExpiresAt == secondCancel.AddSeconds(2) && row.FailureClass is null;
                }, "attempt 2 timeout recorded as a transient retry with 2 s backoff");

                // Attempt 3: claimed after the 2 s backoff; retries exhausted -> terminal failed with tool-timeout.
                await WaitForExpiryEffectAsync(secondCancel.AddSeconds(2), () => Task.FromResult(invocationFake.Count >= 3), "attempt 3 claimed after the 2 s backoff");
                var attempt3 = invocationFake.ToArray()[2];
                Check.Equal(3, attempt3.Attempt, "attempt 3 invoked");
                Check.True(attempt3.At >= secondCancel.AddSeconds(2), "attempt 3 claimed no earlier than the 2 s backoff expiry");
                var timeout3 = attempt3.At.AddSeconds(5);
                await AdvanceToAsync(timeout3);
                await WaitUntilAsync(() => Task.FromResult(cancelFake.Count >= 3), "attempt 3 times out at the per-job wall clock", 10000);
                var thirdCancel = cancelFake.ToArray()[2];
                Check.Equal(timeout3, thirdCancel, "attempt 3 cancelled exactly at its 5 s per-job timeout");
                await WaitUntilAsync(async () =>
                {
                    var row = await store.GetAsync(job.JobId);
                    return row is not null && row.State == JobState.Failed && row.Attempts == 3;
                }, "attempt 3 timeout exhausts retries and fails terminally");

                var failed = (await store.GetAsync(job.JobId))!;
                var attempts = invocationFake.ToArray();
                var allCancels = cancelFake.ToArray();
                Check.Equal(3, allCancels.Length, "three attempts each hit the per-job timeout");
                Check.Equal(FailureClasses.ToolTimeout, failed.FailureClass, "terminal timeout failure class recorded");
                Check.Equal<DateTimeOffset?>(allCancels[2], failed.FinishedAt, "finished_at is the attempt 3 timeout instant");
                Check.Equal<DateTimeOffset?>(allCancels[2], failed.RetentionStart, "retention_start set at terminal failure");
                Check.Equal<DateTimeOffset?>(allCancels[2].Add(RetentionWindow), failed.ExpiresAt, "retention expiry is 30 days after failure");
                Check.Null(failed.LeaseOwner, "terminal failure clears lease owner");
                Check.Null(failed.LeaseExpiresAt, "terminal failure clears lease expiry");
                Check.Null(failed.HeartbeatAt, "terminal failure clears heartbeat");
                Check.True(failed.StartedAt is not null && failed.StartedAt == attempts[0].At, "first start timestamp preserved");
                Check.Equal(3, invocationFake.Count, "exactly three attempts (initial + max two retries)");
                Check.Equal(0, results.CommittedResultFiles().Count, "timed-out job committed no partial output");
                Check.True(File.Exists(results.StagingPath(job.JobId)), "only the uncommitted staging file exists");

                // No further retries after the bounded policy is exhausted.
                await AdvanceStepsAsync(TimeSpan.FromSeconds(1), 10);
                await Task.Delay(200);
                var stillFailed = (await store.GetAsync(job.JobId))!;
                Check.Equal(JobState.Failed, stillFailed.State, "exhausted job stays failed");
                Check.Equal(3, stillFailed.Attempts, "exhausted job is never retried again");
                Check.Equal(3, invocationFake.Count, "handler not invoked after retries are exhausted");
            });
        }
        finally
        {
            KillPidQuietly(parentPid);
            KillPidQuietly(grandchildPid);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: shutdown cancellation kills child processes, releases the lease and recovers on restart
    // ------------------------------------------------------------------------------------------------
    private async Task ShutdownRecoveryAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;
        var child = BuildSyntheticChild("shutdown");
        var runner = new ChildProcessRunner();
        var invocations = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        JobProcessor handler = async (OcrJob job, CancellationToken ct) =>
        {
            invocations.Enqueue((job.Attempts, _clock.GetUtcNow()));
            results.WriteStaging(job, "attempt-" + job.Attempts);
            if (job.Attempts == 1)
            {
                await runner.RunAsync(child.Spec, ct);
                ct.ThrowIfCancellationRequested();
                return JobExecutionOutcome.Failed(FailureClasses.ToolCrash);
            }

            results.Commit(job, "recovered-after-shutdown");
            return JobExecutionOutcome.Success;
        };

        var job = (await store.EnqueueAsync(Request("idem-shutdown", associationId: "assoc:shutdown"))).Job!;
        var claimedAt = _clock.GetUtcNow();
        var parentPid = 0;
        var grandchildPid = 0;
        try
        {
            var worker = CreateWorker("worker-shutdown", handler, maxConcurrency: 1);
            using (var stop = new CancellationTokenSource())
            {
                var runTask = worker.RunAsync(stop.Token);
                try
                {
                    await WaitUntilAsync(() => Task.FromResult(File.Exists(child.GrandchildPidFile) && File.Exists(child.ParentPidFile)), "synthetic child tree started under the worker");
                    parentPid = ReadPid(child.ParentPidFile);
                    grandchildPid = ReadPid(child.GrandchildPidFile);
                    Check.True(IsProcessAlive(parentPid) && IsProcessAlive(grandchildPid), "child tree is alive before shutdown");

                    // Cancel the worker: in-flight attempt cancelled, child tree killed, lease released early.
                    stop.Cancel();
                    await runTask.WaitAsync(TimeSpan.FromSeconds(20));
                }
                catch (TimeoutException)
                {
                    stop.Cancel();
                    throw new CheckFailure("worker did not stop promptly after shutdown cancellation");
                }
            }

            Check.True(!worker.IsRunning, "worker reports stopped after shutdown cancellation");
            await WaitUntilAsync(() => Task.FromResult(!IsProcessAlive(parentPid) && !IsProcessAlive(grandchildPid)), "shutdown cancellation kills the child process tree", 10000);
            Check.True(!File.Exists(child.GrandchildDoneFile), "cancelled child tree never completed its work");

            var afterShutdown = (await store.GetAsync(job.JobId))!;
            Check.Equal(JobState.Running, afterShutdown.State, "shutdown cancellation leaves the job recoverable (running)");
            Check.Equal(1, afterShutdown.Attempts, "shutdown attempt counted once");
            Check.Equal("worker-shutdown", afterShutdown.LeaseOwner, "lease still owned until shortened expiry");
            Check.Equal<DateTimeOffset?>(claimedAt.AddMilliseconds(1), afterShutdown.LeaseExpiresAt, "lease shortened to the minimum positive recovery duration");
            Check.Null(afterShutdown.FailureClass, "shutdown cancellation is not recorded as a job failure");
            Check.Null(afterShutdown.FinishedAt, "shutdown cancellation records no finish time");
            Check.Null(afterShutdown.RetentionStart, "shutdown cancellation sets no retention window");
            Check.Equal(0, results.CommittedResultFiles().Count, "shutdown cancellation committed no result");
            Check.Equal(1, results.StagingFiles().Count, "only the uncommitted staging file remains after shutdown");
            Check.Equal(1, invocations.Count, "shutdown attempt invoked once");
        }
        finally
        {
            KillPidQuietly(parentPid);
            KillPidQuietly(grandchildPid);
        }

        // Restart: a fresh worker recovers the job once the shortened lease has expired.
        var invocationsAfterRestart = invocations;
        var restartWorker = CreateWorker("worker-restart", handler, maxConcurrency: 1);
        await WithWorkerAsync(restartWorker, async () =>
        {
            await Task.Delay(400);
            var untouched = (await store.GetAsync(job.JobId))!;
            Check.Equal(JobState.Running, untouched.State, "restart startup leaves the not-yet-expired shortened lease alone");
            Check.Equal(1, untouched.Attempts, "no restart attempt before the shortened lease expires");
            Check.Equal("worker-shutdown", untouched.LeaseOwner, "lease owner unchanged before expiry");

            await WaitForExpiryEffectAsync(
                claimedAt.AddMilliseconds(1),
                () => Task.FromResult(invocationsAfterRestart.Count >= 2),
                "restarted worker recovers the job after the shortened lease expires");
            var observedInvocations = invocationsAfterRestart.ToArray();
            var recoveredAttempt = observedInvocations[1];
            Check.Equal(2, recoveredAttempt.Attempt, "recovered attempt is attempt 2");
            Check.True(recoveredAttempt.At >= claimedAt.AddMilliseconds(1), "recovery ran after the shortened lease expiry");
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(job.JobId);
                return row is not null && row.State == JobState.Succeeded && row.Attempts == 2;
            }, "recovered attempt completes");

            var done = (await store.GetAsync(job.JobId))!;
            Check.Equal(2, done.Attempts, "recovered job ran as attempt 2");
            Check.Equal<DateTimeOffset?>(claimedAt, done.StartedAt, "started_at preserved from the interrupted attempt");
            Check.Equal<DateTimeOffset?>(recoveredAttempt.At, done.FinishedAt, "recovered attempt completed at its frozen fake clock instant");
            Check.Null(done.FailureClass, "recovered job has no failure class");
            Check.Null(done.LeaseOwner, "recovered job lease cleared");
            Check.Equal<DateTimeOffset?>(done.FinishedAt!.Value.Add(RetentionWindow), done.ExpiresAt, "retention window set on recovery completion");

            Check.Equal(2, invocationsAfterRestart.Count, "attempt 1 interrupted, attempt 2 recovered");
            var attempts = invocationsAfterRestart.Select(item => item.Attempt).ToArray();
            Check.True(attempts.SequenceEqual(new[] { 1, 2 }), "handled attempts were 1 then 2");

            var committed = results.CommittedResultFiles();
            Check.Equal(1, committed.Count, "exactly one committed result after restart recovery");
            Check.Equal(0, results.StagingFiles().Count, "no staging file remains after the atomic commit");
            var payload = JsonNode.Parse(File.ReadAllText(results.ResultPath(job.JobId)))!.AsObject();
            Check.Equal(job.JobId, payload["jobId"]!.GetValue<string>(), "committed result belongs to the job");
            Check.Equal(job.OriginalDigest, payload["originalDigest"]!.GetValue<string>(), "committed result carries the original digest");
            Check.Equal("recovered-after-shutdown", payload["marker"]!.GetValue<string>(), "committed result came from the recovery attempt");
            Check.Equal(true, payload["complete"]!.GetValue<bool>(), "committed result is complete");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: transient retries max two with backoff driven by the fake clock
    // ------------------------------------------------------------------------------------------------
    private async Task TransientBackoffAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;
        var attempts = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        JobProcessor handler = (OcrJob job, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            attempts.Enqueue((job.Attempts, _clock.GetUtcNow()));
            if (job.Attempts <= 2)
            {
                results.WriteStaging(job, "failed-attempt-" + job.Attempts);
                return Task.FromResult(JobExecutionOutcome.Failed(FailureClasses.ToolCrash));
            }

            results.Commit(job, "transient-recovered");
            return Task.FromResult(JobExecutionOutcome.Success);
        };

        var job = (await store.EnqueueAsync(Request("idem-transient-twice", associationId: "assoc:transient-twice"))).Job!;
        var start = _clock.GetUtcNow();
        var worker = CreateWorker("worker-transient", handler, maxConcurrency: 1);
        await WithWorkerAsync(worker, async () =>
        {
            await WaitUntilAsync(() => Task.FromResult(attempts.Count == 1), "attempt 1 invoked");
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(job.JobId);
                return row is not null && row.State == JobState.Running && row.Attempts == 1
                    && row.FailureClass is null && row.LeaseExpiresAt == start.AddSeconds(1);
            }, "transient failure schedules retry 1 after a 1 s backoff (lease expiry = fail time + 1 s)");
            Check.Equal<DateTimeOffset?>(start, (await store.GetAsync(job.JobId))!.StartedAt, "job started at the fake clock origin");
            Check.Equal(0, results.CommittedResultFiles().Count, "failed attempt 1 commits no result");
            Check.True(File.Exists(results.StagingPath(job.JobId)), "failed attempt 1 leaves only staging");

            await WaitForExpiryEffectAsync(start.AddSeconds(1), () => Task.FromResult(attempts.Count >= 2), "attempt 2 claimed after the 1 s backoff");
            var observed1 = attempts.ToArray();
            var secondClaimAt = observed1[1].At;
            Check.Equal(2, observed1[1].Attempt, "attempt 2 invoked");
            Check.True(secondClaimAt >= start.AddSeconds(1), "attempt 2 is claimed no earlier than the 1 s backoff boundary");
            Check.True(secondClaimAt <= start.AddSeconds(2), "attempt 2 is claimed promptly after the 1 s backoff boundary");
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(job.JobId);
                return row is not null && row.State == JobState.Running && row.Attempts == 2
                    && row.FailureClass is null && row.LeaseExpiresAt == secondClaimAt.AddSeconds(2);
            }, "transient failure 2 schedules retry 2 after a 2 s backoff (lease expiry = fail time + 2 s)");

            await WaitForExpiryEffectAsync(secondClaimAt.AddSeconds(2), () => Task.FromResult(attempts.Count >= 3), "attempt 3 claimed after the 2 s backoff");
            var observed2 = attempts.ToArray();
            var thirdClaimAt = observed2[2].At;
            Check.Equal(3, observed2[2].Attempt, "attempt 3 invoked");
            Check.True(thirdClaimAt >= secondClaimAt.AddSeconds(2), "attempt 3 is claimed no earlier than the 2 s backoff boundary");
            Check.True(thirdClaimAt <= secondClaimAt.AddSeconds(3), "attempt 3 is claimed promptly after the 2 s backoff boundary");
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(job.JobId);
                return row is not null && row.State == JobState.Succeeded && row.Attempts == 3;
            }, "attempt 3 succeeds after the 2 s backoff");
            var finalRow = (await store.GetAsync(job.JobId))!;
            Check.Equal(3, finalRow.Attempts, "two transient retries were used (three attempts total)");
            Check.Equal<DateTimeOffset?>(start, finalRow.StartedAt, "started_at preserved across both retries");
            Check.Equal<DateTimeOffset?>(thirdClaimAt, finalRow.FinishedAt, "attempt 3 completed at its frozen fake clock instant");
            Check.Null(finalRow.FailureClass, "successful retry leaves no failure class");
            Check.Null(finalRow.LeaseOwner, "terminal job lease cleared");
            Check.Equal<DateTimeOffset?>(finalRow.FinishedAt!.Value.Add(RetentionWindow), finalRow.ExpiresAt, "retention window set on completion");

            var observed = attempts.ToArray();
            Check.Equal(3, observed.Length, "handler invoked on attempts 1, 2 and 3");
            Check.True(observed.Select(item => item.Attempt).SequenceEqual(new[] { 1, 2, 3 }), "attempt numbers are 1, 2, 3");
            Check.Equal(start, observed[0].At, "attempt 1 at the fake clock origin");
            Check.True(secondClaimAt >= observed[0].At.AddSeconds(1), "attempt 2 followed the 1 s backoff");
            Check.True(thirdClaimAt >= secondClaimAt.AddSeconds(2), "attempt 3 followed the further 2 s backoff");

            Check.Equal(1, results.CommittedResultFiles().Count(file => file == results.ResultPath(job.JobId)), "exactly one committed result");
            Check.Equal(0, results.StagingFiles().Count, "staging removed by the atomic commit");

            // No extra attempts after success.
            await AdvanceStepsAsync(TimeSpan.FromSeconds(1), 10);
            await Task.Delay(200);
            var later = (await store.GetAsync(job.JobId))!;
            Check.Equal(JobState.Succeeded, later.State, "job stays succeeded");
            Check.Equal(3, later.Attempts, "succeeded job is never retried again");
            Check.Equal(3, attempts.Count, "handler not invoked after success");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: failure-class routing matrix (all eight contract classes end to end)
    // ------------------------------------------------------------------------------------------------
    private async Task FailureClassMatrixAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;
        var invocations = new ConcurrentDictionary<string, int>();
        JobProcessor handler = (OcrJob job, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            invocations.AddOrUpdate(job.JobId, 1, (_, n) => n + 1);
            const string ClassPrefix = "assoc:class:";
            if (job.AssociationId is not null && job.AssociationId.StartsWith(ClassPrefix, StringComparison.Ordinal))
            {
                return Task.FromResult(JobExecutionOutcome.Failed(job.AssociationId[ClassPrefix.Length..]));
            }

            results.WriteStaging(job, "matrix-ok");
            results.Commit(job, "matrix-ok");
            return Task.FromResult(JobExecutionOutcome.Success);
        };

        var jobIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var failureClass in FailureClasses.All)
        {
            var enqueued = await store.EnqueueAsync(Request("idem-matrix-" + failureClass, associationId: "assoc:class:" + failureClass, attachmentId: 9300 + index));
            jobIds[failureClass] = enqueued.Job!.JobId;
            index++;
        }

        var okJob = (await store.EnqueueAsync(Request("idem-matrix-ok", associationId: "assoc:ok", attachmentId: 9399))).Job!;

        var transientClasses = new[]
        {
            FailureClasses.ToolCrash,
            FailureClasses.ModelUnavailable,
            FailureClasses.ToolTimeout,
            FailureClasses.ModelTimeout,
            FailureClasses.Internal,
        };
        var permanentClasses = new[]
        {
            FailureClasses.ToolMissing,
            FailureClasses.DecodeFailed,
            FailureClasses.LimitsExceeded,
        };

        var worker = CreateWorker("worker-matrix", handler, maxConcurrency: 4);
        await WithWorkerAsync(worker, async () =>
        {
            await AdvanceUntilAsync(
                TimeSpan.FromSeconds(1),
                async () => await CountByStateAsync("queued") == 0 && await CountByStateAsync("running") == 0
                    && await CountByStateAsync("succeeded") + await CountByStateAsync("failed") == 9,
                "all matrix jobs reach a terminal state",
                TimeSpan.FromSeconds(60));

            foreach (var failureClass in transientClasses)
            {
                var row = (await store.GetAsync(jobIds[failureClass]))!;
                Check.Equal(JobState.Failed, row.State, $"transient {failureClass}: terminal failed");
                Check.Equal(failureClass, row.FailureClass, $"transient {failureClass}: failure class recorded");
                Check.Equal(3, row.Attempts, $"transient {failureClass}: initial attempt plus at most two retries");
                Check.Equal(3, invocations.GetValueOrDefault(row.JobId), $"transient {failureClass}: handler invoked three times");
                Check.True(row.FinishedAt is not null && row.FinishedAt == row.RetentionStart, $"transient {failureClass}: terminal timestamps set");
                Check.Equal<DateTimeOffset?>(row.FinishedAt!.Value.Add(RetentionWindow), row.ExpiresAt, $"transient {failureClass}: 30-day retention set");
                Check.Null(row.LeaseOwner, $"transient {failureClass}: lease cleared");
            }

            foreach (var failureClass in permanentClasses)
            {
                var row = (await store.GetAsync(jobIds[failureClass]))!;
                Check.Equal(JobState.Failed, row.State, $"permanent {failureClass}: terminal failed");
                Check.Equal(failureClass, row.FailureClass, $"permanent {failureClass}: failure class recorded");
                Check.Equal(1, row.Attempts, $"permanent {failureClass}: no retry");
                Check.Equal(1, invocations.GetValueOrDefault(row.JobId), $"permanent {failureClass}: handler invoked once");
                Check.Null(row.LeaseOwner, $"permanent {failureClass}: lease cleared");
            }

            var okRow = (await store.GetAsync(okJob.JobId))!;
            Check.Equal(JobState.Succeeded, okRow.State, "control job succeeded");
            Check.Equal(1, okRow.Attempts, "control job needed one attempt");
            Check.Null(okRow.FailureClass, "control job has no failure class");
            Check.Equal(1, invocations.GetValueOrDefault(okRow.JobId), "control job invoked once");
            Check.Equal(1, results.CommittedResultFiles().Count(file => file == results.ResultPath(okJob.JobId)), "control job committed its result");

            Check.Equal(9L, await CountJobsAsync(), "exactly the nine seeded jobs exist");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: crash mid-job recovery leaves no partial output
    // ------------------------------------------------------------------------------------------------
    private async Task CrashRecoveryAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;

        // Variant A: a crashed worker holds a valid lease; a fresh worker must wait for expiry, then recover.
        var invocations = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        JobProcessor handler = (OcrJob job, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            invocations.Enqueue((job.Attempts, _clock.GetUtcNow()));
            Check.True(!File.Exists(results.ResultPath(job.JobId)), "no committed result exists before the recovery attempt");
            results.WriteStaging(job, "recovered-attempt");
            results.Commit(job, "recovered-attempt");
            return Task.FromResult(JobExecutionOutcome.Success);
        };

        var recovered = (await store.EnqueueAsync(Request("idem-crash-recover", associationId: "assoc:recover"))).Job!;
        var crashedAt = _clock.GetUtcNow();
        var crashed = (await store.ClaimNextAsync("crashed-worker", TimeSpan.FromSeconds(30)))!;
        Check.Equal(recovered.JobId, crashed.JobId, "crashed worker claimed the job");
        Check.Equal(1, crashed.Attempts, "crashed attempt persisted as attempt 1");
        results.WriteStaging(crashed, "crashed-partial-attempt");
        Check.Equal(0, results.CommittedResultFiles().Count, "crashed attempt committed no result");
        Check.Equal(1, results.StagingFiles().Count, "crashed attempt left only an uncommitted staging file");

        var freshWorker = CreateWorker("worker-recovery", handler, maxConcurrency: 1);
        await WithWorkerAsync(freshWorker, async () =>
        {
            await Task.Delay(400);
            var row = (await store.GetAsync(recovered.JobId))!;
            Check.Equal(JobState.Running, row.State, "unexpired crashed lease is untouched by restart");
            Check.Equal(1, row.Attempts, "crashed attempt is not repeated before lease expiry");
            Check.Equal("crashed-worker", row.LeaseOwner, "lease owner unchanged until expiry");
            Check.Equal<DateTimeOffset?>(crashedAt.AddSeconds(30), row.LeaseExpiresAt, "lease expiry unchanged");
            Check.Equal(0, invocations.Count, "no recovery attempt before lease expiry");
            Check.Equal(0, results.CommittedResultFiles().Count, "still no committed output before recovery");

            await WaitForExpiryEffectAsync(
                crashedAt.AddSeconds(30),
                () => Task.FromResult(invocations.Count >= 1),
                "expired crashed job is recovered and rerun");

            var observed = invocations.ToArray();
            Check.Equal(1, observed.Length, "recovery attempt invoked exactly once");
            Check.Equal(2, observed[0].Attempt, "handler observed attempt 2");
            Check.True(observed[0].At >= crashedAt.AddSeconds(30), "recovery reran only after the crashed lease expired");

            await WaitUntilAsync(async () =>
            {
                var current = await store.GetAsync(recovered.JobId);
                return current is not null && current.State == JobState.Succeeded && current.Attempts == 2;
            }, "recovered attempt completes");

            var done = (await store.GetAsync(recovered.JobId))!;
            Check.Equal(2, done.Attempts, "recovery reran the job as attempt 2");
            Check.Equal<DateTimeOffset?>(crashedAt, done.StartedAt, "started_at preserved from the crashed attempt");
            Check.Equal<DateTimeOffset?>(crashedAt, done.CreatedAt, "created_at unchanged by recovery");
            Check.Equal<DateTimeOffset?>(observed[0].At, done.FinishedAt, "recovered attempt completed at its frozen fake clock instant");
            Check.Null(done.FailureClass, "recovered job has no failure class");
            Check.Null(done.LeaseOwner, "recovered job lease cleared");
            Check.Equal<DateTimeOffset?>(done.FinishedAt!.Value.Add(RetentionWindow), done.ExpiresAt, "retention window set on completion");

            var committed = results.CommittedResultFiles();
            Check.Equal(1, committed.Count, "exactly one committed result after recovery");
            Check.Equal(0, results.StagingFiles().Count, "no staging file remains after atomic commit");
            var payload = JsonNode.Parse(File.ReadAllText(results.ResultPath(recovered.JobId)))!.AsObject();
            Check.Equal(recovered.JobId, payload["jobId"]!.GetValue<string>(), "committed result belongs to the job");
            Check.Equal(recovered.AttachmentId, payload["attachmentId"]!.GetValue<long>(), "committed result carries the attachment id");
            Check.Equal(recovered.OriginalDigest, payload["originalDigest"]!.GetValue<string>(), "committed result carries the original digest");
            Check.Equal("recovered-attempt", payload["marker"]!.GetValue<string>(), "committed result comes from the recovery attempt");
            Check.Equal(true, payload["complete"]!.GetValue<bool>(), "committed result is complete (no partial payload)");
        });

        // Variant B: the lease expired while the service was down; startup recovery requeues it immediately.
        await ResetAsync();
        var startupInvocations = new ConcurrentQueue<(int Attempt, DateTimeOffset At)>();
        JobProcessor startupHandler = (OcrJob job, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            startupInvocations.Enqueue((job.Attempts, _clock.GetUtcNow()));
            results.WriteStaging(job, "startup-recovered");
            results.Commit(job, "startup-recovered");
            return Task.FromResult(JobExecutionOutcome.Success);
        };

        var jobB = (await store.EnqueueAsync(Request("idem-crash-expired", associationId: "assoc:recover-expired"))).Job!;
        var crashedB = (await store.ClaimNextAsync("crashed-worker-2", TimeSpan.FromSeconds(30)))!;
        Check.Equal(jobB.JobId, crashedB.JobId, "second crashed worker claimed the job");
        Check.Equal(1, crashedB.Attempts, "second crashed attempt persisted as attempt 1");
        _clock.Advance(TimeSpan.FromSeconds(45));

        var startupWorker = CreateWorker("worker-startup-recovery", startupHandler, maxConcurrency: 1);
        await WithWorkerAsync(startupWorker, async () =>
        {
            await WaitUntilAsync(async () =>
            {
                var current = await store.GetAsync(jobB.JobId);
                return current is not null && current.State == JobState.Succeeded && current.Attempts == 2;
            }, "startup recovery requeues the expired running job and completes it");

            var doneB = (await store.GetAsync(jobB.JobId))!;
            Check.Equal(2, doneB.Attempts, "startup recovery reran the job as attempt 2");
            Check.Equal<DateTimeOffset?>(crashedB.StartedAt, doneB.StartedAt, "started_at preserved across restart recovery");
            Check.Equal(1, startupInvocations.Count, "startup recovery invoked the handler once");
            Check.Equal(1, results.CommittedResultFiles().Count, "exactly one committed result from startup recovery");
            Check.Equal(0, results.StagingFiles().Count, "no staging file remains after startup recovery");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: lease heartbeat keeps a long-running job from being stolen
    // ------------------------------------------------------------------------------------------------
    private async Task HeartbeatAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var invocations = 0;
        JobProcessor handler = async (job, ct) =>
        {
            Interlocked.Increment(ref invocations);
            await gate.Task.WaitAsync(ct);
            results.WriteStaging(job, "heartbeat");
            results.Commit(job, "heartbeat");
            return JobExecutionOutcome.Success;
        };

        var job = (await store.EnqueueAsync(Request("idem-heartbeat", associationId: "assoc:long"))).Job!;
        var claimedAt = _clock.GetUtcNow();
        var worker = CreateWorker(
            "worker-heartbeat",
            handler,
            maxConcurrency: 1,
            leaseDuration: TimeSpan.FromSeconds(4),
            heartbeatInterval: TimeSpan.FromSeconds(1));
        await WithWorkerAsync(worker, async () =>
        {
            await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref invocations) == 1), "long job invoked");
            var initial = (await store.GetAsync(job.JobId))!;
            Check.Equal(JobState.Running, initial.State, "long job running");
            Check.Equal<DateTimeOffset?>(claimedAt.AddSeconds(4), initial.LeaseExpiresAt, "initial lease expires after 4 s");
            Check.Equal<DateTimeOffset?>(claimedAt, initial.HeartbeatAt, "claim stamps the first heartbeat");

            // Advance past the initial 4 s lease; heartbeats extend the lease so the job is never requeued.
            await AdvanceStepsAsync(Step, 18); // 4.5 s
            var now = _clock.GetUtcNow();
            Check.Equal(claimedAt.AddSeconds(4.5), now, "fake clock advanced to 4.5 s");
            await WaitUntilAsync(async () =>
            {
                var row = await store.GetAsync(job.JobId);
                return row is not null && row.State == JobState.Running && row.Attempts == 1
                    && row.LeaseExpiresAt is not null && row.LeaseExpiresAt > now
                    && row.HeartbeatAt is not null && row.HeartbeatAt > claimedAt;
            }, "heartbeats keep the lease alive past the initial lease duration", 10000);
            var alive = (await store.GetAsync(job.JobId))!;
            Check.Equal(JobState.Running, alive.State, "job still running past the initial lease duration");
            Check.Equal(1, alive.Attempts, "heartbeats prevented requeue/re-claim");
            Check.Equal("worker-heartbeat", alive.LeaseOwner, "lease still owned by the worker");
            Check.True(alive.LeaseExpiresAt is not null && alive.LeaseExpiresAt > now, "heartbeat extended lease expiry past now");
            Check.True(alive.HeartbeatAt is not null && alive.HeartbeatAt > claimedAt, "heartbeat timestamp advanced");

            // Another claimant cannot steal the still-leased job.
            var stolen = await store.ClaimNextAsync("other-worker", TimeSpan.FromSeconds(10));
            Check.Null(stolen, "another claimant cannot claim the leased running job");
            Check.Equal(1, Volatile.Read(ref invocations), "long job invoked exactly once so far");

            gate.TrySetResult(true);
            await WaitUntilAsync(async () => (await store.GetAsync(job.JobId))!.State == JobState.Succeeded, "long job completes after release");
            var done = (await store.GetAsync(job.JobId))!;
            Check.Equal(1, done.Attempts, "long job succeeded on its first attempt");
            Check.Equal<DateTimeOffset?>(now, done.FinishedAt, "long job completed at the fake clock after heartbeats");
            Check.Null(done.LeaseOwner, "lease cleared after completion");
            Check.Null(done.LeaseExpiresAt, "lease expiry cleared after completion");
            Check.Null(done.FailureClass, "no failure class on success");
            Check.Equal(1, Volatile.Read(ref invocations), "long job invoked exactly once");
            Check.Equal(1, results.CommittedResultFiles().Count(file => file == results.ResultPath(job.JobId)), "long job committed exactly one result");
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Check: persisted state invariants across a mixed run (success, transient recovery, permanent, exception)
    // ------------------------------------------------------------------------------------------------
    private async Task InvariantsAsync()
    {
        var store = _store!;
        await ResetAsync();
        var results = _results!;
        JobExecutionOutcome CommitOk(OcrJob job)
        {
            results.WriteStaging(job, "inv");
            results.Commit(job, "inv");
            return JobExecutionOutcome.Success;
        }

        JobProcessor handler = (OcrJob job, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            switch (job.AssociationId)
            {
                case "assoc:exception":
                    throw new InvalidOperationException("synthetic handler failure");
                case "assoc:permanent-decode":
                    return Task.FromResult(JobExecutionOutcome.Failed(FailureClasses.DecodeFailed));
                case "assoc:transient-once":
                    return Task.FromResult(job.Attempts == 1
                        ? JobExecutionOutcome.Failed(FailureClasses.ToolCrash)
                        : CommitOk(job));
                default:
                    return Task.FromResult(CommitOk(job));
            }
        };

        var ok = (await store.EnqueueAsync(Request("idem-inv-ok", associationId: "assoc:ok", attachmentId: 9401))).Job!;
        var transientOnce = (await store.EnqueueAsync(Request("idem-inv-transient", associationId: "assoc:transient-once", attachmentId: 9402))).Job!;
        var permanent = (await store.EnqueueAsync(Request("idem-inv-permanent", associationId: "assoc:permanent-decode", attachmentId: 9403))).Job!;
        var thrown = (await store.EnqueueAsync(Request("idem-inv-throw", associationId: "assoc:exception", attachmentId: 9404))).Job!;

        var worker = CreateWorker("worker-invariants", handler, maxConcurrency: 2);
        await WithWorkerAsync(worker, async () =>
        {
            await AdvanceUntilAsync(
                TimeSpan.FromSeconds(1),
                async () => await CountByStateAsync("queued") == 0 && await CountByStateAsync("running") == 0
                    && await CountByStateAsync("succeeded") + await CountByStateAsync("failed") == 4,
                "all invariant mix jobs reach a terminal state",
                TimeSpan.FromSeconds(60));

            var okRow = (await store.GetAsync(ok.JobId))!;
            Check.Equal(JobState.Succeeded, okRow.State, "ok job succeeded");
            Check.Equal(1, okRow.Attempts, "ok job one attempt");

            var transientRow = (await store.GetAsync(transientOnce.JobId))!;
            Check.Equal(JobState.Succeeded, transientRow.State, "transient-once job recovered");
            Check.Equal(2, transientRow.Attempts, "transient-once job needed attempt 2");
            Check.Null(transientRow.FailureClass, "recovered job has no failure class");

            var permanentRow = (await store.GetAsync(permanent.JobId))!;
            Check.Equal(JobState.Failed, permanentRow.State, "permanent job failed");
            Check.Equal(1, permanentRow.Attempts, "permanent job not retried");
            Check.Equal(FailureClasses.DecodeFailed, permanentRow.FailureClass, "permanent failure class recorded");

            var thrownRow = (await store.GetAsync(thrown.JobId))!;
            Check.Equal(JobState.Failed, thrownRow.State, "handler exception job failed");
            Check.Equal(3, thrownRow.Attempts, "unhandled exception classified internal and retried at most twice");
            Check.Equal(FailureClasses.Internal, thrownRow.FailureClass, "unhandled exception recorded as internal");

            Check.Equal(2L, await CountByStateAsync("succeeded"), "two succeeded rows");
            Check.Equal(2L, await CountByStateAsync("failed"), "two failed rows");
            Check.Equal(0L, await CountByStateAsync("queued"), "no queued rows remain");
            Check.Equal(0L, await CountByStateAsync("running"), "no running rows remain");
            Check.Equal(4L, await CountJobsAsync(), "four invariant rows persist");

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
        });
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

    // ------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------
    private JobProcessor CreateOkProcessor()
    {
        var results = _results!;
        return (job, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            results.WriteStaging(job, "ok");
            results.Commit(job, "ok");
            return Task.FromResult(JobExecutionOutcome.Success);
        };
    }

    private async Task ResetAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(conn, "DELETE FROM ocr.\"Jobs\"");
        _results!.Reset();
    }

    private async Task<long> CountJobsAsync()
    {
        await using var conn = await OpenTargetAsync();
        return Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Jobs\""), CultureInfo.InvariantCulture);
    }

    private async Task<long> CountByStateAsync(string state)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand("SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE state = @state", conn);
        command.Parameters.Add(new NpgsqlParameter("state", state));
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private async Task<long> CountJobsWithKeyAsync(string idempotencyKey)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand("SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE idempotency_key = @key", conn);
        command.Parameters.Add(new NpgsqlParameter("key", idempotencyKey));
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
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
        string associationId = "assoc:ok",
        long attachmentId = 9001,
        string configVersion = "ocr-config-v1",
        string mime = "image/jpeg") => new(
            IdempotencyKey: key,
            AttachmentId: attachmentId,
            OriginalDigest: Digest(),
            SourceRevision: 3,
            Mime: mime,
            ByteLength: 81234,
            AssociationId: associationId,
            ConfigVersion: configVersion,
            ReaderVersion: "reader-v1",
            CallbackUrl: null,
            Priority: 0);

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
            ["maxQueueDepth"] = 2,
            ["jobTimeoutSeconds"] = 5,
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

    // ---- synthetic child process tree helpers ----
    private (ChildProcessSpec Spec, string ParentPidFile, string GrandchildPidFile, string GrandchildDoneFile) BuildSyntheticChild(string name)
    {
        var dir = Path.Combine(_tempDir, "child-" + name);
        Directory.CreateDirectory(dir);
        var parentPidFile = Path.Combine(dir, "parent.pid");
        var grandchildPidFile = Path.Combine(dir, "grandchild.pid");
        var grandchildDoneFile = Path.Combine(dir, "grandchild.done");
        var parentDoneFile = Path.Combine(dir, "parent.done");

        if (OperatingSystem.IsWindows())
        {
            var childScript = "$PID | Set-Content -LiteralPath '" + grandchildPidFile + "' -Encoding ascii; Start-Sleep -Seconds 120; Set-Content -LiteralPath '" + grandchildDoneFile + "' -Value 'x' -Encoding ascii";
            var childEncoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(childScript));
            var parentScript =
                "$PID | Set-Content -LiteralPath '" + parentPidFile + "' -Encoding ascii; " +
                "Start-Process -FilePath 'powershell.exe' -WindowStyle Hidden -ArgumentList @('-NoProfile','-NonInteractive','-EncodedCommand','" + childEncoded + "'); " +
                "Start-Sleep -Seconds 120; Set-Content -LiteralPath '" + parentDoneFile + "' -Value 'x' -Encoding ascii";
            var parentEncoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(parentScript));
            var spec = new ChildProcessSpec("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", parentEncoded }, dir);
            return (spec, parentPidFile, grandchildPidFile, grandchildDoneFile);
        }
        else
        {
            var script = "echo $$ > '" + parentPidFile + "'; sh -c \"echo \\$\\$ > '" + grandchildPidFile + "'; sleep 120; touch '" + grandchildDoneFile + "'\" & sleep 120; touch '" + parentDoneFile + "'";
            var spec = new ChildProcessSpec("/bin/sh", new[] { "-c", script }, dir);
            return (spec, parentPidFile, grandchildPidFile, grandchildDoneFile);
        }
    }

    private static int ReadPid(string path)
    {
        var text = File.ReadAllText(path).Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
        {
            throw new CheckFailure("pid file did not contain a positive process id");
        }

        return pid;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void KillPidQuietly(int pid)
    {
        if (pid <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
        }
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