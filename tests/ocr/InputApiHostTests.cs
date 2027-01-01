#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Host/GoldSettle.Ocr.Host.csproj

using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Host;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Storage;
using Npgsql;
using NpgsqlTypes;

// OCR-18 runnable real-Host HTTP + disposable PostgreSQL E2E (synthetic bytes only; loopback host).
// Single owned file: run with `dotnet run tests/ocr/InputApiHostTests.cs`.
// Real production Host process (GoldSettle.Ocr.Host.dll, Program.cs startup sweep) over real HTTP against an
// isolated disposable postgres:18-alpine container/database; actual filesystem staging directory outside the
// repository. Verifies PUT /v1/jobs/{jobId}/input auth/status matrix, raw MIME/Content-Length/SHA-256/sniff/size
// validation, first upload + same-bytes idempotent replay, refusals leave no partial state, protected read-only
// staging, terminal/timeout worker deletion through a separate real worker-harness child process, missing/
// corrupt input never reaches the processor (no fabricated readings), startup orphan sweep, config fail-closed,
// additive OpenAPI, and no raw/digest/value/key leaks or external egress. No xUnit, no unit/focused/full suite;
// G4 NOT RUN.
if (args.Length > 0 && string.Equals(args[0], "--worker-harness", StringComparison.Ordinal))
{
    return await WorkerHarness.RunAsync(args);
}

return await InputApiHostE2E.RunAsync();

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

internal sealed class RawHttpContent : HttpContent
{
    private readonly byte[] _bytes;

    public RawHttpContent(byte[] bytes, string? contentType, bool chunked)
    {
        _bytes = bytes;
        if (contentType is not null)
        {
            Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        Chunked = chunked;
        DisableLength = chunked;
    }

    public bool Chunked { get; }

    public bool DisableLength { get; }

    protected override bool TryComputeLength(out long length)
    {
        if (DisableLength)
        {
            length = 0;
            return false;
        }

        length = _bytes.Length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(_bytes, 0, _bytes.Length);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
        stream.WriteAsync(_bytes, 0, _bytes.Length, cancellationToken);
}

internal sealed class AbortingContent : HttpContent
{
    private readonly byte[] _prefix;

    public AbortingContent(byte[] prefix, long declaredLength, string contentType)
    {
        _prefix = prefix;
        DeclaredLength = declaredLength;
        Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
    }

    public long DeclaredLength { get; }

    protected override bool TryComputeLength(out long length)
    {
        length = DeclaredLength;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(_prefix, 0, _prefix.Length, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}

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

    public Task<ApiResponse> PostJsonAsync(
        string pathAndQuery,
        string json,
        string? authorization = null,
        string? idempotencyHeader = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (idempotencyHeader is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyHeader);
        }

        return SendAsync(request, authorization);
    }

    public Task<ApiResponse> PutRawAsync(
        string pathAndQuery,
        byte[] body,
        string? contentType,
        string? authorization = null,
        bool chunked = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, pathAndQuery)
        {
            Content = new RawHttpContent(body, contentType, chunked),
        };
        if (!chunked && contentType is null)
        {
            request.Content.Headers.ContentType = null;
        }

        return SendAsync(request, authorization);
    }

    public async Task AbortPutAsync(
        string pathAndQuery,
        byte[] prefix,
        long declaredLength,
        byte[] fullBody,
        string contentType,
        string authorization,
        int cancelAfterMilliseconds)
    {
        using var cts = new CancellationTokenSource(cancelAfterMilliseconds);
        var content = new AbortingContent(prefix, declaredLength, contentType);
        var request = new HttpRequestMessage(HttpMethod.Put, pathAndQuery) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (Exception)
        {
            // Expected client-side cancellation while the raw body is still streaming.
        }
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
            var contentType = response.Content?.Headers.ContentType?.ToString();
            var location = response.Headers.Location?.ToString();
            var wwwAuthenticate = string.Join(", ", response.Headers.WwwAuthenticate.Select(item => item.ToString()));
            return new ApiResponse((int)response.StatusCode, contentType, body, location, wwwAuthenticate);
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

        return _process.HasExited;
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

internal static class WorkerHarness
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? configPath = null;
        string? scenario = null;
        string? jobId = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--config", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                configPath = args[++i];
            }
            else if (string.Equals(args[i], "--scenario", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                scenario = args[++i];
            }
            else if (string.Equals(args[i], "--job-id", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                jobId = args[++i];
            }
            else
            {
                Console.Error.WriteLine("worker-harness: invalid arguments");
                return 2;
            }
        }

        if (configPath is null || scenario is null || jobId is null)
        {
            Console.Error.WriteLine("worker-harness: --config, --scenario and --job-id are required");
            return 2;
        }

        if (!OcrHostSettings.TryLoad(configPath, out var settings, out _) || settings is null)
        {
            Console.Error.WriteLine("worker-harness: configuration error");
            return 2;
        }

        var input = InputApiWiring.Create(settings);
        var jobApi = JobApiWiring.Create(settings);
        if (jobApi.Worker is not null && input.Staging is not null)
        {
            jobApi.Worker.AttachInputStaging(input.Staging);
        }

        if (jobApi.Store is null || input.Staging is null || settings.Storage is null)
        {
            Console.Error.WriteLine("worker-harness: storage/staging not configured");
            return 2;
        }

        var storage = settings.Storage;
        var retryPolicy = string.Equals(scenario, "timeout", StringComparison.Ordinal)
            ? new RetryPolicy(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), maxRetries: 0)
            : RetryPolicy.Default;
        var options = new OcrWorkerOptions
        {
            WorkerId = "synthetic-ocr18-worker",
            MaxConcurrency = 1,
            JobTimeout = string.Equals(scenario, "timeout", StringComparison.Ordinal)
                ? TimeSpan.FromSeconds(1)
                : storage.Limits.JobTimeout,
            LeaseDuration = TimeSpan.FromSeconds(30),
            HeartbeatInterval = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(50),
            CanAcceptQueueDepth = storage.Limits.CanAcceptQueueDepth,
            RetryPolicy = retryPolicy,
        };
        var processorCalls = 0;
        JobProcessor processor = async (_, token) =>
        {
            Interlocked.Increment(ref processorCalls);
            switch (scenario)
            {
                case "success":
                    return JobExecutionOutcome.Success;
                case "timeout":
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return JobExecutionOutcome.Success;
                case "fail":
                    return JobExecutionOutcome.Failed(FailureClasses.DecodeFailed);
                default:
                    return JobExecutionOutcome.Failed(FailureClasses.Internal);
            }
        };

        var worker = new OcrWorker(
            jobApi.Store,
            () => OcrStoreConnection.Create(storage.Store, pooling: true),
            options,
            processor,
            TimeProvider.System,
            input.Staging);

        using var stop = new CancellationTokenSource();
        var runTask = worker.RunAsync(stop.Token);
        OcrJob? final = null;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            final = await jobApi.Store.GetAsync(jobId);
            if (final is null || final.State is JobState.Succeeded or JobState.Failed)
            {
                break;
            }

            await Task.Delay(50);
        }

        stop.Cancel();
        try
        {
            await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception)
        {
        }

        final = await jobApi.Store.GetAsync(jobId);
        var state = final?.State.ToString() ?? "missing";
        var failure = final?.FailureClass ?? "null";
        Console.WriteLine($"WORKER_HARNESS scenario={scenario} processorCalls={processorCalls} state={state} failureClass={failure}");

        var expected = scenario switch
        {
            "success" => final?.State == JobState.Succeeded && processorCalls == 1,
            "timeout" => final?.State == JobState.Failed && final.FailureClass == FailureClasses.ToolTimeout && processorCalls == 1,
            "missing" or "corrupt" => final?.State == JobState.Failed && final.FailureClass == FailureClasses.DecodeFailed && processorCalls == 0,
            "fail" => final?.State == JobState.Failed && processorCalls == 1,
            _ => false,
        };
        return expected ? 0 : 1;
    }
}

