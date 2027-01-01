#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Observability/GoldSettle.Ocr.Observability.csproj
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
using System.Text.Json;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Observability;
using GoldSettle.Ocr.Storage;
using Npgsql;

// OCR-15 runnable observability/resilience E2E (synthetic data only; disposable PostgreSQL database goldsettle_ocr_test_ocr15).
// Single owned file: run with `dotnet run tests/ocr/ResilienceTests.cs`.
// Starts its own isolated disposable postgres:18-alpine container on a fixed free loopback port (so the real store outage
// check can stop/restart it), plants a synthetic goldsettle sentinel, applies OCR-06B migration 001 and removes the
// container in finally. Never connects to or modifies the GoldSettle application database or any other project's database.
// Exercises the real OcrWorker + JobStore + PostgreSQL boundary with PII-free metrics/logs, real store/tool/local-model
// readiness probes, failure isolation, cancellation/restart, backpressure, store outage and real cold/warm concurrent burst.
// No private images, external providers, production writes or customer data are used.
return await ResilienceE2E.RunAsync();

internal sealed class CheckFailure : Exception
{
    public CheckFailure(string message)
        : base(message)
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
                throw new CheckFailure($"{label} contains forbidden private material");
            }
        }
    }

    public static void Throws<T>(Action action, string message)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new CheckFailure($"{message}: expected {typeof(T).Name} got {ex.GetType().Name}");
        }

        throw new CheckFailure($"{message}: expected {typeof(T).Name}");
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

