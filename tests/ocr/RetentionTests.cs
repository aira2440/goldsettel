#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Retention/GoldSettle.Ocr.Retention.csproj
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj
#:project ../../ocr-service/src/Jobs/GoldSettle.Ocr.Jobs.csproj

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Retention;
using GoldSettle.Ocr.Storage;
using Npgsql;
using NpgsqlTypes;

// OCR-14 runnable retention cleanup E2E (synthetic data only; disposable PostgreSQL database goldsettle_ocr_test_ocr14).
// Single owned file: run with `dotnet run tests/ocr/RetentionTests.cs`.
// Uses GOLDSETTLE_OCR_TEST_PG / GOLDSETTLE_TEST_PG when set (disposable PostgreSQL with CREATE DATABASE permission);
// otherwise starts its own isolated disposable postgres:18-alpine container on a fixed free loopback port and removes
// it in finally. Never connects to or modifies the GoldSettle application database or any other project's database.
// A deterministic fake clock drives before/at/after expiry boundaries, idempotent reruns, failure/retry recording,
// ledger fail-closed behaviour and protected-record guards; synthetic rows only (no real receipts or customer data).
return await RetentionE2E.RunAsync();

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

    public static async Task<Exception> ExpectThrowsAsync(Func<Task> action, string message)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new CheckFailure(message + ": expected an exception");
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
            var frame = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? string.Empty;
            var inIndex = frame.IndexOf(" in ", StringComparison.Ordinal);
            if (inIndex > 0)
            {
                frame = frame[..inIndex];
            }

            Emit($"FAIL {name}: unexpected {ex.GetType().Name} {frame}");
        }
    }

    private void Emit(string line)
    {
        _sink.Add(line);
        Console.WriteLine(line);
    }
}

/// <summary>Deterministic fake clock (no timers needed; cleanup reads UtcNow only).</summary>
internal sealed class FakeClock : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now;

    public FakeClock(DateTimeOffset start)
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

    public void Set(DateTimeOffset value)
    {
        lock (_gate)
        {
            _now = value.ToUniversalTime();
        }
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta));
        }

        lock (_gate)
        {
            _now = _now.Add(delta);
        }
    }
}

internal sealed record LedgerRow(
    string RunId,
    string Actor,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset CutoffAt,
    long DeletedJobs,
    long DeletedReadings,
    long DeletedArtifacts,
    long DeletedAnnotations,
    long DeletedReports,
    long Failures,
    string? FailureDetail);

internal sealed class RetentionE2E
{
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr14";
    private const string SyntheticMarker = "SYNTHETIC_SECRET_MARKER_9c2e";
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string CleanupActor = "ocr-retention-cleanup-synthetic";

    private readonly List<string> _output = new();
    private readonly List<string> _secrets = new();
    private readonly CheckRunner _runner;
    private readonly FakeClock _clock = new(T0);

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
    private List<string> _goldsettleFingerprint = new();
    private int _attachmentSequence;
    private int _jobSequence;

    // Fixture state captured while seeding the boundary set (checks 3-6).
    private OcrJob _boundarySucceeded = null!;
    private OcrJob _boundaryFailed = null!;
    private OcrJob _futureSucceeded = null!;
    private OcrJob _runningJob = null!;
    private OcrJob _queuedJob = null!;
    private DateTimeOffset _beforeExpiryLedgerFinishedAt;

