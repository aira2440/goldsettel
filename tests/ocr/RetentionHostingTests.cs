#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Host/GoldSettle.Ocr.Host.csproj

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Host;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Retention;
using GoldSettle.Ocr.Storage;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;

// OCR-14A runnable real-Host + disposable PostgreSQL E2E (synthetic data only; loopback host).
// Single owned file: run with `dotnet run tests/ocr/RetentionHostingTests.cs`.
// Real Host process (built from ocr-service/src/Host): the deterministic due-instant clock is supplied ONLY by
// this test harness through DI (OcrHostApp.Build(settings, clock)); production Program.cs has no clock override.
// Verifies the daily UTC retention schedule deletes only expired synthetic derived rows at the exact inclusive
// boundary, writes the cleanup ledger, leaves protected/unexpired/null-expiry/GoldSettle rows untouched, is
// idempotent on a second run, and fails closed on a store outage with zero deletion. Auth, readiness and the
// actual OCR-07C job API are preserved; config bounds have no hidden defaults. No xUnit, no unit suite; G4 NOT RUN.
if (args.Length > 0 && string.Equals(args[0], "--harness", StringComparison.Ordinal))
{
    return await RetentionHostingHarness.RunAsync(args);
}

return await RetentionHostingE2E.RunAsync();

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
                throw new CheckFailure($"{label} contains forbidden raw value material");
            }
        }
    }
}

internal sealed class CheckRunner
{
    private int _passed;
    private int _failed;

    public int Passed => _passed;
    public int Failed => _failed;

    public async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }
}

internal static class SessionCapture
{
    private static readonly object Gate = new();
    private static readonly List<string> Texts = new();

    public static void Add(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (Gate)
        {
            Texts.Add(text);
        }
    }

    public static IReadOnlyList<string> Snapshot()
    {
        lock (Gate)
        {
            return Texts.ToArray();
        }
    }
}

internal sealed record ApiResponse(int Status, string? ContentType, string Body, string? Location, string WwwAuthenticate);

internal sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;

    public ApiClient(int port)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public Task<ApiResponse> GetAsync(string pathAndQuery, string? authorization = null) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, pathAndQuery), authorization);

    public Task<ApiResponse> PostJsonAsync(string pathAndQuery, string json, string? authorization = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        return SendAsync(request, authorization);
    }

    private async Task<ApiResponse> SendAsync(HttpRequestMessage request, string? authorization)
    {
        using (request)
        {
            if (authorization is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            }

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead);
            var body = response.Content is null ? string.Empty : await response.Content.ReadAsStringAsync();
            SessionCapture.Add(body);
            return new ApiResponse(
                (int)response.StatusCode,
                response.Content?.Headers.ContentType?.ToString(),
                body,
                response.Headers.Location?.ToString(),
                string.Join(", ", response.Headers.WwwAuthenticate.Select(item => item.ToString())));
        }
    }

    public void Dispose() => _http.Dispose();
}

internal sealed class HostProcess : IAsyncDisposable
{
    private static readonly Regex ListeningPattern = new("^ocr-host: listening on http://127\\.0\\.0\\.1:(\\d+)$", RegexOptions.Compiled);
    private readonly Process _process;
    private readonly object _gate = new();
    private readonly List<string> _stdoutLines = new();
    private readonly List<string> _stderrLines = new();
    private readonly TaskCompletionSource<int> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private HostProcess(Process process) => _process = process;

    public int Port { get; private set; }

    public bool HasExited => _process.HasExited;

    public IReadOnlyList<string> StdoutLines
    {
        get
        {
            lock (_gate)
            {
                return _stdoutLines.ToArray();
            }
        }
    }

    public IReadOnlyList<string> StderrLines
    {
        get
        {
            lock (_gate)
            {
                return _stderrLines.ToArray();
            }
        }
    }

    public string StdoutText => string.Join("\n", StdoutLines);
    public string StderrText => string.Join("\n", StderrLines);

    public static HostProcess Start(string fileName, string[] arguments, string workingDirectory)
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

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var host = new HostProcess(process);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                host.OnStdout(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                host.OnStderr(e.Data);
            }
        };
        if (!process.Start())
        {
            throw new CheckFailure("Failed to start host process.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return host;
    }

    public async Task WaitForListeningAsync()
    {
        var finished = await Task.WhenAny(_listening.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        if (finished != _listening.Task)
        {
            throw new CheckFailure($"Host did not report listening. stdout='{StdoutText}' stderr='{StderrText}'");
        }

        Port = await _listening.Task;
    }

    public async Task<bool> StopAsync()
    {
        if (!_process.HasExited)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await _process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
        }

        if (!_process.HasExited)
        {
            try
            {
                _process.Kill();
            }
            catch (Exception)
            {
            }

            using var secondTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                await _process.WaitForExitAsync(secondTimeout.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_process.HasExited)
        {
            _process.WaitForExit();
            return true;
        }

        return false;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _process.Dispose();
    }

    private void OnStdout(string line)
    {
        lock (_gate)
        {
            _stdoutLines.Add(line);
        }

        var match = ListeningPattern.Match(line);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            _listening.TrySetResult(port);
        }
    }

    private void OnStderr(string line)
    {
        lock (_gate)
        {
            _stderrLines.Add(line);
        }
    }
}

/// <summary>
/// Deterministic harness clock: starts one second before the due midnight, then one timer auto-advances the clock
/// to the exact due instant and fires so the real Host scheduler executes its daily cleanup once. Subsequent
/// timers never fire, so each Host process performs exactly one due-instant run (a restart is the second/idempotent
/// run; an outage attempt remains fail-closed without spinning into unlimited retries).
/// </summary>
internal sealed class DueInstantClock : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now;
    private readonly DateTimeOffset _dueAt;
    private bool _armed = true;

    public DueInstantClock(DateTimeOffset start, DateTimeOffset dueAt)
    {
        _now = start.ToUniversalTime();
        _dueAt = dueAt.ToUniversalTime();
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
        lock (_gate)
        {
            if (_armed && dueTime > TimeSpan.Zero && _now + dueTime >= _dueAt)
            {
                _armed = false;
                var timer = new System.Threading.Timer(
                    _ =>
                    {
                        lock (_gate)
                        {
                            if (_now < _dueAt)
                            {
                                _now = _dueAt;
                            }
                        }

                        callback(state);
                    },
                    null,
                    TimeSpan.FromMilliseconds(350),
                    Timeout.InfiniteTimeSpan);
                return new WrappedTimer(timer);
            }

            return new WrappedTimer(new System.Threading.Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite));
        }
    }

    private sealed class WrappedTimer : ITimer
    {
        private readonly System.Threading.Timer _timer;

        public WrappedTimer(System.Threading.Timer timer) => _timer = timer;

        public bool Change(TimeSpan dueTime, TimeSpan period) => _timer.Change(dueTime, period);

        public void Dispose() => _timer.Dispose();

        public ValueTask DisposeAsync()
        {
            _timer.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal static class RetentionHostingHarness
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? configPath = null;
        DateTimeOffset? dueAt = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--config", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                configPath = args[++i];
            }
            else if (string.Equals(args[i], "--due-at", StringComparison.Ordinal) && i + 1 < args.Length
                && DateTimeOffset.TryParse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                dueAt = parsed.ToUniversalTime();
            }
            else
            {
                Console.Error.WriteLine("ocr-host: configuration error: invalid harness arguments");
                return 2;
            }
        }

        if (configPath is null || dueAt is null)
        {
            Console.Error.WriteLine("ocr-host: configuration error: harness --config and --due-at are required");
            return 2;
        }

        if (!OcrHostSettings.TryLoad(configPath, out var settings, out var errors) || settings is null)
        {
            foreach (var error in errors)
            {
                Console.Error.WriteLine($"ocr-host: configuration error: {error}");
            }

            return 2;
        }

        try
        {
            var clock = new DueInstantClock(dueAt.Value.AddSeconds(-1), dueAt.Value);
            var app = OcrHostApp.Build(settings, clock);
            await app.StartAsync();

            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()?.Addresses;
            if (addresses is null || addresses.Count == 0)
            {
                foreach (var address in app.Urls)
                {
                    Console.WriteLine($"ocr-host: listening on {address}");
                }
            }
            else
            {
                foreach (var address in addresses)
                {
                    Console.WriteLine($"ocr-host: listening on {address}");
                }
            }

            await Console.Out.FlushAsync();
            await app.WaitForShutdownAsync();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ocr-host: startup failed: {ex.GetType().Name}");
            return 1;
        }
    }
}

