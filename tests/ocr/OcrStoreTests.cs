#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Storage;
using Npgsql;

// OCR-06B runnable store E2E (synthetic data only; disposable PostgreSQL database goldsettle_ocr_test_ocr06b).
// Single owned file: run with `dotnet run tests/ocr/OcrStoreTests.cs`.
// Requires GOLDSETTLE_OCR_TEST_PG (preferred) or GOLDSETTLE_TEST_PG pointing at a disposable PostgreSQL server
// with CREATE DATABASE permission; never connects to or modifies the application database.
return await OcrStoreE2E.RunAsync();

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

internal sealed class OcrStoreE2E
{
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr06b";
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");
    private const string SyntheticMarker = "SYNTHETIC_SECRET_MARKER_7f3a";
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);

    private static readonly string[] RequiredIndexNames =
    {
        "IX_Jobs_queue", "IX_Jobs_lease", "IX_Jobs_attachment", "IX_Jobs_expires_at",
        "IX_Readings_lookup", "IX_Readings_job", "IX_Readings_policy_snapshot", "IX_Readings_expires_at",
        "IX_Artifacts_job", "IX_Artifacts_reading", "IX_Artifacts_expires_at",
        "IX_Annotations_job", "IX_Annotations_reading", "IX_Annotations_expires_at",
        "IX_Reports_expires_at", "IX_CleanupRuns_started_at", "IX_PolicySnapshots_lookup",
    };

    private const int ExpectedInitStatements = 33;

    private readonly List<string> _collectedOutput = new();
    private readonly List<string> _secrets = new();
    private readonly CheckRunner _runner;

    private string _adminConnectionString = string.Empty;
    private string _targetConnectionString = string.Empty;
    private string _tempDir = string.Empty;
    private string _configPath = string.Empty;
    private OcrStorageSettings? _settings;
    private bool _databaseCreated;
    private bool _databaseDropped;

    private OcrStoreE2E()
    {
        _runner = new CheckRunner(_collectedOutput);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new OcrStoreE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        var env = Environment.GetEnvironmentVariable("GOLDSETTLE_OCR_TEST_PG");
        if (string.IsNullOrWhiteSpace(env))
        {
            env = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        }

        if (string.IsNullOrWhiteSpace(env))
        {
            Console.WriteLine("OCR_STORE_E2E: BLOCKED GOLDSETTLE_OCR_TEST_PG or GOLDSETTLE_TEST_PG (disposable PostgreSQL) is required");
            return 2;
        }

        try
        {
            await _runner.RunAsync("sql-init-guard-accepts", () => { CheckInitGuardAccepts(); return Task.CompletedTask; });
            await _runner.RunAsync("sql-guard-rejects-non-idempotent-or-foreign-schema", () => { CheckGuardRejects(); return Task.CompletedTask; });
            await _runner.RunAsync("config-valid-and-redacted", () => { CheckConfigValid(env); return Task.CompletedTask; });
            await _runner.RunAsync("config-fail-closed", () => { CheckConfigFailClosed(env); return Task.CompletedTask; });
            await _runner.RunAsync("limits-policy", () => { CheckLimitsPolicy(); return Task.CompletedTask; });

            await _runner.RunAsync("setup-disposable-db", () => SetupDisposableDbAsync(env));
            await _runner.RunAsync("sentinel-goldsettle-schema", () => CreateSentinelAsync());
            await _runner.RunAsync("readiness-before-migration", () => { CheckReadinessBeforeMigration(); return Task.CompletedTask; });
            await _runner.RunAsync("migration-first-run", () => MigrationFirstRunAsync());
            await _runner.RunAsync("readiness-after-migration", () => { CheckReadinessAfterMigration(); return Task.CompletedTask; });
            await _runner.RunAsync("migration-second-run-idempotent", () => MigrationSecondRunAsync());
            await _runner.RunAsync("schema-constraints-synthetic", () => SchemaConstraintsAsync());
            await _runner.RunAsync("migration-repairs-missing-table", () => MigrationRepairsMissingTableAsync());
            await _runner.RunAsync("readiness-store-down", () => ReadinessStoreDownAsync());
            await _runner.RunAsync("no-secret-material-in-output", () => { CheckNoSecretMaterial(); return Task.CompletedTask; });
        }
        finally
        {
            if (_databaseCreated && !_databaseDropped)
            {
                await _runner.RunAsync("cleanup-disposable-db", () => CleanupAsync());
            }

            TryDeleteTempDir();
        }

        var verdict = _runner.Failed == 0 ? "PASS" : "FAIL";
        Console.WriteLine($"OCR_STORE_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    private void CheckInitGuardAccepts()
    {
        var sql = OcrSchemaMigration.ReadInitScript();
        var issues = OcrSchemaMigration.ValidateIdempotentOcrDdl(sql);
        Check.Equal(0, issues.Count, "001_init.sql must pass the idempotent ocr-schema guard");
        var schemaStatements = Regex.Matches(sql, @"(?im)^CREATE SCHEMA IF NOT EXISTS ocr;").Count;
        var tableStatements = Regex.Matches(sql, @"(?im)^CREATE TABLE IF NOT EXISTS ocr\.").Count;
        var indexStatements = Regex.Matches(sql, @"(?im)^CREATE INDEX IF NOT EXISTS """).Count;
        var commentStatements = Regex.Matches(sql, @"(?im)^COMMENT ON ").Count;
        Check.Equal(1, schemaStatements, "001_init.sql schema statement count");
        Check.Equal(7, tableStatements, "001_init.sql table statement count");
        Check.Equal(17, indexStatements, "001_init.sql index statement count");
        Check.Equal(8, commentStatements, "001_init.sql comment statement count");
        Check.Equal(ExpectedInitStatements, schemaStatements + tableStatements + indexStatements + commentStatements, "001_init.sql total statement count");
        foreach (var table in OcrSchemaMigration.RequiredTables)
        {
            Check.True(sql.Contains($"CREATE TABLE IF NOT EXISTS ocr.\"{table}\"", StringComparison.Ordinal), $"001_init.sql creates ocr.\"{table}\" idempotently");
        }

        Check.True(sql.Contains("CREATE SCHEMA IF NOT EXISTS ocr;", StringComparison.Ordinal), "001_init.sql creates schema ocr idempotently");
        foreach (var table in new[] { "Jobs", "Readings", "Artifacts", "Annotations", "Reports" })
        {
            Check.True(Regex.IsMatch(sql, $@"CREATE TABLE IF NOT EXISTS ocr\.\""{table}\""[\s\S]*?retention_start\s+timestamptz"), $"{table} has retention_start column");
            Check.True(Regex.IsMatch(sql, $@"CREATE TABLE IF NOT EXISTS ocr\.\""{table}\""[\s\S]*?expires_at\s+timestamptz"), $"{table} has expires_at column");
        }

        foreach (var table in new[] { "CleanupRuns", "PolicySnapshots" })
        {
            var block = Regex.Match(sql, $@"CREATE TABLE IF NOT EXISTS ocr\.\""{table}\""[\s\S]*?\);").Value;
            Check.True(block.Length > 0, $"{table} table block found");
            Check.True(!block.Contains("retention_start", StringComparison.Ordinal) && !block.Contains("expires_at", StringComparison.Ordinal), $"{table} is audit-retained without retention columns");
        }

        foreach (var index in RequiredIndexNames)
        {
            Check.True(sql.Contains($"CREATE INDEX IF NOT EXISTS \"{index}\" ON ocr.", StringComparison.Ordinal), $"001_init.sql creates index {index} idempotently");
        }
    }

    private void CheckGuardRejects()
    {
        var badScripts = new[]
        {
            string.Empty,
            "DROP TABLE ocr.\"Jobs\"",
            "CREATE TABLE ocr.\"Extra\" (id integer)",
            "CREATE TABLE goldsettle.\"Injected\" (id integer)",
            "CREATE TABLE IF NOT EXISTS public.\"Injected\" (id integer)",
            "INSERT INTO ocr.\"Jobs\" (job_id) VALUES ('x')",
            "UPDATE ocr.\"Jobs\" SET state = 'failed'",
            "DELETE FROM ocr.\"Jobs\"",
            "TRUNCATE ocr.\"Jobs\"",
            "ALTER TABLE ocr.\"Jobs\" ADD COLUMN injected integer",
            "SET search_path TO goldsettle",
            "CREATE SCHEMA IF NOT EXISTS goldsettle",
            "CREATE TABLE ocr.\"Jobs\" (job_id text PRIMARY KEY)",
        };
        foreach (var script in badScripts)
        {
            var issues = OcrSchemaMigration.ValidateIdempotentOcrDdl(script);
            Check.True(issues.Count > 0, "guard must reject disallowed script");
            foreach (var issue in issues)
            {
                Check.True(issue.StartsWith("migration", StringComparison.Ordinal), "guard issue is a structural message");
                Check.True(!issue.Contains("DROP TABLE", StringComparison.OrdinalIgnoreCase) && !issue.Contains("Injected", StringComparison.OrdinalIgnoreCase), "guard issue never echoes raw statement text");
            }
        }

        // Multiple statements: a valid one followed by an invalid one must still be rejected as a whole.
        var mixed = OcrSchemaMigration.ReadInitScript() + "\nDROP TABLE ocr.\"Jobs\";\n";
        Check.True(OcrSchemaMigration.ValidateIdempotentOcrDdl(mixed).Count > 0, "guard rejects trailing disallowed statement");
    }

    private void CheckConfigValid(string env)
    {
        var builder = new NpgsqlConnectionStringBuilder(env);
        if (!string.IsNullOrEmpty(builder.Password))
        {
            _secrets.Add(builder.Password);
        }

        _secrets.Add(SyntheticMarker);
        _adminConnectionString = BuildAdminConnectionString(env);

        var targetBuilder = new NpgsqlConnectionStringBuilder(env)
        {
            Database = TargetDatabaseName,
        };
        _targetConnectionString = targetBuilder.ConnectionString;
        _secrets.Add(_targetConnectionString);

        var json = ValidConfigJson(_targetConnectionString, 500, 20, 8, 2400, 1_048_576, 16_777_216);
        Check.True(OcrStorageSettings.TryParseJson(json, out var settings, out var errors), "valid storage config parses");
        Check.Equal(0, errors.Count, "valid storage config has no errors");
        Check.True(settings is not null, "valid storage config returns settings");
        _settings = settings!;
        Check.Equal(500, settings!.Limits.MaxQueueDepth, "maxQueueDepth");
        Check.Equal(20, settings.Limits.JobTimeoutSeconds, "jobTimeoutSeconds");
        Check.Equal(8, settings.Limits.MaxPages, "maxPages");
        Check.Equal(2400, settings.Limits.MaxImageDimensionPx, "maxImageDimensionPx");
        Check.Equal(1_048_576, settings.Limits.MaxInputBytes, "maxInputBytes");
        Check.Equal(16_777_216, settings.Limits.MaxArtifactBytes, "maxArtifactBytes");
        Check.Equal(3, settings.Store.ConnectTimeoutSeconds, "connectTimeoutSeconds");
        Check.Equal(5, settings.Store.CommandTimeoutSeconds, "commandTimeoutSeconds");
        Check.Equal(TimeSpan.FromSeconds(20), settings.Limits.JobTimeout, "job timeout span");

        // Secret material must never be visible through string forms.
        Check.NoLeak(settings.Store.ToString(), "store settings ToString", _secrets.ToArray());
        Check.NoLeak(settings.Limits.ToString(), "limits ToString", _secrets.ToArray());

        // Real settings file on disk (temp directory outside the repository).
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr-store-e2e-{Environment.ProcessId}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "storage.json");
        File.WriteAllText(_configPath, json, new UTF8Encoding(false));
        Check.True(OcrStorageSettings.TryLoadFile(_configPath, out var loaded, out var loadErrors), "settings file loads");
        Check.Equal(0, loadErrors.Count, "settings file has no errors");
        Check.True(loaded is not null, "settings file returns settings");

        // Missing file fails closed with a structural error only.
        Check.True(!OcrStorageSettings.TryLoadFile(Path.Combine(_tempDir, "missing.json"), out _, out var missingErrors), "missing settings file fails closed");
        Check.True(missingErrors.Count > 0, "missing settings file reports structural error");
        Check.NoLeak(string.Join("|", missingErrors), "missing file errors", _secrets.ToArray());
    }

    private void CheckConfigFailClosed(string env)
    {
        var validConn = new NpgsqlConnectionStringBuilder(env) { Database = TargetDatabaseName }.ConnectionString;
        var cases = new List<(string Label, string Json)>
        {
            ("root-array", "[]"),
            ("invalid-json", "{not-json"),
            ("missing-store", JsonLimitsOnly()),
            ("missing-limits", JsonStoreOnly(validConn)),
            ("unknown-top-level", JsonWithExtraTopLevel(validConn, SyntheticMarker)),
            ("unknown-store-property", JsonWithStoreExtra(validConn, SyntheticMarker)),
            ("unknown-limits-property", JsonWithLimitsExtra(validConn, SyntheticMarker)),
            ("duplicate-top-level", "{\"store\":" + ValidStoreNode(validConn).ToJsonString() + ",\"store\":" + ValidStoreNode(validConn).ToJsonString() + ",\"limits\":" + ValidLimitsNode().ToJsonString() + "}"),
            ("missing-connection-string", ValidConfigJsonWith(conn: null)),
            ("empty-connection-string", ValidConfigJsonWith(conn: " ")),
            ("invalid-connection-string", ValidConfigJsonWith(conn: $"Host=127.0.0.1;Password={SyntheticMarker};NotAKeyword=1")),
            ("missing-max-queue-depth", ValidConfigJsonWith(removeLimit: "maxQueueDepth")),
            ("missing-job-timeout", ValidConfigJsonWith(removeLimit: "jobTimeoutSeconds")),
            ("missing-max-pages", ValidConfigJsonWith(removeLimit: "maxPages")),
            ("missing-max-image-dimension", ValidConfigJsonWith(removeLimit: "maxImageDimensionPx")),
            ("missing-max-input-bytes", ValidConfigJsonWith(removeLimit: "maxInputBytes")),
            ("missing-max-artifact-bytes", ValidConfigJsonWith(removeLimit: "maxArtifactBytes")),
            ("zero-max-queue-depth", ValidConfigJsonWith(limitOverride: ("maxQueueDepth", 0))),
            ("negative-job-timeout", ValidConfigJsonWith(limitOverride: ("jobTimeoutSeconds", -1))),
            ("too-large-job-timeout", ValidConfigJsonWith(limitOverride: ("jobTimeoutSeconds", 601))),
            ("zero-max-pages", ValidConfigJsonWith(limitOverride: ("maxPages", 0))),
            ("too-large-max-pages", ValidConfigJsonWith(limitOverride: ("maxPages", 65))),
            ("too-small-image-dimension", ValidConfigJsonWith(limitOverride: ("maxImageDimensionPx", 63))),
            ("too-large-image-dimension", ValidConfigJsonWith(limitOverride: ("maxImageDimensionPx", 16_385))),
            ("too-large-input-bytes", ValidConfigJsonWith(limitOverride: ("maxInputBytes", 268_435_457))),
            ("zero-artifact-bytes", ValidConfigJsonWith(limitOverride: ("maxArtifactBytes", 0))),
            ("float-limit", ValidConfigJsonWith(limitOverrideRaw: ("maxPages", "8.0"))),
            ("string-limit", ValidConfigJsonWith(limitOverrideRaw: ("maxPages", "\"8\""))),
            ("leading-zero-limit", ValidConfigJsonWith(limitOverrideRaw: ("maxPages", "08"))),
            ("zero-connect-timeout", ValidConfigJsonWith(storeOverride: ("connectTimeoutSeconds", 0))),
            ("too-large-command-timeout", ValidConfigJsonWith(storeOverride: ("commandTimeoutSeconds", 121))),
            ("store-not-object", "{\"store\":[]," + "\"limits\":" + ValidLimitsNode().ToJsonString() + "}"),
        };

        foreach (var (label, json) in cases)
        {
            var ok = OcrStorageSettings.TryParseJson(json, out var settings, out var errors);
            Check.True(!ok && settings is null, $"config case '{label}' must fail closed");
            Check.True(errors.Count > 0, $"config case '{label}' reports structural errors");
            Check.NoLeak(string.Join("|", errors), $"config case '{label}' errors", _secrets.ToArray());
        }
    }

    private void CheckLimitsPolicy()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        var limits = settings.Limits;

        Check.True(limits.CanAcceptQueueDepth(0), "queue empty accepts");
        Check.True(limits.CanAcceptQueueDepth(limits.MaxQueueDepth - 1), "queue below cap accepts");
        Check.True(!limits.CanAcceptQueueDepth(limits.MaxQueueDepth), "queue at cap applies backpressure");
        Check.True(!limits.CanAcceptQueueDepth(limits.MaxQueueDepth + 1), "queue above cap applies backpressure");
        Check.True(!limits.CanAcceptQueueDepth(-1), "negative queue depth rejected");

        Check.Equal(LimitViolation.None, limits.CheckInputCaps(1_048_576, 8, 2400, 2400), "inputs at exact caps are accepted");
        Check.Equal(LimitViolation.InputBytesExceeded, limits.CheckInputCaps(1_048_577, 1, 100, 100), "input bytes above cap rejected");
        Check.Equal(LimitViolation.InputBytesExceeded, limits.CheckInputCaps(-1, 1, 100, 100), "negative input bytes rejected");
        Check.Equal(LimitViolation.PagesExceeded, limits.CheckInputCaps(100, 9, 100, 100), "pages above cap rejected");
        Check.Equal(LimitViolation.PagesExceeded, limits.CheckInputCaps(100, 0, 100, 100), "zero pages rejected");
        Check.Equal(LimitViolation.ImageDimensionsExceeded, limits.CheckInputCaps(100, 1, 2401, 100), "width above cap rejected");
        Check.Equal(LimitViolation.ImageDimensionsExceeded, limits.CheckInputCaps(100, 1, 100, 2401), "height above cap rejected");
        Check.Equal(LimitViolation.ImageDimensionsExceeded, limits.CheckInputCaps(100, 1, 0, 100), "zero width rejected");
        Check.True(limits.FitsArtifactCap(16_777_216), "artifact at cap fits");
        Check.True(!limits.FitsArtifactCap(16_777_217), "artifact above cap rejected");
        Check.True(!limits.FitsArtifactCap(-1), "negative artifact length rejected");

        // No hidden policy defaults: a differently configured file yields exactly its configured limits.
        var tinyJson = ValidConfigJson(_targetConnectionString, 2, 5, 1, 128, 64, 64);
        Check.True(OcrStorageSettings.TryParseJson(tinyJson, out var tiny, out _) && tiny is not null, "alternate limits config parses");
        Check.True(tiny!.Limits.CanAcceptQueueDepth(1), "alternate queue below cap accepts");
        Check.True(!tiny.Limits.CanAcceptQueueDepth(2), "alternate queue at cap backpressures");
        Check.Equal(LimitViolation.PagesExceeded, tiny.Limits.CheckInputCaps(64, 2, 128, 128), "alternate page cap enforced");
        Check.Equal(LimitViolation.ImageDimensionsExceeded, tiny.Limits.CheckInputCaps(64, 1, 129, 128), "alternate dimension cap enforced");
        Check.Equal(LimitViolation.InputBytesExceeded, tiny.Limits.CheckInputCaps(65, 1, 128, 128), "alternate byte cap enforced");
    }

    private async Task SetupDisposableDbAsync(string env)
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database name is an allowed disposable OCR test database");
        var envBuilder = new NpgsqlConnectionStringBuilder(env);
        Check.True(!string.Equals(envBuilder.Database, ForbiddenAppDatabase, StringComparison.OrdinalIgnoreCase), "env connection string must not target the application database");
        Check.True(_settings is not null, "settings initialised");

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            var current = (string?)await ScalarAsync(admin, "SELECT current_database()");
            Check.Equal("postgres", current, "admin connection database");

            await ExecAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
            await ExecAsync(admin, $"CREATE DATABASE \"{TargetDatabaseName}\"");
            _databaseCreated = true;
        }

        await using (var target = new NpgsqlConnection(_targetConnectionString))
        {
            await target.OpenAsync();
            var current = (string?)await ScalarAsync(target, "SELECT current_database()");
            Check.Equal(TargetDatabaseName, current, "disposable database connected");
        }

        Check.True(File.Exists(_configPath), "temp settings file exists");
    }

    private async Task CreateSentinelAsync()
    {
        await using var conn = await OpenTargetAsync();
        await ExecAsync(conn, "CREATE SCHEMA goldsettle");
        await ExecAsync(conn, "CREATE TABLE goldsettle.\"Sentinel\" (id integer PRIMARY KEY, note text NOT NULL)");
        await ExecAsync(conn, "INSERT INTO goldsettle.\"Sentinel\" (id, note) VALUES (1, 'synthetic-sentinel')");
        var fingerprint = await GoldsettleFingerprintAsync(conn);
        Check.True(fingerprint.Count > 0, "goldsettle sentinel fingerprint captured");
        _goldsettleFingerprint = fingerprint;
    }

    private List<string> _goldsettleFingerprint = new();

    private void CheckReadinessBeforeMigration()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        var probe = new OcrStoreReadinessProbe(settings);
        var result = probe.Check();
        Check.True(!result.IsReady, "store not ready before migration");
        Check.Equal(StoreReadinessReason.SchemaIncomplete, result.Reason, "store reachable but schema incomplete before migration");
        Check.True(!probe.IsReady(), "boolean readiness false before migration");
        Check.True(result.ToString().Contains("isReady=false", StringComparison.Ordinal), "readiness ToString is safe");
        Check.NoLeak(result.ToString(), "readiness ToString", _secrets.ToArray());
    }

    private async Task MigrationFirstRunAsync()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        var result = await OcrSchemaMigration.ApplyInitAsync(settings);
        Check.Equal(ExpectedInitStatements, result.StatementCount, "first migration statement count");

        await using var conn = await OpenTargetAsync();
        var tables = await ListAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'ocr' ORDER BY table_name");
        var expectedTables = OcrSchemaMigration.RequiredTables.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Check.True(tables.SequenceEqual(expectedTables), "exactly the seven ocr tables exist after migration");

        foreach (var (table, requiredColumns) in new (string, string[])[]
        {
            ("Jobs", new[] { "job_id", "idempotency_key", "state", "priority", "attempts", "failure_class", "lease_owner", "lease_expires_at", "retention_start", "expires_at" }),
            ("Readings", new[] { "reading_id", "job_id", "reading_json", "outcome", "policy_snapshot_id", "retention_start", "expires_at" }),
            ("Artifacts", new[] { "artifact_id", "job_id", "reading_id", "content_hash", "byte_length", "content", "retention_start", "expires_at" }),
            ("Annotations", new[] { "annotation_id", "job_id", "reading_id", "payload", "retention_start", "expires_at" }),
            ("Reports", new[] { "report_id", "kind", "report_json", "retention_start", "expires_at" }),
            ("CleanupRuns", new[] { "run_id", "actor", "cutoff_at", "deleted_jobs", "deleted_readings", "deleted_artifacts", "deleted_annotations", "deleted_reports", "failures", "failure_detail" }),
            ("PolicySnapshots", new[] { "policy_snapshot_id", "policy_version", "snapshot_json", "content_hash" }),
        })
        {
            var columns = await ListAsync(conn, $"SELECT column_name FROM information_schema.columns WHERE table_schema = 'ocr' AND table_name = '{table}' ORDER BY column_name");
            foreach (var column in requiredColumns)
            {
                Check.True(columns.Contains(column), $"ocr.\"{table}\" has column {column}");
            }
        }

        var cleanupColumns = await ListAsync(conn, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'ocr' AND table_name = 'CleanupRuns'");
        Check.True(!cleanupColumns.Contains("retention_start") && !cleanupColumns.Contains("expires_at"), "CleanupRuns is audit-retained (no retention columns)");
        var policyColumns = await ListAsync(conn, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'ocr' AND table_name = 'PolicySnapshots'");
        Check.True(!policyColumns.Contains("retention_start") && !policyColumns.Contains("expires_at"), "PolicySnapshots is audit-retained (no retention columns)");

        var indexes = await ListAsync(conn, "SELECT indexname FROM pg_indexes WHERE schemaname = 'ocr'");
        foreach (var index in RequiredIndexNames)
        {
            Check.True(indexes.Contains(index), $"index {index} exists");
        }

        var fingerprintAfter = await GoldsettleFingerprintAsync(conn);
        Check.True(fingerprintAfter.SequenceEqual(_goldsettleFingerprint), "goldsettle schema untouched by migration");
        var publicTables = await ListAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'");
        Check.Equal(0, publicTables.Count, "migration created no objects in public schema");
        var otherSchemas = await ListAsync(conn, "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema','pg_toast','ocr','goldsettle','public') ORDER BY schema_name");
        Check.Equal(0, otherSchemas.Count, "migration created no other schemas");
    }

    private void CheckReadinessAfterMigration()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        var probe = new OcrStoreReadinessProbe(settings);
        var result = probe.Check();
        Check.True(result.IsReady, "store ready after migration");
        Check.Equal(StoreReadinessReason.Ready, result.Reason, "readiness reason ready");
        Check.True(probe.IsReady(), "boolean readiness true after migration");
        var state = new StoreReadiness(false, StoreReadinessReason.StoreUnavailable);
        Check.True(state.ToString().Contains("StoreUnavailable", StringComparison.Ordinal), "readiness record ToString safe");
        Check.NoLeak(probe.Check().ToString(), "readiness ToString", _secrets.ToArray());
    }

    private async Task MigrationSecondRunAsync()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        await using var conn = await OpenTargetAsync();
        var before = await OcrSchemaSnapshotAsync(conn);
        var fingerprintBefore = await GoldsettleFingerprintAsync(conn);
        Check.True(before.Count > 0, "ocr schema snapshot captured");

        var second = await OcrSchemaMigration.ApplyInitAsync(settings);
        Check.Equal(ExpectedInitStatements, second.StatementCount, "second migration statement count");

        var after = await OcrSchemaSnapshotAsync(conn);
        Check.True(before.SequenceEqual(after), "second migration run leaves ocr schema identical (idempotent)");
        var fingerprintAfter = await GoldsettleFingerprintAsync(conn);
        Check.True(fingerprintBefore.SequenceEqual(fingerprintAfter), "second migration run leaves goldsettle untouched");
        var duplicates = await ScalarAsync(conn, "SELECT count(*)::int FROM (SELECT indexname FROM pg_indexes WHERE schemaname = 'ocr' GROUP BY indexname HAVING count(*) > 1) d");
        Check.Equal(0, Convert.ToInt32(duplicates, System.Globalization.CultureInfo.InvariantCulture), "no duplicate ocr indexes after second run");
    }

    private async Task SchemaConstraintsAsync()
    {
        await using var conn = await OpenTargetAsync();
        var retentionStart = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var expiresAt = retentionStart.AddDays(30);
        const string validJob =
            "INSERT INTO ocr.\"Jobs\" (job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length, config_version, state, retention_start, expires_at) " +
            "VALUES (@jobId, @key, 9001, 'sha256:' || repeat('a', 64), 3, 'image/jpeg', 81234, 'ocr-config-v1', 'queued', @rs, @ea)";

        await using (var insert = new NpgsqlCommand(validJob, conn))
        {
            insert.Parameters.AddWithValue("jobId", "job:synthetic-1");
            insert.Parameters.AddWithValue("key", "idem-synthetic-1");
            insert.Parameters.AddWithValue("rs", retentionStart);
            insert.Parameters.AddWithValue("ea", expiresAt);
            Check.Equal(1, await insert.ExecuteNonQueryAsync(), "valid synthetic job insert");
        }

        await ExpectDbErrorAsync(
            conn,
            "INSERT INTO ocr.\"Jobs\" (job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length, config_version, state) VALUES ('job:synthetic-2', 'idem-synthetic-1', 9001, 'sha256:' || repeat('a', 64), 3, 'image/jpeg', 1, 'v1', 'queued')",
            "23505",
            "UX_Jobs_idempotency_key",
            "duplicate idempotency key rejected");
        await ExpectDbErrorAsync(
            conn,
            "INSERT INTO ocr.\"Jobs\" (job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length, config_version, state) VALUES ('job:synthetic-3', 'idem-synthetic-3', 9001, 'sha256:' || repeat('a', 64), 3, 'image/jpeg', 1, 'v1', 'bogus')",
            "23514",
            "CK_Jobs_state",
            "invalid job state rejected");
        await ExpectDbErrorAsync(
            conn,
            "INSERT INTO ocr.\"Jobs\" (job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length, config_version, state, retention_start, expires_at) VALUES ('job:synthetic-4', 'idem-synthetic-4', 9001, 'sha256:' || repeat('a', 64), 3, 'image/jpeg', 1, 'v1', 'queued', @rs, @ea)",
            "23514",
            "CK_Jobs_retention_window",
            "expiry before retention start rejected",
            ("rs", expiresAt),
            ("ea", retentionStart));

        await using (var artifact = new NpgsqlCommand(
            "INSERT INTO ocr.\"Artifacts\" (job_id, reading_id, kind, content_hash, byte_length, content, retention_start, expires_at) VALUES ('job:synthetic-1', NULL, 'raster', 'sha256:' || repeat('b', 64), 3, @content, @rs, @ea) RETURNING artifact_id", conn))
        {
            artifact.Parameters.AddWithValue("content", new byte[] { 1, 2, 3 });
            artifact.Parameters.AddWithValue("rs", retentionStart);
            artifact.Parameters.AddWithValue("ea", expiresAt);
            var id = await artifact.ExecuteScalarAsync();
            Check.True(Convert.ToInt64(id, System.Globalization.CultureInfo.InvariantCulture) >= 1, "synthetic artifact inserted");
        }

        await using (var readBack = new NpgsqlCommand("SELECT content FROM ocr.\"Artifacts\" WHERE job_id = 'job:synthetic-1'", conn))
        {
            var content = (byte[]?)await readBack.ExecuteScalarAsync();
            Check.True(content is not null && content.SequenceEqual(new byte[] { 1, 2, 3 }), "artifact bytea round-trip");
        }

        await ExpectDbErrorAsync(
            conn,
            "INSERT INTO ocr.\"Artifacts\" (job_id, kind, content_hash, byte_length, content) VALUES ('job:synthetic-1', 'crop', 'sha256:' || repeat('b', 64), 4, @content)",
            "23514",
            "CK_Artifacts_byte_length",
            "artifact byte length mismatch rejected",
            ("content", new byte[] { 1, 2, 3 }));

        await using (var reading = new NpgsqlCommand(
            "INSERT INTO ocr.\"Readings\" (reading_id, job_id, attachment_id, original_digest, source_revision, reading_version, reader_version, api_version, config_version, outcome, reading_json, retention_start, expires_at) " +
            "VALUES ('rr:9001:v1', 'job:synthetic-1', 9001, 'sha256:' || repeat('a', 64), 3, 1, 'receipt-v2', 'v1', 'ocr-config-v1', 'review', @json::jsonb, @rs, @ea)", conn))
        {
            reading.Parameters.AddWithValue("json", "{\"schemaVersion\":2,\"readingId\":\"rr:9001:v1\"}");
            reading.Parameters.AddWithValue("rs", retentionStart);
            reading.Parameters.AddWithValue("ea", expiresAt);
            Check.Equal(1, await reading.ExecuteNonQueryAsync(), "synthetic reading insert");
        }

        await ExpectDbErrorAsync(
            conn,
            "INSERT INTO ocr.\"Readings\" (reading_id, job_id, attachment_id, original_digest, source_revision, reading_version, reader_version, api_version, config_version, outcome, reading_json) VALUES ('rr:9001:v2', 'job:synthetic-1', 9001, 'sha256:' || repeat('a', 64), 3, 2, 'receipt-v2', 'v1', 'ocr-config-v1', 'unknown-outcome', '{}'::jsonb)",
            "23514",
            "CK_Readings_outcome",
            "invalid reading outcome rejected");

        await ExecAsync(conn, "DELETE FROM ocr.\"Readings\"");
        await ExecAsync(conn, "DELETE FROM ocr.\"Artifacts\"");
        await ExecAsync(conn, "DELETE FROM ocr.\"Jobs\"");
        var remaining = await ScalarAsync(conn, "SELECT (SELECT count(*) FROM ocr.\"Jobs\") + (SELECT count(*) FROM ocr.\"Readings\") + (SELECT count(*) FROM ocr.\"Artifacts\")");
        Check.Equal(0L, Convert.ToInt64(remaining, System.Globalization.CultureInfo.InvariantCulture), "synthetic rows cleaned");
    }

    private async Task MigrationRepairsMissingTableAsync()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");
        var probe = new OcrStoreReadinessProbe(settings);
        await using (var conn = await OpenTargetAsync())
        {
            await ExecAsync(conn, "DROP TABLE ocr.\"PolicySnapshots\"");
        }

        var degraded = probe.Check();
        Check.True(!degraded.IsReady, "store not ready when a required ocr table is missing");
        Check.Equal(StoreReadinessReason.SchemaIncomplete, degraded.Reason, "missing table reported as schema incomplete");

        var repair = await OcrSchemaMigration.ApplyInitAsync(settings);
        Check.Equal(ExpectedInitStatements, repair.StatementCount, "repair migration statement count");
        Check.True(probe.IsReady(), "store ready again after idempotent migration repair");
        await using var check = await OpenTargetAsync();
        var table = await ScalarAsync(check, "SELECT to_regclass('ocr.\"PolicySnapshots\"')::text");
        Check.True(table is not null && ((string)table).Length > 0, "PolicySnapshots recreated");
    }

    private async Task ReadinessStoreDownAsync()
    {
        var settings = _settings ?? throw new CheckFailure("settings not initialised");

        // 1. Closed loopback port: store unreachable.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var closedJson = ValidConfigJson(
            $"Host=127.0.0.1;Port={closedPort};Database={TargetDatabaseName};Username=synthetic_user;Password={SyntheticMarker};Pooling=false",
            10, 5, 8, 2400, 1_048_576, 16_777_216,
            connectTimeoutSeconds: 1, commandTimeoutSeconds: 2);
        Check.True(OcrStorageSettings.TryParseJson(closedJson, out var closedSettings, out _) && closedSettings is not null, "closed-port settings parse");
        var closedProbe = new OcrStoreReadinessProbe(closedSettings!);
        var stopwatch = Stopwatch.StartNew();
        var down = closedProbe.Check();
        stopwatch.Stop();
        Check.True(!down.IsReady, "readiness fails when store port is closed");
        Check.Equal(StoreReadinessReason.StoreUnavailable, down.Reason, "closed port reported as store unavailable");
        Check.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), "closed-port readiness fails within the configured timeout");
        Check.NoLeak(down.ToString(), "store-down readiness ToString", _secrets.ToArray());
        Check.NoLeak(closedSettings!.Store.ToString(), "store-down settings ToString", _secrets.ToArray());

        // 2. Non-existent database on the real server: store reachable but database unavailable.
        var env = Environment.GetEnvironmentVariable("GOLDSETTLE_OCR_TEST_PG");
        if (string.IsNullOrWhiteSpace(env))
        {
            env = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG") ?? string.Empty;
        }

        var missingConn = new NpgsqlConnectionStringBuilder(env) { Database = "goldsettle_ocr_test_missing_ocr06b" }.ConnectionString;
        var missingJson = ValidConfigJson(missingConn, 10, 5, 8, 2400, 1_048_576, 16_777_216, connectTimeoutSeconds: 3, commandTimeoutSeconds: 3);
        Check.True(OcrStorageSettings.TryParseJson(missingJson, out var missingSettings, out _) && missingSettings is not null, "missing-db settings parse");
        var missingProbe = new OcrStoreReadinessProbe(missingSettings!);
        var missing = missingProbe.Check();
        Check.True(!missing.IsReady, "readiness fails for a non-existent database");
        Check.Equal(StoreReadinessReason.StoreUnavailable, missing.Reason, "missing database reported as store unavailable");

        // 3. Recovery: the real disposable store is still ready afterwards.
        var liveProbe = new OcrStoreReadinessProbe(settings);
        Check.True(liveProbe.IsReady(), "store ready again after failed probes");
        await Task.CompletedTask;
    }

    private void CheckNoSecretMaterial()
    {
        var combined = string.Join("\n", _collectedOutput);
        Check.NoLeak(combined, "collected test output", _secrets.ToArray());
        foreach (var secret in _secrets.Where(x => x.Length > 8))
        {
            Check.True(!combined.Contains(secret, StringComparison.Ordinal), "no secret material in output");
        }
    }

    private async Task CleanupAsync()
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await ExecAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
        var remaining = await ScalarAsync(admin, "SELECT count(*)::int FROM pg_database WHERE datname = @name", ("name", TargetDatabaseName));
        Check.Equal(0, Convert.ToInt32(remaining, System.Globalization.CultureInfo.InvariantCulture), "disposable database dropped");
        _databaseDropped = true;
    }

    private void TryDeleteTempDir()
    {
        try
        {
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task<NpgsqlConnection> OpenTargetAsync()
    {
        var conn = new NpgsqlConnection(_targetConnectionString);
        await conn.OpenAsync();
        using var check = new NpgsqlCommand("SELECT 1", conn);
        await check.ExecuteScalarAsync();
        return conn;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task<List<string>> ListAsync(NpgsqlConnection conn, string sql)
    {
        var result = new List<string>();
        await using var command = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static async Task ExpectDbErrorAsync(
        NpgsqlConnection conn,
        string sql,
        string expectedSqlState,
        string expectedConstraint,
        string label,
        params (string Name, object Value)[] parameters)
    {
        try
        {
            await ExecAsync(conn, sql, parameters);
        }
        catch (PostgresException ex)
        {
            Check.Equal(expectedSqlState, ex.SqlState, $"{label} sqlstate");
            Check.Equal(expectedConstraint, ex.ConstraintName, $"{label} constraint");
            return;
        }

        throw new CheckFailure($"{label}: expected database error was not raised");
    }

    private static async Task<List<string>> OcrSchemaSnapshotAsync(NpgsqlConnection conn) =>
        await ListAsync(
            conn,
            "SELECT 'col|' || c.relname::text || '|' || a.attname::text || '|' || format_type(a.atttypid, a.atttypmod) || '|' || a.attnotnull::text || '|' || a.attidentity::text " +
            "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid " +
            "WHERE n.nspname = 'ocr' AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped " +
            "UNION ALL " +
            "SELECT 'idx|' || c.relname::text || '|' || pg_get_indexdef(i.indexrelid) " +
            "FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'ocr' " +
            "UNION ALL " +
            "SELECT 'con|' || c.relname::text || '|' || con.conname::text || '|' || pg_get_constraintdef(con.oid) " +
            "FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'ocr' " +
            "ORDER BY 1");

    private static async Task<List<string>> GoldsettleFingerprintAsync(NpgsqlConnection conn)
    {
        var objects = await ListAsync(
            conn,
            "SELECT 'obj|' || n.nspname::text || '|' || c.relname::text || '|' || c.relkind::text || '|' || coalesce(a.attname::text, '') || '|' || coalesce(format_type(a.atttypid, a.atttypmod), '') " +
            "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace LEFT JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped " +
            "WHERE n.nspname NOT IN ('pg_catalog','information_schema','pg_toast','ocr') ORDER BY 1");
        var rows = await ListAsync(conn, "SELECT 'row|' || id::text || '|' || note FROM goldsettle.\"Sentinel\" ORDER BY 1");
        var result = new List<string>(objects);
        result.AddRange(rows);
        return result;
    }

    private static string BuildAdminConnectionString(string env)
    {
        var builder = new NpgsqlConnectionStringBuilder(env)
        {
            Database = "postgres",
            Pooling = false,
            Timeout = 10,
            CommandTimeout = 120,
        };
        return builder.ConnectionString;
    }

    private static JsonObject ValidStoreNode(string connectionString) => new()
    {
        ["connectionString"] = connectionString,
        ["connectTimeoutSeconds"] = 3,
        ["commandTimeoutSeconds"] = 5,
    };

    private static JsonObject ValidLimitsNode() => new()
    {
        ["maxQueueDepth"] = 500,
        ["jobTimeoutSeconds"] = 20,
        ["maxPages"] = 8,
        ["maxImageDimensionPx"] = 2400,
        ["maxInputBytes"] = 1_048_576,
        ["maxArtifactBytes"] = 16_777_216,
    };

    private static string ValidConfigJson(
        string connectionString,
        int maxQueueDepth,
        int jobTimeoutSeconds,
        int maxPages,
        int maxImageDimensionPx,
        int maxInputBytes,
        int maxArtifactBytes,
        int connectTimeoutSeconds = 3,
        int commandTimeoutSeconds = 5)
    {
        var root = new JsonObject
        {
            ["store"] = new JsonObject
            {
                ["connectionString"] = connectionString,
                ["connectTimeoutSeconds"] = connectTimeoutSeconds,
                ["commandTimeoutSeconds"] = commandTimeoutSeconds,
            },
            ["limits"] = new JsonObject
            {
                ["maxQueueDepth"] = maxQueueDepth,
                ["jobTimeoutSeconds"] = jobTimeoutSeconds,
                ["maxPages"] = maxPages,
                ["maxImageDimensionPx"] = maxImageDimensionPx,
                ["maxInputBytes"] = maxInputBytes,
                ["maxArtifactBytes"] = maxArtifactBytes,
            },
        };
        return root.ToJsonString();
    }

    private static string JsonLimitsOnly() => "{\"limits\":" + ValidLimitsNode().ToJsonString() + "}";

    private static string JsonStoreOnly(string connectionString) => "{\"store\":" + ValidStoreNode(connectionString).ToJsonString() + "}";

    private static string JsonWithExtraTopLevel(string connectionString, string marker) =>
        "{\"store\":" + ValidStoreNode(connectionString).ToJsonString() + ",\"limits\":" + ValidLimitsNode().ToJsonString() + ",\"extra\":\"" + marker + "\"}";

    private static string JsonWithStoreExtra(string connectionString, string marker)
    {
        var store = ValidStoreNode(connectionString);
        store["extra"] = marker;
        return "{\"store\":" + store.ToJsonString() + ",\"limits\":" + ValidLimitsNode().ToJsonString() + "}";
    }

    private static string JsonWithLimitsExtra(string connectionString, string marker)
    {
        var limits = ValidLimitsNode();
        limits["extra"] = marker;
        return "{\"store\":" + ValidStoreNode(connectionString).ToJsonString() + ",\"limits\":" + limits.ToJsonString() + "}";
    }

    private static string ValidConfigJsonWith(
        string? conn = null,
        string? removeLimit = null,
        (string Key, long Value)? limitOverride = null,
        (string Key, string RawJson)? limitOverrideRaw = null,
        (string Key, long Value)? storeOverride = null)
    {
        const string defaultConnection = "Host=127.0.0.1;Port=15441;Database=placeholder;Username=placeholder";
        var limits = new List<(string Key, string Raw)>
        {
            ("maxQueueDepth", "500"),
            ("jobTimeoutSeconds", "20"),
            ("maxPages", "8"),
            ("maxImageDimensionPx", "2400"),
            ("maxInputBytes", "1048576"),
            ("maxArtifactBytes", "16777216"),
        };
        var store = new List<(string Key, string Raw)>
        {
            ("connectionString", JsonValue.Create(conn ?? defaultConnection).ToJsonString()),
            ("connectTimeoutSeconds", "3"),
            ("commandTimeoutSeconds", "5"),
        };

        if (conn is null)
        {
            store.RemoveAll(x => x.Key == "connectionString");
        }

        if (removeLimit is not null)
        {
            limits.RemoveAll(x => x.Key == removeLimit);
        }

        if (limitOverride is not null)
        {
            Replace(limits, limitOverride.Value.Key, limitOverride.Value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (limitOverrideRaw is not null)
        {
            Replace(limits, limitOverrideRaw.Value.Key, limitOverrideRaw.Value.RawJson);
        }

        if (storeOverride is not null)
        {
            Replace(store, storeOverride.Value.Key, storeOverride.Value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return "{\"store\":{" + string.Join(",", store.Select(p => $"\"{p.Key}\":{p.Raw}")) + "},\"limits\":{" + string.Join(",", limits.Select(p => $"\"{p.Key}\":{p.Raw}")) + "}}";

        static void Replace(List<(string Key, string Raw)> list, string key, string raw)
        {
            var index = list.FindIndex(x => x.Key == key);
            if (index < 0)
            {
                throw new InvalidOperationException("missing key");
            }

            list[index] = (key, raw);
        }
    }
}