internal sealed class ResilienceE2E
{
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr15";
    private const string SyntheticMarker = "SYNTHETIC_PII_MARKER_a71c";
    private const string ExceptionMarker = "SYNTHETIC_EXCEPTION_SECRET_93be";
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);

    private readonly List<string> _output = new();
    private readonly List<string> _secrets = new();
    private readonly List<string> _capturedSurfaces = new();
    private readonly List<string> _capturedLogLines = new();
    private readonly CheckRunner _runner;
    private readonly TimeSpan _coldStartDelay = TimeSpan.FromMilliseconds(250);
    private readonly TimeSpan _warmDelay = TimeSpan.FromMilliseconds(15);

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
    private Func<DbConnection> _connectionFactory = null!;
    private JobStore _store = null!;
    private int _jobSequence;
    private List<string> _goldsettleFingerprint = new();
    private string? _burstReportJson;

    private ResilienceE2E()
    {
        _runner = new CheckRunner(_output);
        _secrets.Add(SyntheticMarker);
        _secrets.Add(ExceptionMarker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new ResilienceE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db-and-schema-isolation", SetupAsync);
            await _runner.RunAsync("readiness-reflects-tool-model-store-dependencies", ReadinessAsync);
            await _runner.RunAsync("failure-isolation-tool-crash-model-unavailable-internal", FailureIsolationAsync);
            await _runner.RunAsync("one-blocked-job-cannot-block-others", BlockedJobIsolationAsync);
            await _runner.RunAsync("cancellation-isolation-and-restart-recovery", CancellationAndRestartAsync);
            await _runner.RunAsync("backpressure-admission-and-metrics", BackpressureAsync);
            await _runner.RunAsync("cold-warm-concurrent-burst-and-report", ColdWarmBurstAsync);
            await _runner.RunAsync("store-outage-worker-recovery-and-readiness", StoreOutageAsync);
            await _runner.RunAsync("no-private-material-in-metrics-logs-report", NoPrivateMaterialAsync);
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
        Console.WriteLine($"OCR_RESILIENCE_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: disposable isolated PostgreSQL container, schema migration and sentinel isolation
    // ------------------------------------------------------------------------------------------------
    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr15-resilience-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _containerName = "gs-ocr15-resilience-e2e-" + Guid.NewGuid().ToString("N")[..10];
        var password = RandomKey();
        _secrets.Add(password);

        // Fixed free loopback host port: Docker Desktop reassigns an ephemeral port after stop/start, and the
        // store outage check must reconnect to the same address after recovery.
        var probeListener = new TcpListener(IPAddress.Loopback, 0);
        probeListener.Start();
        _containerPort = ((IPEndPoint)probeListener.LocalEndpoint).Port;
        probeListener.Stop();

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
        while (DateTime.UtcNow < deadline && await CountReadyLogsAsync(_containerName) < 2)
        {
            await Task.Delay(500);
        }

        Check.True(await CountReadyLogsAsync(_containerName) >= 2, "disposable PostgreSQL is accepting TCP connections");

        _adminConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database=postgres;Username=ocr_test_admin;Password={password};Timeout=10;Pooling=false";
        _targetConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database={TargetDatabaseName};Username=ocr_test_admin;Password={password};Timeout=5;Pooling=false";
        _secrets.Add(_adminConnectionString);
        _secrets.Add(_targetConnectionString);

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
        Check.True(OcrStorageSettings.TryParseJson(configJson, out var settings, out var errors) && settings is not null, $"storage config parses ({string.Join("|", errors)})");
        Check.Equal(0, errors.Count, "storage config has no errors");
        _settings = settings!;

        var beforeMigration = new OcrStoreReadinessProbe(_settings).Check();
        Check.True(!beforeMigration.IsReady, "OCR store is not ready before migration");
        Check.Equal(StoreReadinessReason.SchemaIncomplete, beforeMigration.Reason, "unmigrated store reports schema-incomplete readiness");

        var migration = await OcrSchemaMigration.ApplyInitAsync(_settings);
        Check.Equal(33, migration.StatementCount, "OCR migration 001 statement count");
        Check.True(new OcrStoreReadinessProbe(_settings).IsReady(), "OCR store ready after migration");

        await using (var check = new NpgsqlConnection(_targetConnectionString))
        {
            await check.OpenAsync();
            var tables = int.Parse(await ScalarAsync(check, "SELECT count(*)::int FROM information_schema.tables WHERE table_schema = 'ocr'") ?? "-1", CultureInfo.InvariantCulture);
            Check.Equal(7, tables, "ocr schema tables exist after migration");
        }

        _connectionFactory = () => new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true));
        _store = new JobStore(
            _connectionFactory,
            TimeProvider.System,
            null,
            () => $"job:synthetic-{Interlocked.Increment(ref _jobSequence):D6}");
    }

    // ------------------------------------------------------------------------------------------------
    // Check: readiness reflects real store + executable tool + local loopback model endpoint
    // ------------------------------------------------------------------------------------------------
    private async Task ReadinessAsync()
    {
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        collector.SetModelLoadState(ModelLoadState.Loaded);
        var peakRss = Process.GetCurrentProcess().PeakWorkingSet64;
        Check.True(peakRss > 0, "measured process peak RSS is positive");
        collector.SetPeakResources(peakRss, null);

        var realStoreProbe = new OcrStoreReadinessProbe(_settings!);
        var storeProbe = new DelegateReadinessProbe(ReadinessDependency.Store, () => MapStoreReadiness(realStoreProbe.Check()));
        await using var modelStub = new LocalModelHttpStub();
        using var modelProbe = new ModelEndpointProbe(modelStub.Endpoint, TimeSpan.FromSeconds(2));
        var toolProbe = new ExecutableToolProbe(new[]
        {
            new ToolCommandSpec("dotnet", new[] { "--version" }, TimeSpan.FromSeconds(15)),
        });
        var evaluator = new DependencyReadinessEvaluator(new IDependencyReadinessProbe[] { storeProbe, toolProbe, modelProbe }, collector, log);

        var snapshot = evaluator.Evaluate();
        Check.True(snapshot.IsReady, "all three real dependencies ready");
        Check.Equal(ReadinessReason.Ready, snapshot.Reason, "overall readiness reason ready");
        Check.Equal(3, snapshot.Dependencies.Count, "readiness reports store, tool and model");
        Check.True(snapshot.Dependencies.All(entry => entry.IsReady && entry.Reason == ReadinessReason.Ready), "each dependency ready with reason ready");

        var allReadyMetrics = collector.Render();
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_ready 1\n", StringComparison.Ordinal), "ready gauge 1 when all dependencies ready");
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"store\"} 1\n", StringComparison.Ordinal), "store dependency gauge 1");
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"tool\"} 1\n", StringComparison.Ordinal), "tool dependency gauge 1");
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"model\"} 1\n", StringComparison.Ordinal), "model dependency gauge 1");
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_model_load_state{state=\"loaded\"} 1\n", StringComparison.Ordinal), "loaded model state gauge");
        Check.True(allReadyMetrics.Contains("goldsettle_ocr_peak_rss_bytes ", StringComparison.Ordinal), "measured peak RSS gauge present");
        Check.True(!allReadyMetrics.Contains("goldsettle_ocr_peak_vram_bytes", StringComparison.Ordinal), "no fabricated VRAM gauge without a measured value");
        CaptureMetrics(collector);
        CaptureLog(log);

        // Local model endpoint becomes unhealthy (real local HTTP 503): readiness guards model.
        modelStub.Healthy = false;
        var modelDown = evaluator.Evaluate();
        Check.True(!modelDown.IsReady, "readiness false when local model endpoint returns 503");
        Check.Equal(ReadinessReason.ModelUnavailable, modelDown.Reason, "blocking reason model-unavailable");
        var modelEntry = modelDown.Dependencies.Single(entry => entry.Dependency == ReadinessDependency.Model);
        Check.True(!modelEntry.IsReady && modelEntry.Reason == ReadinessReason.ModelUnavailable, "model dependency reflects unavailable reason");
        var modelDownMetrics = collector.Render();
        Check.True(modelDownMetrics.Contains("goldsettle_ocr_ready 0\n", StringComparison.Ordinal), "ready gauge 0 during model outage");
        Check.True(modelDownMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"model\"} 0\n", StringComparison.Ordinal), "model dependency gauge 0 during outage");
        Check.True(modelDownMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"store\"} 1\n", StringComparison.Ordinal), "store stays ready during model outage");
        CaptureMetrics(collector);

        modelStub.Healthy = true;
        var modelRecovered = evaluator.Evaluate();
        Check.True(modelRecovered.IsReady, "readiness recovers when local model endpoint returns 200 again");

        // Missing tool executable fails closed as tool-unavailable.
        var missingToolEvaluator = new DependencyReadinessEvaluator(
            new IDependencyReadinessProbe[]
            {
                storeProbe,
                new ExecutableToolProbe(new[]
                {
                    new ToolCommandSpec("gs-ocr15-missing-tool-" + Guid.NewGuid().ToString("N")[..8], Array.Empty<string>(), TimeSpan.FromSeconds(2)),
                }),
                modelProbe,
            },
            collector,
            log);
        var toolMissing = missingToolEvaluator.Evaluate();
        Check.True(!toolMissing.IsReady, "readiness false when required tool command is missing");
        Check.Equal(ReadinessReason.ToolUnavailable, toolMissing.Reason, "blocking reason tool-unavailable");
        var toolMissingMetrics = collector.Render();
        Check.True(toolMissingMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"tool\"} 0\n", StringComparison.Ordinal), "tool dependency gauge 0 when tool missing");
        Check.True(toolMissingMetrics.Contains("goldsettle_ocr_ready 0\n", StringComparison.Ordinal), "ready gauge 0 when tool missing");
        CaptureMetrics(collector);

        // Restoring the real tool probe returns readiness to true.
        var restored = evaluator.Evaluate();
        Check.True(restored.IsReady, "readiness true after restoring the real tool probe");

        // External/non-loopback model readiness endpoint is rejected before any network activity.
        Check.Throws<ArgumentException>(
            () => new ModelEndpointProbe(new Uri("http://198.51.100.1:8080/health"), TimeSpan.FromSeconds(1)),
            "non-loopback model readiness endpoint rejected");
        Check.Throws<ArgumentException>(
            () => new ExecutableToolProbe(new[] { new ToolCommandSpec(string.Empty, Array.Empty<string>(), TimeSpan.FromSeconds(1)) }),
            "empty tool command spec rejected");

        CheckLogContains(log, "\"event\":\"readiness_changed\"");
        CheckLogContains(log, "\"event\":\"dependency_unavailable\"");
        CheckLogContains(log, "\"reason\":\"model-unavailable\"");
        CaptureLog(log);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: tool crash, model unavailable and unexpected exception are isolated per job
    // ------------------------------------------------------------------------------------------------
    private async Task FailureIsolationAsync()
    {
        await ResetJobsAsync();
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400), RetryPolicy.MaxTransientRetries);

        JobProcessor raw = (job, cancellationToken) =>
        {
            var association = job.AssociationId ?? string.Empty;
            if (association.EndsWith(":tool-crash", StringComparison.Ordinal))
            {
                throw new ToolCrashException();
            }

            if (association.EndsWith(":model-unavailable", StringComparison.Ordinal))
            {
                throw new ModelUnavailableException();
            }

            if (association.EndsWith(":internal-marker", StringComparison.Ordinal))
            {
                // Synthetic secret in the exception message must never reach logs or metrics.
                throw new InvalidOperationException(ExceptionMarker);
            }

            return Task.FromResult(JobExecutionOutcome.Success);
        };

        var instrumented = new InstrumentedJobProcessor(raw, collector, retry, log);
        var worker = CreateWorker("worker-failure-isolation", instrumented.CreateDelegate(), maxConcurrency: 2, retries: retry, pollInterval: TimeSpan.FromMilliseconds(10));

        var toolJob = await EnqueueAsync("failure-tool", "tool-crash");
        var modelJob = await EnqueueAsync("failure-model", "model-unavailable");
        var internalJob = await EnqueueAsync("failure-internal", "internal-marker");
        var goodJob = await EnqueueAsync("failure-good", "good");

        using var stop = new CancellationTokenSource();
        var runTask = worker.RunAsync(stop.Token);
        try
        {
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 1, "good job succeeds despite concurrent bad jobs");
            await WaitUntilAsync(async () => await CountByStateAsync("failed") == 3, "all three bad jobs terminate as failed");
            Check.Equal(0L, await CountByStateAsync("queued") + await CountByStateAsync("running"), "queue is empty after isolation check");

            var toolFinal = await _store.GetAsync(toolJob.JobId);
            var modelFinal = await _store.GetAsync(modelJob.JobId);
            var internalFinal = await _store.GetAsync(internalJob.JobId);
            var goodFinal = await _store.GetAsync(goodJob.JobId);
            Check.True(toolFinal is not null && toolFinal.State == JobState.Failed && toolFinal.FailureClass == FailureClasses.ToolCrash, "tool crash persisted as tool-crash");
            Check.True(modelFinal is not null && modelFinal.State == JobState.Failed && modelFinal.FailureClass == FailureClasses.ModelUnavailable, "model unavailable persisted as model-unavailable");
            Check.True(internalFinal is not null && internalFinal.State == JobState.Failed && internalFinal.FailureClass == FailureClasses.Internal, "unexpected exception persisted as internal");
            Check.True(goodFinal is not null && goodFinal.State == JobState.Succeeded, "good job stayed succeeded");
            Check.Equal(3, toolFinal!.Attempts, "tool crash retried twice then terminal (3 attempts)");
            Check.Equal(3, modelFinal!.Attempts, "model unavailable retried twice then terminal (3 attempts)");
            Check.Equal(3, internalFinal!.Attempts, "internal failure retried twice then terminal (3 attempts)");
            Check.Equal(1, goodFinal!.Attempts, "good job completed on one attempt");
            var snapshot = collector.Snapshot();
            Check.Equal(1L, snapshot.JobOutcomes["succeeded"], "succeeded outcome count");
            Check.Equal(6L, snapshot.JobOutcomes["retried"], "retried outcome count (two retries per bad job)");
            Check.Equal(3L, snapshot.JobOutcomes["failed"], "terminal failed outcome count");
            Check.Equal(0L, snapshot.JobOutcomes["cancelled"], "no cancellations in this check");
            Check.Equal(0L, snapshot.JobOutcomes["backpressured"], "no backpressure in this check");
            Check.Equal(3L, snapshot.FailureClasses[FailureClasses.ToolCrash], "tool-crash failure class count");
            Check.Equal(3L, snapshot.FailureClasses[FailureClasses.ModelUnavailable], "model-unavailable failure class count");
            Check.Equal(3L, snapshot.FailureClasses[FailureClasses.Internal], "internal failure class count");
            Check.Equal(10L, snapshot.ReadDurationSeconds.TotalCount, "attempt read durations observed (10 attempts)");
            Check.Equal(10L, snapshot.QueueWaitSeconds.TotalCount, "attempt queue waits observed (10 attempts)");
            Check.True(snapshot.ReadDurationSeconds.P50Seconds is not null && snapshot.ReadDurationSeconds.P95Seconds is not null, "read duration p50/p95 present");
            Check.True(snapshot.ReadDurationSeconds.P95Seconds >= snapshot.ReadDurationSeconds.P50Seconds, "read duration p95 >= p50");
            Check.Equal(10L, snapshot.ReadDurationSeconds.QuantileN, "read duration quantile denominator");

            var metrics = collector.Render();
            Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"succeeded\"} 1\n", StringComparison.Ordinal), "succeeded metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"retried\"} 6\n", StringComparison.Ordinal), "retried metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"failed\"} 3\n", StringComparison.Ordinal), "failed metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_job_failure_classes_total{failure_class=\"tool-crash\"} 3\n", StringComparison.Ordinal), "tool-crash metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_job_failure_classes_total{failure_class=\"model-unavailable\"} 3\n", StringComparison.Ordinal), "model-unavailable metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_read_duration_seconds{quantile=\"0.5\"} ", StringComparison.Ordinal), "p50 metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_read_duration_seconds{quantile=\"0.95\"} ", StringComparison.Ordinal), "p95 metric rendered");
            Check.True(metrics.Contains("goldsettle_ocr_read_duration_seconds_quantile_n 10\n", StringComparison.Ordinal), "p95 denominator metric rendered");
            Check.NoLeak(metrics, "failure metrics", SyntheticMarker, ExceptionMarker, _targetConnectionString, _adminConnectionString);
            CheckLogContains(log, "\"event\":\"job_retried\"");
            CheckLogContains(log, "\"failureClass\":\"tool-crash\"");
            CheckLogContains(log, "\"failureClass\":\"model-unavailable\"");
            CheckLogContains(log, "\"failureClass\":\"internal\"");
            var logText = log.Render();
            Check.NoLeak(logText, "failure safe log", SyntheticMarker, ExceptionMarker, _targetConnectionString);
            CaptureMetrics(collector);
            CaptureLog(log);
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
                throw new CheckFailure("failure-isolation worker did not stop promptly");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: one blocked/stuck job cannot block another job in the real worker
    // ------------------------------------------------------------------------------------------------
    private async Task BlockedJobIsolationAsync()
    {
        await ResetJobsAsync();
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(100), RetryPolicy.MaxTransientRetries);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        JobProcessor raw = async (job, cancellationToken) =>
        {
            if ((job.AssociationId ?? string.Empty).EndsWith(":stuck", StringComparison.Ordinal))
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return JobExecutionOutcome.Success;
            }

            return JobExecutionOutcome.Success;
        };

        var instrumented = new InstrumentedJobProcessor(raw, collector, retry, log);
        var stuckJob = await EnqueueAsync("blocked-stuck", "stuck");
        var goodJob = await EnqueueAsync("blocked-good", "good");
        var worker = CreateWorker("worker-blocked-isolation", instrumented.CreateDelegate(), maxConcurrency: 2, retries: retry, pollInterval: TimeSpan.FromMilliseconds(10));
        using var stop = new CancellationTokenSource();
        var run = worker.RunAsync(stop.Token);
        try
        {
            await WaitUntilAsync(async () =>
            {
                var stuck = await _store.GetAsync(stuckJob.JobId);
                var good = await _store.GetAsync(goodJob.JobId);
                return stuck is not null && stuck.State == JobState.Running && good is not null && good.State == JobState.Succeeded;
            }, "good job succeeds while stuck job is still running in the real worker");
            var stuckWhileGoodDone = await _store.GetAsync(stuckJob.JobId);
            Check.True(stuckWhileGoodDone is not null && stuckWhileGoodDone.State == JobState.Running, "stuck job is still in flight after the other job completes");
            Check.True(stuckWhileGoodDone!.FinishedAt is null, "stuck job has no terminal timestamp yet");

            gate.TrySetResult(true);
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "stuck job completes after its isolation gate is released");
            Check.Equal(0L, await CountByStateAsync("queued") + await CountByStateAsync("running"), "queue empty after blocked isolation check");
            Check.Equal(2L, collector.Snapshot().JobOutcomes["succeeded"], "both jobs counted succeeded independently");
            Check.Equal(0L, collector.Snapshot().JobOutcomes["failed"], "blocked job did not fail other work");
            Check.NoLeak(collector.Render(), "blocked isolation metrics", SyntheticMarker, ExceptionMarker);
            CaptureMetrics(collector);
            CaptureLog(log);
        }
        finally
        {
            gate.TrySetResult(true);
            stop.Cancel();
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (TimeoutException)
            {
                throw new CheckFailure("blocked-isolation worker did not stop promptly");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: shutdown cancellation isolates a stuck job; restart recovers both jobs
    // ------------------------------------------------------------------------------------------------
    private async Task CancellationAndRestartAsync()
    {
        await ResetJobsAsync();
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(100), RetryPolicy.MaxTransientRetries);

        JobProcessor raw = async (job, cancellationToken) =>
        {
            if ((job.AssociationId ?? string.Empty).EndsWith(":cancel-slow", StringComparison.Ordinal) && job.Attempts == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }

            return JobExecutionOutcome.Success;
        };

        var instrumented = new InstrumentedJobProcessor(raw, collector, retry, log);
        var slowJob = await EnqueueAsync("cancel-slow", "cancel-slow");
        var goodJob = await EnqueueAsync("cancel-good", "good-during-cancel");
        var worker1 = CreateWorker("worker-cancel-1", instrumented.CreateDelegate(), maxConcurrency: 2, retries: retry, pollInterval: TimeSpan.FromMilliseconds(10));

        using (var stop1 = new CancellationTokenSource())
        {
            var run1 = worker1.RunAsync(stop1.Token);
            try
            {
                await WaitUntilAsync(async () =>
                {
                    var slow = await _store.GetAsync(slowJob.JobId);
                    var good = await _store.GetAsync(goodJob.JobId);
                    return slow is not null && slow.State == JobState.Running && good is not null && good.State == JobState.Succeeded;
                }, "slow job running while good job completes in parallel");
                Check.Equal(1L, await CountByStateAsync("succeeded"), "good job completed while slow job remained in flight");

                stop1.Cancel();
                await run1.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally
            {
                if (!run1.IsCompleted)
                {
                    stop1.Cancel();
                    try
                    {
                        await run1.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        var slowAfterCancel = await _store.GetAsync(slowJob.JobId);
        Check.True(slowAfterCancel is not null && slowAfterCancel.State == JobState.Running, "shutdown cancellation leaves the interrupted job running for lease-expiry recovery");
        Check.True(slowAfterCancel!.FinishedAt is null, "cancelled job has no terminal timestamp or partial terminal state");
        var afterCancel = collector.Snapshot();
        Check.Equal(1L, afterCancel.JobOutcomes["succeeded"], "good job counted succeeded before cancellation");
        Check.Equal(1L, afterCancel.JobOutcomes["cancelled"], "shutdown cancellation counted as cancelled outcome");
        Check.Equal(0L, afterCancel.JobOutcomes["failed"], "shutdown cancellation is not a terminal failure");
        CheckLogContains(log, "\"event\":\"job_cancelled\"");

        var worker2 = CreateWorker("worker-cancel-2", instrumented.CreateDelegate(), maxConcurrency: 2, retries: retry, pollInterval: TimeSpan.FromMilliseconds(10));
        using var stop2 = new CancellationTokenSource();
        var run2 = worker2.RunAsync(stop2.Token);
        try
        {
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "restart recovers and completes both jobs");
            var slowFinal = await _store.GetAsync(slowJob.JobId);
            var goodFinal = await _store.GetAsync(goodJob.JobId);
            Check.True(slowFinal is not null && slowFinal.State == JobState.Succeeded && slowFinal.Attempts == 2, "slow job recovered on attempt 2");
            Check.True(goodFinal is not null && goodFinal.State == JobState.Succeeded && goodFinal.Attempts == 1, "good job not retried after restart");
            Check.Equal(0L, await CountByStateAsync("queued") + await CountByStateAsync("running"), "queue empty after restart recovery");

            var finalSnapshot = collector.Snapshot();
            Check.Equal(2L, finalSnapshot.JobOutcomes["succeeded"], "succeeded total after recovery");
            Check.Equal(1L, finalSnapshot.JobOutcomes["cancelled"], "cancelled total after recovery");
            Check.Equal(0L, finalSnapshot.JobOutcomes["failed"], "no terminal failure from shutdown cancellation");
            var metrics = collector.Render();
            Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"cancelled\"} 1\n", StringComparison.Ordinal), "cancelled metric rendered");
            Check.NoLeak(metrics, "cancellation metrics", SyntheticMarker, ExceptionMarker);
            CaptureMetrics(collector);
            CaptureLog(log);
        }
        finally
        {
            stop2.Cancel();
            try
            {
                await run2.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (TimeoutException)
            {
                throw new CheckFailure("restart worker did not stop promptly");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: bounded queue backpressure preserves the rejected original and records the outcome
    // ------------------------------------------------------------------------------------------------
    private async Task BackpressureAsync()
    {
        await ResetJobsAsync();
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(100), RetryPolicy.MaxTransientRetries);
        Func<long, bool> canAccept = depth => depth >= 0 && depth < 2;
        JobProcessor raw = (_, _) => Task.FromResult(JobExecutionOutcome.Success);
        var instrumented = new InstrumentedJobProcessor(raw, collector, retry, log);
        var worker = CreateWorker("worker-backpressure", instrumented.CreateDelegate(), maxConcurrency: 2, canAccept: canAccept, retries: retry, pollInterval: TimeSpan.FromMilliseconds(10));

        var first = await worker.EnqueueWithBackpressureAsync(Request("bp-1", "backpressure"));
        var second = await worker.EnqueueWithBackpressureAsync(Request("bp-2", "backpressure"));
        Check.True(first.IsCreated && second.IsCreated, "first two requests admitted below queue cap");
        var rejected = Request("bp-3", "backpressure");
        var snapshotRequest = rejected;
        var third = await worker.EnqueueWithBackpressureAsync(rejected);
        if (third.IsBackpressured)
        {
            collector.RecordBackpressure();
            log.Record(SafeEventKind.BackpressureRejected, count: 1);
        }

        Check.True(third.IsBackpressured && third.Job is null && !third.IsCreated, "third request rejected by backpressure");
        Check.True(ReferenceEquals(rejected, snapshotRequest), "rejected request object is not mutated");
        Check.Equal("bp-3", rejected.IdempotencyKey[^4..], "rejected original idempotency key preserved");
        Check.Equal(0L, await CountJobsWithKeyAsync(rejected.IdempotencyKey), "backpressured request wrote no job row");
        Check.Equal(2L, await CountJobsAsync(), "exactly two rows persisted for admitted requests");

        var depth = await worker.GetQueueDepthAsync();
        collector.SetQueueDepth(depth);
        Check.Equal(2L, depth, "real pending queue depth at cap");
        var snapshot = collector.Snapshot();
        Check.Equal(1L, snapshot.JobOutcomes["backpressured"], "backpressured outcome metric");
        Check.Equal(2L, snapshot.QueueDepth, "queue depth gauge");
        Check.Equal(2L, snapshot.QueueDepthPeak, "queue depth peak gauge");
        var metrics = collector.Render();
        Check.True(metrics.Contains("goldsettle_ocr_queue_depth 2\n", StringComparison.Ordinal), "queue depth metric rendered");
        Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"backpressured\"} 1\n", StringComparison.Ordinal), "backpressure outcome metric rendered");
        CheckLogContains(log, "\"event\":\"backpressure_rejected\"");
        CaptureMetrics(collector);
        CaptureLog(log);

        using var stop = new CancellationTokenSource();
        var run = worker.RunAsync(stop.Token);
        try
        {
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "admitted jobs drain after backpressure");
            Check.Equal(0L, await worker.GetQueueDepthAsync(), "queue depth returns to zero after drain");
            Check.Equal(2L, collector.Snapshot().JobOutcomes["succeeded"], "drained jobs counted succeeded");
        }
        finally
        {
            stop.Cancel();
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (TimeoutException)
            {
                throw new CheckFailure("backpressure worker did not stop promptly");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: real cold/warm concurrent burst produces an aggregate report and metrics
    // ------------------------------------------------------------------------------------------------
    private async Task ColdWarmBurstAsync()
    {
        await ResetJobsAsync();
        var processor = new ColdWarmSyntheticProcessor(_coldStartDelay, _warmDelay);
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(100), RetryPolicy.MaxTransientRetries);

        async Task<BurstReport> RunPhaseAsync(BurstPhase phase)
        {
            await ResetJobsAsync();
            var collector = new OcrMetricsCollector();
            var log = new SafeOperationalLog();
            var instrumented = new InstrumentedJobProcessor(
                (job, cancellationToken) => processor.ProcessAsync(job, cancellationToken),
                collector,
                retry,
                log,
                CreateBurstReadingObservation);
            var worker = CreateWorker(
                $"worker-burst-{phase.ToString().ToLowerInvariant()}",
                instrumented.CreateDelegate(),
                maxConcurrency: 8,
                retries: retry,
                pollInterval: TimeSpan.FromMilliseconds(10));
            using var stop = new CancellationTokenSource();
            var runTask = worker.RunAsync(stop.Token);
            try
            {
                var phaseName = phase == BurstPhase.Cold ? "cold" : "warm";
                var harness = new ConcurrentBurstHarness(collector);
                var report = await harness.RunAsync(
                    new BurstPlan(phase, 20, TimeSpan.FromMilliseconds(25), TimeSpan.FromSeconds(30)),
                    async (index, cancellationToken) =>
                    {
                        var request = Request($"burst-{phaseName}-{index:D3}", $"burst:{phaseName}:{index}");
                        var result = await _store.EnqueueAsync(request, cancellationToken);
                        return result.Status switch
                        {
                            EnqueueStatus.Created => BurstSubmitDisposition.Created,
                            EnqueueStatus.Duplicate => BurstSubmitDisposition.Duplicate,
                            EnqueueStatus.Conflict => BurstSubmitDisposition.Conflict,
                            _ => BurstSubmitDisposition.Failed,
                        };
                    },
                    SampleQueueAsync,
                    CountTerminalAsync,
                    CancellationToken.None);

                Check.Equal(20L, report.Admitted, $"{phaseName} burst admitted all jobs");
                Check.Equal(0L, report.Backpressured, $"{phaseName} burst had no backpressure at bounded depth 500");
                Check.Equal(0L, report.SubmissionFailed, $"{phaseName} burst had no submission failures");
                Check.Equal(20L, report.Succeeded, $"{phaseName} burst all jobs succeeded");
                Check.Equal(0L, report.Failed, $"{phaseName} burst had no failed jobs");
                Check.Equal(0L, report.Retried, $"{phaseName} burst had no retries");
                Check.Equal(20L, report.ReadingsTotal, $"{phaseName} burst emitted 20 reading observation samples");
                Check.Equal(4L, report.SecondPassTotal, $"{phaseName} burst second-pass total");
                Check.Equal(5L, report.ReviewRequiredTotal, $"{phaseName} burst review-required total");
                Check.Equal(0L, report.AutoApprovalEligibleTotal, $"{phaseName} burst eligible total is zero (synthetic safety)");
                Check.True(Math.Abs(report.SecondPassRate - 0.2d) < 0.000001d, $"{phaseName} second-pass rate is 4/20");
                Check.True(Math.Abs(report.ReviewRate - 0.25d) < 0.000001d, $"{phaseName} review rate is 5/20");
                Check.True(Math.Abs(report.AutoApprovalEligibleRate) < 0.000001d, $"{phaseName} auto-approval-eligible rate is zero");
                Check.Equal(20L, report.ReadDurationP95N, $"{phaseName} read duration p95 denominator");
                Check.Equal(20L, report.QueueWaitP95N, $"{phaseName} queue wait p95 denominator");
                Check.True(report.ReadDurationP50Ms is not null && report.ReadDurationP95Ms is not null && report.ReadDurationMaxMs is not null, $"{phaseName} read duration p50/p95/max present");
                Check.True(report.ReadDurationP95Ms >= report.ReadDurationP50Ms, $"{phaseName} read duration p95 >= p50");
                Check.True(report.ReadDurationMaxMs >= report.ReadDurationP95Ms, $"{phaseName} read duration max >= p95");
                Check.True(report.QueueWaitP50Ms is not null && report.QueueWaitP95Ms is not null, $"{phaseName} queue wait p50/p95 present");
                Check.True(report.QueueWaitP95Ms >= report.QueueWaitP50Ms, $"{phaseName} queue wait p95 >= p50");
                Check.True(report.JobAgeP95Ms is not null && report.JobAgeP95N >= 1, $"{phaseName} job age sampled while pending");
                Check.True(report.QueueDepthPeak >= 1, $"{phaseName} recorded pending queue depth peak");
                Check.True(report.FirstCompletionMs is not null, $"{phaseName} first completion timing present");
                Check.True(report.ThroughputJobsPerSecond > 0d, $"{phaseName} measured throughput positive");
                Check.Equal(4L, report.ReadingOutcomes["review"], $"{phaseName} review reading outcome count");
                Check.Equal(4L, report.ReadingOutcomes["unavailable"], $"{phaseName} unavailable reading outcome count");
                Check.Equal(3L, report.ReadingOutcomes["unsupported"], $"{phaseName} unsupported reading outcome count");
                Check.Equal(3L, report.ReadingOutcomes["timeout"], $"{phaseName} timeout reading outcome count");
                Check.Equal(3L, report.ReadingOutcomes["unreadable"], $"{phaseName} unreadable reading outcome count");
                Check.Equal(3L, report.ReadingOutcomes["disabled"], $"{phaseName} disabled reading outcome count");
                Check.Equal(2L, report.UnavailableComponents["model"], $"{phaseName} unavailable component sample count");

                var metrics = collector.Render();
                Check.True(metrics.Contains("goldsettle_ocr_job_outcomes_total{outcome=\"succeeded\"} 20\n", StringComparison.Ordinal), $"{phaseName} succeeded outcome metric");
                Check.True(metrics.Contains("goldsettle_ocr_second_pass_rate 0.2\n", StringComparison.Ordinal), $"{phaseName} second-pass rate metric");
                Check.True(metrics.Contains("goldsettle_ocr_review_rate 0.25\n", StringComparison.Ordinal), $"{phaseName} review rate metric");
                Check.True(metrics.Contains("goldsettle_ocr_auto_approval_eligible_rate 0\n", StringComparison.Ordinal), $"{phaseName} auto-approval-eligible rate metric");
                Check.True(metrics.Contains("goldsettle_ocr_read_duration_seconds_quantile_n 20\n", StringComparison.Ordinal), $"{phaseName} p95 denominator metric");
                Check.True(metrics.Contains("goldsettle_ocr_unavailable_component_total{component=\"model\"} 2\n", StringComparison.Ordinal), $"{phaseName} unavailable component metric");
                Check.True(metrics.Contains("goldsettle_ocr_reading_outcomes_total{outcome=\"review\"} 4\n", StringComparison.Ordinal), $"{phaseName} outcome metric review");
                Check.True(metrics.Contains("goldsettle_ocr_job_failure_classes_total{failure_class=\"tool-crash\"} 0\n", StringComparison.Ordinal), $"{phaseName} failure classes remain zero");

                var json = report.ToJson();
                var reportPath = Path.Combine(_tempDir, $"burst-{phaseName}.json");
                report.WriteJsonFile(reportPath);
                Check.True(File.Exists(reportPath) && new FileInfo(reportPath).Length > 0, $"{phaseName} burst report file produced");
                Check.True(json.Contains("\"phase\": \"" + phaseName + "\"", StringComparison.Ordinal), $"{phaseName} report carries phase");
                Check.True(json.Contains("\"readDurationP95N\": 20", StringComparison.Ordinal), $"{phaseName} report carries p95 denominator");
                Check.NoLeak(json, $"{phaseName} burst report", SyntheticMarker, ExceptionMarker, _targetConnectionString, _adminConnectionString);
                _burstReportJson = json;
                CaptureMetrics(collector);
                CaptureLog(log);
                Console.WriteLine($"OCR_BURST_REPORT_{phaseName.ToUpperInvariant()}: {report.ToJson(indented: false)}");
                return report;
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
                    throw new CheckFailure($"{phase} burst worker did not stop promptly");
                }
            }
        }

        var cold = await RunPhaseAsync(BurstPhase.Cold);
        Check.Equal(1, processor.ColdStartExecutions, "cold start executed exactly once in the cold burst");
        Check.True(cold.ReadDurationMaxMs >= _coldStartDelay.TotalMilliseconds * 0.5d, "cold burst max read duration reflects the cold model startup boundary");
        Check.True(cold.FirstCompletionMs >= _coldStartDelay.TotalMilliseconds * 0.5d, "cold first completion reflects the cold model startup boundary");
        var warm = await RunPhaseAsync(BurstPhase.Warm);
        Check.Equal(1, processor.ColdStartExecutions, "warm burst reuses the warmed processor without another cold start");
        Check.True(warm.ReadDurationP95Ms <= 1500d, "warm burst p95 completes without the cold startup delay");
        Check.True(warm.ReadDurationMaxMs <= 1500d, "warm burst max read duration completes without the cold startup delay");
        Check.True(warm.FirstCompletionMs is not null && cold.FirstCompletionMs is not null, "cold and warm first completion timings recorded");
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------
    // Check: real PostgreSQL store outage — readiness fails closed, worker survives, recovery resumes
    // ------------------------------------------------------------------------------------------------
    private async Task StoreOutageAsync()
    {
        await ResetJobsAsync();
        var collector = new OcrMetricsCollector();
        var log = new SafeOperationalLog();
        var retry = new RetryPolicy(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(100), RetryPolicy.MaxTransientRetries);
        JobProcessor raw = (_, _) => Task.FromResult(JobExecutionOutcome.Success);
        var instrumented = new InstrumentedJobProcessor(raw, collector, retry, log);
        var worker = CreateWorker("worker-store-outage", instrumented.CreateDelegate(), maxConcurrency: 2, retries: retry, pollInterval: TimeSpan.FromMilliseconds(25));

        var stopResult = await RunProcessAsync("docker", new[] { "stop", _containerName }, _tempDir, 90);
        Check.Equal(0, stopResult.ExitCode, "disposable PostgreSQL stop exit code");

        var realStoreProbe = new OcrStoreReadinessProbe(_settings!);
        var storeCheck = realStoreProbe.Check();
        Check.True(!storeCheck.IsReady, "store readiness false during real PostgreSQL outage");
        Check.Equal(StoreReadinessReason.StoreUnavailable, storeCheck.Reason, "store outage reason is unavailable");

        await using var modelStub = new LocalModelHttpStub();
        using var modelProbe = new ModelEndpointProbe(modelStub.Endpoint, TimeSpan.FromSeconds(2));
        var toolProbe = new ExecutableToolProbe(new[]
        {
            new ToolCommandSpec("dotnet", new[] { "--version" }, TimeSpan.FromSeconds(15)),
        });
        var evaluator = new DependencyReadinessEvaluator(
            new IDependencyReadinessProbe[]
            {
                new DelegateReadinessProbe(ReadinessDependency.Store, () => MapStoreReadiness(realStoreProbe.Check())),
                toolProbe,
                modelProbe,
            },
            collector,
            log);
        var outageSnapshot = evaluator.Evaluate();
        Check.True(!outageSnapshot.IsReady, "composite readiness false during store outage");
        Check.Equal(ReadinessReason.StoreUnavailable, outageSnapshot.Reason, "composite blocking reason store-unavailable");
        var outageMetrics = collector.Render();
        Check.True(outageMetrics.Contains("goldsettle_ocr_ready 0\n", StringComparison.Ordinal), "ready gauge 0 during store outage");
        Check.True(outageMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"store\"} 0\n", StringComparison.Ordinal), "store dependency gauge 0 during outage");
        Check.True(outageMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"tool\"} 1\n", StringComparison.Ordinal), "tool stays ready during store outage");
        Check.True(outageMetrics.Contains("goldsettle_ocr_dependency_ready{dependency=\"model\"} 1\n", StringComparison.Ordinal), "model stays ready during store outage");
        CaptureMetrics(collector);

        // Worker starts and polls while the store is down; store errors must not crash the loop.
        using var stop = new CancellationTokenSource();
        var runTask = worker.RunAsync(stop.Token);
        try
        {
            await WaitUntilAsync(() => Task.FromResult(worker.IsRunning), "worker enters running state while store is down");
            await Task.Delay(1800);
            Check.True(worker.IsRunning, "worker survives repeated store connection failures without terminating");
            Check.Equal(0L, await CountByStateAsyncSafeAsync("succeeded"), "no job can be processed while store is down");

            var startResult = await RunProcessAsync("docker", new[] { "start", _containerName }, _tempDir, 90);
            Check.Equal(0, startResult.ExitCode, "disposable PostgreSQL start exit code");
            await WaitForStoreReadyAsync(realStoreProbe, TimeSpan.FromSeconds(180));
            Check.True(worker.IsRunning, "worker remains running through store recovery");

            var recoveredSnapshot = evaluator.Evaluate();
            Check.True(recoveredSnapshot.IsReady, "composite readiness recovers after PostgreSQL restart");
            Check.True(collector.Render().Contains("goldsettle_ocr_ready 1\n", StringComparison.Ordinal), "ready gauge 1 after recovery");

            var first = await EnqueueAsync("outage-good-1", "good-after-outage-1");
            var second = await EnqueueAsync("outage-good-2", "good-after-outage-2");
            await WaitUntilAsync(async () => await CountByStateAsync("succeeded") == 2, "worker resumes and processes queued jobs after store recovery", 30000);
            var firstFinal = await _store.GetAsync(first.JobId);
            var secondFinal = await _store.GetAsync(second.JobId);
            Check.True(firstFinal is not null && firstFinal.State == JobState.Succeeded, "first post-outage job succeeded");
            Check.True(secondFinal is not null && secondFinal.State == JobState.Succeeded, "second post-outage job succeeded");
            Check.Equal(2L, collector.Snapshot().JobOutcomes["succeeded"], "post-outage jobs counted succeeded");
            Check.Equal(0L, collector.Snapshot().JobOutcomes["failed"], "store outage itself did not become a job failure");
            CheckLogContains(log, "\"reason\":\"store-unavailable\"");
            var finalMetrics = collector.Render();
            Check.NoLeak(finalMetrics, "store outage metrics", SyntheticMarker, _targetConnectionString, _adminConnectionString);
            CaptureMetrics(collector);
            CaptureLog(log);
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
                throw new CheckFailure("store-outage worker did not stop promptly");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Check: no private material in outputs, metrics, logs or the burst report
    // ------------------------------------------------------------------------------------------------
    private async Task NoPrivateMaterialAsync()
    {
        var allText = string.Join("\n", _capturedSurfaces) + "\n" + string.Join("\n", _output) + "\n" + (_burstReportJson ?? string.Empty);
        Check.NoLeak(allText, "captured surfaces", _secrets.ToArray());
        foreach (var forbidden in new[] { "job:", "idem-", "assoc:", "sha256:", "postgresql://", "Password=", "Host=" })
        {
            Check.NoLeak(string.Join("\n", _capturedSurfaces), "metrics/log/report surfaces", forbidden);
        }

        Check.True(_capturedLogLines.Count > 0, "operational log events were captured");
        var allowedKeys = new HashSet<string>(StringComparer.Ordinal) { "event", "failureClass", "dependency", "reason", "count", "durationMs" };
        var allowedEvents = new HashSet<string>(StringComparer.Ordinal)
        {
            "job_failed", "job_retried", "job_cancelled", "backpressure_rejected", "readiness_changed", "dependency_unavailable",
        };
        var allowedFailureClasses = new HashSet<string>(FailureClasses.All, StringComparer.Ordinal);
        var allowedDependencies = new HashSet<string>(StringComparer.Ordinal) { "store", "tool", "model" };
        var allowedReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            "ready", "store-unavailable", "store-schema-incomplete", "tool-unavailable", "model-unavailable", "unknown",
        };

        foreach (var line in _capturedLogLines)
        {
            using var document = JsonDocument.Parse(line);
            Check.Equal(JsonValueKind.Object, document.RootElement.ValueKind, "safe log line is a JSON object");
            foreach (var property in document.RootElement.EnumerateObject())
            {
                Check.True(allowedKeys.Contains(property.Name), "safe log key is in the fixed allow-list");
                switch (property.Name)
                {
                    case "event":
                        Check.True(allowedEvents.Contains(property.Value.GetString() ?? string.Empty), "safe log event is in the fixed allow-list");
                        break;
                    case "failureClass":
                        Check.True(allowedFailureClasses.Contains(property.Value.GetString() ?? string.Empty), "safe log failure class is in the contract allow-list");
                        break;
                    case "dependency":
                        Check.True(allowedDependencies.Contains(property.Value.GetString() ?? string.Empty), "safe log dependency is fixed");
                        break;
                    case "reason":
                        Check.True(allowedReasons.Contains(property.Value.GetString() ?? string.Empty), "safe log reason is fixed");
                        break;
                }
            }
        }

        Check.True(_burstReportJson is not null, "burst report was produced and captured");
        Check.NoLeak(_burstReportJson!, "burst report", _secrets.ToArray());

        await using var target = new NpgsqlConnection(_targetConnectionString);
        await target.OpenAsync();
        var finalFingerprint = await ReadGoldsettleFingerprintAsync(target);
        Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", finalFingerprint), "goldsettle sentinel schema/data untouched");
    }

    // ------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------

    private async Task<OcrJob> EnqueueAsync(string label, string role)
    {
        var result = await _store.EnqueueAsync(Request(label, role));
        Check.True(result.IsCreated && result.Job is not null, $"synthetic job '{label}' created");
        return result.Job!;
    }

    private EnqueueRequest Request(string label, string role)
    {
        var idempotencyKey = $"idem-{SyntheticMarker}-{label}";
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
        return new EnqueueRequest(
            idempotencyKey,
            100_000 + Interlocked.Increment(ref _jobSequence),
            digest,
            1,
            "image/png",
            128,
            $"assoc:{SyntheticMarker}:{role}",
            "ocr-config-synthetic-v1",
            "receipt-v2");
    }

    private OcrWorker CreateWorker(
        string workerId,
        JobProcessor processor,
        int maxConcurrency,
        Func<long, bool>? canAccept = null,
        RetryPolicy? retries = null,
        TimeSpan? pollInterval = null)
    {
        var limits = _settings!.Limits;
        return new OcrWorker(
            _store,
            _connectionFactory,
            new OcrWorkerOptions
            {
                WorkerId = workerId,
                MaxConcurrency = maxConcurrency,
                JobTimeout = limits.JobTimeout,
                LeaseDuration = TimeSpan.FromSeconds(10),
                HeartbeatInterval = TimeSpan.FromSeconds(3),
                PollInterval = pollInterval ?? TimeSpan.FromMilliseconds(20),
                CanAcceptQueueDepth = canAccept ?? limits.CanAcceptQueueDepth,
                RetryPolicy = retries ?? RetryPolicy.Default,
            },
            processor,
            TimeProvider.System);
    }

    private async Task ResetJobsAsync()
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true));
        await connection.OpenAsync();
        await ExecuteAsync(connection, "DELETE FROM ocr.\"Jobs\"");
    }

    private async Task<long> CountJobsAsync()
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: false));
        await connection.OpenAsync();
        return Convert.ToInt64(await ScalarAsync(connection, "SELECT count(*)::bigint FROM ocr.\"Jobs\""), CultureInfo.InvariantCulture);
    }

    private async Task<long> CountJobsWithKeyAsync(string idempotencyKey)
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: false));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE idempotency_key = @key";
        command.Parameters.AddWithValue("key", idempotencyKey);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private async Task<long> CountByStateAsync(string state)
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE state = @state";
        command.Parameters.AddWithValue("state", state);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private async Task<long> CountByStateAsyncSafeAsync(string state)
    {
        try
        {
            return await CountByStateAsync(state);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private async Task<BurstQueueSample> SampleQueueAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true));
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT count(*)::bigint,
                   CASE WHEN count(*) = 0 THEN NULL
                        ELSE EXTRACT(EPOCH FROM (clock_timestamp() - min(created_at)))::double precision END
            FROM ocr."Jobs"
            WHERE state IN ('queued', 'running')
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var depth = reader.GetInt64(0);
        TimeSpan? age = reader.IsDBNull(1) ? null : TimeSpan.FromSeconds(Math.Max(0d, reader.GetDouble(1)));
        return new BurstQueueSample(depth, age);
    }

    private async Task<long> CountTerminalAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(OcrStoreConnection.BuildConnectionString(_settings!.Store, pooling: true));
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE state IN ('succeeded', 'failed')";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private async Task WaitForStoreReadyAsync(OcrStoreReadinessProbe probe, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (probe.Check().IsReady)
            {
                return;
            }

            await Task.Delay(500);
        }

        var check = probe.Check();
        throw new CheckFailure($"store did not become ready after restart (reason {check.Reason})");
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

    private static ReadinessProbeResult MapStoreReadiness(StoreReadiness readiness) => readiness.Reason switch
    {
        StoreReadinessReason.Ready => ReadinessProbeResult.Ready,
        StoreReadinessReason.SchemaIncomplete => ReadinessProbeResult.NotReady(ReadinessReason.StoreSchemaIncomplete),
        _ => ReadinessProbeResult.NotReady(ReadinessReason.StoreUnavailable),
    };

    private ReadingObservation? CreateBurstReadingObservation(OcrJob job, JobExecutionOutcome outcome)
    {
        if (!outcome.Succeeded)
        {
            return null;
        }

        var association = job.AssociationId ?? string.Empty;
        var lastColon = association.LastIndexOf(':');
        var index = lastColon >= 0 && int.TryParse(association[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
        var readingOutcome = (ReadingOutcome)(index % 6);
        var secondPass = index % 5 == 0;
        var reviewRequired = index % 4 == 0;
        var unavailable = index % 10 == 0
            ? new[] { UnavailableComponent.Model }
            : Array.Empty<UnavailableComponent>();
        return new ReadingObservation(
            readingOutcome,
            secondPass,
            reviewRequired,
            AutoApprovalEligible: false,
            FailureClass: null,
            Unavailable: unavailable);
    }

    private void CaptureMetrics(OcrMetricsCollector collector)
    {
        _capturedSurfaces.Add(collector.Render());
    }

    private void CaptureLog(SafeOperationalLog log)
    {
        _capturedSurfaces.Add(log.Render());
        _capturedLogLines.AddRange(log.Snapshot());
    }

    private void CheckLogContains(SafeOperationalLog log, string fragment)
    {
        var rendered = log.Render();
        Check.True(rendered.Contains(fragment, StringComparison.Ordinal), $"safe log contains {fragment}");
    }

    private string BuildStorageConfigJson(string connectionString)
    {
        var escaped = connectionString.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $$"""
            {
              "store": {
                "connectionString": "{{escaped}}",
                "connectTimeoutSeconds": 1,
                "commandTimeoutSeconds": 5
              },
              "limits": {
                "maxQueueDepth": 500,
                "jobTimeoutSeconds": 10,
                "maxPages": 8,
                "maxImageDimensionPx": 2400,
                "maxInputBytes": 1048576,
                "maxArtifactBytes": 16777216
              }
            }
            """;
    }

    private async Task CleanupAsync()
    {
        if (_containerName.Length > 0)
        {
            if (_containerStarted && !_containerRemoved)
            {
                // A stopped container cannot accept the DROP DATABASE cleanup; attempt a bounded start, then remove it.
                _ = await RunProcessAsync("docker", new[] { "start", _containerName }, _tempDir, 90);
                if (_databaseCreated && !_databaseDropped)
                {
                    try
                    {
                        await using var admin = new NpgsqlConnection(_adminConnectionString);
                        await admin.OpenAsync();
                        await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
                        _databaseDropped = true;
                    }
                    catch (Exception)
                    {
                        // Container removal below removes the disposable data directory regardless.
                    }
                }

                var remove = await RunProcessAsync("docker", new[] { "rm", "-f", _containerName }, _tempDir, 90);
                Check.Equal(0, remove.ExitCode, "disposable PostgreSQL remove exit code");
                _containerRemoved = true;
                var inspect = await RunProcessAsync("docker", new[] { "inspect", _containerName }, _tempDir, 30);
                Check.True(inspect.ExitCode != 0, "disposable PostgreSQL container removed");
            }
        }
    }

    private async Task<int> CountReadyLogsAsync(string containerName)
    {
        if (!_containerStarted)
        {
            return 0;
        }

        var logs = await RunProcessAsync("docker", new[] { "logs", containerName }, _tempDir, 30);
        return Regex.Matches(logs.Output, "database system is ready to accept connections").Count;
    }

    private static async Task<string?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadGoldsettleFingerprintAsync(NpgsqlConnection connection)
    {
        var fingerprint = new List<string>();
        await using (var tables = connection.CreateCommand())
        {
            tables.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'goldsettle' ORDER BY table_name";
            await using var reader = await tables.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                fingerprint.Add("table:" + reader.GetString(0));
            }
        }

        await using (var rows = connection.CreateCommand())
        {
            rows.CommandText = "SELECT id, note FROM goldsettle.\"Sentinel\" ORDER BY id";
            await using var reader = await rows.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                fingerprint.Add($"row:{reader.GetInt32(0)}:{reader.GetString(1)}");
            }
        }

        return fingerprint;
    }

    private void TryDeleteTempDir()
    {
        if (_tempDir.Length == 0)
        {
            return;
        }

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (Exception)
        {
        }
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

    private static string RandomKey()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}