internal sealed class FakeClock : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now;

    public FakeClock(DateTimeOffset start) => _now = start.ToUniversalTime();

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

internal sealed class RetentionHostingE2E
{
    private const int LaneDPortMin = 5252;
    private const int LaneDPortMax = 5261;
    private const int MaxRequestBodyBytes = 4096;
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr14a";
    private const string CleanupActor = "ocr-retention-host-synthetic";
    private const int BatchSize = 2;
    private const int MaxRetriesPerBatch = 2;
    private const string Marker = "SYNTH-OCR14A-MARKER-9001";
    private const string PriorLedgerRunId = "cleanup:prior-synthetic-audit";
    private const string PriorLedgerActor = "prior-synthetic-audit";
    private static readonly string DigestBase = "sha256:" + new string('0', 60) + "9001";
    private static readonly DateTimeOffset DueInstant = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T0 = DueInstant.AddDays(-30);
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");

    private readonly List<string> _secrets = new();
    private readonly CheckRunner _runner = new();
    private readonly FakeClock _seedClock = new(T0);
    private readonly List<string> _hostLogs = new();

    private string _tempDir = string.Empty;
    private string _containerName = string.Empty;
    private int _containerPort;
    private int _hostPort;
    private int _secondHostPort;
    private int _noStoragePort;
    private bool _containerStarted;
    private bool _containerRemoved;
    private bool _databaseCreated;
    private bool _databaseDropped;
    private string _adminConnectionString = string.Empty;
    private string _targetConnectionString = string.Empty;
    private string _storageSettingsJson = string.Empty;
    private string _hostConfigPath = string.Empty;
    private string _engineKey = string.Empty;
    private string _wrongScopeKey = string.Empty;
    private string _disabledKey = string.Empty;
    private string _disposablePassword = string.Empty;
    private string _hostDll = string.Empty;
    private List<string> _goldsettleFingerprint = new();
    private List<string> _preservedSnapshotBeforeFirstRun = new();
    private string _priorLedgerRaw = string.Empty;
    private string _run1Id = string.Empty;
    private string _run1LedgerRaw = string.Empty;
    private string _apiJobId = string.Empty;
    private List<string> _preservedSnapshotBeforeSecondRun = new();
    private readonly List<string> _expiredJobIds = new();
    private string _futureJobId = string.Empty;
    private string _runningJobId = string.Empty;
    private string _queuedJobId = string.Empty;
    private int _attachmentSequence = 910000;
    private int _jobSequence;

    private RetentionHostingE2E()
    {
        _secrets.Add(Marker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new RetentionHostingE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db", SetupAsync);
            await _runner.RunAsync("seed-synthetic-retention-fixtures", SeedAsync);
            await _runner.RunAsync("due-instant-deletes-expired-and-writes-ledger", FirstRunAggregateAsync);
            await _runner.RunAsync("unexpired-null-protected-and-goldsettle-untouched", ProtectedUntouchedAsync);
            await _runner.RunAsync("ocr07c-api-auth-and-readiness-preserved", ApiPreservedAsync);
            await _runner.RunAsync("idempotent-second-run-and-ledger-append", SecondRunAsync);
            await _runner.RunAsync("store-outage-fails-closed-no-deletion", OutageAsync);
            await _runner.RunAsync("production-host-starts-with-explicit-config", ProductionHostAsync);
            await _runner.RunAsync("config-bounds-no-hidden-defaults-fail-closed", ConfigBoundsAsync);
            await _runner.RunAsync("schema-isolation-and-disposable-cleanup", SchemaAndCleanupAsync);
            await _runner.RunAsync("no-secret-material-in-output", () => { CheckNoSecrets(); return Task.CompletedTask; });
        }
        finally
        {
            await CleanupAsyncSafeAsync();
        }

        var verdict = _runner.Failed == 0 ? "PASS" : "FAIL";
        Console.WriteLine($"OCR_RETENTION_HOSTING_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr14a-hosting-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var repoRoot = FindRepoRoot();
        var hostProject = Path.Combine(repoRoot, "ocr-service", "src", "Host", "GoldSettle.Ocr.Host.csproj");
        _hostDll = Path.Combine(repoRoot, "ocr-service", "src", "Host", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Host.dll");
        var build = await RunProcessAsync("dotnet", new[] { "build", hostProject, "--nologo", "-v", "q" }, repoRoot, 240);
        Check.Equal(0, build.ExitCode, $"Host build exit code ({build.Output})");
        Check.True(File.Exists(_hostDll), "Host executable assembly was produced");

        _engineKey = RandomKey();
        _wrongScopeKey = RandomKey();
        _disabledKey = RandomKey();
        _disposablePassword = RandomKey();
        _secrets.Add(_engineKey);
        _secrets.Add(_wrongScopeKey);
        _secrets.Add(_disabledKey);
        _secrets.Add(_disposablePassword);

        _containerName = "gs-ocr14a-hosting-e2e-" + Guid.NewGuid().ToString("N")[..10];
        _hostPort = PickFreeLaneDPort();
        _secondHostPort = PickFreeLaneDPort(_hostPort);
        _noStoragePort = PickFreeLaneDPort(_hostPort, _secondHostPort);
        _containerPort = PickFreeEphemeralPort(_hostPort, _secondHostPort, _noStoragePort);
        await StartDisposableContainerAsync();
        await WaitForDatabaseReadyAsync(TimeSpan.FromSeconds(180));

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            Check.Equal("postgres", (string?)await ScalarAsync(admin, "SELECT current_database()"), "admin connection uses postgres maintenance database");
            await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{TargetDatabaseName}\" WITH (FORCE)");
            await ExecuteAsync(admin, $"CREATE DATABASE \"{TargetDatabaseName}\"");
            _databaseCreated = true;
        }

        await using (var target = new NpgsqlConnection(_targetConnectionString))
        {
            await target.OpenAsync();
            Check.Equal(TargetDatabaseName, (string?)await ScalarAsync(target, "SELECT current_database()"), "connected to disposable OCR database");
            Check.True(_targetConnectionString.Contains(TargetDatabaseName, StringComparison.Ordinal), "target connection uses only disposable OCR database");
            await ExecuteAsync(target, "CREATE SCHEMA goldsettle");
            await ExecuteAsync(target, "CREATE TABLE goldsettle.\"Sentinel\" (id integer PRIMARY KEY, note text NOT NULL)");
            await ExecuteAsync(target, "INSERT INTO goldsettle.\"Sentinel\" (id, note) VALUES (1, 'synthetic-ocr14a-sentinel')");
            await ExecuteAsync(target, "CREATE TABLE goldsettle.\"ConsumedReadingEvidence\" (id integer PRIMARY KEY, note text NOT NULL, created_at timestamptz NOT NULL)");
            await ExecuteAsync(target, "INSERT INTO goldsettle.\"ConsumedReadingEvidence\" (id, note, created_at) VALUES (1, 'synthetic-ocr14a-consumed-reading-evidence', '2020-01-01T00:00:00Z')");
            _goldsettleFingerprint = await ReadGoldsettleFingerprintAsync(target);
            Check.Equal(2, _goldsettleFingerprint.Count, "goldsettle sentinel and consumed-evidence fingerprint captured");
        }

        _secrets.Add(_adminConnectionString);
        _secrets.Add(_targetConnectionString);

        _storageSettingsJson = BuildStorageSettingsJson(_targetConnectionString, 1, 2, 10);
        Check.True(OcrStorageSettings.TryParseJson(_storageSettingsJson, out var storageSettings, out var storageErrors) && storageSettings is not null, $"storage settings parse ({string.Join("|", storageErrors)})");
        var migration = await OcrSchemaMigration.ApplyInitAsync(storageSettings!);
        Check.Equal(33, migration.StatementCount, "OCR migration 001 statement count");
        Check.True(new OcrStoreReadinessProbe(storageSettings!).IsReady(), "OCR store ready after migration");

        _hostConfigPath = Path.Combine(_tempDir, "host-retention.json");
        await WriteHostConfigAsync(_hostConfigPath, _hostPort, _engineKey, _wrongScopeKey, _disabledKey, BuildStorageSectionJson(_targetConnectionString), BuildRetentionJson(CleanupActor, BatchSize, MaxRetriesPerBatch));
        var configText = await File.ReadAllTextAsync(_hostConfigPath);
        Check.True(configText.Contains(Sha256Hex(_engineKey), StringComparison.Ordinal), "host config stores only the service key SHA-256 hash");
        Check.NoLeak(configText, "host config file", _engineKey, _wrongScopeKey, _disabledKey);
        Check.True(!configText.Contains(ForbiddenAppDatabase, StringComparison.Ordinal), "host config targets disposable database only");
    }