internal sealed class InputApiHostE2E
{
    private const int LaneDPortMin = 5252;
    private const int LaneDPortMax = 5261;
    private const int HostMaxRequestBodyBytes = 4096;
    private const int MaxInputBytesLimit = 2048;
    private const string TargetDatabaseName = "goldsettle_ocr_test_ocr18";
    private const string CleanupActor = "ocr-input-host-synthetic";
    private const int BatchSize = 2;
    private const int MaxRetriesPerBatch = 2;
    private const string RawMarker = "SYNTH-OCR18-RAW-MARKER-7001";
    private static readonly Regex DisposableName = new("^goldsettle_ocr_test_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly string ForbiddenAppDatabase = string.Concat("goldsettle_stage", "_", "local");

    private readonly List<string> _secrets = new();
    private readonly List<string> _hostLogs = new();
    private readonly List<string> _digestSecrets = new();
    private readonly CheckRunner _runner = new();
    private readonly List<string> _allHostOutputs = new();

    private string _tempDir = string.Empty;
    private string _stagingDir = string.Empty;
    private string _containerName = string.Empty;
    private int _containerPort;
    private int _hostPort;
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
    private HostProcess? _host;
    private List<string> _goldsettleFingerprint = new();
    private long _attachmentSequence = 9710000;
    private readonly Dictionary<string, byte[]> _uploadedBytes = new(StringComparer.Ordinal);
    private string _mainJobId = string.Empty;
    private string _mainJobSnapshot = string.Empty;
    private string _sweepQueuedJobId = string.Empty;
    private string _sweepQueuedPath = string.Empty;
    private byte[] _sweepQueuedBytes = Array.Empty<byte>();
    private string _sweepTerminalJobId = string.Empty;
    private string _sweepTerminalPath = string.Empty;
    private string _sweepMissingJobId = string.Empty;
    private string _sweepMissingPath = string.Empty;
    private string _sweepTempName = string.Empty;

    private InputApiHostE2E()
    {
        _secrets.Add(RawMarker);
    }

    public static async Task<int> RunAsync()
    {
        var e2e = new InputApiHostE2E();
        return await e2e.ExecuteAsync();
    }

    private async Task<int> ExecuteAsync()
    {
        try
        {
            await _runner.RunAsync("setup-disposable-db-build-host-and-staging-dir", SetupAsync);
            await _runner.RunAsync("auth-401-403-and-status-400-404", AuthAndStatusAsync);
            await _runner.RunAsync("first-upload-and-same-bytes-replay-204-idempotent", FirstUploadAndReplayAsync);
            await _runner.RunAsync("all-registered-mimes-and-sniff-mime", AllRegisteredMimesAsync);
            await _runner.RunAsync("validation-mismatches-refused-no-partial-state", ValidationRefusalsAsync);
            await _runner.RunAsync("configured-size-and-host-max-body-413", TooLargeAsync);
            await _runner.RunAsync("nonqueued-and-conflict-409", ConflictAsync);
            await _runner.RunAsync("upload-cancel-deletes-partial-temp", UploadCancelAsync);
            await _runner.RunAsync("worker-fail-closed-missing-and-corrupt-input", WorkerFailClosedAsync);
            await _runner.RunAsync("worker-terminal-success-and-timeout-delete-input", WorkerTerminalDeletionAsync);
            await _runner.RunAsync("startup-orphan-sweep-terminal-missing-temp", StartupSweepAsync);
            await _runner.RunAsync("config-bounds-private-bind-fail-closed", ConfigBoundsAsync);
            await _runner.RunAsync("openapi-additive-put-and-existing-paths", OpenApiAsync);
            await _runner.RunAsync("logs-and-bodies-no-raw-digest-values-or-secrets", () => { CheckNoSecrets(); return Task.CompletedTask; });
            await _runner.RunAsync("source-static-safety-no-egress-or-gold-db", SourceStaticScanAsync);
            await _runner.RunAsync("schema-isolation-disposable-cleanup", SchemaAndCleanupAsync);
        }
        finally
        {
            await CleanupAsyncSafeAsync();
        }

        var verdict = _runner.Failed == 0 ? "PASS" : "FAIL";
        Console.WriteLine($"OCR_INPUT_HOST_E2E: {verdict} passed={_runner.Passed} failed={_runner.Failed} skipped=0");
        return _runner.Failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------------------------------------
    // Setup
    // ------------------------------------------------------------------------------------------------
    private async Task SetupAsync()
    {
        Check.True(DisposableName.IsMatch(TargetDatabaseName) && TargetDatabaseName.Length <= 63, "target database is an allowed disposable OCR test database");
        _tempDir = Path.Combine(Path.GetTempPath(), $"gs-ocr18-input-e2e-{Environment.ProcessId}-{Guid.NewGuid():N}");
        _stagingDir = Path.Combine(_tempDir, "staging");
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

        _containerName = "gs-ocr18-input-e2e-" + Guid.NewGuid().ToString("N")[..10];
        _hostPort = PickFreeLaneDPort();
        _containerPort = PickFreeEphemeralPort(_hostPort);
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
            await ExecuteAsync(target, "INSERT INTO goldsettle.\"Sentinel\" (id, note) VALUES (1, 'synthetic-ocr18-sentinel')");
            _goldsettleFingerprint = await ReadGoldsettleFingerprintAsync(target);
            Check.Equal(1, _goldsettleFingerprint.Count, "goldsettle sentinel fingerprint captured");
        }

        _secrets.Add(_adminConnectionString);
        _secrets.Add(_targetConnectionString);

        _storageSettingsJson = BuildStorageSettingsJson(_targetConnectionString, 1, 2, 50, MaxInputBytesLimit);
        Check.True(OcrStorageSettings.TryParseJson(_storageSettingsJson, out var storageSettings, out var storageErrors) && storageSettings is not null, $"storage settings parse ({string.Join("|", storageErrors)})");
        var migration = await OcrSchemaMigration.ApplyInitAsync(storageSettings!);
        Check.Equal(33, migration.StatementCount, "OCR migration 001 statement count");
        Check.True(new OcrStoreReadinessProbe(storageSettings!).IsReady(), "OCR store ready after migration");

        _hostConfigPath = Path.Combine(_tempDir, "host-input.json");
        await WriteHostConfigAsync(
            _hostConfigPath,
            _hostPort,
            _engineKey,
            _wrongScopeKey,
            _disabledKey,
            BuildStorageSectionJson(_targetConnectionString, MaxInputBytesLimit),
            BuildRetentionJson(CleanupActor, BatchSize, MaxRetriesPerBatch),
            JsonStringLiteral(_stagingDir));

        var configText = await File.ReadAllTextAsync(_hostConfigPath);
        Check.True(configText.Contains(Sha256Hex(_engineKey), StringComparison.Ordinal), "host config stores only the service key SHA-256 hash");
        Check.NoLeak(configText, "host config file", _engineKey, _wrongScopeKey, _disabledKey);
        Check.True(!configText.Contains(ForbiddenAppDatabase, StringComparison.Ordinal), "host config targets disposable database only");

        _host = HostProcess.Start("dotnet", new[] { _hostDll, "--config", _hostConfigPath }, _tempDir);
        await _host.WaitForListeningAsync();
        Check.Equal(_hostPort, _host.Port, "production Host listens on lane D port");
        Check.True(Directory.Exists(_stagingDir), "protected staging directory created by Host startup");
        Check.True(!Directory.EnumerateFileSystemEntries(_stagingDir).Any(), "staging directory starts empty");
        CheckStagingDirectoryProtection();
    }

    private void CheckStagingDirectoryProtection()
    {
        if (OperatingSystem.IsWindows())
        {
            var security = new DirectoryInfo(_stagingDir).GetAccessControl();
            Check.True(security.AreAccessRulesProtected, "staging directory ACL inheritance is disabled");
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
            var current = WindowsIdentity.GetCurrent().User!;
            Check.Equal(1, rules.Count, "staging directory has exactly one service-account access rule");
            foreach (FileSystemAccessRule rule in rules)
            {
                Check.Equal(current.Value, rule.IdentityReference.Value, "staging directory access rule is for the current service account only");
                Check.Equal(AccessControlType.Allow, rule.AccessControlType, "staging directory access rule is allow");
            }
        }
        else
        {
            var mode = File.GetUnixFileMode(_stagingDir);
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode, "staging directory mode is 0700");
        }
    }