internal sealed class ColdWarmSyntheticProcessor
{
    private readonly TimeSpan _coldStartDelay;
    private readonly TimeSpan _warmDelay;
    private readonly object _gate = new();
    private Task? _warmup;
    private int _coldStartExecutions;

    public ColdWarmSyntheticProcessor(TimeSpan coldStartDelay, TimeSpan warmDelay)
    {
        _coldStartDelay = coldStartDelay;
        _warmDelay = warmDelay;
    }

    public int ColdStartExecutions => Volatile.Read(ref _coldStartExecutions);

    public async Task<JobExecutionOutcome> ProcessAsync(OcrJob job, CancellationToken cancellationToken)
    {
        Task warmup;
        lock (_gate)
        {
            if (_warmup is null)
            {
                _warmup = Task.Run(async () =>
                {
                    Interlocked.Exchange(ref _coldStartExecutions, 1);
                    await Task.Delay(_coldStartDelay).ConfigureAwait(false);
                });
            }

            warmup = _warmup;
        }

        await warmup.WaitAsync(cancellationToken).ConfigureAwait(false);
        await Task.Delay(_warmDelay, cancellationToken).ConfigureAwait(false);
        return JobExecutionOutcome.Success;
    }
}

internal sealed class LocalModelHttpStub : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _acceptLoop;
    private volatile bool _healthy = true;

    public LocalModelHttpStub()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Endpoint = new Uri($"http://127.0.0.1:{port}/health");
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public Uri Endpoint { get; }

    public bool Healthy
    {
        get => _healthy;
        set => _healthy = value;
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.Token.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = HandleAsync(client);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                await using var stream = client.GetStream();
                var buffer = new byte[2048];
                var received = 0;
                while (received < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(received, buffer.Length - received)).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    received += read;
                    if (Encoding.ASCII.GetString(buffer, 0, received).Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        break;
                    }
                }

                var response = Healthy
                    ? "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"
                    : "HTTP/1.1 503 Service Unavailable\r\nContent-Type: text/plain\r\nContent-Length: 4\r\nConnection: close\r\n\r\ndown";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response)).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Local probe traffic is best-effort; the probe itself fails closed.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        _stop.Dispose();
    }
}