    private RetentionE2E()
    {
        _runner = new CheckRunner(_output);
        _secrets.Add(SyntheticMarker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new RetentionE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db", SetupAsync);
            await _runner.RunAsync("policy-window-schedule-sizing-options", PolicyAndSizingAsync);
            await _runner.RunAsync("before-expiry-nothing-deleted", BeforeExpiryAsync);
            await _runner.RunAsync("at-expiry-deletes-exact-boundary", AtExpiryAsync);
            await _runner.RunAsync("after-expiry-and-idempotent-rerun", AfterExpiryAsync);
            await _runner.RunAsync("protected-records-never-deleted", ProtectedRecordsAsync);
            await _runner.RunAsync("failure-records-ledger-and-retries", FailureLedgerAsync);
            await _runner.RunAsync("ledger-write-failure-fails-closed-before-deletion", LedgerFailClosedAsync);
            await _runner.RunAsync("ledger-append-only-and-audit-retention", LedgerAppendOnlyAsync);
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
        Console.WriteLine($"OCR_RETENTION_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: disposable isolated database setup
    // ------------------------------------------------------------------------------------------------
    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr14-retention-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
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
            await ExecuteAsync(target, "CREATE TABLE goldsettle.\"ConsumedReadingEvidence\" (id integer PRIMARY KEY, note text NOT NULL, created_at timestamptz NOT NULL)");
            await ExecuteAsync(target, "INSERT INTO goldsettle.\"ConsumedReadingEvidence\" (id, note, created_at) VALUES (1, 'synthetic-consumed-reading-evidence', '2020-01-01T00:00:00Z')");
            _goldsettleFingerprint = await ReadGoldsettleFingerprintAsync(target);
            Check.Equal(2, _goldsettleFingerprint.Count, "goldsettle sentinel and consumed-evidence fingerprint captured");
        }

        var configJson = BuildStorageConfigJson(_targetConnectionString);
        Check.True(OcrStorageSettings.TryParseJson(configJson, out var settings, out var errors) && settings is not null, "storage config parses for migration");
        Check.Equal(0, errors.Count, "storage config has no errors");
        _settings = settings!;
        var migration = await OcrSchemaMigration.ApplyInitAsync(settings!);
        Check.Equal(33, migration.StatementCount, "OCR migration 001 statement count");
        Check.True(new OcrStoreReadinessProbe(settings!).IsReady(), "ocr store ready after migration");

        // Retention columns exist on the five derived tables and not on the two audit-retained tables.
        await using (var check = new NpgsqlConnection(_targetConnectionString))
        {
            await check.OpenAsync();
            foreach (var table in RetentionCleanupJob.DeletableTables)
            {
                var columns = await ListStringsAsync(
                    check,
                    $"""
                    SELECT column_name FROM information_schema.columns
                    WHERE table_schema = 'ocr' AND table_name = '{table}'
                      AND column_name IN ('retention_start', 'expires_at')
                    ORDER BY column_name
                    """);
                Check.Equal(2, columns.Count, $"table {table} has retention_start and expires_at columns");
            }

            foreach (var table in RetentionCleanupJob.ProtectedTables)
            {
                var columns = await ListStringsAsync(
                    check,
                    $"""
                    SELECT column_name FROM information_schema.columns
                    WHERE table_schema = 'ocr' AND table_name = '{table}'
                      AND column_name IN ('retention_start', 'expires_at')
                    """);
                Check.Equal(0, columns.Count, $"audit table {table} has no retention columns");
                Check.Equal(true, await ScalarAsync(check, $"SELECT to_regclass('ocr.\"{table}\"') IS NOT NULL") is bool present && present, $"ocr table {table} exists");
            }
        }
    }

    private async Task StartDisposableContainerAsync()
    {
        _containerName = "gs-ocr14-retention-e2e-" + Guid.NewGuid().ToString("N")[..10];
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
    // Check: retention window, schedule, sizing formula and explicit options validation
    // ------------------------------------------------------------------------------------------------
    private Task PolicyAndSizingAsync()
    {
        Check.Equal(TimeSpan.FromDays(30), RetentionPolicy.Window, "retention window is exactly 30 days");
        Check.Equal(30, RetentionPolicy.RetentionDays, "retention days constant is 30");

        var window = RetentionPolicy.ComputeWindow(T0);
        Check.Equal(T0, window.RetentionStart, "retention_start equals terminal instant");
        Check.Equal(T0.AddDays(30), window.ExpiresAt, "expires_at equals retention_start + 30 days");

        // Non-UTC offset normalizes to the same UTC instant.
        var shifted = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.FromHours(3.5));
        var shiftedWindow = RetentionPolicy.ComputeWindow(shifted);
        Check.Equal(TimeSpan.Zero, shiftedWindow.RetentionStart.Offset, "retention_start normalized to UTC");
        Check.Equal(shifted.ToUniversalTime(), shiftedWindow.RetentionStart, "retention_start instant preserved");
        Check.Equal(TimeSpan.FromDays(30), shiftedWindow.ExpiresAt - shiftedWindow.RetentionStart, "window offset is 30 days");

        // Expiry boundary: expires_at <= now (before false, at true, after true, null never).
        var expires = T0.AddDays(30);
        Check.True(!RetentionPolicy.IsExpired(expires, expires.AddSeconds(-1)), "one second before expiry is not expired");
        Check.True(RetentionPolicy.IsExpired(expires, expires), "at expiry is expired (inclusive boundary)");
        Check.True(RetentionPolicy.IsExpired(expires, expires.AddSeconds(1)), "after expiry is expired");
        Check.True(!RetentionPolicy.IsExpired(null, expires.AddYears(10)), "null expiry is never expired");

        // Daily schedule: next 00:00 UTC strictly after now.
        Check.Equal(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero), RetentionSchedule.NextDailyRunUtc(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)), "exactly midnight schedules next midnight");
        Check.Equal(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero), RetentionSchedule.NextDailyRunUtc(new DateTimeOffset(2027, 1, 1, 15, 30, 0, TimeSpan.Zero)), "mid-day schedules next midnight");
        Check.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), RetentionSchedule.NextDailyRunUtc(new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero)), "year boundary rolls over");
        Check.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), RetentionSchedule.NextDailyRunUtc(new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.FromHours(3.5))), "non-UTC input normalized before scheduling");

        // Sizing formula: bytes/day = receipts x (raster + crops + annotations); 30-day store = daily x 30 (decimal bytes).
        Check.Equal(750_000_000L, RetentionSizing.EstimateBytesPerDay(500, 1_500_000, 0, 0), "500 receipts/day x 1.5 MB per day");
        Check.Equal(22_500_000_000L, RetentionSizing.EstimateRetentionStoreBytes(500, 1_500_000, 0, 0), "worked example 500/day -> 22.5 GB for 30 days");
        Check.Equal(225_000_000_000L, RetentionSizing.EstimateRetentionStoreBytes(5_000, 1_500_000, 0, 0), "worked example 5,000/day -> 225 GB for 30 days");
        Check.Equal(22_500_000_000L, RetentionSizing.EstimateRetentionStoreBytes(500, 900_000, 500_000, 100_000), "component sum equals 1.5 MB per receipt");
        Check.Equal(0L, RetentionSizing.EstimateRetentionStoreBytes(0, 1_500_000, 0, 0), "zero receipts yields zero store");
        Check.True(Throws<ArgumentOutOfRangeException>(() => RetentionSizing.EstimateBytesPerDay(-1, 1, 1, 1)), "negative receipts rejected");
        Check.True(Throws<ArgumentOutOfRangeException>(() => RetentionSizing.EstimateRetentionStoreBytes(1, -1, 0, 0)), "negative byte component rejected");
        Check.True(Throws<OverflowException>(() => RetentionSizing.EstimateRetentionStoreBytes(long.MaxValue / 2, 100, 0, 0)), "overflow fails closed");

        // Options are explicit and fail closed on invalid values.
        var options = new RetentionCleanupOptions(CleanupActor, 2, 1);
        Check.Equal(CleanupActor, options.Actor, "options actor");
        Check.Equal(2, options.BatchSize, "options batch size");
        Check.Equal(1, options.MaxRetriesPerBatch, "options retries");
        Check.True(Throws<ArgumentException>(() => new RetentionCleanupOptions("", 1, 0)), "empty actor rejected");
        Check.True(Throws<ArgumentException>(() => new RetentionCleanupOptions("  ", 1, 0)), "whitespace actor rejected");
        Check.True(Throws<ArgumentException>(() => new RetentionCleanupOptions("actor\nline", 1, 0)), "control characters in actor rejected");
        Check.True(Throws<ArgumentException>(() => new RetentionCleanupOptions(new string('a', 129), 1, 0)), "overlong actor rejected");
        Check.True(Throws<ArgumentOutOfRangeException>(() => new RetentionCleanupOptions(CleanupActor, 0, 0)), "zero batch size rejected");
        Check.True(Throws<ArgumentOutOfRangeException>(() => new RetentionCleanupOptions(CleanupActor, 10_001, 0)), "over-max batch size rejected");
        Check.True(Throws<ArgumentOutOfRangeException>(() => new RetentionCleanupOptions(CleanupActor, 1, -1)), "negative retries rejected");
        Check.True(Throws<ArgumentOutOfRangeException>(() => new RetentionCleanupOptions(CleanupActor, 1, 6)), "over-max retries rejected");
        Check.Equal(0, new[] { "Artifacts", "Annotations", "Reports", "Readings", "Jobs" }.Except(RetentionCleanupJob.DeletableTables).Count(), "deletable allow-list is the five derived tables");
        Check.Equal(0, new[] { "CleanupRuns", "PolicySnapshots" }.Except(RetentionCleanupJob.ProtectedTables).Count(), "protected tables are the two audit tables");
        Check.True(!RetentionCleanupJob.DeletableTables.Contains("CleanupRuns") && !RetentionCleanupJob.DeletableTables.Contains("PolicySnapshots"), "audit tables are never on the delete allow-list");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: before expiry nothing is deleted (fake clock at expires_at - 1 s)
    // ------------------------------------------------------------------------------------------------
    private async Task BeforeExpiryAsync()
    {
        await SeedBoundarySetAsync();

        // JobStore terminal transitions already stamped retention_start / expires_at = +30 days.
        Check.Equal(T0, _boundarySucceeded.RetentionStart, "succeeded job retention_start stamped at terminal instant");
        Check.Equal(T0.AddDays(30), _boundarySucceeded.ExpiresAt, "succeeded job expires_at is +30 days");
        Check.Equal(T0, _boundaryFailed.RetentionStart, "failed job retention_start stamped at terminal instant");
        Check.Equal(T0.AddDays(30), _boundaryFailed.ExpiresAt, "failed job expires_at is +30 days");
        Check.Equal(T0.AddSeconds(1), _futureSucceeded.RetentionStart, "future job retention_start stamped at its terminal instant");
        Check.Equal(T0.AddDays(30).AddSeconds(1), _futureSucceeded.ExpiresAt, "future job expires_at is its terminal instant +30 days");
        Check.Null(_runningJob.ExpiresAt, "running job has no retention expiry");
        Check.Null(_queuedJob.ExpiresAt, "queued job has no retention expiry");

        var seededCounts = await ReadCountsAsync();
        Check.Equal(5L, seededCounts.Jobs, "seeded jobs: 2 boundary + 1 future + running + queued");
        Check.Equal(7L, seededCounts.Artifacts, "seeded artifacts: 5 boundary + 1 future + 1 null-expiry");
        Check.Equal(4L, seededCounts.Annotations, "seeded annotations: 2 boundary + 1 future + 1 null-expiry");
        Check.Equal(3L, seededCounts.Reports, "seeded reports: 1 boundary + 1 future + 1 null-expiry");
        Check.Equal(4L, seededCounts.Readings, "seeded readings: 2 boundary + 1 future + 1 null-expiry");

        var beforeExpiry = T0.AddDays(30).AddSeconds(-1);
        _clock.Set(beforeExpiry);
        var job = CreateCleanupJob(batchSize: 2, maxRetries: 1, runId: "cleanup:before-expiry");
        var result = await job.RunAsync();

        Check.Equal("cleanup:before-expiry", result.RunId, "before-expiry run id");
        Check.Equal(CleanupActor, result.Actor, "before-expiry actor");
        Check.Equal(beforeExpiry, result.StartedAt, "before-expiry started_at uses fake clock");
        Check.Equal(beforeExpiry, result.CutoffAt, "before-expiry cutoff uses fake clock");
        Check.Equal(beforeExpiry, result.FinishedAt, "before-expiry finished_at uses fake clock");
        Check.Equal(0L, result.TotalDeleted, "before expiry nothing is deleted");
        Check.Equal(0L, result.Failures, "before expiry no failures");
        Check.Equal(0L, result.Retries, "before expiry no retries");
        Check.Equal(0, result.FailureDetails.Count, "before expiry no failure details");

        var afterCounts = await ReadCountsAsync();
        Check.Equal(seededCounts.Jobs, afterCounts.Jobs, "before expiry jobs unchanged");
        Check.Equal(seededCounts.Artifacts, afterCounts.Artifacts, "before expiry artifacts unchanged");
        Check.Equal(seededCounts.Annotations, afterCounts.Annotations, "before expiry annotations unchanged");
        Check.Equal(seededCounts.Reports, afterCounts.Reports, "before expiry reports unchanged");
        Check.Equal(seededCounts.Readings, afterCounts.Readings, "before expiry readings unchanged");

        var ledger = await ReadLedgerAsync("cleanup:before-expiry");
        Check.True(ledger is not null, "before-expiry ledger row written");
        Check.Equal(CleanupActor, ledger!.Actor, "ledger actor recorded");
        Check.Equal(beforeExpiry, ledger.StartedAt, "ledger started_at recorded");
        Check.Equal(beforeExpiry, ledger.FinishedAt, "ledger finished_at recorded");
        Check.Equal(beforeExpiry, ledger.CutoffAt, "ledger cutoff_at recorded");
        Check.Equal(0L, ledger.DeletedJobs + ledger.DeletedReadings + ledger.DeletedArtifacts + ledger.DeletedAnnotations + ledger.DeletedReports, "ledger deleted counts are zero");
        Check.Equal(0L, ledger.Failures, "ledger failures zero");
        Check.Null(ledger.FailureDetail, "clean run records no failure_detail");
        _beforeExpiryLedgerFinishedAt = ledger.FinishedAt!.Value;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: at expiry the exact boundary rows are deleted (expires_at == now) and future rows kept
    // ------------------------------------------------------------------------------------------------
    private async Task AtExpiryAsync()
    {
        var atExpiry = T0.AddDays(30);
        _clock.Set(atExpiry);
        var job = CreateCleanupJob(batchSize: 2, maxRetries: 1, runId: "cleanup:at-expiry");
        var result = await job.RunAsync();

        Check.Equal(atExpiry, result.CutoffAt, "at-expiry cutoff equals clock");
        Check.Equal(2L, result.DeletedJobs, "at expiry exactly the 2 terminal boundary jobs deleted");
        Check.Equal(2L, result.DeletedReadings, "at expiry exactly the 2 boundary readings deleted");
        Check.Equal(5L, result.DeletedArtifacts, "at expiry all 5 boundary artifacts deleted across batches");
        Check.Equal(2L, result.DeletedAnnotations, "at expiry exactly the 2 boundary annotations deleted");
        Check.Equal(1L, result.DeletedReports, "at expiry exactly the 1 boundary report deleted");
        Check.Equal(12L, result.TotalDeleted, "at expiry total 12 boundary rows deleted");
        Check.Equal(0L, result.Failures, "at expiry no failures");
        Check.Equal(0L, result.Retries, "at expiry no retries");

        var counts = await ReadCountsAsync();
        Check.Equal(3L, counts.Jobs, "future + running + queued jobs remain");
        Check.Equal(2L, counts.Artifacts, "future + null-expiry artifacts remain");
        Check.Equal(2L, counts.Annotations, "future + null-expiry annotations remain");
        Check.Equal(2L, counts.Reports, "future + null-expiry reports remain");
        Check.Equal(2L, counts.Readings, "future + null-expiry readings remain");

        // Boundary rows are gone; future, non-terminal and null-expiry rows are present.
        Check.True(!await JobExistsAsync(_boundarySucceeded.JobId), "boundary succeeded job deleted at expiry");
        Check.True(!await JobExistsAsync(_boundaryFailed.JobId), "boundary failed job deleted at expiry");
        Check.True(await JobExistsAsync(_futureSucceeded.JobId), "future job (expires +1 s) kept at boundary");
        Check.True(await JobExistsAsync(_runningJob.JobId), "running job never deleted");
        Check.True(await JobExistsAsync(_queuedJob.JobId), "queued job never deleted");
        Check.True(!await RowExistsAsync("Artifacts", "job:seed-artifact-boundary-1") && !await RowExistsAsync("Artifacts", "job:seed-artifact-boundary-5"), "boundary artifacts deleted");
        Check.True(!await RowExistsAsync("Artifacts", "job:seed-artifact-boundary-3"), "middle boundary artifact deleted (all batches completed)");
        Check.True(await RowExistsAsync("Artifacts", "job:seed-artifact-future"), "future artifact kept");
        Check.True(await RowExistsAsync("Artifacts", "job:seed-artifact-null"), "null-expiry artifact kept");
        Check.True(!await RowExistsAsync("Annotations", "job:seed-annotation-boundary-1") && !await RowExistsAsync("Annotations", "job:seed-annotation-boundary-2"), "boundary annotations deleted");
        Check.True(await RowExistsAsync("Annotations", "job:seed-annotation-future") && await RowExistsAsync("Annotations", "job:seed-annotation-null"), "future and null-expiry annotations kept");
        Check.True(!await RowExistsAsync("Reports", "report:synthetic-boundary-1"), "boundary report deleted");
        Check.True(await RowExistsAsync("Reports", "report:synthetic-future") && await RowExistsAsync("Reports", "report:synthetic-null"), "future and null-expiry reports kept");
        Check.True(!await RowExistsAsync("Readings", "rr:synthetic-boundary-1:v1") && !await RowExistsAsync("Readings", "rr:synthetic-boundary-2:v1"), "boundary readings deleted");
        Check.True(await RowExistsAsync("Readings", "rr:synthetic-future:v1") && await RowExistsAsync("Readings", "rr:synthetic-null:v1"), "future and null-expiry readings kept");
        Check.True(await RowExistsAsync("PolicySnapshots", "policy:synthetic-1"), "policy snapshot (audit-retained) kept");

        var ledger = await ReadLedgerAsync("cleanup:at-expiry");
        Check.True(ledger is not null, "at-expiry ledger row written");
        Check.Equal(2L, ledger!.DeletedJobs, "ledger deleted_jobs");
        Check.Equal(2L, ledger.DeletedReadings, "ledger deleted_readings");
        Check.Equal(5L, ledger.DeletedArtifacts, "ledger deleted_artifacts");
        Check.Equal(2L, ledger.DeletedAnnotations, "ledger deleted_annotations");
        Check.Equal(1L, ledger.DeletedReports, "ledger deleted_reports");
        Check.Equal(0L, ledger.Failures, "ledger failures");
        Check.Equal(atExpiry, ledger.FinishedAt, "ledger finished_at");
        Check.Equal(atExpiry, ledger.CutoffAt, "ledger cutoff_at");
        Check.Null(ledger.FailureDetail, "clean at-expiry ledger has no failure_detail");
        Check.Equal(2L, await CountAsync("CleanupRuns"), "ledger rows append (before-expiry row preserved)");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: after expiry the remaining future rows are deleted and reruns are idempotent
    // ------------------------------------------------------------------------------------------------
    private async Task AfterExpiryAsync()
    {
        var afterExpiry = T0.AddDays(30).AddSeconds(1);
        _clock.Set(afterExpiry);
        var job = CreateCleanupJob(batchSize: 2, maxRetries: 1, runId: "cleanup:after-expiry");
        var result = await job.RunAsync();

        Check.Equal(1L, result.DeletedJobs, "after expiry the future job deleted");
        Check.Equal(1L, result.DeletedReadings, "after expiry the future reading deleted");
        Check.Equal(1L, result.DeletedArtifacts, "after expiry the future artifact deleted");
        Check.Equal(1L, result.DeletedAnnotations, "after expiry the future annotation deleted");
        Check.Equal(1L, result.DeletedReports, "after expiry the future report deleted");
        Check.Equal(5L, result.TotalDeleted, "after expiry total 5 future rows deleted");
        Check.Equal(0L, result.Failures, "after expiry no failures");

        var counts = await ReadCountsAsync();
        Check.Equal(2L, counts.Jobs, "only running + queued jobs remain");
        Check.Equal(1L, counts.Artifacts, "only null-expiry artifact remains");
        Check.Equal(1L, counts.Annotations, "only null-expiry annotation remains");
        Check.Equal(1L, counts.Reports, "only null-expiry report remains");
        Check.Equal(1L, counts.Readings, "only null-expiry reading remains");
        Check.True(!await JobExistsAsync(_futureSucceeded.JobId), "future job deleted at its expiry instant");
        Check.True(await JobExistsAsync(_runningJob.JobId) && await JobExistsAsync(_queuedJob.JobId), "non-terminal jobs remain after future expiry");
        Check.True(await RowExistsAsync("Artifacts", "job:seed-artifact-null"), "null-expiry artifact remains");
        Check.True(await RowExistsAsync("PolicySnapshots", "policy:synthetic-1"), "policy snapshot remains");

        // Idempotent rerun at the same instant deletes nothing and appends its own ledger row.
        var rerun = await CreateCleanupJob(batchSize: 2, maxRetries: 1, runId: "cleanup:after-expiry-rerun").RunAsync();
        Check.Equal(0L, rerun.TotalDeleted, "rerun at same clock deletes nothing");
        Check.Equal(0L, rerun.Failures, "rerun has no failures");
        Check.Equal(afterExpiry, rerun.CutoffAt, "rerun cutoff equals clock");
        Check.Equal(counts with { CleanupRuns = counts.CleanupRuns + 1 }, await ReadCountsAsync(), "rerun leaves data table counts unchanged and appends one ledger row");
        Check.Equal(4L, await CountAsync("CleanupRuns"), "rerun appends a ledger row and preserves earlier rows");

        // Later rerun still deletes nothing (non-terminal and null-expiry rows are never guessed).
        _clock.Set(afterExpiry.AddDays(10));
        var later = await CreateCleanupJob(batchSize: 2, maxRetries: 1, runId: "cleanup:rerun-later").RunAsync();
        Check.Equal(0L, later.TotalDeleted, "later rerun deletes nothing");
        Check.Equal(5L, await CountAsync("CleanupRuns"), "later rerun appends a ledger row");
        Check.Equal(counts with { CleanupRuns = counts.CleanupRuns + 2 }, await ReadCountsAsync(), "later rerun leaves data table counts unchanged and appends one ledger row");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: protected records (non-terminal jobs, null-expiry rows, audit tables, GoldSettle) never deleted
    // ------------------------------------------------------------------------------------------------
    private async Task ProtectedRecordsAsync()
    {
        // Advance far beyond any window and run on two consecutive daily schedule instants.
        var now = T0.AddDays(400);
        var firstRunAt = RetentionSchedule.NextDailyRunUtc(now);
        _clock.Set(firstRunAt);
        var first = await CreateCleanupJob(batchSize: 50, maxRetries: 0).RunAsync();
        Check.Equal(0L, first.TotalDeleted, "daily run on day +400 deletes nothing protected");
        Check.Equal(0L, first.Failures, "daily run on day +400 has no failures");
        var secondRunAt = RetentionSchedule.NextDailyRunUtc(firstRunAt);
        _clock.Set(secondRunAt);
        var second = await CreateCleanupJob(batchSize: 50, maxRetries: 0).RunAsync();
        Check.Equal(0L, second.TotalDeleted, "next daily run deletes nothing protected");
        Check.True(first.RunId != second.RunId, "default run id factory produces distinct run ids");

        var counts = await ReadCountsAsync();
        Check.Equal(2L, counts.Jobs, "running and queued jobs survive 400+ days");
        Check.Equal(1L, counts.Artifacts, "null-expiry artifact survives 400+ days");
        Check.Equal(1L, counts.Annotations, "null-expiry annotation survives 400+ days");
        Check.Equal(1L, counts.Reports, "null-expiry report survives 400+ days");
        Check.Equal(1L, counts.Readings, "null-expiry reading survives 400+ days");
        Check.Equal(1L, counts.PolicySnapshots, "policy snapshot survives 400+ days");
        Check.Equal(7L, counts.CleanupRuns, "all cleanup ledger rows retained (5 previous + 2 daily runs)");

        var store = CreateJobStore();
        var running = await store.GetAsync(_runningJob.JobId);
        var queued = await store.GetAsync(_queuedJob.JobId);
        Check.True(running is not null && running.State == JobState.Running, "running job still present and running");
        Check.True(queued is not null && queued.State == JobState.Queued, "queued job still present and queued");
        Check.Null(running!.RetentionStart, "running job still has no retention window");
        Check.Null(queued!.RetentionStart, "queued job still has no retention window");

        // Null-expiry derived rows keep their original old created_at (never backfilled or guessed).
        await using (var conn = await OpenTargetAsync())
        {
            var oldCreated = await ScalarAsync(conn, "SELECT created_at FROM ocr.\"Artifacts\" WHERE job_id = 'job:seed-artifact-null'");
            var createdAt = (DateTime)oldCreated!;
            Check.Equal(T0.AddDays(-365).UtcDateTime, DateTime.SpecifyKind(createdAt, DateTimeKind.Utc), "null-expiry artifact keeps its original old created_at");
        }

        // Earlier ledger rows remain intact (append-only; cleanup never deletes its own ledger).
        var beforeExpiryLedger = await ReadLedgerAsync("cleanup:before-expiry");
        Check.True(beforeExpiryLedger is not null, "earlier ledger row survives later cleanup runs");
        Check.Equal(_beforeExpiryLedgerFinishedAt, beforeExpiryLedger!.FinishedAt, "earlier ledger row finished_at unchanged");
        Check.Equal(0L, beforeExpiryLedger.DeletedArtifacts + beforeExpiryLedger.DeletedJobs, "earlier ledger row counts unchanged");

        // GoldSettle schema (originals sentinel + consumed reading evidence) untouched.
        await using (var conn = await OpenTargetAsync())
        {
            var fingerprint = await ReadGoldsettleFingerprintAsync(conn);
            Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", fingerprint), "goldsettle sentinel and consumed reading evidence unchanged");
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: failed delete batch is retried, recorded in the ledger (no raw message), other tables continue
    // ------------------------------------------------------------------------------------------------
    private async Task FailureLedgerAsync()
    {
        await ResetOcrAsync();
        _clock.Set(T0);
        var window = RetentionPolicy.ComputeWindow(T0);
        await EnqueueTerminalAsync("seed-failure-succeeded", succeed: true);
        await InsertArtifactAsync("job:seed-failure-artifact-1", "raster", window.RetentionStart, window.ExpiresAt, T0);
        await InsertArtifactAsync("job:seed-failure-artifact-2", "crop", window.RetentionStart, window.ExpiresAt, T0);
        var reading = await InsertReadingAsync("rr:synthetic-failure-1:v1", "job:seed-failure-succeeded", window.RetentionStart, window.ExpiresAt, T0);
        await InsertAnnotationAsync("job:seed-failure-annotation", reading, window.RetentionStart, window.ExpiresAt, T0);
        await InsertReportAsync("report:synthetic-failure-1", window.RetentionStart, window.ExpiresAt, T0);

        var atExpiry = T0.AddDays(30);
        _clock.Set(atExpiry);

        await CreateArtifactDeleteFailureTriggerAsync();
        try
        {
            var job = CreateCleanupJob(batchSize: 10, maxRetries: 2, runId: "cleanup:failure-run");
            var result = await job.RunAsync();

            Check.Equal(1L, result.Failures, "one failed batch recorded");
            Check.Equal(2L, result.Retries, "two bounded retries performed for the failed batch");
            Check.Equal(0L, result.DeletedArtifacts, "failed table deletes nothing");
            Check.Equal(1L, result.DeletedAnnotations, "other tables continue: annotations deleted");
            Check.Equal(1L, result.DeletedReports, "other tables continue: reports deleted");
            Check.Equal(1L, result.DeletedReadings, "other tables continue: readings deleted");
            Check.Equal(1L, result.DeletedJobs, "other tables continue: terminal job deleted");
            Check.Equal(4L, result.TotalDeleted, "failed run total deleted");
            Check.Equal(1, result.FailureDetails.Count, "single failure detail returned");
            var failure = result.FailureDetails[0];
            Check.Equal("Artifacts", failure.Table, "failure detail table");
            Check.Equal(1, failure.BatchNumber, "failure detail batch number");
            Check.Equal(3, failure.Attempts, "failure detail attempts (initial + 2 retries)");
            Check.True(failure.ErrorKind.StartsWith("PostgresException", StringComparison.Ordinal), "failure detail error is structural exception type");
            Check.True(failure.ErrorKind.Contains("P0001", StringComparison.Ordinal), "failure detail error includes SQLSTATE");
            Check.True(!failure.ErrorKind.Contains(SyntheticMarker, StringComparison.Ordinal), "failure detail error kind contains no raw message");

            var counts = await ReadCountsAsync();
            Check.Equal(2L, counts.Artifacts, "failed artifacts still present for a later run");
            Check.Equal(0L, counts.Annotations + counts.Reports + counts.Readings + counts.Jobs, "healthy tables fully cleaned in the same run");

            var ledger = await ReadLedgerAsync("cleanup:failure-run");
            Check.True(ledger is not null, "failure run ledger row written");
            Check.Equal(1L, ledger!.Failures, "ledger failures recorded");
            Check.Equal(0L, ledger.DeletedArtifacts, "ledger deleted_artifacts zero for failed table");
            Check.Equal(1L, ledger.DeletedAnnotations, "ledger deleted_annotations");
            Check.Equal(1L, ledger.DeletedReports, "ledger deleted_reports");
            Check.Equal(1L, ledger.DeletedReadings, "ledger deleted_readings");
            Check.Equal(1L, ledger.DeletedJobs, "ledger deleted_jobs");
            Check.Equal(atExpiry, ledger.FinishedAt, "failure ledger finished_at recorded");
            Check.Equal(atExpiry, ledger.CutoffAt, "failure ledger cutoff_at recorded");
            Check.True(ledger.FailureDetail is not null, "failure ledger failure_detail written");
            Check.True(!ledger.FailureDetail!.Contains(SyntheticMarker, StringComparison.Ordinal), "ledger failure_detail leaks no raw trigger message");

            using (var document = JsonDocument.Parse(ledger.FailureDetail!))
            {
                var root = document.RootElement;
                Check.Equal(2L, root.GetProperty("retries").GetInt64(), "failure_detail retries count");
                var errors = root.GetProperty("errors");
                Check.Equal(1, errors.GetArrayLength(), "failure_detail single error entry");
                var error = errors[0];
                Check.Equal("Artifacts", error.GetProperty("table").GetString(), "failure_detail error table");
                Check.Equal(1, error.GetProperty("batch").GetInt32(), "failure_detail error batch");
                Check.Equal(3, error.GetProperty("attempts").GetInt32(), "failure_detail error attempts");
                var errorKind = error.GetProperty("error").GetString() ?? string.Empty;
                Check.True(errorKind.StartsWith("PostgresException", StringComparison.Ordinal) && errorKind.Contains("P0001", StringComparison.Ordinal), "failure_detail error kind is structural");
            }
        }
        finally
        {
            await DropArtifactDeleteFailureTriggerAsync();
        }

        // After the fault clears, a rerun at the same clock deletes the remaining artifacts and records a clean ledger row.
        var rerunAt = T0.AddDays(30);
        _clock.Set(rerunAt);
        var rerun = await CreateCleanupJob(batchSize: 10, maxRetries: 2, runId: "cleanup:failure-rerun").RunAsync();
        Check.Equal(2L, rerun.DeletedArtifacts, "retry run deletes the artifacts that previously failed");
        Check.Equal(0L, rerun.Failures, "retry run has no failures");
        Check.Equal(0L, rerun.Retries, "retry run has no retries");
        Check.Equal(2L, rerun.TotalDeleted, "retry run total deleted");
        Check.Equal(0L, (await ReadCountsAsync()).Artifacts, "no expired artifacts remain after successful retry");
        var rerunLedger = await ReadLedgerAsync("cleanup:failure-rerun");
        Check.True(rerunLedger is not null, "retry run ledger row written");
        Check.Equal(0L, rerunLedger!.Failures, "retry run ledger failures zero");
        Check.Null(rerunLedger.FailureDetail, "clean retry ledger has no failure_detail");
        Check.Equal(2L, await CountAsync("CleanupRuns"), "failed run ledger preserved alongside retry ledger");

        var thirdRun = await CreateCleanupJob(batchSize: 10, maxRetries: 2, runId: "cleanup:failure-third").RunAsync();
        Check.Equal(0L, thirdRun.TotalDeleted, "third run at same clock is idempotent");
        Check.Equal(0L, thirdRun.Failures, "third run has no failures");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: if the ledger cannot be written, the run fails closed with zero deletions
    // ------------------------------------------------------------------------------------------------
    private async Task LedgerFailClosedAsync()
    {
        await ResetOcrAsync();
        _clock.Set(T0);
        var window = RetentionPolicy.ComputeWindow(T0);
        await EnqueueTerminalAsync("seed-failclosed-succeeded", succeed: true);
        await InsertArtifactAsync("job:seed-failclosed-artifact", "raster", window.RetentionStart, window.ExpiresAt, T0);
        await InsertAnnotationAsync("job:seed-failclosed-annotation", null, window.RetentionStart, window.ExpiresAt, T0);

        var atExpiry = T0.AddDays(30);
        _clock.Set(atExpiry);
        var countsBefore = await ReadCountsAsync();

        await CreateLedgerInsertFailureTriggerAsync();
        try
        {
            var job = CreateCleanupJob(batchSize: 10, maxRetries: 2, runId: "cleanup:ledger-fail");
            var exception = await Check.ExpectThrowsAsync(() => job.RunAsync(), "ledger write failure must fail the run");
            Check.True(exception is PostgresException pg && pg.SqlState == "P0001", "ledger write failure surfaces the underlying database failure");

            var countsAfter = await ReadCountsAsync();
            Check.Equal(countsBefore.Artifacts, countsAfter.Artifacts, "ledger failure: no artifacts deleted");
            Check.Equal(countsBefore.Annotations, countsAfter.Annotations, "ledger failure: no annotations deleted");
            Check.Equal(countsBefore.Jobs, countsAfter.Jobs, "ledger failure: no jobs deleted");
            Check.Equal(0L, countsAfter.CleanupRuns, "ledger failure: no ledger row written");
        }
        finally
        {
            await DropLedgerInsertFailureTriggerAsync();
        }

        var recovery = await CreateCleanupJob(batchSize: 10, maxRetries: 2, runId: "cleanup:ledger-recovery").RunAsync();
        Check.Equal(1L, recovery.DeletedArtifacts, "after ledger recovers: artifact deleted");
        Check.Equal(1L, recovery.DeletedAnnotations, "after ledger recovers: annotation deleted");
        Check.Equal(1L, recovery.DeletedJobs, "after ledger recovers: job deleted");
        Check.Equal(0L, recovery.Failures, "recovery run has no failures");
        Check.Equal(1L, await CountAsync("CleanupRuns"), "recovery ledger row written");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: ledger is append-only, audit rows retained, default run ids unique across runs
    // ------------------------------------------------------------------------------------------------
    private async Task LedgerAppendOnlyAsync()
    {
        await InsertPolicySnapshotAsync();
        var baselineLedgerCount = await CountAsync("CleanupRuns");
        var original = await ReadLedgerAsync("cleanup:ledger-recovery");
        Check.True(original is not null, "recovery ledger row present before append-only checks");

        var runIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i <= 2; i++)
        {
            _clock.Advance(TimeSpan.FromDays(1));
            var result = await CreateCleanupJob(batchSize: 10, maxRetries: 0).RunAsync();
            Check.Equal(0L, result.TotalDeleted, $"append-only run {i} deletes nothing");
            Check.Equal(0L, result.Failures, $"append-only run {i} has no failures");
            Check.True(result.RunId.StartsWith("cleanup:", StringComparison.Ordinal), "default run id uses cleanup: prefix");
            Check.True(runIds.Add(result.RunId), "default run ids are unique");
            Check.Equal(baselineLedgerCount + i, await CountAsync("CleanupRuns"), $"append-only run {i} appends exactly one ledger row");
            var row = await ReadLedgerAsync(result.RunId);
            Check.True(row is not null, $"append-only run {i} ledger row readable");
            Check.Equal(0L, row!.DeletedJobs + row.DeletedReadings + row.DeletedArtifacts + row.DeletedAnnotations + row.DeletedReports, "append-only run ledger counts zero");
            Check.Null(row.FailureDetail, "clean append-only run has no failure_detail");
        }

        // Advance far past retention and run again: the ledger and policy snapshots are never deleted.
        _clock.Advance(TimeSpan.FromDays(400));
        var far = await CreateCleanupJob(batchSize: 10, maxRetries: 0).RunAsync();
        Check.Equal(0L, far.TotalDeleted, "long-horizon run deletes nothing protected");
        var counts = await ReadCountsAsync();
        Check.Equal(baselineLedgerCount + 3, counts.CleanupRuns, "ledger rows retained and appended after 400 days");
        Check.Equal(1L, counts.PolicySnapshots, "policy snapshot retained after 400 days");
        var preserved = await ReadLedgerAsync("cleanup:ledger-recovery");
        Check.Equal(original!.FinishedAt, preserved!.FinishedAt, "original ledger row unchanged after later runs");
        Check.Equal(original.DeletedArtifacts, preserved.DeletedArtifacts, "original ledger counts unchanged after later runs");
        Check.Equal(original.Actor, preserved.Actor, "original ledger actor unchanged after later runs");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: GoldSettle schema untouched and no schema pollution
    // ------------------------------------------------------------------------------------------------
    private async Task SchemaIsolationAsync()
    {
        await using var conn = await OpenTargetAsync();
        var fingerprint = await ReadGoldsettleFingerprintAsync(conn);
        Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", fingerprint), "goldsettle sentinel and consumed reading evidence unchanged after all cleanup runs");

        var publicTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name");
        Check.Equal(0, publicTables.Count, "no objects created in the public schema");
        var otherSchemas = await ListStringsAsync(conn, "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema','pg_toast','ocr','goldsettle','public') ORDER BY schema_name");
        Check.Equal(0, otherSchemas.Count, "no other schemas created");
        var ocrTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'ocr' ORDER BY table_name");
        Check.Equal(7, ocrTables.Count, "ocr schema still holds exactly the 7 migrated tables");
        Check.True(ocrTables.Contains("CleanupRuns") && ocrTables.Contains("PolicySnapshots"), "audit tables still present");
        Check.True((await CountAsync("CleanupRuns")) == 4, "cleanup ledger holds the recorded runs");
    }

    private void CheckNoSecrets()
    {
        var combined = string.Join("\n", _output);
        Check.NoLeak(combined, "E2E output", _secrets.ToArray());
    }

    private async Task CleanupAsync()
    {
        Exception? failure = null;

        // Remove any leftover test triggers/functions before dropping the disposable database.
        try
        {
            await DropArtifactDeleteFailureTriggerAsync();
            await DropLedgerInsertFailureTriggerAsync();
        }
        catch (Exception)
        {
        }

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
    // Seeding helpers (synthetic rows only)
    // ------------------------------------------------------------------------------------------------
    private async Task SeedBoundarySetAsync()
    {
        await ResetOcrAsync();
        _clock.Set(T0);

        _boundarySucceeded = await EnqueueTerminalAsync("seed-boundary-succeeded", succeed: true);
        _boundaryFailed = await EnqueueTerminalAsync("seed-boundary-failed", succeed: false);

        _clock.Set(T0.AddSeconds(1));
        _futureSucceeded = await EnqueueTerminalAsync("seed-future-succeeded", succeed: true);

        _runningJob = await EnqueueRunningAsync("seed-running");
        _queuedJob = await EnqueueQueuedAsync("seed-queued");

        _clock.Set(T0);
        var boundaryWindow = RetentionPolicy.ComputeWindow(T0);
        var futureWindow = RetentionPolicy.ComputeWindow(T0.AddSeconds(1));

        for (var i = 1; i <= 5; i++)
        {
            await InsertArtifactAsync($"job:seed-artifact-boundary-{i}", "raster", boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        }

        await InsertArtifactAsync("job:seed-artifact-future", "raster", futureWindow.RetentionStart, futureWindow.ExpiresAt, futureWindow.RetentionStart);
        await InsertArtifactAsync("job:seed-artifact-null", "raster", null, null, T0.AddDays(-365));

        await InsertAnnotationAsync("job:seed-annotation-boundary-1", null, boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        await InsertAnnotationAsync("job:seed-annotation-boundary-2", null, boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        await InsertAnnotationAsync("job:seed-annotation-future", null, futureWindow.RetentionStart, futureWindow.ExpiresAt, futureWindow.RetentionStart);
        await InsertAnnotationAsync("job:seed-annotation-null", null, null, null, T0.AddDays(-365));

        await InsertReportAsync("report:synthetic-boundary-1", boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        await InsertReportAsync("report:synthetic-future", futureWindow.RetentionStart, futureWindow.ExpiresAt, futureWindow.RetentionStart);
        await InsertReportAsync("report:synthetic-null", null, null, T0.AddDays(-365));

        await InsertReadingAsync("rr:synthetic-boundary-1:v1", "job:seed-boundary-succeeded", boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        await InsertReadingAsync("rr:synthetic-boundary-2:v1", "job:seed-boundary-failed", boundaryWindow.RetentionStart, boundaryWindow.ExpiresAt, T0);
        await InsertReadingAsync("rr:synthetic-future:v1", "job:seed-future-succeeded", futureWindow.RetentionStart, futureWindow.ExpiresAt, futureWindow.RetentionStart);
        await InsertReadingAsync("rr:synthetic-null:v1", "job:seed-running", null, null, T0.AddDays(-365));

        await InsertPolicySnapshotAsync();
    }

    private JobStore CreateJobStore() => new(
        ConnectionFactory(),
        _clock,
        RetentionPolicy.Window,
        () => $"job:synthetic-{Interlocked.Increment(ref _jobSequence):D6}");

    private RetentionCleanupJob CreateCleanupJob(int batchSize, int maxRetries, string? runId = null) => new(
        ConnectionFactory(),
        new RetentionCleanupOptions(CleanupActor, batchSize, maxRetries),
        _clock,
        runId is null ? null : () => runId);

    private Func<DbConnection> ConnectionFactory()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        return () => new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(settings.Store, pooling: true));
    }

    private static EnqueueRequest JobRequest(string idempotencyKey, long attachmentId) => new(
        idempotencyKey,
        attachmentId,
        SyntheticDigest(idempotencyKey),
        0,
        "image/png",
        1234,
        null,
        "cfg-synthetic-1",
        "reader-synthetic-1");

    private long NextAttachmentId() => Interlocked.Increment(ref _attachmentSequence) + 1000;

    private async Task<OcrJob> EnqueueTerminalAsync(string idempotencyKey, bool succeed)
    {
        var store = CreateJobStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey, NextAttachmentId()));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed terminal job {idempotencyKey} created");
        var claimed = await store.ClaimNextAsync("seed-worker", TimeSpan.FromDays(1));
        Check.True(claimed is not null && claimed.JobId == enqueued.Job!.JobId, $"seed terminal job {idempotencyKey} claimed");
        return succeed
            ? await store.CompleteAsync(claimed!.JobId, "seed-worker")
            : await store.FailAsync(claimed!.JobId, "seed-worker", FailureClasses.DecodeFailed);
    }

    private async Task<OcrJob> EnqueueRunningAsync(string idempotencyKey)
    {
        var store = CreateJobStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey, NextAttachmentId()));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed running job {idempotencyKey} created");
        var claimed = await store.ClaimNextAsync("seed-worker", TimeSpan.FromDays(1));
        Check.True(claimed is not null && claimed.JobId == enqueued.Job!.JobId, $"seed running job {idempotencyKey} claimed and left running");
        return claimed!;
    }

    private async Task<OcrJob> EnqueueQueuedAsync(string idempotencyKey)
    {
        var store = CreateJobStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey, NextAttachmentId()));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed queued job {idempotencyKey} created");
        return enqueued.Job!;
    }

    private async Task InsertArtifactAsync(string jobId, string kind, DateTimeOffset? retentionStart, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        var content = Encoding.UTF8.GetBytes("synthetic-artifact-" + jobId);
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Artifacts" (job_id, reading_id, kind, content_hash, byte_length, content, created_at, retention_start, expires_at)
            VALUES (@jobId, NULL, @kind, @hash, @len, @content, @createdAt, @retentionStart, @expiresAt)
            """,
            conn);
        AddParam(command, "@jobId", jobId);
        AddParam(command, "@kind", kind);
        AddParam(command, "@hash", SyntheticDigest("artifact:" + jobId));
        AddParam(command, "@len", (long)content.Length);
        command.Parameters.Add(new NpgsqlParameter("@content", NpgsqlDbType.Bytea) { Value = content });
        AddTimestamp(command, "@createdAt", createdAt);
        AddTimestamp(command, "@retentionStart", retentionStart);
        AddTimestamp(command, "@expiresAt", expiresAt);
        await command.ExecuteNonQueryAsync();
    }

    private async Task InsertAnnotationAsync(string jobId, string? readingId, DateTimeOffset? retentionStart, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Annotations" (job_id, reading_id, slip_id, kind, content_hash, payload, created_at, retention_start, expires_at)
            VALUES (@jobId, @readingId, 'slip-synthetic-1', 'overlay', @hash, CAST(@payload AS jsonb), @createdAt, @retentionStart, @expiresAt)
            """,
            conn);
        AddParam(command, "@jobId", jobId);
        AddParam(command, "@readingId", readingId);
        AddParam(command, "@hash", SyntheticDigest("annotation:" + jobId));
        AddJson(command, "@payload", "{\"synthetic\":true}");
        AddTimestamp(command, "@createdAt", createdAt);
        AddTimestamp(command, "@retentionStart", retentionStart);
        AddTimestamp(command, "@expiresAt", expiresAt);
        await command.ExecuteNonQueryAsync();
    }

    private async Task InsertReportAsync(string reportId, DateTimeOffset? retentionStart, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Reports" (report_id, kind, content_hash, report_json, created_at, retention_start, expires_at)
            VALUES (@reportId, 'synthetic-report', @hash, CAST(@payload AS jsonb), @createdAt, @retentionStart, @expiresAt)
            """,
            conn);
        AddParam(command, "@reportId", reportId);
        AddParam(command, "@hash", SyntheticDigest("report:" + reportId));
        AddJson(command, "@payload", "{\"synthetic\":true,\"aggregateOnly\":true}");
        AddTimestamp(command, "@createdAt", createdAt);
        AddTimestamp(command, "@retentionStart", retentionStart);
        AddTimestamp(command, "@expiresAt", expiresAt);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string> InsertReadingAsync(string readingId, string jobId, DateTimeOffset? retentionStart, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Readings" (
                reading_id, job_id, attachment_id, original_digest, source_revision, reading_version,
                reader_version, api_version, config_version, outcome, reading_json, created_at, retention_start, expires_at)
            VALUES (
                @readingId, @jobId, @attachmentId, @digest, 0, 1,
                'reader-synthetic-1', 'v1', 'cfg-synthetic-1', 'review', CAST(@payload AS jsonb), @createdAt, @retentionStart, @expiresAt)
            """,
            conn);
        AddParam(command, "@readingId", readingId);
        AddParam(command, "@jobId", jobId);
        AddParam(command, "@attachmentId", NextAttachmentId());
        AddParam(command, "@digest", SyntheticDigest("reading:" + readingId));
        AddJson(command, "@payload", "{\"schemaVersion\":2,\"synthetic\":true,\"reviewRequired\":true,\"autoApprovalEligible\":false}");
        AddTimestamp(command, "@createdAt", createdAt);
        AddTimestamp(command, "@retentionStart", retentionStart);
        AddTimestamp(command, "@expiresAt", expiresAt);
        await command.ExecuteNonQueryAsync();
        return readingId;
    }

    private async Task InsertPolicySnapshotAsync()
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."PolicySnapshots" (policy_snapshot_id, policy_version, bank, form, content_hash, snapshot_json, created_at)
            VALUES ('policy:synthetic-1', 'v1', 'SYNTHETIC_BANK_A', 'SYNTHETIC_FORM_A', @hash, CAST(@payload AS jsonb), @createdAt)
            ON CONFLICT (policy_snapshot_id) DO NOTHING
            """,
            conn);
        AddParam(command, "@hash", SyntheticDigest("policy:synthetic-1"));
        AddJson(command, "@payload", "{\"synthetic\":true}");
        AddTimestamp(command, "@createdAt", T0);
        await command.ExecuteNonQueryAsync();
    }

    // ------------------------------------------------------------------------------------------------
    // Fault-injection triggers (disposable test database only; dropped in finally)
    // ------------------------------------------------------------------------------------------------
    private async Task CreateArtifactDeleteFailureTriggerAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(
            conn,
            """
            CREATE OR REPLACE FUNCTION ocr.synthetic_fail_artifact_delete() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
                RAISE EXCEPTION 'synthetic artifact delete failure %', 'SYNTHETIC_SECRET_MARKER_9c2e';
            END
            $fn$;
            """);
        await ExecuteAsync(conn, "CREATE TRIGGER synthetic_fail_artifact_delete BEFORE DELETE ON ocr.\"Artifacts\" FOR EACH ROW EXECUTE FUNCTION ocr.synthetic_fail_artifact_delete()");
    }

    private async Task DropArtifactDeleteFailureTriggerAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(conn, "DROP TRIGGER IF EXISTS synthetic_fail_artifact_delete ON ocr.\"Artifacts\"");
        await ExecuteAsync(conn, "DROP FUNCTION IF EXISTS ocr.synthetic_fail_artifact_delete()");
    }

    private async Task CreateLedgerInsertFailureTriggerAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(
            conn,
            """
            CREATE OR REPLACE FUNCTION ocr.synthetic_fail_ledger_insert() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
                RAISE EXCEPTION 'synthetic ledger insert failure';
            END
            $fn$;
            """);
        await ExecuteAsync(conn, "CREATE TRIGGER synthetic_fail_ledger_insert BEFORE INSERT ON ocr.\"CleanupRuns\" FOR EACH ROW EXECUTE FUNCTION ocr.synthetic_fail_ledger_insert()");
    }

    private async Task DropLedgerInsertFailureTriggerAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(conn, "DROP TRIGGER IF EXISTS synthetic_fail_ledger_insert ON ocr.\"CleanupRuns\"");
        await ExecuteAsync(conn, "DROP FUNCTION IF EXISTS ocr.synthetic_fail_ledger_insert()");
    }

    // ------------------------------------------------------------------------------------------------
    // Query / assertion helpers
    // ------------------------------------------------------------------------------------------------
    private sealed record TableCounts(long Jobs, long Readings, long Artifacts, long Annotations, long Reports, long CleanupRuns, long PolicySnapshots)
    {
        public static TableCounts operator +(TableCounts a, TableCounts b) => new(
            a.Jobs + b.Jobs,
            a.Readings + b.Readings,
            a.Artifacts + b.Artifacts,
            a.Annotations + b.Annotations,
            a.Reports + b.Reports,
            a.CleanupRuns + b.CleanupRuns,
            a.PolicySnapshots + b.PolicySnapshots);
    }

    private async Task<TableCounts> ReadCountsAsync()
    {
        await using var conn = await OpenTargetAsync();
        return new TableCounts(
            await CountOnAsync(conn, "Jobs"),
            await CountOnAsync(conn, "Readings"),
            await CountOnAsync(conn, "Artifacts"),
            await CountOnAsync(conn, "Annotations"),
            await CountOnAsync(conn, "Reports"),
            await CountOnAsync(conn, "CleanupRuns"),
            await CountOnAsync(conn, "PolicySnapshots"));
    }

    private async Task<long> CountAsync(string table)
    {
        await using var conn = await OpenTargetAsync();
        return await CountOnAsync(conn, table);
    }

    private static async Task<long> CountOnAsync(NpgsqlConnection conn, string table)
    {
        var sql = table switch
        {
            "Jobs" => "SELECT count(*)::bigint FROM ocr.\"Jobs\"",
            "Readings" => "SELECT count(*)::bigint FROM ocr.\"Readings\"",
            "Artifacts" => "SELECT count(*)::bigint FROM ocr.\"Artifacts\"",
            "Annotations" => "SELECT count(*)::bigint FROM ocr.\"Annotations\"",
            "Reports" => "SELECT count(*)::bigint FROM ocr.\"Reports\"",
            "CleanupRuns" => "SELECT count(*)::bigint FROM ocr.\"CleanupRuns\"",
            "PolicySnapshots" => "SELECT count(*)::bigint FROM ocr.\"PolicySnapshots\"",
            _ => throw new CheckFailure("unknown count table"),
        };
        return Convert.ToInt64(await ScalarAsync(conn, sql), CultureInfo.InvariantCulture);
    }

    private async Task<bool> JobExistsAsync(string jobId)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM ocr.\"Jobs\" WHERE job_id = @id)", conn);
        AddParam(command, "@id", jobId);
        return await command.ExecuteScalarAsync() is bool exists && exists;
    }

    private async Task<bool> RowExistsAsync(string table, string id)
    {
        var sql = table switch
        {
            "Artifacts" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Artifacts\" WHERE job_id = @id)",
            "Annotations" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Annotations\" WHERE job_id = @id)",
            "Reports" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Reports\" WHERE report_id = @id)",
            "Readings" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Readings\" WHERE reading_id = @id)",
            "PolicySnapshots" => "SELECT EXISTS (SELECT 1 FROM ocr.\"PolicySnapshots\" WHERE policy_snapshot_id = @id)",
            _ => throw new CheckFailure("unknown exists table"),
        };
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(sql, conn);
        AddParam(command, "@id", id);
        return await command.ExecuteScalarAsync() is bool exists && exists;
    }

    private async Task<LedgerRow?> ReadLedgerAsync(string runId)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT run_id, actor, started_at, finished_at, cutoff_at,
                   deleted_jobs, deleted_readings, deleted_artifacts, deleted_annotations, deleted_reports,
                   failures, failure_detail::text
            FROM ocr."CleanupRuns"
            WHERE run_id = @runId
            """,
            conn);
        AddParam(command, "@runId", runId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new LedgerRow(
            reader.GetString(0),
            reader.GetString(1),
            ReadTimestamp(reader, 2),
            reader.IsDBNull(3) ? null : ReadTimestamp(reader, 3),
            ReadTimestamp(reader, 4),
            reader.GetInt64(5),
            reader.GetInt64(6),
            reader.GetInt64(7),
            reader.GetInt64(8),
            reader.GetInt64(9),
            reader.GetInt64(10),
            reader.IsDBNull(11) ? null : reader.GetString(11));
    }

    private async Task ResetOcrAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecuteAsync(
            conn,
            """
            TRUNCATE TABLE ocr."Artifacts", ocr."Annotations", ocr."Reports", ocr."Readings", ocr."Jobs",
                           ocr."CleanupRuns", ocr."PolicySnapshots"
            RESTART IDENTITY
            """);
    }

    private async Task<NpgsqlConnection> OpenTargetAsync()
    {
        var conn = new NpgsqlConnection(_targetConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<List<string>> ReadGoldsettleFingerprintAsync(NpgsqlConnection conn)
    {
        var rows = new List<string>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT 'sentinel:' || id::text || ':' || note FROM goldsettle."Sentinel"
            UNION ALL
            SELECT 'evidence:' || id::text || ':' || note || ':' || to_char(created_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')
            FROM goldsettle."ConsumedReadingEvidence"
            ORDER BY 1
            """,
            conn))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add(reader.GetString(0));
            }
        }

        return rows;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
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

    private static void AddParam(NpgsqlCommand command, string name, object? value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, value ?? DBNull.Value));
    }

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is null ? DBNull.Value : value.Value.UtcDateTime,
        });
    }

    private static void AddJson(NpgsqlCommand command, string name, string json)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json });
    }

    private static DateTimeOffset ReadTimestamp(DbDataReader reader, int ordinal)
    {
        var value = reader.GetDateTime(ordinal);
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static string SyntheticDigest(string input) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private static string BuildStorageConfigJson(string connectionString)
    {
        var escaped = connectionString.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $$"""
            {
              "store": {
                "connectionString": "{{escaped}}",
                "connectTimeoutSeconds": 5,
                "commandTimeoutSeconds": 15
              },
              "limits": {
                "maxQueueDepth": 10,
                "jobTimeoutSeconds": 20,
                "maxPages": 8,
                "maxImageDimensionPx": 2400,
                "maxInputBytes": 1048576,
                "maxArtifactBytes": 16777216
              }
            }
            """;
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