    private async Task StartDisposableContainerAsync()
    {
        Check.True(_containerPort != _hostPort && _containerPort != _secondHostPort && _containerPort != _noStoragePort, "disposable PostgreSQL port distinct from lane D Host ports");
        var run = await RunProcessAsync(
            "docker",
            new[]
            {
                "run", "-d", "--name", _containerName,
                "-e", "POSTGRES_USER=ocr_test_admin",
                "-e", "POSTGRES_PASSWORD=" + _disposablePassword,
                "-e", "POSTGRES_DB=postgres",
                "-p", $"127.0.0.1:{_containerPort}:5432",
                "postgres:18-alpine",
            },
            _tempDir,
            120);
        Check.Equal(0, run.ExitCode, "disposable PostgreSQL container start exit code");
        _containerStarted = true;
        _adminConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database=postgres;Username=ocr_test_admin;Password={_disposablePassword};Timeout=10;Pooling=false";
        _targetConnectionString = $"Host=127.0.0.1;Port={_containerPort};Database={TargetDatabaseName};Username=ocr_test_admin;Password={_disposablePassword};Timeout=5;Pooling=false";
    }

    private async Task WaitForDatabaseReadyAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_adminConnectionString);
                await conn.OpenAsync();
                if (await ScalarAsync(conn, "SELECT 1") is int one && one == 1)
                {
                    return;
                }
            }
            catch (Exception)
            {
            }

            await Task.Delay(1000);
        }

        throw new CheckFailure("disposable PostgreSQL did not become ready");
    }

    // ------------------------------------------------------------------------------------------------
    // Seeding (synthetic rows only)
    // ------------------------------------------------------------------------------------------------
    private async Task SeedAsync()
    {
        _seedClock.Set(T0);

        var expiredSucceeded = await EnqueueTerminalAsync("ocr14a-seed-expired-succeeded", succeed: true);
        var expiredFailed = await EnqueueTerminalAsync("ocr14a-seed-expired-failed", succeed: false);
        _expiredJobIds.Add(expiredSucceeded.JobId);
        _expiredJobIds.Add(expiredFailed.JobId);
        Check.Equal(T0, expiredSucceeded.RetentionStart, "expired succeeded job retention_start is T0");
        Check.Equal(DueInstant, expiredSucceeded.ExpiresAt, "expired succeeded job expires_at is exact 30-day boundary");
        Check.Equal(DueInstant, expiredFailed.ExpiresAt, "expired failed job expires_at is exact 30-day boundary");

        _seedClock.Set(T0.AddSeconds(1));
        var futureSucceeded = await EnqueueTerminalAsync("ocr14a-seed-future-succeeded", succeed: true);
        _futureJobId = futureSucceeded.JobId;
        Check.Equal(DueInstant.AddSeconds(1), futureSucceeded.ExpiresAt, "future job expires one second after boundary");

        _seedClock.Set(T0);
        _runningJobId = (await EnqueueRunningAsync("ocr14a-seed-running-null")).JobId;
        _queuedJobId = (await EnqueueQueuedAsync("ocr14a-seed-queued-null")).JobId;
        await InsertProtectedRunningExpiredJobAsync();

        var boundary = RetentionPolicy.ComputeWindow(T0);
        var future = RetentionPolicy.ComputeWindow(T0.AddSeconds(1));

        for (var i = 1; i <= 3; i++)
        {
            await InsertArtifactAsync($"job:ocr14a-expired-artifact-{i}", "raster", boundary.RetentionStart, boundary.ExpiresAt, T0);
        }

        await InsertArtifactAsync("job:ocr14a-future-artifact", "raster", future.RetentionStart, future.ExpiresAt, future.RetentionStart);
        await InsertArtifactAsync("job:ocr14a-null-artifact", "raster", null, null, T0.AddDays(-365));

        await InsertAnnotationAsync("job:ocr14a-expired-annotation-1", null, boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertAnnotationAsync("job:ocr14a-expired-annotation-2", null, boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertAnnotationAsync("job:ocr14a-future-annotation", null, future.RetentionStart, future.ExpiresAt, future.RetentionStart);
        await InsertAnnotationAsync("job:ocr14a-null-annotation", null, null, null, T0.AddDays(-365));

        await InsertReportAsync("report:ocr14a-expired-1", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertReportAsync("report:ocr14a-future", future.RetentionStart, future.ExpiresAt, future.RetentionStart);
        await InsertReportAsync("report:ocr14a-null", null, null, T0.AddDays(-365));

        await InsertReadingAsync("rr:ocr14a-expired-1:v1", "job:ocr14a-seed-expired-succeeded", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertReadingAsync("rr:ocr14a-expired-2:v1", "job:ocr14a-seed-expired-failed", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertReadingAsync("rr:ocr14a-future:v1", "job:ocr14a-seed-future-succeeded", future.RetentionStart, future.ExpiresAt, future.RetentionStart);
        await InsertReadingAsync("rr:ocr14a-null:v1", "job:ocr14a-runtime", null, null, T0.AddDays(-365));

        await InsertPolicySnapshotAsync();
        await InsertPriorLedgerRowAsync();

        var counts = await ReadCountsAsync();
        Check.Equal(6L, counts.Jobs, "seeded job rows (2 expired + future + running + queued + protected running-expired)");
        Check.Equal(4L, counts.Readings, "seeded reading rows");
        Check.Equal(5L, counts.Artifacts, "seeded artifact rows");
        Check.Equal(4L, counts.Annotations, "seeded annotation rows");
        Check.Equal(3L, counts.Reports, "seeded report rows");
        Check.Equal(1L, counts.CleanupRuns, "seeded prior cleanup ledger row");
        Check.Equal(1L, counts.PolicySnapshots, "seeded policy snapshot");
        _priorLedgerRaw = await ReadLedgerRowRawAsync(PriorLedgerRunId);
        Check.True(_priorLedgerRaw.Length > 0, "prior ledger row snapshot captured");
        _preservedSnapshotBeforeFirstRun = await ReadPreservedRowsAsync();
        Check.True(_preservedSnapshotBeforeFirstRun.Count >= 12, "preserved-row snapshot captured");
    }

    private JobStore CreateSeedStore() => new(
        () => new NpgsqlConnection(_targetConnectionString),
        _seedClock,
        RetentionPolicy.Window,
        () => $"job:ocr14a-synthetic-{Interlocked.Increment(ref _jobSequence):D6}");

    private async Task<OcrJob> EnqueueTerminalAsync(string idempotencyKey, bool succeed)
    {
        var store = CreateSeedStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed terminal job {idempotencyKey} created");
        var claimed = await store.ClaimNextAsync("seed-worker", TimeSpan.FromDays(1));
        Check.True(claimed is not null && claimed.JobId == enqueued.Job!.JobId, $"seed terminal job {idempotencyKey} claimed");
        return succeed
            ? await store.CompleteAsync(claimed!.JobId, "seed-worker")
            : await store.FailAsync(claimed!.JobId, "seed-worker", FailureClasses.DecodeFailed);
    }

    private async Task<OcrJob> EnqueueRunningAsync(string idempotencyKey)
    {
        var store = CreateSeedStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed running job {idempotencyKey} created");
        var claimed = await store.ClaimNextAsync("seed-worker", TimeSpan.FromDays(1));
        Check.True(claimed is not null && claimed.JobId == enqueued.Job!.JobId, $"seed running job {idempotencyKey} claimed");
        return claimed!;
    }

    private async Task<OcrJob> EnqueueQueuedAsync(string idempotencyKey)
    {
        var store = CreateSeedStore();
        var enqueued = await store.EnqueueAsync(JobRequest(idempotencyKey));
        Check.True(enqueued.IsCreated && enqueued.Job is not null, $"seed queued job {idempotencyKey} created");
        return enqueued.Job!;
    }

    private EnqueueRequest JobRequest(string idempotencyKey) => new(
        idempotencyKey,
        NextAttachmentId(),
        SyntheticDigest(idempotencyKey),
        0,
        "image/png",
        1234,
        null,
        "cfg-synthetic-1",
        "reader-synthetic-1");

    private long NextAttachmentId() => Interlocked.Increment(ref _attachmentSequence);

    private async Task InsertProtectedRunningExpiredJobAsync()
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Jobs" (
                job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length,
                association_id, config_version, reader_version, state, priority, attempts, failure_class,
                lease_owner, lease_expires_at, heartbeat_at, created_at, started_at, finished_at,
                retention_start, expires_at)
            VALUES (
                @id, @key, @attachment, @digest, 0, 'image/png', 1234,
                NULL, 'cfg-synthetic-1', 'reader-synthetic-1', 'running', 0, 1, NULL,
                'seed-worker', @leaseExpires, @started, @created, @started, NULL,
                @retentionStart, @expires)
            """,
            conn);
        AddParam(command, "@id", "job:ocr14a-protected-running-expired");
        AddParam(command, "@key", "ocr14a-protected-running-expired");
        AddParam(command, "@attachment", 920001L);
        AddParam(command, "@digest", SyntheticDigest("protected-running-expired"));
        AddTimestamp(command, "@leaseExpires", T0.AddDays(1));
        AddTimestamp(command, "@started", T0);
        AddTimestamp(command, "@created", T0);
        AddTimestamp(command, "@retentionStart", T0);
        AddTimestamp(command, "@expires", DueInstant);
        await command.ExecuteNonQueryAsync();
    }

    private async Task InsertExpiredOutageRowsAsync()
    {
        var boundary = RetentionPolicy.ComputeWindow(T0);
        await InsertArtifactAsync("job:ocr14a-outage-artifact", "raster", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertAnnotationAsync("job:ocr14a-outage-annotation", null, boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertReportAsync("report:ocr14a-outage", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertReadingAsync("rr:ocr14a-outage:v1", "job:ocr14a-outage-job", boundary.RetentionStart, boundary.ExpiresAt, T0);
        await InsertExpiredTerminalJobAsync("job:ocr14a-outage-job", "ocr14a-outage-job", boundary.RetentionStart, boundary.ExpiresAt);
    }

    private async Task InsertExpiredTerminalJobAsync(string jobId, string idempotencyKey, DateTimeOffset retentionStart, DateTimeOffset expiresAt)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."Jobs" (
                job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length,
                association_id, config_version, reader_version, state, priority, attempts, failure_class,
                lease_owner, lease_expires_at, heartbeat_at, created_at, started_at, finished_at,
                retention_start, expires_at)
            VALUES (
                @id, @key, @attachment, @digest, 0, 'image/png', 1234,
                NULL, 'cfg-synthetic-1', 'reader-synthetic-1', 'succeeded', 0, 1, NULL,
                NULL, NULL, NULL, @created, @started, @finished,
                @retentionStart, @expires)
            """,
            conn);
        AddParam(command, "@id", jobId);
        AddParam(command, "@key", idempotencyKey);
        AddParam(command, "@attachment", NextAttachmentId());
        AddParam(command, "@digest", SyntheticDigest(idempotencyKey));
        AddTimestamp(command, "@created", T0);
        AddTimestamp(command, "@started", T0);
        AddTimestamp(command, "@finished", retentionStart);
        AddTimestamp(command, "@retentionStart", retentionStart);
        AddTimestamp(command, "@expires", expiresAt);
        await command.ExecuteNonQueryAsync();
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

    private async Task InsertReadingAsync(string readingId, string jobId, DateTimeOffset? retentionStart, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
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
    }

    private async Task InsertPolicySnapshotAsync()
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."PolicySnapshots" (policy_snapshot_id, policy_version, bank, form, content_hash, snapshot_json, created_at)
            VALUES ('policy:ocr14a-synthetic-1', 'v1', 'SYNTHETIC_BANK_A', 'SYNTHETIC_FORM_A', @hash, CAST(@payload AS jsonb), @createdAt)
            """,
            conn);
        AddParam(command, "@hash", SyntheticDigest("policy:ocr14a-synthetic-1"));
        AddJson(command, "@payload", "{\"synthetic\":true}");
        AddTimestamp(command, "@createdAt", T0);
        await command.ExecuteNonQueryAsync();
    }

    private async Task InsertPriorLedgerRowAsync()
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO ocr."CleanupRuns" (
                run_id, actor, started_at, finished_at, cutoff_at,
                deleted_jobs, deleted_readings, deleted_artifacts, deleted_annotations, deleted_reports, failures, failure_detail)
            VALUES (@runId, @actor, @startedAt, @finishedAt, @cutoff, 0, 0, 0, 0, 0, 0, NULL)
            """,
            conn);
        AddParam(command, "@runId", PriorLedgerRunId);
        AddParam(command, "@actor", PriorLedgerActor);
        AddTimestamp(command, "@startedAt", T0.AddDays(-365));
        AddTimestamp(command, "@finishedAt", T0.AddDays(-365));
        AddTimestamp(command, "@cutoff", T0.AddDays(-365));
        await command.ExecuteNonQueryAsync();
    }

    // ------------------------------------------------------------------------------------------------
    // First due-instant run
    // ------------------------------------------------------------------------------------------------
    private HostProcess? _host1;
    private HostProcess? _host2;
    private HostProcess? _host3;
    private HostProcess? _productionHost;

    private HostProcess StartHarnessProcess()
    {
        var exe = Environment.ProcessPath ?? throw new CheckFailure("Cannot resolve current test harness executable path.");
        return HostProcess.Start(
            exe,
            new[] { "--harness", "--config", _hostConfigPath, "--due-at", DueInstant.ToString("O", CultureInfo.InvariantCulture) },
            _tempDir);
    }

    private async Task FirstRunAggregateAsync()
    {
        _host1 = StartHarnessProcess();
        await _host1.WaitForListeningAsync();
        Check.Equal(_hostPort, _host1.Port, "harness host listens on lane D configured port");
        await WaitForActorLedgerFinishedAsync(1);
        Check.True(!_host1.HasExited, "harness host remains alive after due-instant cleanup");

        await using var conn = await OpenTargetAsync();
        var rows = await ReadActorLedgerRowsAsync(conn);
        Check.Equal(1, rows.Count, "first due-instant run appends exactly one cleanup ledger row");
        var row = rows[0];
        _run1Id = row.RunId;
        _run1LedgerRaw = await ReadLedgerRowRawAsync(_run1Id);
        Check.True(row.RunId.StartsWith("cleanup:", StringComparison.Ordinal), "run id uses default cleanup prefix");
        Check.True(row.RunId != PriorLedgerRunId, "run id distinct from prior audit row");
        Check.Equal(CleanupActor, row.Actor, "ledger actor comes from explicit config");
        Check.Equal(DueInstant, row.StartedAt, "ledger started_at equals deterministic due instant");
        Check.Equal(DueInstant, row.FinishedAt, "ledger finished_at equals deterministic due instant");
        Check.Equal(DueInstant, row.CutoffAt, "ledger cutoff_at equals deterministic due instant (expires_at <= now inclusive)");
        Check.Equal(2L, row.DeletedJobs, "ledger deleted_jobs = 2 expired terminal jobs");
        Check.Equal(2L, row.DeletedReadings, "ledger deleted_readings = 2 expired readings");
        Check.Equal(3L, row.DeletedArtifacts, "ledger deleted_artifacts = 3 expired artifacts (batch size 2 across batches)");
        Check.Equal(2L, row.DeletedAnnotations, "ledger deleted_annotations = 2 expired annotations");
        Check.Equal(1L, row.DeletedReports, "ledger deleted_reports = 1 expired report");
        Check.Equal(0L, row.Failures, "ledger failures = 0");
        Check.True(row.FailureDetail is null, "ledger failure_detail null when no failures/retries");

        var counts = await ReadCountsAsync();
        Check.Equal(4L, counts.Jobs, "expired terminal jobs removed; future/running/queued/protected-running remain");
        Check.Equal(2L, counts.Readings, "expired readings removed; future/null remain");
        Check.Equal(2L, counts.Artifacts, "expired artifacts removed; future/null remain");
        Check.Equal(2L, counts.Annotations, "expired annotations removed; future/null remain");
        Check.Equal(2L, counts.Reports, "expired reports removed; future/null remain");
        Check.Equal(2L, counts.CleanupRuns, "prior ledger + first run ledger rows appended");
        Check.Equal(1L, counts.PolicySnapshots, "policy snapshot retained");
        Check.True(!await RowExistsAsync("Jobs", _expiredJobIds[0]), "boundary expired succeeded job deleted");
        Check.True(!await RowExistsAsync("Jobs", _expiredJobIds[1]), "boundary expired failed job deleted");
        Check.True(await RowExistsAsync("Jobs", _futureJobId), "future terminal job untouched");
        Check.True(!await RowExistsAsync("Artifacts", "job:ocr14a-expired-artifact-1"), "boundary expired artifact deleted");
        Check.True(!await RowExistsAsync("Annotations", "job:ocr14a-expired-annotation-1"), "boundary expired annotation deleted");
        Check.True(!await RowExistsAsync("Reports", "report:ocr14a-expired-1"), "boundary expired report deleted");
        Check.True(!await RowExistsAsync("Readings", "rr:ocr14a-expired-1:v1"), "boundary expired reading deleted");
    }

    private async Task ProtectedUntouchedAsync()
    {
        var snapshotAfter = await ReadPreservedRowsAsync();
        Check.Equal(string.Join("|", _preservedSnapshotBeforeFirstRun), string.Join("|", snapshotAfter), "unexpired, null-expiry, protected/non-terminal and policy rows byte-identical after first run");
        Check.Equal(_priorLedgerRaw, await ReadLedgerRowRawAsync(PriorLedgerRunId), "prior audit ledger row unchanged");
        Check.True(await RowExistsAsync("Jobs", "job:ocr14a-protected-running-expired"), "non-terminal running job with expired timestamp is never deleted");
        Check.True(await RowExistsAsync("Jobs", _runningJobId), "running job with null expiry kept");
        Check.True(await RowExistsAsync("Jobs", _queuedJobId), "queued job kept");
        await using var conn = await OpenTargetAsync();
        var goldsettle = await ReadGoldsettleFingerprintAsync(conn);
        Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", goldsettle), "goldsettle sentinel and consumed-reading evidence unchanged");
        Check.True(await RowExistsAsync("Artifacts", "job:ocr14a-future-artifact"), "future artifact kept");
        Check.True(await RowExistsAsync("Artifacts", "job:ocr14a-null-artifact"), "null-expiry artifact kept");
        Check.True(await RowExistsAsync("Readings", "rr:ocr14a-future:v1"), "future reading kept");
        Check.True(await RowExistsAsync("Readings", "rr:ocr14a-null:v1"), "null-expiry reading kept");
    }

    private async Task ApiPreservedAsync()
    {
        Check.True(_host1 is not null && !_host1.HasExited, "harness host running");
        var engineAuth = "Bearer " + _engineKey;
        var wrongScopeAuth = "Bearer " + _wrongScopeKey;
        var disabledAuth = "Bearer " + _disabledKey;
        using var api = new ApiClient(_hostPort);

        var live = await api.GetAsync("/health/live");
        Check.Equal(204, live.Status, "GET /health/live 204");
        var ready = await api.GetAsync("/health/ready");
        Check.Equal(204, ready.Status, "GET /health/ready 204 with storage+retention configured");

        var metricsNoAuth = await api.GetAsync("/metrics");
        Check.Equal(401, metricsNoAuth.Status, "GET /metrics without key 401");
        var metricsDisabled = await api.GetAsync("/metrics", disabledAuth);
        Check.Equal(401, metricsDisabled.Status, "GET /metrics disabled key 401");
        var metricsWrong = await api.GetAsync("/metrics", wrongScopeAuth);
        Check.Equal(403, metricsWrong.Status, "GET /metrics wrong scope 403");
        var metricsOk = await api.GetAsync("/metrics", engineAuth);
        Check.Equal(200, metricsOk.Status, "GET /metrics authorized 200");
        Check.True(metricsOk.Body.Contains("goldsettle_ocr_ready 1", StringComparison.Ordinal), "readiness gauge 1");

        var createNoAuth = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson("synthetic-ocr14a-api-job-1"), null);
        Check.Equal(401, createNoAuth.Status, "POST /v1/jobs without key 401");
        var createForbidden = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson("synthetic-ocr14a-api-job-1"), wrongScopeAuth);
        Check.Equal(403, createForbidden.Status, "POST /v1/jobs wrong scope 403");
        var getNoAuth = await api.GetAsync("/v1/jobs/job:ocr14a-unknown", null);
        Check.Equal(401, getNoAuth.Status, "GET /v1/jobs without key 401");

        var createOk = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson("synthetic-ocr14a-api-job-1"), engineAuth);
        Check.Equal(202, createOk.Status, "POST /v1/jobs authorized 202 preserved");
        using (var document = JsonDocument.Parse(createOk.Body))
        {
            _apiJobId = document.RootElement.GetProperty("jobId").GetString() ?? string.Empty;
            Check.True(_apiJobId.StartsWith("job:", StringComparison.Ordinal), "created API job has job id");
            Check.Equal("queued", document.RootElement.GetProperty("state").GetString(), "created API job queued");
        }

        var getOk = await api.GetAsync("/v1/jobs/" + _apiJobId, engineAuth);
        Check.Equal(200, getOk.Status, "GET /v1/jobs/{jobId} authorized 200 preserved");
        using (var document = JsonDocument.Parse(getOk.Body))
        {
            Check.Equal(_apiJobId, document.RootElement.GetProperty("jobId").GetString(), "GET returns created job");
            Check.Equal("queued", document.RootElement.GetProperty("state").GetString(), "created job remains queued (no hosted worker)");
        }

        await CaptureAndStopHostAsync("host1", _host1!, expectOnlyListeningLine: true);
        _host1 = null;
    }

    // ------------------------------------------------------------------------------------------------
    // Idempotent second due-instant run
    // ------------------------------------------------------------------------------------------------
    private async Task SecondRunAsync()
    {
        _preservedSnapshotBeforeSecondRun = await ReadPreservedRowsAsync();
        var countsBefore = await ReadCountsAsync();
        Check.Equal(1L, await CountJobAsync(_apiJobId), "API-created queued job persisted before second run");

        _host2 = StartHarnessProcess();
        await _host2.WaitForListeningAsync();
        await WaitForActorLedgerFinishedAsync(2);
        Check.True(!_host2.HasExited, "second harness host remains alive after due-instant run");

        await using var conn = await OpenTargetAsync();
        var rows = await ReadActorLedgerRowsAsync(conn);
        Check.Equal(2, rows.Count, "second due-instant run appends one more ledger row");
        var row2 = rows.Single(item => item.RunId != _run1Id);
        Check.True(row2.RunId != _run1Id && row2.RunId.StartsWith("cleanup:", StringComparison.Ordinal), "second run id distinct cleanup id");
        Check.Equal(CleanupActor, row2.Actor, "second run actor from explicit config");
        Check.Equal(DueInstant, row2.StartedAt, "second run started_at equals due instant");
        Check.Equal(DueInstant, row2.FinishedAt, "second run finished_at equals due instant");
        Check.Equal(DueInstant, row2.CutoffAt, "second run cutoff_at equals due instant");
        Check.Equal(0L, row2.DeletedJobs, "second run deletes 0 jobs");
        Check.Equal(0L, row2.DeletedReadings, "second run deletes 0 readings");
        Check.Equal(0L, row2.DeletedArtifacts, "second run deletes 0 artifacts");
        Check.Equal(0L, row2.DeletedAnnotations, "second run deletes 0 annotations");
        Check.Equal(0L, row2.DeletedReports, "second run deletes 0 reports");
        Check.Equal(0L, row2.Failures, "second run failures 0");
        Check.True(row2.FailureDetail is null, "second run failure_detail null");
        Check.Equal(_run1LedgerRaw, await ReadLedgerRowRawAsync(_run1Id), "first run ledger row unchanged by second run");
        Check.Equal(_priorLedgerRaw, await ReadLedgerRowRawAsync(PriorLedgerRunId), "prior ledger row unchanged by second run");

        var countsAfter = await ReadCountsAsync();
        Check.Equal(countsBefore.Jobs, countsAfter.Jobs, "jobs unchanged by idempotent second run");
        Check.Equal(countsBefore.Readings, countsAfter.Readings, "readings unchanged by idempotent second run");
        Check.Equal(countsBefore.Artifacts, countsAfter.Artifacts, "artifacts unchanged by idempotent second run");
        Check.Equal(countsBefore.Annotations, countsAfter.Annotations, "annotations unchanged by idempotent second run");
        Check.Equal(countsBefore.Reports, countsAfter.Reports, "reports unchanged by idempotent second run");
        Check.Equal(countsBefore.CleanupRuns + 1, countsAfter.CleanupRuns, "second run only appends ledger row");
        Check.Equal(countsBefore.PolicySnapshots, countsAfter.PolicySnapshots, "policy snapshots unchanged by second run");
        var snapshotAfter = await ReadPreservedRowsAsync();
        Check.Equal(string.Join("|", _preservedSnapshotBeforeSecondRun), string.Join("|", snapshotAfter), "all preserved/API rows unchanged by idempotent second run");
        Check.True(await CountJobAsync(_apiJobId) == 1, "API-created queued job remains after second run");

        await CaptureAndStopHostAsync("host2", _host2!, expectOnlyListeningLine: true);
        _host2 = null;
    }

    // ------------------------------------------------------------------------------------------------
    // Store outage fails closed
    // ------------------------------------------------------------------------------------------------
    private async Task OutageAsync()
    {
        await InsertExpiredOutageRowsAsync();
        var countsBeforeOutage = await ReadCountsAsync();
        Check.Equal(6L, countsBeforeOutage.Jobs, "outage seed adds one expired job");
        Check.Equal(3L, countsBeforeOutage.Readings, "outage seed adds one expired reading");
        Check.Equal(3L, countsBeforeOutage.Artifacts, "outage seed adds one expired artifact");
        Check.Equal(3L, countsBeforeOutage.Annotations, "outage seed adds one expired annotation");
        Check.Equal(3L, countsBeforeOutage.Reports, "outage seed adds one expired report");
        Check.Equal(3L, countsBeforeOutage.CleanupRuns, "ledger has prior + two runs before outage");

        var stop = await RunProcessAsync("docker", new[] { "stop", "-t", "30", _containerName }, _tempDir, 60);
        Check.Equal(0, stop.ExitCode, "disposable PostgreSQL stop exit code");

        _host3 = StartHarnessProcess();
        await _host3.WaitForListeningAsync();
        using (var api = new ApiClient(_host3.Port))
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            ApiResponse? notReady = null;
            while (DateTime.UtcNow < deadline)
            {
                notReady = await api.GetAsync("/health/ready");
                if (notReady.Status == 503 && notReady.Body.Contains("not-ready", StringComparison.Ordinal))
                {
                    break;
                }

                await Task.Delay(200);
            }

            Check.True(notReady is not null && notReady.Status == 503, "readiness fails closed 503 not-ready during store outage");
        }

        await Task.Delay(TimeSpan.FromSeconds(4));
        Check.True(!_host3.HasExited, "host stays alive after failed cleanup (fail closed)");

        var start = await RunProcessAsync("docker", new[] { "start", _containerName }, _tempDir, 60);
        Check.Equal(0, start.ExitCode, "disposable PostgreSQL restart exit code");
        await WaitForDatabaseReadyAsync(TimeSpan.FromSeconds(300));

        using (var api = new ApiClient(_host3.Port))
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            var readyAgain = false;
            while (DateTime.UtcNow < deadline)
            {
                var ready = await api.GetAsync("/health/ready");
                if (ready.Status == 204)
                {
                    readyAgain = true;
                    break;
                }

                await Task.Delay(500);
            }

            Check.True(readyAgain, "same host recovers readiness 204 after store returns");
        }

        var countsAfterOutage = await ReadCountsAsync();
        Check.Equal(countsBeforeOutage.Jobs, countsAfterOutage.Jobs, "outage made zero job deletion");
        Check.Equal(countsBeforeOutage.Readings, countsAfterOutage.Readings, "outage made zero reading deletion");
        Check.Equal(countsBeforeOutage.Artifacts, countsAfterOutage.Artifacts, "outage made zero artifact deletion");
        Check.Equal(countsBeforeOutage.Annotations, countsAfterOutage.Annotations, "outage made zero annotation deletion");
        Check.Equal(countsBeforeOutage.Reports, countsAfterOutage.Reports, "outage made zero report deletion");
        Check.Equal(countsBeforeOutage.CleanupRuns, countsAfterOutage.CleanupRuns, "outage wrote no cleanup ledger row (ledger start failed closed)");
        Check.Equal(countsBeforeOutage.PolicySnapshots, countsAfterOutage.PolicySnapshots, "policy snapshot unchanged through outage");
        Check.True(await RowExistsAsync("Artifacts", "job:ocr14a-outage-artifact"), "outage expired artifact preserved (no deletion)");
        Check.True(await RowExistsAsync("Annotations", "job:ocr14a-outage-annotation"), "outage expired annotation preserved");
        Check.True(await RowExistsAsync("Reports", "report:ocr14a-outage"), "outage expired report preserved");
        Check.True(await RowExistsAsync("Readings", "rr:ocr14a-outage:v1"), "outage expired reading preserved");
        Check.True(await RowExistsAsync("Jobs", "job:ocr14a-outage-job"), "outage expired job preserved");
        Check.Equal(_run1LedgerRaw, await ReadLedgerRowRawAsync(_run1Id), "run1 ledger row unchanged after outage");
        await using (var conn = await OpenTargetAsync())
        {
            var actorRows = await ReadActorLedgerRowsAsync(conn);
            Check.Equal(2, actorRows.Count, "only two actor ledger rows exist (outage added none)");
        }

        await CaptureAndStopHostAsync("host3", _host3!, expectOnlyListeningLine: true);
        _host3 = null;
    }

    // ------------------------------------------------------------------------------------------------
    // Actual production Host executable (production clock; no harness override)
    // ------------------------------------------------------------------------------------------------
    private async Task ProductionHostAsync()
    {
        var configPath = Path.Combine(_tempDir, "host-production.json");
        await WriteHostConfigAsync(configPath, _secondHostPort, _engineKey, _wrongScopeKey, _disabledKey, BuildStorageSectionJson(_targetConnectionString), BuildRetentionJson(CleanupActor, BatchSize, MaxRetriesPerBatch));
        _productionHost = HostProcess.Start("dotnet", new[] { _hostDll, "--config", configPath }, _tempDir);
        await _productionHost.WaitForListeningAsync();
        Check.Equal(_secondHostPort, _productionHost.Port, "production Host listens on lane D port");

        using var api = new ApiClient(_secondHostPort);
        var live = await api.GetAsync("/health/live");
        Check.Equal(204, live.Status, "production Host /health/live 204");
        var ready = await api.GetAsync("/health/ready");
        Check.Equal(204, ready.Status, "production Host /health/ready 204");
        var unauth = await api.GetAsync("/v1/jobs/job:ocr14a-unknown", null);
        Check.Equal(401, unauth.Status, "production Host preserves auth 401");

        await CaptureAndStopHostAsync("host-production", _productionHost!, expectOnlyListeningLine: true);
        _productionHost = null;

        // Storage absent remains the preserved OCR-06A/07C placeholder path (no retention scheduler required).
        var noStorageConfig = Path.Combine(_tempDir, "host-nostorage.json");
        await WriteRawHostConfigAsync(noStorageConfig, _noStoragePort, _engineKey, _wrongScopeKey, _disabledKey, string.Empty, null);
        _productionHost = HostProcess.Start("dotnet", new[] { _hostDll, "--config", noStorageConfig }, _tempDir);
        await _productionHost.WaitForListeningAsync();
        Check.Equal(_noStoragePort, _productionHost.Port, "no-storage Host listens on lane D port");
        using (var noStorageApi = new ApiClient(_productionHost.Port))
        {
            var noStorageLive = await noStorageApi.GetAsync("/health/live");
            Check.Equal(204, noStorageLive.Status, "no-storage Host /health/live 204");
            var noStorageReady = await noStorageApi.GetAsync("/health/ready");
            Check.Equal(204, noStorageReady.Status, "no-storage Host /health/ready 204");
            var noStorageUnauth = await noStorageApi.PostJsonAsync("/v1/jobs", BuildCreateJobJson("synthetic-ocr14a-nostorage-job"), null);
            Check.Equal(401, noStorageUnauth.Status, "no-storage Host preserves auth 401");
            var placeholder = await noStorageApi.PostJsonAsync("/v1/jobs", BuildCreateJobJson("synthetic-ocr14a-nostorage-job"), "Bearer " + _engineKey);
            Check.Equal(503, placeholder.Status, "no-storage Host preserves OCR-06A 503 placeholder");
            Check.True(placeholder.Body.Contains("service-unavailable", StringComparison.Ordinal), "no-storage placeholder problem code preserved");
        }

        await CaptureAndStopHostAsync("host-nostorage", _productionHost!, expectOnlyListeningLine: true);
        _productionHost = null;
    }

    private async Task ConfigBoundsAsync()
    {
        var validStorage = BuildStorageSectionJson(_targetConnectionString);
        var validRetention = BuildRetentionJson(CleanupActor, BatchSize, MaxRetriesPerBatch);
        var cases = new (string Label, string StorageJson, string? RetentionJson)[]
        {
            ("missing-retention-with-storage", validStorage, null),
            ("retention-without-storage", string.Empty, validRetention),
            ("retention-not-object", validStorage, "\"not-an-object\""),
            ("retention-missing-actor", validStorage, "{\"batchSize\":2,\"maxRetriesPerBatch\":2}"),
            ("retention-missing-batchSize", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"maxRetriesPerBatch\":2}"),
            ("retention-missing-maxRetriesPerBatch", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":2}"),
            ("retention-actor-whitespace", validStorage, "{\"actor\":\"   \",\"batchSize\":2,\"maxRetriesPerBatch\":2}"),
            ("retention-actor-control-char", validStorage, "{\"actor\":\"bad\\u0001actor\",\"batchSize\":2,\"maxRetriesPerBatch\":2}"),
            ("retention-actor-wrong-type", validStorage, "{\"actor\":123,\"batchSize\":2,\"maxRetriesPerBatch\":2}"),
            ("retention-batch-zero", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":0,\"maxRetriesPerBatch\":2}"),
            ("retention-batch-too-large", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":10001,\"maxRetriesPerBatch\":2}"),
            ("retention-batch-wrong-type", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":\"2\",\"maxRetriesPerBatch\":2}"),
            ("retention-retries-negative", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":2,\"maxRetriesPerBatch\":-1}"),
            ("retention-retries-too-large", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":2,\"maxRetriesPerBatch\":6}"),
            ("retention-unknown-property", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"batchSize\":2,\"maxRetriesPerBatch\":2,\"extra\":\"" + Marker + "\"}"),
            ("retention-duplicate-property", validStorage, "{\"actor\":\"" + CleanupActor + "\",\"actor\":\"" + CleanupActor + "\",\"batchSize\":2,\"maxRetriesPerBatch\":2}"),
        };

        foreach (var (label, storageJson, retentionJson) in cases)
        {
            var path = Path.Combine(_tempDir, $"host-invalid-{label}.json");
            await WriteRawHostConfigAsync(path, _secondHostPort, _engineKey, _wrongScopeKey, _disabledKey, storageJson, retentionJson);
            var result = await RunProcessAsync("dotnet", new[] { _hostDll, "--config", path }, _tempDir, 30);
            SessionCapture.Add(result.Output);
            Check.Equal(2, result.ExitCode, $"invalid config '{label}' exits 2");
            Check.True(!result.Output.Contains("listening on", StringComparison.Ordinal), $"invalid config '{label}' does not listen");
            Check.True(result.Output.Contains("configuration error", StringComparison.Ordinal), $"invalid config '{label}' reports configuration error");
            Check.NoLeak(result.Output, $"invalid config '{label}' output", CollectSecrets());
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Schema isolation / cleanup / secret scan
    // ------------------------------------------------------------------------------------------------
    private async Task SchemaAndCleanupAsync()
    {
        await using (var conn = await OpenTargetAsync())
        {
            var goldsettle = await ReadGoldsettleFingerprintAsync(conn);
            Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", goldsettle), "goldsettle schema fingerprint unchanged at end of E2E");
            var publicTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name");
            Check.Equal(0, publicTables.Count, "no objects created in public schema");
            var otherSchemas = await ListStringsAsync(conn, "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema','pg_toast','ocr','goldsettle','public') ORDER BY schema_name");
            Check.Equal(0, otherSchemas.Count, "no other schemas created");
            var ocrTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'ocr' ORDER BY table_name");
            Check.Equal(7, ocrTables.Count, "ocr schema holds exactly seven migrated tables");
            Check.True(ocrTables.Contains("CleanupRuns") && ocrTables.Contains("PolicySnapshots"), "audit tables retained");
        }

        // All hosts are stopped before container cleanup.
        Check.True(_host1 is null && _host2 is null && _host3 is null && _productionHost is null, "all Host processes stopped");

        await CleanupDisposableAsync();
        Check.True(_containerRemoved, "disposable PostgreSQL container removed");
        Check.True(!Directory.Exists(_tempDir), "temp config directory removed");
    }

    private void CheckNoSecrets()
    {
        var combined = string.Join("\n", SessionCapture.Snapshot())
            + "\n" + string.Join("\n", _hostLogs)
            + "\n" + string.Join("\n", _host1?.StdoutLines ?? Array.Empty<string>())
            + "\n" + string.Join("\n", _host2?.StdoutLines ?? Array.Empty<string>())
            + "\n" + string.Join("\n", _host3?.StdoutLines ?? Array.Empty<string>())
            + "\n" + string.Join("\n", _productionHost?.StdoutLines ?? Array.Empty<string>());
        Check.NoLeak(combined, "E2E captured output", CollectSecrets());
    }

    private string[] CollectSecrets() =>
        new[] { _engineKey, _wrongScopeKey, _disabledKey, _disposablePassword, _adminConnectionString, _targetConnectionString, Marker }
            .Where(value => !string.IsNullOrEmpty(value))
            .ToArray();

    private async Task CleanupDisposableAsync()
    {
        if (_databaseCreated && !_databaseDropped && _adminConnectionString.Length > 0)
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
            }
        }

        if (_containerStarted && !_containerRemoved)
        {
            await RunProcessAsync("docker", new[] { "rm", "-f", _containerName }, _tempDir, 60);
            _containerRemoved = true;
        }

        TryDeleteTempDir();
    }

    private void TryDeleteTempDir()
    {
        try
        {
            if (_tempDir.Length > 0 && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task CleanupAsyncSafeAsync()
    {
        try
        {
            await _host1?.StopAsync()!;
            await _host2?.StopAsync()!;
            await _host3?.StopAsync()!;
            await _productionHost?.StopAsync()!;
        }
        catch (Exception)
        {
        }

        try
        {
            await CleanupDisposableAsync();
        }
        catch (Exception)
        {
        }

        try
        {
            if (_containerStarted && _containerRemoved)
            {
                var inspect = await RunProcessAsync("docker", new[] { "inspect", _containerName }, _tempDir, 30);
                Check.True(inspect.ExitCode != 0, "disposable PostgreSQL container removed");
            }
        }
        catch (Exception)
        {
        }

        try
        {
            if (_tempDir.Length > 0 && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Host capture / ledger wait / query helpers
    // ------------------------------------------------------------------------------------------------
    private async Task CaptureAndStopHostAsync(string name, HostProcess host, bool expectOnlyListeningLine)
    {
        Check.True(await host.StopAsync(), $"{name} exited after stop");
        var stdout = host.StdoutLines.ToArray();
        var stderr = host.StderrLines.ToArray();
        _hostLogs.Add($"[{name}] stdout:\n" + string.Join("\n", stdout));
        _hostLogs.Add($"[{name}] stderr:\n" + string.Join("\n", stderr));
        SessionCapture.Add(string.Join("\n", stdout));
        SessionCapture.Add(string.Join("\n", stderr));
        if (expectOnlyListeningLine)
        {
            Check.True(stdout.Length == 1 && stdout[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), $"{name} stdout only listening line (got {stdout.Length} line(s))");
            Check.Equal(0, stderr.Length, $"{name} stderr empty");
        }

        Check.NoLeak(string.Join("\n", stdout) + "\n" + string.Join("\n", stderr), $"{name} logs", CollectSecrets());
        await host.DisposeAsync();
    }

    private async Task WaitForActorLedgerFinishedAsync(int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await OpenTargetAsync();
            var count = Convert.ToInt32(await ScalarAsync(
                conn,
                "SELECT count(*)::int FROM ocr.\"CleanupRuns\" WHERE actor = @actor AND finished_at IS NOT NULL",
                ("actor", CleanupActor)), CultureInfo.InvariantCulture);
            if (count >= expected)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new CheckFailure($"cleanup ledger did not reach {expected} finished actor row(s)");
    }

    private async Task<List<LedgerRow>> ReadActorLedgerRowsAsync(NpgsqlConnection conn)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT run_id, actor, started_at, finished_at, cutoff_at,
                   deleted_jobs, deleted_readings, deleted_artifacts, deleted_annotations, deleted_reports,
                   failures, failure_detail::text
            FROM ocr."CleanupRuns"
            WHERE actor = @actor
            ORDER BY started_at, run_id
            """,
            conn);
        AddParam(command, "@actor", CleanupActor);
        var rows = new List<LedgerRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new LedgerRow(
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
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        return rows;
    }

    private async Task<string> ReadLedgerRowRawAsync(string runId)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand("SELECT row_to_json(c)::text FROM ocr.\"CleanupRuns\" AS c WHERE c.run_id = @runId", conn);
        AddParam(command, "@runId", runId);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? string.Empty : (string)value;
    }

    private sealed record TableCounts(long Jobs, long Readings, long Artifacts, long Annotations, long Reports, long CleanupRuns, long PolicySnapshots);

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

    private async Task<long> CountJobAsync(string jobId)
    {
        await using var conn = await OpenTargetAsync();
        return Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Jobs\" WHERE job_id = @id", ("id", jobId)), CultureInfo.InvariantCulture);
    }

    private async Task<List<string>> ReadPreservedRowsAsync()
    {
        await using var conn = await OpenTargetAsync();
        var rows = new List<string>();
        rows.AddRange(await ListStringsAsync(conn,
            """
            SELECT 'artifact:' || row_to_json(t)::text FROM ocr."Artifacts" AS t
            WHERE t.expires_at IS NULL OR t.expires_at > @due ORDER BY t.artifact_id
            """, ("due", DueInstant.UtcDateTime)));
        rows.AddRange(await ListStringsAsync(conn,
            """
            SELECT 'annotation:' || row_to_json(t)::text FROM ocr."Annotations" AS t
            WHERE t.expires_at IS NULL OR t.expires_at > @due ORDER BY t.annotation_id
            """, ("due", DueInstant.UtcDateTime)));
        rows.AddRange(await ListStringsAsync(conn,
            """
            SELECT 'report:' || row_to_json(t)::text FROM ocr."Reports" AS t
            WHERE t.expires_at IS NULL OR t.expires_at > @due ORDER BY t.report_id
            """, ("due", DueInstant.UtcDateTime)));
        rows.AddRange(await ListStringsAsync(conn,
            """
            SELECT 'reading:' || row_to_json(t)::text FROM ocr."Readings" AS t
            WHERE t.expires_at IS NULL OR t.expires_at > @due ORDER BY t.reading_id
            """, ("due", DueInstant.UtcDateTime)));
        rows.AddRange(await ListStringsAsync(conn,
            """
            SELECT 'job:' || row_to_json(t)::text FROM ocr."Jobs" AS t
            WHERE t.expires_at IS NULL OR t.expires_at > @due OR t.state NOT IN ('succeeded','failed')
            ORDER BY t.job_id
            """, ("due", DueInstant.UtcDateTime)));
        rows.AddRange(await ListStringsAsync(conn, "SELECT 'policy:' || row_to_json(t)::text FROM ocr.\"PolicySnapshots\" AS t ORDER BY t.policy_snapshot_id"));
        return rows;
    }

    private async Task<bool> RowExistsAsync(string table, string id)
    {
        var sql = table switch
        {
            "Artifacts" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Artifacts\" WHERE job_id = @id)",
            "Annotations" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Annotations\" WHERE job_id = @id)",
            "Reports" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Reports\" WHERE report_id = @id)",
            "Readings" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Readings\" WHERE reading_id = @id)",
            "Jobs" => "SELECT EXISTS (SELECT 1 FROM ocr.\"Jobs\" WHERE job_id = @id)",
            _ => throw new CheckFailure("unknown exists table"),
        };
        await using var conn = await OpenTargetAsync();
        return await ScalarAsync(conn, sql, ("id", id)) is bool exists && exists;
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

    // ------------------------------------------------------------------------------------------------
    // Config builders
    // ------------------------------------------------------------------------------------------------
    private async Task WriteHostConfigAsync(string path, int port, string engineKey, string wrongScopeKey, string disabledKey, string storageSectionJson, string retentionJson) =>
        await WriteRawHostConfigAsync(path, port, engineKey, wrongScopeKey, disabledKey, storageSectionJson, retentionJson);

    private static async Task WriteRawHostConfigAsync(string path, int port, string engineKey, string wrongScopeKey, string disabledKey, string storageSectionJson, string? retentionJson)
    {
        var keys = "[" +
            "{\"id\":\"synthetic-engine\",\"sha256\":\"" + Sha256Hex(engineKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-other-scope\",\"sha256\":\"" + Sha256Hex(wrongScopeKey) + "\",\"scopes\":[\"other-scope\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-disabled\",\"sha256\":\"" + Sha256Hex(disabledKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":false}" +
            "]";
        var json = "{\"bindAddress\":\"127.0.0.1\",\"port\":" + port.ToString(CultureInfo.InvariantCulture) +
            ",\"maxRequestBodyBytes\":" + MaxRequestBodyBytes.ToString(CultureInfo.InvariantCulture) +
            ",\"serviceKeys\":" + keys;
        if (!string.IsNullOrEmpty(storageSectionJson))
        {
            json += ",\"storage\":" + storageSectionJson;
        }

        if (!string.IsNullOrEmpty(retentionJson))
        {
            json += ",\"retention\":" + retentionJson;
        }

        json += "}";
        await File.WriteAllTextAsync(path, json);
    }

    private static string BuildRetentionJson(string actor, int batchSize, int maxRetriesPerBatch) =>
        "{\"actor\":\"" + JsonStringBody(actor) + "\",\"batchSize\":" + batchSize.ToString(CultureInfo.InvariantCulture) +
        ",\"maxRetriesPerBatch\":" + maxRetriesPerBatch.ToString(CultureInfo.InvariantCulture) + "}";

    private static string BuildStorageSectionJson(string connectionString) =>
        "{\"connectionString\":\"" + JsonStringBody(connectionString) +
        "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2,\"limits\":{\"maxQueueDepth\":10,\"jobTimeoutSeconds\":20," +
        "\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";

    private static string BuildStorageSettingsJson(string connectionString, int connectTimeoutSeconds, int commandTimeoutSeconds, int maxQueueDepth) =>
        "{\"store\":{\"connectionString\":\"" + JsonStringBody(connectionString) +
        "\",\"connectTimeoutSeconds\":" + connectTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        ",\"commandTimeoutSeconds\":" + commandTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        "},\"limits\":{\"maxQueueDepth\":" + maxQueueDepth.ToString(CultureInfo.InvariantCulture) +
        ",\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";

    private static string BuildCreateJobJson(string idempotencyKey) =>
        "{\"attachmentId\":930001,\"originalDigest\":\"" + DigestBase + "\",\"sourceRevision\":3,\"mime\":\"image/jpeg\",\"byteLength\":81234," +
        "\"associationId\":\"assoc:930001\",\"configVersion\":\"ocr-config-v1\",\"callbackUrl\":null,\"idempotencyKey\":\"" + JsonStringBody(idempotencyKey) + "\"}";

    private static string JsonStringBody(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    // ------------------------------------------------------------------------------------------------
    // Misc helpers
    // ------------------------------------------------------------------------------------------------
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            AddParam(command, name, value);
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task<List<string>> ListStringsAsync(NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var values = new List<string>();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            AddParam(command, name, value);
        }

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

    private static string RandomKey()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static int PickFreeLaneDPort(params int[] exclude)
    {
        for (var port = LaneDPortMin; port <= LaneDPortMax; port++)
        {
            if (exclude.Contains(port))
            {
                continue;
            }

            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
                try
                {
                    listener.Stop();
                }
                catch (Exception)
                {
                }
            }
        }

        throw new CheckFailure($"No free loopback port in lane D range {LaneDPortMin}-{LaneDPortMax}.");
    }

    private static int PickFreeEphemeralPort(params int[] exclude)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (!exclude.Contains(port))
            {
                return port;
            }
        }

        throw new CheckFailure("Could not allocate a distinct ephemeral loopback port.");
    }

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile) ?? throw new CheckFailure("Cannot resolve source directory.");
        var root = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        if (!File.Exists(Path.Combine(root, "ocr-service", "src", "Host", "GoldSettle.Ocr.Host.csproj")))
        {
            throw new CheckFailure($"Cannot locate repository root from '{directory}'.");
        }

        return root;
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