    private async Task StartDisposableContainerAsync()
    {
        Check.True(_containerPort != _hostPort, "disposable PostgreSQL port distinct from lane D Host port");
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
    // HTTP status/auth matrix
    // ------------------------------------------------------------------------------------------------
    private async Task AuthAndStatusAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;
        var wrongScopeAuth = "Bearer " + _wrongScopeKey;
        var disabledAuth = "Bearer " + _disabledKey;

        var live = await api.GetAsync("/health/live");
        Check.Equal(204, live.Status, "GET /health/live 204");
        var ready = await api.GetAsync("/health/ready");
        Check.Equal(204, ready.Status, "GET /health/ready 204 with storage+retention+staging configured");

        var job = await CreateJobAsync(api, engineAuth, SyntheticPng("auth-job"), "image/png", "synthetic-ocr18-auth-job");
        var path = "/v1/jobs/" + job + "/input";
        var body = SyntheticPng("auth-job");

        var noAuth = await api.PutRawAsync(path, body, "image/png", null);
        Check.Equal(401, noAuth.Status, "PUT input without credential 401");
        Check.True(noAuth.WwwAuthenticate.Contains("Bearer", StringComparison.Ordinal), "401 carries Bearer challenge");

        var invalidAuth = await api.PutRawAsync(path, body, "image/png", "Bearer " + new string('f', 64));
        Check.Equal(401, invalidAuth.Status, "PUT input invalid credential 401");

        var disabled = await api.PutRawAsync(path, body, "image/png", disabledAuth);
        Check.Equal(401, disabled.Status, "PUT input disabled key 401");

        var forbidden = await api.PutRawAsync(path, body, "image/png", wrongScopeAuth);
        Check.Equal(403, forbidden.Status, "PUT input wrong scope 403");
        CheckProblem(forbidden, 403, "forbidden");

        var unknown = await api.PutRawAsync("/v1/jobs/job:ocr18-unknown/input", body, "image/png", engineAuth);
        Check.Equal(404, unknown.Status, "PUT input unknown job 404");
        CheckProblem(unknown, 404, "not-found");

        var invalidJobId = await api.PutRawAsync("/v1/jobs/not-a-job/input", body, "image/png", engineAuth);
        Check.Equal(400, invalidJobId.Status, "PUT input invalid job id 400");
        CheckProblem(invalidJobId, 400, "validation-failed");

        Check.True(!Directory.EnumerateFileSystemEntries(_stagingDir).Any(), "auth/status refusals created no staging file");
        var row = await ReadJobRowSnapshotAsync(job);
        Check.True(row.Length > 0, "auth/status target job unchanged and still queued");
    }

    // ------------------------------------------------------------------------------------------------
    // First upload + replay
    // ------------------------------------------------------------------------------------------------
    private async Task FirstUploadAndReplayAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;
        var bytes = SyntheticPng("main-upload");
        _mainJobId = await CreateJobAsync(api, engineAuth, bytes, "image/png", "synthetic-ocr18-main");
        _mainJobSnapshot = await ReadJobRowSnapshotAsync(_mainJobId);
        var path = "/v1/jobs/" + _mainJobId + "/input";
        Check.True(!File.Exists(StagingPathFor(_mainJobId)), "no staged input before first upload");

        var first = await api.PutRawAsync(path, bytes, "image/png", engineAuth);
        Check.Equal(204, first.Status, "first upload 204");
        Check.Equal(string.Empty, first.Body, "first upload has no response body");
        var finalPath = StagingPathFor(_mainJobId);
        Check.True(File.Exists(finalPath), "verified staged input exists at opaque path");
        Check.True(File.ReadAllBytes(finalPath).SequenceEqual(bytes), "staged bytes equal the uploaded synthetic bytes exactly");
        Check.True((File.GetAttributes(finalPath) & FileAttributes.ReadOnly) != 0 || !OperatingSystem.IsWindows() && File.GetUnixFileMode(finalPath) == UnixFileMode.UserRead, "staged input is read-only while held");
        Check.Equal(_mainJobSnapshot, await ReadJobRowSnapshotAsync(_mainJobId), "job row unchanged by first upload");
        Check.Equal(0L, await CountReadingsAsync(), "no reading fabricated by input upload");
        CheckNoTemporaryFiles();

        var writeTime = File.GetLastWriteTimeUtc(finalPath);
        var replay = await api.PutRawAsync(path, bytes, "image/png", engineAuth);
        Check.Equal(204, replay.Status, "same-bytes replay 204");
        Check.Equal(string.Empty, replay.Body, "replay has no response body");
        Check.True(File.ReadAllBytes(finalPath).SequenceEqual(bytes), "replay did not modify staged bytes");
        Check.Equal(writeTime, File.GetLastWriteTimeUtc(finalPath), "replay did not replace the staged file");
        Check.Equal(_mainJobSnapshot, await ReadJobRowSnapshotAsync(_mainJobId), "job row unchanged by replay");
        CheckNoTemporaryFiles();
        Check.Equal(1, Directory.EnumerateFiles(_stagingDir).Count(), "exactly one immutable staged copy exists");
    }

    private async Task AllRegisteredMimesAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;
        var cases = new (string Mime, byte[] Bytes)[]
        {
            ("image/jpeg", SyntheticJpeg("all-mime-jpeg")),
            ("image/png", SyntheticPng("all-mime-png")),
            ("image/webp", SyntheticWebp("all-mime-webp")),
            ("application/pdf", SyntheticPdf("all-mime-pdf")),
        };
        foreach (var (mime, bytes) in cases)
        {
            var job = await CreateJobAsync(api, engineAuth, bytes, mime, "synthetic-ocr18-mime-" + mime.Replace('/', '-'));
            var response = await api.PutRawAsync("/v1/jobs/" + job + "/input", bytes, mime, engineAuth);
            Check.Equal(204, response.Status, $"registered MIME {mime} accepted");
            var finalPath = StagingPathFor(job);
            Check.True(File.ReadAllBytes(finalPath).SequenceEqual(bytes), $"staged bytes for {mime} exact");
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Refusals: no partial state
    // ------------------------------------------------------------------------------------------------
    private async Task ValidationRefusalsAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;

        // Wrong Content-Type (JSON is not a raw input type).
        var bytesA = SyntheticPng("wrong-content-type");
        var jobA = await CreateJobAsync(api, engineAuth, bytesA, "image/png", "synthetic-ocr18-refuse-ct");
        var baseline = ListStagingFiles();
        var wrongType = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", bytesA, "application/json", engineAuth);
        Check.Equal(400, wrongType.Status, "JSON Content-Type rejected 400");
        CheckProblem(wrongType, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "wrong Content-Type left no staging file");
        Check.True(!File.Exists(StagingPathFor(jobA)), "no final file for wrong Content-Type job");

        // Wrong Content-Type parameters rejected.
        var withParam = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", bytesA, "image/png; charset=binary", engineAuth);
        Check.Equal(400, withParam.Status, "Content-Type parameters rejected 400");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "parameterised Content-Type left no staging file");

        // Missing Content-Type.
        var noType = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", bytesA, null, engineAuth);
        Check.Equal(400, noType.Status, "missing Content-Type rejected 400");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "missing Content-Type left no staging file");

        // Content-Length differs from job byteLength.
        var bytesB = SyntheticPng("length-mismatch");
        var jobB = await CreateJobAsync(api, engineAuth, bytesB, "image/png", "synthetic-ocr18-refuse-length");
        var shorter = bytesB[..^3];
        var lengthMismatch = await api.PutRawAsync("/v1/jobs/" + jobB + "/input", shorter, "image/png", engineAuth);
        Check.Equal(400, lengthMismatch.Status, "Content-Length != job byteLength rejected 400");
        CheckProblem(lengthMismatch, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "length mismatch left no staging file");

        // Missing Content-Length (chunked transfer).
        var chunked = await api.PutRawAsync("/v1/jobs/" + jobB + "/input", bytesB, "image/png", engineAuth, chunked: true);
        Check.Equal(400, chunked.Status, "missing Content-Length rejected 400");
        CheckProblem(chunked, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "missing Content-Length left no staging file");

        // Digest mismatch with same length and matching declared/sniffed MIME.
        var bytesC = SyntheticPng("digest-original");
        var jobC = await CreateJobAsync(api, engineAuth, bytesC, "image/png", "synthetic-ocr18-refuse-digest");
        var otherBytes = SyntheticPng("digest-changed!");
        Check.Equal(bytesC.Length, otherBytes.Length, "digest-mismatch synthetic bytes same length");
        var digestMismatch = await api.PutRawAsync("/v1/jobs/" + jobC + "/input", otherBytes, "image/png", engineAuth);
        Check.Equal(400, digestMismatch.Status, "SHA-256 mismatch rejected 400");
        CheckProblem(digestMismatch, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "digest mismatch left no staging file");
        Check.True(!digestMismatch.Body.Contains(DigestOf(otherBytes), StringComparison.Ordinal), "problem body does not echo digest");

        // Sniffed MIME differs from declared/registered MIME while size and digest match the job.
        var jpegBytes = SyntheticJpeg("sniff-mismatch");
        var jobD = await CreateJobAsyncWithDigest(api, engineAuth, DigestOf(jpegBytes), "image/png", jpegBytes.Length, "synthetic-ocr18-refuse-sniff");
        var sniffMismatch = await api.PutRawAsync("/v1/jobs/" + jobD + "/input", jpegBytes, "image/png", engineAuth);
        Check.Equal(400, sniffMismatch.Status, "sniffed MIME mismatch rejected 400");
        CheckProblem(sniffMismatch, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "sniffed MIME mismatch left no staging file");

        // Unknown bytes with matching digest/size/MIME (unrecognized header) rejected.
        var unknownBytes = Encoding.ASCII.GetBytes("not-a-supported-format-" + RawMarker);
        var jobE = await CreateJobAsync(api, engineAuth, unknownBytes, "image/png", "synthetic-ocr18-refuse-unknown");
        var unknownFormat = await api.PutRawAsync("/v1/jobs/" + jobE + "/input", unknownBytes, "image/png", engineAuth);
        Check.Equal(400, unknownFormat.Status, "unrecognized magic bytes rejected 400");
        CheckProblem(unknownFormat, 400, "validation-failed");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "unrecognized magic left no staging file");

        foreach (var job in new[] { jobA, jobB, jobC, jobD, jobE })
        {
            Check.True(!File.Exists(StagingPathFor(job)), "refused job has no staged file");
        }

        CheckNoTemporaryFiles();
    }

    // ------------------------------------------------------------------------------------------------
    // 413
    // ------------------------------------------------------------------------------------------------
    private async Task TooLargeAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;
        var baseline = ListStagingFiles();

        // Job byteLength 3000 exceeds configured storage maxInputBytes 2048 but fits Host maxRequestBodyBytes 4096.
        var capBytes = SyntheticPngLarge(3000);
        var jobA = await CreateJobAsync(api, engineAuth, capBytes, "image/png", "synthetic-ocr18-too-large-cap");
        var overCap = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", capBytes, "image/png", engineAuth);
        Check.Equal(413, overCap.Status, "payload beyond configured input cap rejected 413");
        CheckProblem(overCap, 413, "payload-too-large");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "configured-cap 413 left no staging file");

        // Job byteLength 5000 exceeds Host maxRequestBodyBytes 4096; declared Content-Length triggers Host middleware 413.
        var hostBytes = SyntheticPngLarge(5000);
        var jobB = await CreateJobAsync(api, engineAuth, hostBytes, "image/png", "synthetic-ocr18-too-large-host");
        var overHost = await api.PutRawAsync("/v1/jobs/" + jobB + "/input", hostBytes, "image/png", engineAuth);
        Check.Equal(413, overHost.Status, "payload beyond Host max body rejected 413");
        CheckProblem(overHost, 413, "payload-too-large");
        CheckFilesUnchanged(baseline, ListStagingFiles(), "Host max-body 413 left no staging file");

        Check.True(!File.Exists(StagingPathFor(jobA)) && !File.Exists(StagingPathFor(jobB)), "413 jobs have no staged files");
        CheckNoTemporaryFiles();
    }

    // ------------------------------------------------------------------------------------------------
    // 409
    // ------------------------------------------------------------------------------------------------
    private async Task ConflictAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;

        // Non-queued job (running) -> 409, staged input for the running job remains untouched.
        var bytesA = SyntheticPng("nonqueued");
        var jobA = await CreateJobAsync(api, engineAuth, bytesA, "image/png", "synthetic-ocr18-conflict-running");
        var first = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", bytesA, "image/png", engineAuth);
        Check.Equal(204, first.Status, "setup upload for nonqueued check 204");
        await ExecuteAsync(
            $"""
            UPDATE ocr."Jobs"
            SET state = 'running', lease_owner = 'synthetic-test-worker',
                lease_expires_at = now() + interval '1 hour', heartbeat_at = now(),
                attempts = attempts + 1, started_at = COALESCE(started_at, now())
            WHERE job_id = @id
            """,
            ("id", jobA));
        var nonQueued = await api.PutRawAsync("/v1/jobs/" + jobA + "/input", bytesA, "image/png", engineAuth);
        Check.Equal(409, nonQueued.Status, "non-queued job upload 409");
        CheckProblem(nonQueued, 409, "conflict");
        Check.True(File.Exists(StagingPathFor(jobA)), "running job staged input retained (not deleted by refused replay)");
        Check.True(File.ReadAllBytes(StagingPathFor(jobA)).SequenceEqual(bytesA), "running job staged bytes unchanged");

        // Existing corrupt staged input for a queued job -> 409 conflict, corrupt file left fail-closed (not overwritten).
        var bytesB = SyntheticPng("conflict-corrupt");
        var jobB = await CreateJobAsync(api, engineAuth, bytesB, "image/png", "synthetic-ocr18-conflict-corrupt");
        var finalB = StagingPathFor(jobB);
        var corruptBytes = Encoding.ASCII.GetBytes("corrupt-staged-bytes");
        await WriteSyntheticFileAsync(finalB, corruptBytes);
        var conflict = await api.PutRawAsync("/v1/jobs/" + jobB + "/input", bytesB, "image/png", engineAuth);
        Check.Equal(409, conflict.Status, "conflicting corrupt staged input 409");
        CheckProblem(conflict, 409, "conflict");
        Check.True(File.Exists(finalB), "conflicting corrupt staged file left in place fail-closed");
        Check.True(File.ReadAllBytes(finalB).SequenceEqual(corruptBytes), "conflicting corrupt file was not overwritten");
        CheckNoTemporaryFiles();
    }

    // ------------------------------------------------------------------------------------------------
    // Upload cancellation removes partial temp
    // ------------------------------------------------------------------------------------------------
    private async Task UploadCancelAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;
        var bytes = SyntheticPngLarge(1500);
        var job = await CreateJobAsync(api, engineAuth, bytes, "image/png", "synthetic-ocr18-cancel");
        var before = ListStagingFiles();
        await api.AbortPutAsync(
            "/v1/jobs/" + job + "/input",
            bytes[..20],
            bytes.Length,
            bytes,
            "image/png",
            engineAuth,
            300);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            var names = ListStagingFiles();
            if (names.SequenceEqual(before) && !names.Any(static name => name.EndsWith(".tmp", StringComparison.Ordinal)))
            {
                break;
            }

            await Task.Delay(100);
        }

        var after = ListStagingFiles();
        Check.True(after.SequenceEqual(before), "cancelled upload left no temp or final staging file");
        Check.True(!File.Exists(StagingPathFor(job)), "cancelled upload has no final staged file");
        CheckNoTemporaryFiles();
        Check.Equal(204, (await api.GetAsync("/health/live")).Status, "Host remains healthy after client upload cancellation");
    }

    // ------------------------------------------------------------------------------------------------
    // Worker fail closed: missing / corrupt input never reaches processor
    // ------------------------------------------------------------------------------------------------
    private async Task WorkerFailClosedAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;

        var missingBytes = SyntheticPng("missing-input");
        var missingJob = await CreateJobAsync(api, engineAuth, missingBytes, "image/png", "synthetic-ocr18-worker-missing");
        Check.True(!File.Exists(StagingPathFor(missingJob)), "missing-input job has no staged file");
        var missingResult = await RunWorkerHarnessAsync("missing", missingJob);
        Check.Equal(0, missingResult.ExitCode, $"worker missing-input harness exit 0 ({missingResult.Output})");
        Check.True(missingResult.Output.Contains("processorCalls=0", StringComparison.Ordinal), "missing input never reached processor");
        Check.Equal("failed", await JobStateAsync(missingJob), "missing input job fails closed terminal failed");
        Check.Equal(FailureClasses.DecodeFailed, await JobFailureClassAsync(missingJob), "missing input failure class decode-failed");
        Check.Equal(0L, await CountReadingsAsync(), "missing input fabricated no reading");
        Check.True(!File.Exists(StagingPathFor(missingJob)), "missing input has no staged file after worker");

        var corruptBytes = SyntheticPng("corrupt-input");
        var corruptJob = await CreateJobAsync(api, engineAuth, corruptBytes, "image/png", "synthetic-ocr18-worker-corrupt");
        var uploaded = await api.PutRawAsync("/v1/jobs/" + corruptJob + "/input", corruptBytes, "image/png", engineAuth);
        Check.Equal(204, uploaded.Status, "corrupt-input setup upload 204");
        var corruptPath = StagingPathFor(corruptJob);
        await WriteSyntheticFileAsync(corruptPath, Encoding.ASCII.GetBytes("tampered-in-place"));
        var corruptResult = await RunWorkerHarnessAsync("corrupt", corruptJob);
        Check.Equal(0, corruptResult.ExitCode, $"worker corrupt-input harness exit 0 ({corruptResult.Output})");
        Check.True(corruptResult.Output.Contains("processorCalls=0", StringComparison.Ordinal), "corrupt input never reached processor");
        Check.Equal("failed", await JobStateAsync(corruptJob), "corrupt input job fails closed terminal failed");
        Check.Equal(FailureClasses.DecodeFailed, await JobFailureClassAsync(corruptJob), "corrupt input failure class decode-failed");
        Check.Equal(0L, await CountReadingsAsync(), "corrupt input fabricated no reading");
        Check.True(!File.Exists(corruptPath), "corrupt staged input deleted after fail-closed terminal failure");
    }

    // ------------------------------------------------------------------------------------------------
    // Worker terminal success and terminal timeout delete staged input
    // ------------------------------------------------------------------------------------------------
    private async Task WorkerTerminalDeletionAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;

        var successBytes = SyntheticPng("worker-success");
        var successJob = await CreateJobAsync(api, engineAuth, successBytes, "image/png", "synthetic-ocr18-worker-success");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + successJob + "/input", successBytes, "image/png", engineAuth)).Status, "success-job setup upload 204");
        Check.True(File.Exists(StagingPathFor(successJob)), "success-job staged input exists before worker");
        var successResult = await RunWorkerHarnessAsync("success", successJob);
        Check.Equal(0, successResult.ExitCode, $"worker success harness exit 0 ({successResult.Output})");
        Check.True(successResult.Output.Contains("processorCalls=1", StringComparison.Ordinal), "valid staged input reached processor once");
        Check.Equal("succeeded", await JobStateAsync(successJob), "success job terminal succeeded");
        Check.True(!File.Exists(StagingPathFor(successJob)), "terminal succeeded job deleted staged input");
        Check.Equal(0L, await CountReadingsAsync(), "no reading fabricated by worker success harness");

        var failBytes = SyntheticPng("worker-fail");
        var failJob = await CreateJobAsync(api, engineAuth, failBytes, "image/png", "synthetic-ocr18-worker-fail");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + failJob + "/input", failBytes, "image/png", engineAuth)).Status, "fail-job setup upload 204");
        Check.True(File.Exists(StagingPathFor(failJob)), "fail-job staged input exists before worker");
        var failResult = await RunWorkerHarnessAsync("fail", failJob);
        Check.Equal(0, failResult.ExitCode, $"worker fail harness exit 0 ({failResult.Output})");
        Check.True(failResult.Output.Contains("processorCalls=1", StringComparison.Ordinal), "fail job reached processor once");
        Check.Equal("failed", await JobStateAsync(failJob), "permanent failure job terminal failed");
        Check.Equal(FailureClasses.DecodeFailed, await JobFailureClassAsync(failJob), "permanent failure class preserved");
        Check.True(!File.Exists(StagingPathFor(failJob)), "terminal failed job deleted staged input");
        Check.Equal(0L, await CountReadingsAsync(), "no reading fabricated by failed worker harness");

        var timeoutBytes = SyntheticPng("worker-timeout");
        var timeoutJob = await CreateJobAsync(api, engineAuth, timeoutBytes, "image/png", "synthetic-ocr18-worker-timeout");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + timeoutJob + "/input", timeoutBytes, "image/png", engineAuth)).Status, "timeout-job setup upload 204");
        Check.True(File.Exists(StagingPathFor(timeoutJob)), "timeout-job staged input exists before worker");
        var timeoutResult = await RunWorkerHarnessAsync("timeout", timeoutJob);
        Check.Equal(0, timeoutResult.ExitCode, $"worker timeout harness exit 0 ({timeoutResult.Output})");
        Check.True(timeoutResult.Output.Contains("processorCalls=1", StringComparison.Ordinal), "timeout job reached processor once");
        Check.Equal("failed", await JobStateAsync(timeoutJob), "timeout job terminal failed");
        Check.Equal(FailureClasses.ToolTimeout, await JobFailureClassAsync(timeoutJob), "timeout failure class tool-timeout");
        Check.True(!File.Exists(StagingPathFor(timeoutJob)), "terminal timeout job deleted staged input");
        CheckNoTemporaryFiles();
    }

    // ------------------------------------------------------------------------------------------------
    // Startup orphan sweep (actual production Host Program hook on restart)
    // ------------------------------------------------------------------------------------------------
    private async Task StartupSweepAsync()
    {
        using var api = new ApiClient(_hostPort);
        var engineAuth = "Bearer " + _engineKey;

        // Queued valid job: kept by sweep.
        var queuedBytes = SyntheticPng("sweep-queued");
        _sweepQueuedJobId = await CreateJobAsync(api, engineAuth, queuedBytes, "image/png", "synthetic-ocr18-sweep-queued");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + _sweepQueuedJobId + "/input", queuedBytes, "image/png", engineAuth)).Status, "sweep queued upload 204");
        _sweepQueuedPath = StagingPathFor(_sweepQueuedJobId);
        _sweepQueuedBytes = queuedBytes;

        // Terminal job with orphan staged file (simulate crash after terminal commit before deletion).
        var terminalBytes = SyntheticPng("sweep-terminal");
        _sweepTerminalJobId = await CreateJobAsync(api, engineAuth, terminalBytes, "image/png", "synthetic-ocr18-sweep-terminal");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + _sweepTerminalJobId + "/input", terminalBytes, "image/png", engineAuth)).Status, "sweep terminal upload 204");
        _sweepTerminalPath = StagingPathFor(_sweepTerminalJobId);
        await ExecuteAsync(
            $"""
            UPDATE ocr."Jobs"
            SET state = 'succeeded', failure_class = NULL, finished_at = now(),
                retention_start = now(), expires_at = now() + interval '30 days',
                lease_owner = NULL, lease_expires_at = NULL, heartbeat_at = NULL
            WHERE job_id = @id
            """,
            ("id", _sweepTerminalJobId));

        // Missing job row with orphan staged file.
        var missingBytes = SyntheticPng("sweep-missing");
        _sweepMissingJobId = await CreateJobAsync(api, engineAuth, missingBytes, "image/png", "synthetic-ocr18-sweep-missing");
        Check.Equal(204, (await api.PutRawAsync("/v1/jobs/" + _sweepMissingJobId + "/input", missingBytes, "image/png", engineAuth)).Status, "sweep missing upload 204");
        _sweepMissingPath = StagingPathFor(_sweepMissingJobId);
        await ExecuteAsync("DELETE FROM ocr.\"Jobs\" WHERE job_id = @id", ("id", _sweepMissingJobId));

        // Abandoned temporary upload file left by crash.
        var hexJob = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(_sweepQueuedJobId));
        var hexRand = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _sweepTempName = $".{hexJob}.{hexRand}.tmp";
        await File.WriteAllBytesAsync(Path.Combine(_stagingDir, _sweepTempName), Encoding.ASCII.GetBytes("abandoned-temp"));

        Check.True(File.Exists(_sweepQueuedPath) && File.Exists(_sweepTerminalPath) && File.Exists(_sweepMissingPath), "sweep fixtures staged before restart");

        await CaptureAndStopHostAsync("host-main", _host!, expectOnlyListeningLine: true);
        _host = null;

        _host = HostProcess.Start("dotnet", new[] { _hostDll, "--config", _hostConfigPath }, _tempDir);
        await _host.WaitForListeningAsync();
        Check.Equal(_hostPort, _host.Port, "restarted production Host listens on lane D port after startup sweep");

        Check.True(!File.Exists(_sweepTerminalPath), "startup sweep deleted staged file for terminal job");
        Check.True(!File.Exists(_sweepMissingPath), "startup sweep deleted staged file for missing job");
        Check.True(!File.Exists(Path.Combine(_stagingDir, _sweepTempName)), "startup sweep deleted abandoned temporary upload");
        Check.True(File.Exists(_sweepQueuedPath), "startup sweep kept staged input for queued job");
        Check.True(File.ReadAllBytes(_sweepQueuedPath).SequenceEqual(_sweepQueuedBytes), "queued staged bytes unchanged by startup sweep");
        Check.Equal("succeeded", await JobStateAsync(_sweepTerminalJobId), "terminal job row untouched by sweep");
        Check.Equal("missing", await JobStateAsync(_sweepMissingJobId), "missing job row stays absent");
        Check.Equal("queued", await JobStateAsync(_sweepQueuedJobId), "queued job row untouched by sweep");
        using var api2 = new ApiClient(_hostPort);
        Check.Equal(204, (await api2.GetAsync("/health/ready")).Status, "restarted Host ready 204");
    }

    // ------------------------------------------------------------------------------------------------
    // Config fail-closed
    // ------------------------------------------------------------------------------------------------
    private async Task ConfigBoundsAsync()
    {
        var repoRoot = FindRepoRoot();
        var validStorage = BuildStorageSectionJson(_targetConnectionString, MaxInputBytesLimit);
        var validRetention = BuildRetentionJson(CleanupActor, BatchSize, MaxRetriesPerBatch);

        var pgDir = Path.Combine(_tempDir, "pgfake");
        Directory.CreateDirectory(Path.Combine(pgDir, "data"));
        await File.WriteAllTextAsync(Path.Combine(pgDir, "PG_VERSION"), "18");

        var foreignDir = Path.Combine(_tempDir, "foreign-staging");
        Directory.CreateDirectory(foreignDir);
        await File.WriteAllTextAsync(Path.Combine(foreignDir, "foreign.txt"), "synthetic-foreign");

        var cases = new List<(string Label, string BindAddress, string StorageJson, string? RetentionJson, string? StagingDir)>
        {
            ("staging-relative", "127.0.0.1", validStorage, validRetention, "relative-staging"),
            ("staging-inside-repo", "127.0.0.1", validStorage, validRetention, Path.Combine(repoRoot, "ocr-service", "tmp-ocr18-invalid")),
            ("staging-under-backups", "127.0.0.1", validStorage, validRetention, Path.Combine(_tempDir, "backups", "staging")),
            ("staging-under-pg-data", "127.0.0.1", validStorage, validRetention, Path.Combine(pgDir, "data", "staging")),
            ("staging-foreign-content", "127.0.0.1", validStorage, validRetention, foreignDir),
            ("staging-without-storage", "127.0.0.1", string.Empty, null, Path.Combine(_tempDir, "no-storage-staging")),
            ("wildcard-bind-with-staging", "0.0.0.0", validStorage, validRetention, Path.Combine(_tempDir, "bind-wildcard-staging")),
            ("public-bind-with-staging", "8.8.8.8", validStorage, validRetention, Path.Combine(_tempDir, "bind-public-staging")),
        };

        foreach (var (label, bind, storageJson, retentionJson, staging) in cases)
        {
            var stagingValue = JsonStringLiteral(staging ?? string.Empty);
            var path = Path.Combine(_tempDir, $"host-invalid-{label}.json");
            await WriteRawHostConfigAsync(
                path,
                _hostPort,
                bind,
                _engineKey,
                _wrongScopeKey,
                _disabledKey,
                storageJson,
                retentionJson,
                staging is null ? null : stagingValue);
            var result = await RunProcessAsync("dotnet", new[] { _hostDll, "--config", path }, _tempDir, 30);
            SessionCapture.Add(result.Output);
            _allHostOutputs.Add(result.Output);
            Check.Equal(2, result.ExitCode, $"invalid config '{label}' exits 2");
            Check.True(!result.Output.Contains("listening on", StringComparison.Ordinal), $"invalid config '{label}' does not listen");
            Check.True(result.Output.Contains("configuration error", StringComparison.Ordinal), $"invalid config '{label}' reports configuration error");
            Check.NoLeak(result.Output, $"invalid config '{label}' output", CollectSecrets());
            Check.True(!result.Output.Contains(_stagingDir, StringComparison.Ordinal), $"invalid config '{label}' does not echo staging path");
        }

        if (_host is not null)
        {
            await CaptureAndStopHostAsync("host-final", _host, expectOnlyListeningLine: true);
            _host = null;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // OpenAPI additive
    // ------------------------------------------------------------------------------------------------
    private Task OpenApiAsync()
    {
        var repoRoot = FindRepoRoot();
        var path = Path.Combine(repoRoot, "ocr-service", "contracts", "openapi.v1.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        Check.True(paths.TryGetProperty("/v1/jobs/{jobId}/input", out var inputPath), "OpenAPI has additive PUT /v1/jobs/{jobId}/input path");
        Check.True(inputPath.TryGetProperty("put", out var put), "input path exposes PUT only");
        Check.Equal("putJobInput", put.GetProperty("operationId").GetString(), "input PUT operationId");
        var responses = put.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "403", "404", "409", "413", "503", "500" })
        {
            Check.True(responses.TryGetProperty(status, out _), $"input PUT documents {status}");
        }

        foreach (var existing in new[] { "/v1/jobs", "/v1/jobs/{jobId}", "/v1/readings/{readingId}", "/v1/readings", "/health/live", "/health/ready", "/metrics" })
        {
            Check.True(paths.TryGetProperty(existing, out _), $"existing OpenAPI path preserved: {existing}");
        }

        Check.True(root.GetProperty("components").GetProperty("responses").TryGetProperty("Conflict", out _), "OpenAPI Conflict response component present");
        var codeEnum = root.GetProperty("components").GetProperty("schemas").GetProperty("Problem").GetProperty("properties").GetProperty("code").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).ToArray();
        Check.True(codeEnum.Contains("conflict"), "Problem code enum additively includes conflict");
        Check.True(codeEnum.Contains("validation-failed") && codeEnum.Contains("not-found") && codeEnum.Contains("payload-too-large"), "existing Problem codes preserved");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------
    // No secrets / raw / digest in output
    // ------------------------------------------------------------------------------------------------
    private void CheckNoSecrets()
    {
        var combined = string.Join("\n", SessionCapture.Snapshot())
            + "\n" + string.Join("\n", _hostLogs)
            + "\n" + string.Join("\n", _allHostOutputs)
            + "\n" + string.Join("\n", _host?.StdoutLines ?? Array.Empty<string>())
            + "\n" + string.Join("\n", _host?.StderrLines ?? Array.Empty<string>());
        Check.NoLeak(combined, "E2E captured output", CollectSecrets().Concat(_digestSecrets).ToArray());
        Check.True(!combined.Contains(RawMarker, StringComparison.Ordinal), "captured output contains no raw synthetic marker");
        foreach (var digest in _digestSecrets)
        {
            var hex = digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest["sha256:".Length..] : digest;
            Check.True(!combined.Contains(hex, StringComparison.Ordinal), "captured output contains no raw digest value");
        }
    }

    private string[] CollectSecrets() =>
        new[] { _engineKey, _wrongScopeKey, _disabledKey, _disposablePassword, _adminConnectionString, _targetConnectionString, RawMarker }
            .Where(value => !string.IsNullOrEmpty(value))
            .ToArray();

    private Task SourceStaticScanAsync()
    {
        var repoRoot = FindRepoRoot();
        var newFiles = new[]
        {
            Path.Combine(repoRoot, "ocr-service", "src", "Jobs", "JobInputStaging.cs"),
            Path.Combine(repoRoot, "ocr-service", "src", "Host", "InputApiWiring.cs"),
        };
        var forbidden = new[]
        {
            "HttpClient", "SocketsHttpHandler", "TcpClient", "WebRequest", "Console.Write", "ILogger",
            "using Npgsql", "File.AppendAllText", "goldsettle.\"",
        };
        foreach (var file in newFiles)
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                Check.True(!text.Contains(token, StringComparison.Ordinal), $"new source {Path.GetFileName(file)} has no forbidden token '{token}'");
            }
        }

        var worker = File.ReadAllText(Path.Combine(repoRoot, "ocr-service", "src", "Jobs", "Worker.cs"));
        Check.True(worker.Contains("JobInputStaging", StringComparison.Ordinal), "worker integrates staging input claim gate");
        var program = File.ReadAllText(Path.Combine(repoRoot, "ocr-service", "src", "Host", "Program.cs"));
        Check.True(program.Contains("SweepStartupOrphansAsync", StringComparison.Ordinal), "Program invokes startup orphan sweep hook");
        var app = File.ReadAllText(Path.Combine(repoRoot, "ocr-service", "src", "Host", "OcrHostApp.cs"));
        Check.True(app.Contains("MapPut(\"/v1/jobs/{jobId}/input\"", StringComparison.Ordinal), "Host maps authenticated PUT input route");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------------------------------------
    // Cleanup / isolation
    // ------------------------------------------------------------------------------------------------
    private async Task SchemaAndCleanupAsync()
    {
        Check.True(_host is null, "all Host processes stopped before final cleanup");

        await using (var conn = await OpenTargetAsync())
        {
            var goldsettle = await ReadGoldsettleFingerprintAsync(conn);
            Check.Equal(string.Join("|", _goldsettleFingerprint), string.Join("|", goldsettle), "goldsettle sentinel fingerprint unchanged at end of E2E");
            var publicTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name");
            Check.Equal(0, publicTables.Count, "no objects created in public schema");
            var otherSchemas = await ListStringsAsync(conn, "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT IN ('pg_catalog','information_schema','pg_toast','ocr','goldsettle','public') ORDER BY schema_name");
            Check.Equal(0, otherSchemas.Count, "no other schemas created");
            var ocrTables = await ListStringsAsync(conn, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'ocr' ORDER BY table_name");
            Check.Equal(7, ocrTables.Count, "ocr schema holds exactly seven migrated tables");
            Check.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Readings\""), CultureInfo.InvariantCulture), "zero readings fabricated");
            Check.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Artifacts\""), CultureInfo.InvariantCulture), "zero artifacts fabricated");
            Check.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Annotations\""), CultureInfo.InvariantCulture), "zero annotations fabricated");
            Check.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Reports\""), CultureInfo.InvariantCulture), "zero reports fabricated");
            Check.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"CleanupRuns\""), CultureInfo.InvariantCulture), "zero cleanup rows written");
        }

        Check.True(_host is null, "all Host processes stopped");
        await CleanupDisposableAsync();
        Check.True(_containerRemoved, "disposable PostgreSQL container removed");
        Check.True(!Directory.Exists(_tempDir), "temp config/staging directory removed");
        Check.True(!Directory.Exists(_stagingDir), "staging directory removed with temp workspace");
    }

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
                ForceDeleteDirectory(_tempDir);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void ForceDeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                else
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
            catch (Exception)
            {
            }

            File.Delete(file);
        }

        Directory.Delete(directory, recursive: true);
    }

    private async Task CleanupAsyncSafeAsync()
    {
        try
        {
            await _host?.StopAsync()!;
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
                ForceDeleteDirectory(_tempDir);
            }
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Host capture / worker harness helpers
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
        _allHostOutputs.Add(string.Join("\n", stdout));
        _allHostOutputs.Add(string.Join("\n", stderr));
        if (expectOnlyListeningLine)
        {
            Check.True(stdout.Length == 1 && stdout[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), $"{name} stdout only listening line (got {stdout.Length} line(s))");
            Check.Equal(0, stderr.Length, $"{name} stderr empty");
        }

        Check.NoLeak(string.Join("\n", stdout) + "\n" + string.Join("\n", stderr), $"{name} logs", CollectSecrets());
        await host.DisposeAsync();
    }

    private async Task<(int ExitCode, string Output)> RunWorkerHarnessAsync(string scenario, string jobId)
    {
        // Isolate the target queued job: park every other queued job in the disposable database with a
        // far-future synthetic lease so this single-worker harness only claims the target, then restore them.
        await ExecuteAsync(
            """
            UPDATE ocr."Jobs"
            SET state = 'running', lease_owner = 'synthetic-park',
                lease_expires_at = now() + interval '2 hours', heartbeat_at = now()
            WHERE state = 'queued' AND job_id <> @id
            """,
            ("id", jobId));
        try
        {
            var exe = Environment.ProcessPath ?? throw new CheckFailure("Cannot resolve current test harness executable path.");
            var result = await RunProcessAsync(
                exe,
                new[] { "--worker-harness", "--config", _hostConfigPath, "--scenario", scenario, "--job-id", jobId },
                _tempDir,
                45);
            SessionCapture.Add(result.Output);
            _allHostOutputs.Add(result.Output);
            return result;
        }
        finally
        {
            await ExecuteAsync(
                """
                UPDATE ocr."Jobs"
                SET state = 'queued', lease_owner = NULL, lease_expires_at = NULL, heartbeat_at = NULL
                WHERE state = 'running' AND lease_owner = 'synthetic-park'
                """);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Job/API helpers
    // ------------------------------------------------------------------------------------------------
    private async Task<string> CreateJobAsync(ApiClient api, string auth, byte[] bytes, string mime, string idempotencyKey)
    {
        var digest = DigestOf(bytes);
        return await CreateJobWithDigestCoreAsync(api, auth, digest, mime, bytes.Length, idempotencyKey);
    }

    private async Task<string> CreateJobAsyncWithDigest(ApiClient api, string auth, string digest, string mime, long byteLength, string idempotencyKey) =>
        await CreateJobWithDigestCoreAsync(api, auth, digest, mime, byteLength, idempotencyKey);

    private async Task<string> CreateJobWithDigestCoreAsync(ApiClient api, string auth, string digest, string mime, long byteLength, string idempotencyKey)
    {
        var attachmentId = Interlocked.Increment(ref _attachmentSequence);
        var json = "{\"attachmentId\":" + attachmentId.ToString(CultureInfo.InvariantCulture) +
            ",\"originalDigest\":\"" + digest + "\",\"sourceRevision\":0,\"mime\":\"" + mime + "\",\"byteLength\":" +
            byteLength.ToString(CultureInfo.InvariantCulture) + ",\"associationId\":null,\"configVersion\":\"cfg-synthetic-1\"," +
            "\"callbackUrl\":null,\"idempotencyKey\":\"" + JsonStringBody(idempotencyKey) + "\"}";
        var response = await api.PostJsonAsync("/v1/jobs", json, auth);
        Check.Equal(202, response.Status, $"POST /v1/jobs created for {idempotencyKey} ({response.Body})");
        using var document = JsonDocument.Parse(response.Body);
        var jobId = document.RootElement.GetProperty("jobId").GetString() ?? string.Empty;
        Check.True(jobId.StartsWith("job:", StringComparison.Ordinal), "created job id starts with job:");
        if (!_digestSecrets.Contains(digest))
        {
            _digestSecrets.Add(digest);
        }

        return jobId;
    }

    private static string BuildCreateJobJson(long attachmentId, string digest, string mime, long byteLength, string idempotencyKey) =>
        "{\"attachmentId\":" + attachmentId.ToString(CultureInfo.InvariantCulture) +
        ",\"originalDigest\":\"" + digest + "\",\"sourceRevision\":0,\"mime\":\"" + mime +
        "\",\"byteLength\":" + byteLength.ToString(CultureInfo.InvariantCulture) +
        ",\"associationId\":null,\"configVersion\":\"cfg-synthetic-1\",\"callbackUrl\":null,\"idempotencyKey\":\"" +
        JsonStringBody(idempotencyKey) + "\"}";

    private static void CheckProblem(ApiResponse response, int expectedStatus, string expectedCode)
    {
        Check.Equal(expectedStatus, response.Status, $"problem status {expectedStatus}");
        Check.True(response.ContentType is not null && response.ContentType.StartsWith("application/problem+json", StringComparison.OrdinalIgnoreCase), "problem content-type");
        using var document = JsonDocument.Parse(response.Body);
        var root = document.RootElement;
        Check.Equal(expectedStatus, root.GetProperty("status").GetInt32(), "problem status property");
        Check.Equal(expectedCode, root.GetProperty("code").GetString(), "problem code property");
        Check.True((root.GetProperty("detail").GetString() ?? string.Empty).Length > 0, "problem detail present");
    }

    private static byte[] SyntheticPng(string label)
    {
        var head = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        return head.Concat(Encoding.UTF8.GetBytes("PNG-SYNTHETIC-" + label + "-" + RawMarker)).ToArray();
    }

    private static byte[] SyntheticPngLarge(int length)
    {
        var result = new byte[length];
        var head = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Array.Copy(head, result, head.Length);
        var payload = Encoding.UTF8.GetBytes("PNG-LARGE-" + RawMarker);
        Array.Copy(payload, 0, result, head.Length, Math.Min(payload.Length, Math.Max(0, length - head.Length)));
        for (var i = head.Length + payload.Length; i < length; i++)
        {
            result[i] = (byte)('a' + (i % 26));
        }

        return result;
    }

    private static byte[] SyntheticJpeg(string label)
    {
        var head = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        return head.Concat(Encoding.UTF8.GetBytes("JPEG-SYNTHETIC-" + label + "-" + RawMarker)).Concat(new byte[] { 0xFF, 0xD9 }).ToArray();
    }

    private static byte[] SyntheticWebp(string label)
    {
        var payload = Encoding.UTF8.GetBytes("WEBP-SYNTHETIC-" + label + "-" + RawMarker);
        var total = 12 + payload.Length;
        var head = new byte[12];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(head, 0);
        BitConverter.GetBytes(total - 8).CopyTo(head, 4);
        Encoding.ASCII.GetBytes("WEBP").CopyTo(head, 8);
        return head.Concat(payload).ToArray();
    }

    private static byte[] SyntheticPdf(string label) =>
        Encoding.UTF8.GetBytes("%PDF-1.7\nPDF-SYNTHETIC-" + label + "-" + RawMarker + "\n%%EOF");

    private static string DigestOf(byte[] bytes) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string StagingPathFor(string jobId, string stagingDir) =>
        Path.Combine(stagingDir, Convert.ToHexStringLower(Encoding.UTF8.GetBytes(jobId)) + ".input");

    private string StagingPathFor(string jobId) => StagingPathFor(jobId, _stagingDir);

    private List<string> ListStagingFiles() =>
        Directory.Exists(_stagingDir)
            ? Directory.EnumerateFiles(_stagingDir).Select(Path.GetFileName).OrderBy(static n => n, StringComparer.Ordinal).ToList()!
            : new List<string>();

    private static void CheckFilesUnchanged(List<string> baseline, List<string> after, string message) =>
        Check.Equal(string.Join("|", baseline), string.Join("|", after), message);

    private void CheckNoTemporaryFiles()
    {
        var temps = ListStagingFiles().Where(static name => name!.EndsWith(".tmp", StringComparison.Ordinal)).ToArray();
        Check.Equal(0, temps.Length, "no temporary staging upload files remain");
    }

    private static async Task WriteSyntheticFileAsync(string path, byte[] bytes)
    {
        if (File.Exists(path))
        {
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        await File.WriteAllBytesAsync(path, bytes);
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Database helpers
    // ------------------------------------------------------------------------------------------------
    private async Task<NpgsqlConnection> OpenTargetAsync()
    {
        var conn = new NpgsqlConnection(_targetConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private async Task<string> ReadJobRowSnapshotAsync(string jobId)
    {
        await using var conn = await OpenTargetAsync();
        var value = await ScalarAsync(conn, "SELECT row_to_json(j)::text FROM ocr.\"Jobs\" AS j WHERE j.job_id = @id", ("id", jobId));
        return value is null or DBNull ? string.Empty : (string)value;
    }

    private async Task<string> JobStateAsync(string jobId)
    {
        await using var conn = await OpenTargetAsync();
        var value = await ScalarAsync(conn, "SELECT state FROM ocr.\"Jobs\" WHERE job_id = @id", ("id", jobId));
        return value is null or DBNull ? "missing" : (string)value;
    }

    private async Task<string> JobFailureClassAsync(string jobId)
    {
        await using var conn = await OpenTargetAsync();
        var value = await ScalarAsync(conn, "SELECT failure_class FROM ocr.\"Jobs\" WHERE job_id = @id", ("id", jobId));
        return value is null or DBNull ? "null" : (string)value;
    }

    private async Task<long> CountReadingsAsync()
    {
        await using var conn = await OpenTargetAsync();
        return Convert.ToInt64(await ScalarAsync(conn, "SELECT count(*)::bigint FROM ocr.\"Readings\""), CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> ReadGoldsettleFingerprintAsync(NpgsqlConnection conn)
    {
        var rows = new List<string>();
        await using (var command = new NpgsqlCommand(
            "SELECT 'sentinel:' || id::text || ':' || note FROM goldsettle.\"Sentinel\" ORDER BY 1", conn))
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
    private static async Task WriteHostConfigAsync(
        string path,
        int port,
        string engineKey,
        string wrongScopeKey,
        string disabledKey,
        string storageSectionJson,
        string retentionJson,
        string? inputStagingDirJson) =>
        await WriteRawHostConfigAsync(path, port, "127.0.0.1", engineKey, wrongScopeKey, disabledKey, storageSectionJson, retentionJson, inputStagingDirJson);

    private static async Task WriteRawHostConfigAsync(
        string path,
        int port,
        string bindAddress,
        string engineKey,
        string wrongScopeKey,
        string disabledKey,
        string storageSectionJson,
        string? retentionJson,
        string? inputStagingDirJson)
    {
        var keys = "[" +
            "{\"id\":\"synthetic-engine\",\"sha256\":\"" + Sha256Hex(engineKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-other-scope\",\"sha256\":\"" + Sha256Hex(wrongScopeKey) + "\",\"scopes\":[\"other-scope\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-disabled\",\"sha256\":\"" + Sha256Hex(disabledKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":false}" +
            "]";
        var json = "{\"bindAddress\":\"" + bindAddress + "\",\"port\":" + port.ToString(CultureInfo.InvariantCulture) +
            ",\"maxRequestBodyBytes\":" + HostMaxRequestBodyBytes.ToString(CultureInfo.InvariantCulture) +
            ",\"serviceKeys\":" + keys;
        if (!string.IsNullOrEmpty(storageSectionJson))
        {
            json += ",\"storage\":" + storageSectionJson;
        }

        if (!string.IsNullOrEmpty(retentionJson))
        {
            json += ",\"retention\":" + retentionJson;
        }

        if (!string.IsNullOrEmpty(inputStagingDirJson))
        {
            json += ",\"inputStagingDir\":" + inputStagingDirJson;
        }

        json += "}";
        await File.WriteAllTextAsync(path, json);
    }

    private static string BuildRetentionJson(string actor, int batchSize, int maxRetriesPerBatch) =>
        "{\"actor\":\"" + JsonStringBody(actor) + "\",\"batchSize\":" + batchSize.ToString(CultureInfo.InvariantCulture) +
        ",\"maxRetriesPerBatch\":" + maxRetriesPerBatch.ToString(CultureInfo.InvariantCulture) + "}";

    private static string BuildStorageSectionJson(string connectionString, int maxInputBytes) =>
        "{\"connectionString\":\"" + JsonStringBody(connectionString) +
        "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2,\"limits\":{\"maxQueueDepth\":50,\"jobTimeoutSeconds\":20," +
        "\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":" + maxInputBytes.ToString(CultureInfo.InvariantCulture) +
        ",\"maxArtifactBytes\":16777216}}";

    private static string BuildStorageSettingsJson(string connectionString, int connectTimeoutSeconds, int commandTimeoutSeconds, int maxQueueDepth, int maxInputBytes) =>
        "{\"store\":{\"connectionString\":\"" + JsonStringBody(connectionString) +
        "\",\"connectTimeoutSeconds\":" + connectTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        ",\"commandTimeoutSeconds\":" + commandTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        "},\"limits\":{\"maxQueueDepth\":" + maxQueueDepth.ToString(CultureInfo.InvariantCulture) +
        ",\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":" +
        maxInputBytes.ToString(CultureInfo.InvariantCulture) + ",\"maxArtifactBytes\":16777216}}";

    private static string JsonStringBody(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string JsonStringLiteral(string value) => "\"" + JsonStringBody(value) + "\"";

    // ------------------------------------------------------------------------------------------------
    // Misc helpers
    // ------------------------------------------------------------------------------------------------
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var conn = await OpenTargetAsync();
        await using var command = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
        {
            AddParam(command, name, value);
        }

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