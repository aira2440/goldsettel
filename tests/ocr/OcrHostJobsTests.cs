#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj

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
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Storage;
using Npgsql;

// OCR-07C runnable real-Host HTTP + disposable PostgreSQL E2E (synthetic data only; loopback host).
// Single owned file: run with `dotnet run tests/ocr/OcrHostJobsTests.cs`.
// Real Host process (built from ocr-service/src/Host) over real HTTP against an isolated disposable
// postgres:18-alpine container/database: POST /v1/jobs 202/200/409/429, GET /v1/jobs/{jobId}, restart
// persistence, store outage /health/ready 503 and fail-closed 503, no fabricated job/reading, no hosted
// worker (jobs stay queued), readings unavailable, auth/health/limits preserved. No xUnit, no unit suite.
return await OcrHostJobsE2E.RunAsync();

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

    public Task<ApiResponse> PostJsonAsync(
        string pathAndQuery,
        string json,
        string? authorization = null,
        string? idempotencyHeader = null,
        string contentType = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery)
        {
            Content = new StringContent(json, Encoding.UTF8, contentType),
        };
        if (idempotencyHeader is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyHeader);
        }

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

    public static HostProcess Start(string dllPath, string configPath)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(dllPath);
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(configPath);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var host = new HostProcess(process);
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                host.OnStdout(args.Data);
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                host.OnStderr(args.Data);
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
        var delay = Task.Delay(TimeSpan.FromSeconds(30));
        var finished = await Task.WhenAny(_listening.Task, delay);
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
                _process.Kill(entireProcessTree: false);
            }
            catch (Exception)
            {
            }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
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

internal static class OcrHostJobsE2E
{
    private const string ProblemTypeBase = "https://schemas.goldsettle.invalid/ocr/problems/";
    private const int MaxRequestBodyBytes = 4096;
    private const int LaneDPortMin = 5252;
    private const int LaneDPortMax = 5261;
    private const int QueueDepthCap = 2;
    private const string TargetDbName = "goldsettle_ocr_test_ocr07c";
    private const string Marker = "SYNTH-OCR07C-MARKER-9001";
    private const string SentinelnNte = "ocr07c-synthetic-sentinel";
    private const string KeyA = "synthetic-ocr07c-job-a-r3-v1";
    private const string KeyB = "synthetic-ocr07c-job-b-r3-v1";
    private const string KeyC = "synthetic-ocr07c-job-c-r3-v1";
    private const string DigestA = "sha256:0000000000000000000000000000000000000000000000000000000000090001";
    private const string DigestAlt = "sha256:1111111111111111111111111111111111111111111111111111111111190002";

    private sealed class JobsState
    {
        public bool ContainerStarted;
        public bool ContainerRemoved;
        public int PgPort;
        public int HostPort;
        public int NoStoragePort;
        public string AdminConn = string.Empty;
        public string TargetConn = string.Empty;
        public HostProcess? Host;
        public HostProcess? RestartHost;
        public HostProcess? NoStorageHost;
        public string HostConfigPath = string.Empty;
        public string JobA = string.Empty;
        public string JobB = string.Empty;
        public string JobC = string.Empty;
        public string RowASnapshot = string.Empty;
        public string RowBSnapshot = string.Empty;
        public string RowCSnapshot = string.Empty;
        public readonly List<HostLogSnapshot> HostLogs = new();
    }

    public static async Task<int> RunAsync()
    {
        var repoRoot = FindRepoRoot();
        var hostProject = Path.Combine(repoRoot, "ocr-service", "src", "Host", "GoldSettle.Ocr.Host.csproj");
        var hostDll = Path.Combine(repoRoot, "ocr-service", "src", "Host", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Host.dll");

        var build = await RunProcessAsync("dotnet", new[] { "build", hostProject, "--nologo", "-v", "q" }, repoRoot, 240);
        Check.True(build.ExitCode == 0, $"Host build failed (exit {build.ExitCode}): {build.Output}");
        Check.True(File.Exists(hostDll), "Host executable assembly was not produced.");
        Console.WriteLine("Host build: exit=0");

        var tempDir = Path.Combine(Path.GetTempPath(), "gs-ocr07c-hostjobs-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            return await RunChecksAsync(hostDll, tempDir);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    private static async Task<int> RunChecksAsync(string hostDll, string tempDir)
    {
        var engineKey = RandomKey();
        var wrongScopeKey = RandomKey();
        var disabledKey = RandomKey();
        var disposablePassword = RandomKey();
        var secrets = new[] { engineKey, wrongScopeKey, disabledKey, disposablePassword, Marker, SentinelnNte };

        var containerName = "gs-ocr07c-hostjobs-" + Guid.NewGuid().ToString("N")[..10];
        var state = new JobsState();
        await using var containerGuard = new DisposableContainerGuard(containerName, tempDir, state);

        var runner = new CheckRunner();
        var engineAuth = "Bearer " + engineKey;
        var otherScopeAuth = "Bearer " + wrongScopeKey;
        var disabledAuth = "Bearer " + disabledKey;

        await runner.RunAsync("setup-disposable-db", async () =>
        {
            state.HostPort = PickFreeLaneDPort();
            state.PgPort = PickFreeEphemeralPort(state.HostPort);

            var run = await RunProcessAsync(
                "docker",
                new[]
                {
                    "run", "-d", "--name", containerName,
                    "-e", "POSTGRES_USER=ocr_test_admin",
                    "-e", "POSTGRES_PASSWORD=" + disposablePassword,
                    "-e", "POSTGRES_DB=postgres",
                    "-p", $"127.0.0.1:{state.PgPort}:5432",
                    "postgres:18-alpine",
                },
                tempDir,
                120);
            Check.Equal(0, run.ExitCode, "disposable PostgreSQL container start exit code");
            state.ContainerStarted = true;

            var portResult = await RunProcessAsync("docker", new[] { "port", containerName, "5432/tcp" }, tempDir, 30);
            Check.Equal(0, portResult.ExitCode, "disposable PostgreSQL port lookup exit code");
            Check.True(portResult.Output.Contains($":{state.PgPort}", StringComparison.Ordinal), "disposable PostgreSQL publishes the fixed loopback port");

            var deadline = DateTime.UtcNow.AddSeconds(300);
            while (DateTime.UtcNow < deadline)
            {
                if (await CountReadyLogsAsync(containerName, tempDir) >= 2)
                {
                    break;
                }

                await Task.Delay(500);
            }

            Check.True(await CountReadyLogsAsync(containerName, tempDir) >= 2, "disposable PostgreSQL is accepting TCP connections");

            state.AdminConn = $"Host=127.0.0.1;Port={state.PgPort};Database=postgres;Username=ocr_test_admin;Password={disposablePassword};Timeout=10;Pooling=false";
            state.TargetConn = $"Host=127.0.0.1;Port={state.PgPort};Database={TargetDbName};Username=ocr_test_admin;Password={disposablePassword};Timeout=5;Pooling=false";

            await using (var admin = new NpgsqlConnection(state.AdminConn))
            {
                await admin.OpenAsync();
                Check.Equal("postgres", (string?)await new NpgsqlCommand("SELECT current_database()", admin).ExecuteScalarAsync(), "disposable admin database");
                await new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{TargetDbName}\" WITH (FORCE)", admin) { CommandTimeout = 120 }.ExecuteNonQueryAsync();
                await new NpgsqlCommand($"CREATE DATABASE \"{TargetDbName}\"", admin) { CommandTimeout = 120 }.ExecuteNonQueryAsync();
            }

            var storageOnly = BuildStorageSettingsJson(state.TargetConn, QueueDepthCap);
            Check.True(OcrStorageSettings.TryParseJson(storageOnly, out var parsed, out var errors) && parsed is not null, $"storage settings parse for migration ({string.Join("|", errors)})");
            var migration = await OcrSchemaMigration.ApplyInitAsync(parsed!);
            Check.Equal(33, migration.StatementCount, "migration 001 statement count");

            await ExecAsync(
                state.TargetConn,
                "CREATE SCHEMA goldsettle;" +
                "CREATE TABLE goldsettle.\"Sentinel\"(id integer PRIMARY KEY, note text NOT NULL);" +
                "INSERT INTO goldsettle.\"Sentinel\"(\"id\", note) VALUES (1, @note);",
                ("note", SentinelnNte));

            Check.Equal(SentinelnNte, await ScalarStringAsync(state.TargetConn, "SELECT note FROM goldsettle.\"Sentinel\" WHERE id = 1"), "synthetic goldsettle sentinel");
            Check.Equal(7, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM information_schema.tables WHERE table_schema = 'ocr'"), "ocr schema tables after migration");
            Check.Equal(0, await CountJobsAsync(state.TargetConn), "jobs initially empty");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "readings initially empty");
        });

        await runner.RunAsync("host-config-hash-only-and-start", async () =>
        {
            Check.True(state.TargetConn.Length > 0, "disposable DB setup did not complete");
            state.HostConfigPath = Path.Combine(tempDir, "host-storage.json");
            var config = BuildHostConfig(state.HostPort, engineKey, wrongScopeKey, disabledKey, BuildStorageJson(state.TargetConn, QueueDepthCap));
            await File.WriteAllTextAsync(state.HostConfigPath, config);

            var stored = await File.ReadAllTextAsync(state.HostConfigPath);
            Check.True(stored.Contains(Sha256Hex(engineKey), StringComparison.Ordinal), "host config stores only the engine key SHA-256 hash");
            Check.NoLeak(stored, "host config file", engineKey, wrongScopeKey, disabledKey);
            Check.True(stored.Contains("\"storage\"", StringComparison.Ordinal), "host config carries the storage section");
            Check.True(!stored.Contains("receipt-v2", StringComparison.Ordinal), "server-resolved readerVersion is not client-configurable");

            state.Host = HostProcess.Start(hostDll, state.HostConfigPath);
            await state.Host.WaitForListeningAsync();
            Check.Equal(state.HostPort, state.Host.Port, "host listens on the configured lane D port");
            Check.True(state.Host.Port is >= LaneDPortMin and <= LaneDPortMax, "host port is inside the lane D range 5252-5261");
            Console.WriteLine($"Host1 listening on loopback lane D port {state.Host.Port}");
        });

        await runner.RunAsync("health-and-auth-preserved", async () =>
        {
            Check.True(state.Host is not null, "host not started");
            using var api = new ApiClient(state.Host!.Port);

            var ready = await api.GetAsync("/health/ready");
            Check.Equal(204, ready.Status, "GET /health/ready with migrated disposable DB");
            Check.Equal(string.Empty, ready.Body, "ready body empty");

            var live = await api.GetAsync("/health/live");
            Check.Equal(204, live.Status, "GET /health/live");

            var metricsMissing = await api.GetAsync("/metrics");
            AssertProblem(metricsMissing, 401, "unauthorized", expectWwwAuthenticate: true);

            var metricsForbidden = await api.GetAsync("/metrics", otherScopeAuth);
            AssertProblem(metricsForbidden, 403, "forbidden");

            var metricsDisabled = await api.GetAsync("/metrics", disabledAuth);
            AssertProblem(metricsDisabled, 401, "unauthorized", expectWwwAuthenticate: true);

            var metricsOk = await api.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metricsOk.Status, "GET /metrics authorized");
            Check.Equal(1L, MetricValue(metricsOk.Body, "goldsettle_ocr_ready"), "readiness gauge 1");
            Check.NoLeak(metricsOk.Body, "metrics body", secrets);

            var createNoAuth = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA), null, KeyA);
            AssertProblem(createNoAuth, 401, "unauthorized", expectWwwAuthenticate: true);

            var createForbidden = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA), otherScopeAuth, KeyA);
            AssertProblem(createForbidden, 403, "forbidden");

            var getNoAuth = await api.GetAsync("/v1/jobs/job:9001");
            AssertProblem(getNoAuth, 401, "unauthorized", expectWwwAuthenticate: true);
            Check.Equal(0, await CountJobsAsync(state.TargetConn), "rejected auth requests created no job");
        });

        await runner.RunAsync("post-create-202-durable-queued", async () =>
        {
            Check.True(state.Host is not null, "host not started");
            using var api = new ApiClient(state.Host!.Port);

            var bodyA = BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA);
            var response = await api.PostJsonAsync("/v1/jobs", bodyA, engineAuth, KeyA);
            var created = AssertCreateJobResponse(response, 202, KeyA);
            state.JobA = created;

            var rowText = await ReadJobRowTextAsync(state.TargetConn, state.JobA);
            Check.True(rowText is not null, "created job row is durably present in ocr.\"Jobs\"");
            state.RowASnapshot = rowText!;
            using var doc = JsonDocument.Parse(rowText!);
            var row = doc.RootElement;
            Check.Equal(state.JobA, row.GetProperty("job_id").GetString(), "persisted job_id");
            Check.Equal(KeyA, row.GetProperty("idempotency_key").GetString(), "persisted idempotency_key");
            Check.Equal(9001L, row.GetProperty("attachment_id").GetInt64(), "persisted attachment_id");
            Check.Equal(DigestA, row.GetProperty("original_digest").GetString(), "persisted original_digest");
            Check.Equal(3, row.GetProperty("source_revision").GetInt32(), "persisted source_revision");
            Check.Equal("image/jpeg", row.GetProperty("mime").GetString(), "persisted mime");
            Check.Equal(81234L, row.GetProperty("byte_length").GetInt64(), "persisted byte_length");
            Check.Equal("assoc:9001", row.GetProperty("association_id").GetString(), "persisted association_id");
            Check.Equal("ocr-config-v1", row.GetProperty("config_version").GetString(), "persisted config_version");
            Check.Equal("receipt-v2", row.GetProperty("reader_version").GetString(), "server-resolved readerVersion persisted");
            Check.Equal("queued", row.GetProperty("state").GetString(), "persisted queued state");
            Check.Equal(0, row.GetProperty("priority").GetInt16(), "internal default priority");
            Check.Equal(0, row.GetProperty("attempts").GetInt32(), "attempts zero");
            Check.Equal(JsonValueKind.Null, row.GetProperty("failure_class").ValueKind, "failure_class null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("lease_owner").ValueKind, "lease_owner null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("lease_expires_at").ValueKind, "lease_expires_at null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("heartbeat_at").ValueKind, "heartbeat_at null");
            Check.True(row.GetProperty("created_at").GetString() is { Length: > 0 }, "created_at persisted");
            Check.Equal(JsonValueKind.Null, row.GetProperty("started_at").ValueKind, "started_at null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("finished_at").ValueKind, "finished_at null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("retention_start").ValueKind, "retention_start null");
            Check.Equal(JsonValueKind.Null, row.GetProperty("expires_at").ValueKind, "expires_at null");
            Check.Equal(1, await CountJobsAsync(state.TargetConn), "exactly one durable job row");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "no reading fabricated");
            Check.NoLeak(response.Body, "202 body", secrets);
        });

        await runner.RunAsync("no-hosted-worker-leaves-job-queued", async () =>
        {
            // No hosted worker/pipeline exists in OCR-07C: after a short idle wait the job must still be
            // untouched in queued state (no claim, no lease, no attempts, no fabricated reading).
            await Task.Delay(1500);
            var rowText = await ReadJobRowTextAsync(state.TargetConn, state.JobA);
            Check.Equal(state.RowASnapshot, rowText, "queued job row is untouched by any hosted worker");
            using var api = new ApiClient(state.Host!.Port);
            var get = await api.GetAsync("/v1/jobs/" + state.JobA, engineAuth);
            var job = AssertJobResponse(get, "queued", "receipt-v2");
            Check.Equal(0, job.Attempts, "still zero attempts");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "still no reading row");
        });

        await runner.RunAsync("post-duplicate-200-same-job", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);

            // Same key + same canonical body (body key and header) -> 200 existing job, no new row.
            var sameBody = BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA);
            var dup = await api.PostJsonAsync("/v1/jobs", sameBody, engineAuth, KeyA);
            var dupJob = AssertCreateJobResponse(dup, 200, KeyA);
            Check.Equal(state.JobA, dupJob, "duplicate returns the same job id");

            // Header-only retry (body has no idempotencyKey) -> 200 same job.
            var headerOnly = BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", string.Empty, includeBodyKey: false);
            var dupHeaderOnly = await api.PostJsonAsync("/v1/jobs", headerOnly, engineAuth, KeyA);
            var dupHeaderJob = AssertCreateJobResponse(dupHeaderOnly, 200, KeyA);
            Check.Equal(state.JobA, dupHeaderJob, "header-only duplicate returns the same job id");

            // Body-key-only retry (no Idempotency-Key header) -> 200 same job.
            var dupBodyKey = await api.PostJsonAsync("/v1/jobs", sameBody, engineAuth);
            var dupBodyJob = AssertCreateJobResponse(dupBodyKey, 200, KeyA);
            Check.Equal(state.JobA, dupBodyJob, "body-key-only duplicate returns the same job id");

            Check.Equal(1, await CountJobsAsync(state.TargetConn), "duplicates created no additional row");
            Check.Equal(state.RowASnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobA), "existing job row unchanged by duplicates");

            // Second distinct job B without associationId -> 202; omitted and explicit null associationId
            // canonicalize identically, so the explicit-null retry is a 200 duplicate of B.
            var bodyB = BuildCreateJobJson(9002, DigestAlt, 4, "image/png", 55123, null, "ocr-config-v1", KeyB);
            var createdB = await api.PostJsonAsync("/v1/jobs", bodyB, engineAuth, KeyB);
            state.JobB = AssertCreateJobResponse(createdB, 202, KeyB);
            Check.True(!string.Equals(state.JobB, state.JobA, StringComparison.Ordinal), "job B has a distinct id");
            var rowB = await ReadJobRowTextAsync(state.TargetConn, state.JobB);
            Check.True(rowB is not null, "job B durably persisted");
            state.RowBSnapshot = rowB!;
            using (var docB = JsonDocument.Parse(rowB!))
            {
                Check.Equal(JsonValueKind.Null, docB.RootElement.GetProperty("association_id").ValueKind, "omitted associationId persisted as null");
            }

            var explicitNullBody = "{\"attachmentId\":9002,\"originalDigest\":\"" + DigestAlt + "\",\"sourceRevision\":4,\"mime\":\"image/png\",\"byteLength\":55123,\"associationId\":null,\"configVersion\":\"ocr-config-v1\",\"callbackUrl\":null,\"idempotencyKey\":\"" + KeyB + "\"}";
            var dupB = await api.PostJsonAsync("/v1/jobs", explicitNullBody, engineAuth, KeyB);
            Check.Equal(state.JobB, AssertCreateJobResponse(dupB, 200, KeyB), "explicit-null associationId is a duplicate of the omitted-null job");
            Check.Equal(2, await CountJobsAsync(state.TargetConn), "two queued jobs exist (bounded queue full at cap 2)");
            Check.Equal(2, await PendingDepthAsync(state.TargetConn), "pending queue depth equals configured cap");
        });

        await runner.RunAsync("post-idempotency-conflict-409", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);
            Check.Equal(2, await CountJobsAsync(state.TargetConn), "precondition: two jobs");

            var conflicts = new (string Label, string Json)[]
            {
                ("changed-attachmentId", BuildCreateJobJson(9003, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA)),
                ("changed-originalDigest", BuildCreateJobJson(9001, DigestAlt, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA)),
                ("changed-sourceRevision", BuildCreateJobJson(9001, DigestA, 4, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA)),
                ("changed-mime", BuildCreateJobJson(9001, DigestA, 3, "image/png", 81234, "assoc:9001", "ocr-config-v1", KeyA)),
                ("changed-byteLength", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81235, "assoc:9001", "ocr-config-v1", KeyA)),
                ("changed-associationId", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9002", "ocr-config-v1", KeyA)),
                ("changed-associationId-null", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, null, "ocr-config-v1", KeyA)),
                ("changed-configVersion", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v2", KeyA)),
            };

            foreach (var (label, json) in conflicts)
            {
                var response = await api.PostJsonAsync("/v1/jobs", json, engineAuth, KeyA);
                var problem = AssertProblem(response, 409, "idempotency-conflict");
                Check.Equal("/v1/jobs", problem.GetProperty("instance").GetString(), $"{label}: conflict instance");
                Check.NoLeak(response.Body, $"{label} conflict body", secrets);
                Check.True(!response.Body.Contains(KeyA, StringComparison.Ordinal), $"{label}: conflict body does not echo the idempotency key");
                Check.Equal(2, await CountJobsAsync(state.TargetConn), $"{label}: conflict created no row");
                Check.Equal(state.RowASnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobA), $"{label}: existing job unchanged");
            }
        });

        await runner.RunAsync("post-backpressure-429-unchanged", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);
            Check.Equal(2, await PendingDepthAsync(state.TargetConn), "precondition: bounded queue full");

            // New keys at the cap are rejected with 429 backpressure; nothing written, nothing echoed.
            var keyC = KeyC;
            var bodyC = BuildCreateJobJson(9004, DigestAlt, 5, "image/jpeg", 61000, "assoc:9004", "ocr-config-v1", keyC);
            var rejected = await api.PostJsonAsync("/v1/jobs", bodyC, engineAuth, keyC);
            var rejectedProblem = AssertProblem(rejected, 429, "backpressure");
            Check.Equal("/v1/jobs", rejectedProblem.GetProperty("instance").GetString(), "backpressure instance");
            Check.NoLeak(rejected.Body, "429 body", secrets);
            Check.True(!rejected.Body.Contains(keyC, StringComparison.Ordinal), "429 body does not echo the idempotency key");
            Check.Equal(2, await CountJobsAsync(state.TargetConn), "429 wrote no job row");
            Check.Equal(0, await CountJobsByKeyAsync(state.TargetConn, keyC), "rejected key has no row");

            var rejectedAgain = await api.PostJsonAsync("/v1/jobs", bodyC, engineAuth, keyC);
            AssertProblem(rejectedAgain, 429, "backpressure");
            Check.Equal(0, await CountJobsByKeyAsync(state.TargetConn, keyC), "repeated backpressure still wrote no row");

            var otherNew = BuildCreateJobJson(9005, DigestAlt, 6, "image/webp", 42000, null, "ocr-config-v1", "synthetic-ocr07c-job-c2-r3-v1");
            AssertProblem(await api.PostJsonAsync("/v1/jobs", otherNew, engineAuth, "synthetic-ocr07c-job-c2-r3-v1"), 429, "backpressure");
            Check.Equal(2, await CountJobsAsync(state.TargetConn), "no new row from any backpressured key");

            // Existing key is resolved by the store even at the cap: duplicate 200, conflict 409.
            var dupWhileFull = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA), engineAuth, KeyA);
            Check.Equal(state.JobA, AssertCreateJobResponse(dupWhileFull, 200, KeyA), "duplicate existing key returns 200 while queue is full");
            var conflictWhileFull = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81235, "assoc:9001", "ocr-config-v1", KeyA), engineAuth, KeyA);
            AssertProblem(conflictWhileFull, 409, "idempotency-conflict");
            Check.Equal(2, await CountJobsAsync(state.TargetConn), "existing-key duplicate/conflict created no row");
            Check.Equal(state.RowASnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobA), "job A unchanged");

            // Drain one slot by simulating a terminal transition of B directly in the disposable DB only
            // (no worker exists in this card; this frees queue capacity for the "original preserved" proof).
            await ExecAsync(
                state.TargetConn,
                "UPDATE ocr.\"Jobs\" SET state = 'succeeded', failure_class = NULL, " +
                "finished_at = created_at + interval '5 milliseconds', retention_start = created_at + interval '5 milliseconds', " +
                "expires_at = created_at + interval '5 milliseconds' + interval '30 days', " +
                "lease_owner = NULL, lease_expires_at = NULL, heartbeat_at = NULL WHERE idempotency_key = @key",
                ("key", KeyB));
            Check.Equal("succeeded", await ScalarStringAsync(state.TargetConn, "SELECT state FROM ocr.\"Jobs\" WHERE idempotency_key = @key", ("key", KeyB)), "drain simulation state");
            state.RowBSnapshot = (await ReadJobRowTextAsync(state.TargetConn, state.JobB))!;
            Check.Equal(1, await PendingDepthAsync(state.TargetConn), "pending depth 1 after drain");

            // The exact rejected original request is admitted once capacity is available (not dropped/mutated).
            var admitted = await api.PostJsonAsync("/v1/jobs", bodyC, engineAuth, keyC);
            state.JobC = AssertCreateJobResponse(admitted, 202, keyC);
            Check.True(!string.Equals(state.JobC, state.JobA, StringComparison.Ordinal) && !string.Equals(state.JobC, state.JobB, StringComparison.Ordinal), "admitted job C has a new id");
            Check.Equal(1, await CountJobsByKeyAsync(state.TargetConn, keyC), "admitted original request persisted once");
            Check.Equal(3, await CountJobsAsync(state.TargetConn), "three rows total after admission");
            var rowCText = await ReadJobRowTextAsync(state.TargetConn, state.JobC);
            Check.True(rowCText is not null, "job C row present");
            state.RowCSnapshot = rowCText!;
            using (var docC = JsonDocument.Parse(rowCText!))
            {
                Check.Equal("queued", docC.RootElement.GetProperty("state").GetString(), "job C queued");
                Check.Equal(61000L, docC.RootElement.GetProperty("byte_length").GetInt64(), "rejected original byteLength preserved");
                Check.Equal("assoc:9004", docC.RootElement.GetProperty("association_id").GetString(), "rejected original associationId preserved");
            }

            Check.Equal(2, await PendingDepthAsync(state.TargetConn), "queue full again (A queued + C queued)");
            var keyD = "synthetic-ocr07c-job-d-r3-v1";
            var bodyD = BuildCreateJobJson(9006, DigestAlt, 7, "application/pdf", 70000, null, "ocr-config-v1", keyD);
            AssertProblem(await api.PostJsonAsync("/v1/jobs", bodyD, engineAuth, keyD), 429, "backpressure");
            Check.Equal(3, await CountJobsAsync(state.TargetConn), "rejected D wrote no row");
        });

        await runner.RunAsync("get-job-state-200", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);

            var getA = await api.GetAsync("/v1/jobs/" + state.JobA, engineAuth);
            var jobA = AssertJobResponse(getA, "queued", "receipt-v2");
            Check.Equal(state.JobA, jobA.JobId, "GET job A id");
            Check.Equal(0, jobA.Attempts, "job A attempts");
            Check.Equal(JsonValueKind.Null, jobA.FailureClassKind, "job A failureClass null");
            Check.Equal(9001L, jobA.AttachmentId, "job A attachmentId");
            Check.Equal(DigestA, jobA.OriginalDigest, "job A originalDigest");
            Check.Equal(3, jobA.SourceRevision, "job A sourceRevision");
            Check.Equal("ocr-config-v1", jobA.ConfigVersion, "job A configVersion");
            Check.Equal(0, jobA.ReadMs, "queued job has no read time");
            Check.Equal(0, jobA.Passes, "passes 0 (no reading pass in this card)");
            Check.True(jobA.QueuedMs >= 0, "queuedMs non-negative");

            var getB = await api.GetAsync("/v1/jobs/" + state.JobB, engineAuth);
            var jobB = AssertJobResponse(getB, "succeeded", "receipt-v2");
            Check.Equal(JsonValueKind.Null, jobB.FailureClassKind, "succeeded job failureClass null");
            Check.Equal(0, jobB.ReadMs, "succeeded job without started_at reports readMs 0");

            // Running state (simulated directly in the disposable DB: no worker exists in this card).
            await ExecAsync(
                state.TargetConn,
                "UPDATE ocr.\"Jobs\" SET state = 'running', attempts = 1, lease_owner = 'synthetic-worker-test', " +
                "lease_expires_at = created_at + interval '300 milliseconds' + interval '60 seconds', heartbeat_at = created_at + interval '300 milliseconds', " +
                "started_at = created_at + interval '300 milliseconds' WHERE idempotency_key = @key",
                ("key", KeyC));
            var getRunning = await api.GetAsync("/v1/jobs/" + state.JobC, engineAuth);
            var jobRunning = AssertJobResponse(getRunning, "running", "receipt-v2");
            Check.Equal(1, jobRunning.Attempts, "running attempts increments");
            Check.Equal(JsonValueKind.Null, jobRunning.FailureClassKind, "running failureClass null");
            Check.True(jobRunning.QueuedMs >= 300, $"running queuedMs reflects persisted created->started ({jobRunning.QueuedMs})");
            Check.Equal(0, jobRunning.ReadMs, "running readMs 0");
            Check.Equal(0, jobRunning.Passes, "running passes 0");

            // Failed state with a contract failure class (simulated terminal transition in disposable DB).
            await ExecAsync(
                state.TargetConn,
                "UPDATE ocr.\"Jobs\" SET state = 'failed', failure_class = 'decode-failed', attempts = 1, " +
                "finished_at = started_at + interval '1200 milliseconds', retention_start = started_at + interval '1200 milliseconds', " +
                "expires_at = started_at + interval '1200 milliseconds' + interval '30 days', lease_owner = NULL, lease_expires_at = NULL, heartbeat_at = NULL " +
                "WHERE idempotency_key = @key",
                ("key", KeyC));
            var getFailed = await api.GetAsync("/v1/jobs/" + state.JobC, engineAuth);
            var jobFailed = AssertJobResponse(getFailed, "failed", "receipt-v2");
            Check.Equal(1, jobFailed.Attempts, "failed attempts preserved");
            Check.Equal("decode-failed", jobFailed.FailureClass, "failed failureClass persisted");
            Check.Equal(JsonValueKind.String, jobFailed.FailureClassKind, "failed failureClass is a string");
            Check.True(jobFailed.QueuedMs >= 300, $"failed queuedMs reflects persisted timestamps ({jobFailed.QueuedMs})");
            Check.True(jobFailed.ReadMs >= 1200, $"failed readMs reflects persisted started->finished ({jobFailed.ReadMs})");
            Check.Equal(0, jobFailed.Passes, "failed passes 0");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "no reading fabricated by state reads");
            state.RowCSnapshot = (await ReadJobRowTextAsync(state.TargetConn, state.JobC))!;
        });

        await runner.RunAsync("get-job-404-and-400", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);

            var missingId = "job:synthetic-missing-07c";
            var missing = await api.GetAsync("/v1/jobs/" + missingId, engineAuth);
            var problem = AssertProblem(missing, 404, "not-found");
            Check.Equal("/v1/jobs/{jobId}", problem.GetProperty("instance").GetString(), "not-found instance is the route template");
            Check.NoLeak(missing.Body, "404 body", secrets);
            Check.True(!missing.Body.Contains(missingId, StringComparison.Ordinal), "404 body does not echo the requested job id");
            Check.True(!missing.Body.Contains("\"jobId\"", StringComparison.Ordinal), "404 body fabricates no job");

            var bad = await api.GetAsync("/v1/jobs/bad-" + Marker, engineAuth);
            var badProblem = AssertProblem(bad, 400, "validation-failed");
            Check.True(HasErrorPointer(badProblem, "/jobId"), "invalid job id pointer /jobId");
            Check.NoLeak(bad.Body, "400 body", Marker);
            Check.Equal(3, await CountJobsAsync(state.TargetConn), "missing/bad lookups created no row");
        });

        await runner.RunAsync("readings-still-unavailable", async () =>
        {
            using var api = new ApiClient(state.Host!.Port);

            var reading = await api.GetAsync("/v1/readings/rr:9001:v1", engineAuth);
            AssertProblem(reading, 503, "service-unavailable");
            Check.NoLeak(reading.Body, "reading 503 body", secrets);
            Check.True(!reading.Body.Contains("rr:9001:v1", StringComparison.Ordinal), "reading 503 body does not echo the reading id");

            var list = await api.GetAsync("/v1/readings?attachmentId=9001&originalDigest=" + DigestA, engineAuth);
            AssertProblem(list, 503, "service-unavailable");
            Check.NoLeak(list.Body, "readings list 503 body", secrets);
            Check.True(!list.Body.Contains(DigestA, StringComparison.Ordinal), "readings list 503 body does not echo the digest");

            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "no reading row exists");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Artifacts\""), "no artifact row exists");
        });

        await runner.RunAsync("restart-keeps-queued", async () =>
        {
            Check.True(state.Host is not null, "host not started");
            state.HostLogs.Add(await StopAndCaptureLogsAsync("host1", state.Host!));
            state.Host = null;
            Check.True(await WaitPortClosedAsync(state.HostPort), "first host released the lane D port");

            state.RestartHost = HostProcess.Start(hostDll, state.HostConfigPath);
            await state.RestartHost.WaitForListeningAsync();
            Check.Equal(state.HostPort, state.RestartHost.Port, "restarted host binds the same lane D port");

            using var api = new ApiClient(state.RestartHost.Port);
            var ready = await api.GetAsync("/health/ready");
            Check.Equal(204, ready.Status, "restarted host ready 204");

            var getA = await api.GetAsync("/v1/jobs/" + state.JobA, engineAuth);
            var jobA = AssertJobResponse(getA, "queued", "receipt-v2");
            Check.Equal(state.JobA, jobA.JobId, "restart kept queued job A");
            Check.Equal(0, jobA.Attempts, "restart kept attempts 0");
            Check.Equal(9001L, jobA.AttachmentId, "restart kept attachmentId");
            Check.Equal(DigestA, jobA.OriginalDigest, "restart kept digest");

            var dup = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA), engineAuth, KeyA);
            Check.Equal(state.JobA, AssertCreateJobResponse(dup, 200, KeyA), "idempotency survives restart (duplicate 200 same job)");

            var getC = await api.GetAsync("/v1/jobs/" + state.JobC, engineAuth);
            var jobC = AssertJobResponse(getC, "failed", "receipt-v2");
            Check.Equal("decode-failed", jobC.FailureClass, "restart kept failed job state");
            Check.Equal(3, await CountJobsAsync(state.TargetConn), "restart created no extra row");
            Check.Equal(state.RowASnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobA), "job A row byte-identical after restart");
            Check.Equal(state.RowBSnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobB), "job B row byte-identical after restart");
            Check.Equal(state.RowCSnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobC), "job C row unchanged by restart requests");
        });

        await runner.RunAsync("no-storage-keeps-503-placeholders", async () =>
        {
            state.NoStoragePort = PickFreeLaneDPort(state.HostPort);
            var configPath = Path.Combine(tempDir, "host-nostorage.json");
            await File.WriteAllTextAsync(configPath, BuildHostConfigWithoutStorage(state.NoStoragePort, engineKey, wrongScopeKey, disabledKey));

            state.NoStorageHost = HostProcess.Start(hostDll, configPath);
            await state.NoStorageHost.WaitForListeningAsync();
            Check.Equal(state.NoStoragePort, state.NoStorageHost.Port, "no-storage host binds its lane D port");

            using var api = new ApiClient(state.NoStorageHost.Port);
            Check.Equal(204, (await api.GetAsync("/health/ready")).Status, "no-storage host ready 204 (service-key readiness)");

            var create = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", "synthetic-ocr07c-nostorage"), engineAuth, "synthetic-ocr07c-nostorage");
            var createProblem = AssertProblem(create, 503, "service-unavailable");
            Check.True(createProblem.GetProperty("detail").GetString() is { Length: > 0 }, "no-storage 503 detail");
            Check.True(!create.Body.Contains("\"jobId\"", StringComparison.Ordinal), "no-storage 503 fabricates no job");
            Check.NoLeak(create.Body, "no-storage 503 body", secrets);

            var get = await api.GetAsync("/v1/jobs/job:9001", engineAuth);
            AssertProblem(get, 503, "service-unavailable");
            Check.NoLeak(get.Body, "no-storage GET 503 body", secrets);

            Check.Equal(3, await CountJobsAsync(state.TargetConn), "no-storage host wrote no job row");
            state.HostLogs.Add(await StopAndCaptureLogsAsync("no-storage", state.NoStorageHost));
            state.NoStorageHost = null;
        });

        await runner.RunAsync("config-bounds-preserved", async () =>
        {
            var storageMarker = "SYNTH-OCR07C-STORAGE-MARKER-9001";
            var badLimits = BuildStorageJson(state.TargetConn, QueueDepthCap).Replace("\"maxQueueDepth\":" + QueueDepthCap.ToString(CultureInfo.InvariantCulture), "\"maxQueueDepth\":0", StringComparison.Ordinal);
            var badUnknown = "{\"connectionString\":\"" + state.TargetConn + "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2,\"extra\":\"" + storageMarker + "\"," +
                "\"limits\":{\"maxQueueDepth\":2,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";
            var cases = new (string Label, string StorageJson)[]
            {
                ("storage-limit-out-of-range", badLimits),
                ("storage-unknown-property", badUnknown),
            };

            foreach (var (label, storageJson) in cases)
            {
                var path = Path.Combine(tempDir, $"host-bad-{label}.json");
                await File.WriteAllTextAsync(path, BuildHostConfig(state.NoStoragePort, engineKey, wrongScopeKey, disabledKey, storageJson));
                var result = await RunProcessAsync("dotnet", new[] { hostDll, "--config", path }, tempDir, 30);
                SessionCapture.Add(result.Output);
                Check.Equal(2, result.ExitCode, $"invalid config '{label}' exit code");
                Check.True(!result.Output.Contains("listening on", StringComparison.Ordinal), $"invalid config '{label}' must not listen");
                Check.True(result.Output.Contains("configuration error", StringComparison.Ordinal), $"invalid config '{label}' reports configuration error");
                Check.NoLeak(result.Output, $"invalid config '{label}' output", secrets);
                Check.NoLeak(result.Output, $"invalid config '{label}' output", state.TargetConn, storageMarker);
            }
        });

        await runner.RunAsync("outage-ready-503-and-store-fail-closed", async () =>
        {
            Check.True(state.RestartHost is not null, "restarted host not running");
            var stop = await RunProcessAsync("docker", new[] { "stop", containerName }, tempDir, 60);
            Check.Equal(0, stop.ExitCode, "disposable PostgreSQL stop exit code");

            using var api = new ApiClient(state.RestartHost!.Port);
            var stopwatch = Stopwatch.StartNew();
            var ready = await api.GetAsync("/health/ready");
            stopwatch.Stop();
            AssertProblem(ready, 503, "not-ready");
            Check.NoLeak(ready.Body, "outage not-ready body", secrets);
            Check.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), "outage readiness fails closed within the configured timeout");
            Check.True(!ready.Body.Contains($"{state.PgPort}", StringComparison.Ordinal), "not-ready body does not echo the store port");

            var live = await api.GetAsync("/health/live");
            Check.Equal(204, live.Status, "GET /health/live during outage");

            var metrics = await api.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metrics.Status, "GET /metrics authorized during outage");
            Check.Equal(0L, MetricValue(metrics.Body, "goldsettle_ocr_ready"), "readiness gauge 0 during outage");
            Check.NoLeak(metrics.Body, "outage metrics", secrets);

            var outageKey = "synthetic-ocr07c-job-outage-r3-v1";
            var outageBody = BuildCreateJobJson(9007, DigestAlt, 8, "image/jpeg", 50000, null, "ocr-config-v1", outageKey);
            var createOutage = await api.PostJsonAsync("/v1/jobs", outageBody, engineAuth, outageKey);
            AssertProblem(createOutage, 503, "service-unavailable");
            Check.True(!createOutage.Body.Contains("\"jobId\"", StringComparison.Ordinal), "outage create fabricates no job id");
            Check.True(!createOutage.Body.Contains(outageKey, StringComparison.Ordinal), "outage create does not echo the key");
            Check.NoLeak(createOutage.Body, "outage create 503 body", secrets);
            Check.NoLeak(createOutage.Body, "outage create 503 body", state.TargetConn);

            var existingOutage = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(9001, DigestA, 3, "image/jpeg", 81234, "assoc:9001", "ocr-config-v1", KeyA), engineAuth, KeyA);
            AssertProblem(existingOutage, 503, "service-unavailable");

            var getOutage = await api.GetAsync("/v1/jobs/" + state.JobA, engineAuth);
            AssertProblem(getOutage, 503, "service-unavailable");
            Check.True(!getOutage.Body.Contains(state.JobA, StringComparison.Ordinal), "outage GET fabricates no job state");
            Check.NoLeak(getOutage.Body, "outage GET 503 body", secrets);
            Check.NoLeak(getOutage.Body, "outage GET 503 body", state.TargetConn);

            Check.Equal(204, (await api.GetAsync("/health/live")).Status, "host alive after store outage probes");

            var start = await RunProcessAsync("docker", new[] { "start", containerName }, tempDir, 60);
            Check.Equal(0, start.ExitCode, "disposable PostgreSQL start exit code");

            ApiResponse? readyAgain = null;
            var lastStatus = 0;
            var deadline = DateTime.UtcNow.AddSeconds(180);
            while (DateTime.UtcNow < deadline)
            {
                var probe = await api.GetAsync("/health/ready");
                lastStatus = probe.Status;
                if (probe.Status == 204)
                {
                    readyAgain = probe;
                    break;
                }

                await Task.Delay(500);
            }

            if (readyAgain is null)
            {
                var ps = await RunProcessAsync("docker", new[] { "ps", "-a", "--filter", "name=" + containerName, "--format", "{{.Status}}" }, tempDir, 30);
                var published = await RunProcessAsync("docker", new[] { "port", containerName, "5432/tcp" }, tempDir, 30);
                throw new CheckFailure($"/health/ready after store recovery (last status {lastStatus}, ps={ps.Output.Trim()}, port={published.Output.Trim()})");
            }

            Check.Equal(string.Empty, readyAgain!.Body, "recovery ready body empty");
            var metricsAfter = await api.GetAsync("/metrics", engineAuth);
            Check.Equal(1L, MetricValue(metricsAfter.Body, "goldsettle_ocr_ready"), "readiness gauge 1 after recovery");

            // Pooled store connections may surface one stale-socket failure after the container restart;
            // poll the same running Host process until the durable read succeeds (no host restart).
            ApiResponse? getAfter = null;
            var getDeadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < getDeadline)
            {
                var probe = await api.GetAsync("/v1/jobs/" + state.JobA, engineAuth);
                if (probe.Status == 200)
                {
                    getAfter = probe;
                    break;
                }

                await Task.Delay(500);
            }

            Check.True(getAfter is not null, "GET queued job succeeds again after store recovery");
            var jobAfter = AssertJobResponse(getAfter!, "queued", "receipt-v2");
            Check.Equal(state.JobA, jobAfter.JobId, "recovered GET returns the same durable job");
            Check.Equal(3, await CountJobsAsync(state.TargetConn), "outage created no phantom row");
            Check.Equal(0, await CountJobsByKeyAsync(state.TargetConn, outageKey), "rejected outage key has no row");
            Check.Equal(state.RowASnapshot, await ReadJobRowTextAsync(state.TargetConn, state.JobA), "job A row unchanged across outage");
        });

        await runner.RunAsync("cleanup-logs-and-isolation", async () =>
        {
            Check.True(state.RestartHost is not null, "restarted host missing");
            state.HostLogs.Add(await StopAndCaptureLogsAsync("restart-host", state.RestartHost!));
            state.RestartHost = null;
            Check.Equal(3, state.HostLogs.Count, "captured logs for all three real Host processes");

            var combined = new StringBuilder();
            foreach (var hostLog in state.HostLogs)
            {
                combined.Append(string.Join("\n", hostLog.Stdout)).Append('\n').Append(string.Join("\n", hostLog.Stderr)).Append('\n');
                Check.True(hostLog.Stdout.Count == 1 && hostLog.Stdout[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), $"{hostLog.Name} stdout contains only the listening line");
                Check.Equal(0, hostLog.Stderr.Count, $"{hostLog.Name} stderr empty");
            }

            // Isolation: synthetic goldsettle sentinel untouched; only ocr + sentinel schema objects exist.
            Check.Equal(SentinelnNte, await ScalarStringAsync(state.TargetConn, "SELECT note FROM goldsettle.\"Sentinel\" WHERE id = 1"), "synthetic goldsettle sentinel unchanged");
            var schemas = await ScalarStringAsync(
                state.TargetConn,
                "SELECT string_agg(schema_name, ',' ORDER BY schema_name) FROM information_schema.schemata " +
                "WHERE schema_name NOT IN ('information_schema', 'pg_catalog') AND schema_name NOT LIKE 'pg_toast%' AND schema_name NOT LIKE 'pg_temp%'");
            Check.Equal("goldsettle,ocr,public", schemas, "only the disposable ocr schema and synthetic sentinel schema exist");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM information_schema.tables WHERE table_schema = 'public'"), "public schema has no tables");
            Check.Equal(7, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM information_schema.tables WHERE table_schema = 'ocr'"), "ocr schema has the 7 migration tables");

            Check.Equal(3, await CountJobsAsync(state.TargetConn), "final jobs count");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Readings\""), "final readings count zero");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Artifacts\""), "final artifacts count zero");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Annotations\""), "final annotations count zero");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"Reports\""), "final reports count zero");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"CleanupRuns\""), "final cleanup runs count zero");
            Check.Equal(0, await ScalarIntAsync(state.TargetConn, "SELECT count(*)::int FROM ocr.\"PolicySnapshots\""), "final policy snapshots count zero");

            var logs = combined.ToString();
            SessionCapture.Add(logs);
            Check.NoLeak(logs, "host logs", secrets);
            Check.NoLeak(logs, "host logs", state.AdminConn, state.TargetConn);

            var removed = await RunProcessAsync("docker", new[] { "rm", "-f", containerName }, tempDir, 60);
            Check.Equal(0, removed.ExitCode, "disposable PostgreSQL remove exit code");
            state.ContainerRemoved = true;
            var inspect = await RunProcessAsync("docker", new[] { "inspect", containerName }, tempDir, 30);
            Check.True(inspect.ExitCode != 0, "disposable PostgreSQL container removed");
        });

        await runner.RunAsync("no-secret-material-in-output", async () =>
        {
            var allBodies = SessionCapture.Snapshot();
            Check.True(allBodies.Count > 10, "captured response bodies for secret scan");
            foreach (var text in allBodies)
            {
                Check.NoLeak(text, "captured HTTP output", secrets);
                Check.NoLeak(text, "captured HTTP output", state.AdminConn, state.TargetConn);
            }
        });

        var failed = runner.Failed;
        var passed = runner.Passed;
        Console.WriteLine($"OCR_HOST_JOBS_E2E: {(failed == 0 ? "PASS" : "FAIL")} passed={passed} failed={failed} skipped=0");
        return failed == 0 ? 0 : 1;
    }

    private sealed class DisposableContainerGuard : IAsyncDisposable
    {
        private readonly string _containerName;
        private readonly string _tempDir;
        private readonly JobsState _state;

        public DisposableContainerGuard(string containerName, string tempDir, JobsState state)
        {
            _containerName = containerName;
            _tempDir = tempDir;
            _state = state;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var host in new[] { _state.Host, _state.RestartHost, _state.NoStorageHost })
            {
                if (host is not null)
                {
                    try
                    {
                        await host.DisposeAsync();
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            if (_state.ContainerStarted && !_state.ContainerRemoved)
            {
                try
                {
                    await RunProcessAsync("docker", new[] { "rm", "-f", _containerName }, _tempDir, 60);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    private sealed record JobView(
        string JobId,
        string State,
        int Attempts,
        JsonValueKind FailureClassKind,
        string? FailureClass,
        int QueuedMs,
        int ReadMs,
        int Passes,
        long AttachmentId,
        string? OriginalDigest,
        int SourceRevision,
        string? ConfigVersion,
        string? ReaderVersion);

    private static JobView AssertJobResponse(ApiResponse response, string expectedState, string expectedReaderVersion)
    {
        Check.Equal(200, response.Status, $"GET job HTTP status (body length {response.Body.Length})");
        Check.True(response.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true, $"GET job content type ({response.ContentType})");

        using var document = JsonDocument.Parse(response.Body);
        var root = document.RootElement;
        Check.Equal(JsonValueKind.Object, root.ValueKind, "Job body is a JSON object");

        var actualNames = root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var expectedNames = new[]
        {
            "jobId", "state", "attempts", "failureClass", "timings", "attachmentId", "originalDigest",
            "sourceRevision", "configVersion", "readerVersion",
        }.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check.True(actualNames.SequenceEqual(expectedNames), $"Job properties exactly match the frozen schema (got {string.Join(",", actualNames)})");

        var timings = root.GetProperty("timings");
        var timingNames = timings.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check.True(timingNames.SequenceEqual(new[] { "passes", "queuedMs", "readMs" }), $"JobTimings properties exact (got {string.Join(",", timingNames)})");
        Check.Equal(JsonValueKind.Number, timings.GetProperty("queuedMs").ValueKind, "queuedMs integer");
        Check.Equal(JsonValueKind.Number, timings.GetProperty("readMs").ValueKind, "readMs integer");
        Check.Equal(JsonValueKind.Number, timings.GetProperty("passes").ValueKind, "passes integer");
        var queuedMs = timings.GetProperty("queuedMs").GetInt32();
        var readMs = timings.GetProperty("readMs").GetInt32();
        var passes = timings.GetProperty("passes").GetInt32();
        Check.True(queuedMs >= 0 && readMs >= 0 && passes >= 0, "timings are non-negative integers");

        var state = root.GetProperty("state").GetString();
        Check.Equal(expectedState, state, "Job state");
        var readerVersion = root.GetProperty("readerVersion").GetString();
        Check.Equal(expectedReaderVersion, readerVersion, "server-resolved readerVersion");

        var failureClassKind = root.GetProperty("failureClass").ValueKind;
        var failureClass = failureClassKind == JsonValueKind.String ? root.GetProperty("failureClass").GetString() : null;
        if (expectedState == "failed")
        {
            Check.Equal(JsonValueKind.String, failureClassKind, "failed job carries failureClass");
        }
        else
        {
            Check.Equal(JsonValueKind.Null, failureClassKind, "non-failed job failureClass is null");
        }

        var jobId = root.GetProperty("jobId").GetString();
        Check.True(jobId is not null && Regex.IsMatch(jobId, "^job:[A-Za-z0-9][A-Za-z0-9._-]*$"), "Job jobId format");

        return new JobView(
            JobId: jobId!,
            State: state!,
            Attempts: root.GetProperty("attempts").GetInt32(),
            FailureClassKind: failureClassKind,
            FailureClass: failureClass,
            QueuedMs: queuedMs,
            ReadMs: readMs,
            Passes: passes,
            AttachmentId: root.GetProperty("attachmentId").GetInt64(),
            OriginalDigest: root.GetProperty("originalDigest").GetString(),
            SourceRevision: root.GetProperty("sourceRevision").GetInt32(),
            ConfigVersion: root.GetProperty("configVersion").GetString(),
            ReaderVersion: readerVersion);
    }

    private static string AssertCreateJobResponse(ApiResponse response, int expectedStatus, string expectedKey)
    {
        Check.Equal(expectedStatus, response.Status, $"POST /v1/jobs HTTP status (body: {Truncate(response.Body)})");
        Check.True(response.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true, $"POST content type ({response.ContentType})");

        using var document = JsonDocument.Parse(response.Body);
        var root = document.RootElement;
        Check.Equal(JsonValueKind.Object, root.ValueKind, "CreateJobResponse is a JSON object");
        var actualNames = root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check.True(actualNames.SequenceEqual(new[] { "idempotencyKey", "jobId", "state" }), $"CreateJobResponse properties exact (got {string.Join(",", actualNames)})");

        var jobId = root.GetProperty("jobId").GetString();
        Check.True(jobId is not null && Regex.IsMatch(jobId, "^job:[A-Za-z0-9][A-Za-z0-9._-]*$"), "CreateJobResponse jobId format");
        Check.Equal("queued", root.GetProperty("state").GetString(), "CreateJobResponse state queued");
        Check.Equal(expectedKey, root.GetProperty("idempotencyKey").GetString(), "CreateJobResponse idempotencyKey");
        Check.Equal("/v1/jobs/" + jobId, response.Location, "Location header points at the durable job");
        return jobId!;
    }

    private static JsonElement AssertProblem(ApiResponse response, int expectedStatus, string expectedCode, bool expectWwwAuthenticate = false)
    {
        Check.Equal(expectedStatus, response.Status, $"HTTP status (body length {response.Body.Length})");
        Check.True(response.ContentType?.Contains("application/problem+json", StringComparison.OrdinalIgnoreCase) == true, $"application/problem+json content type (got '{response.ContentType}')");

        using var document = JsonDocument.Parse(response.Body);
        var root = document.RootElement;
        Check.Equal(JsonValueKind.Object, root.ValueKind, "Problem body is a JSON object");

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "type", "title", "status", "detail", "instance", "code", "failureClass", "traceId", "errors",
        };
        foreach (var property in root.EnumerateObject())
        {
            Check.True(allowed.Contains(property.Name), $"Problem property '{property.Name}' is not in the frozen schema");
        }

        foreach (var required in new[] { "type", "title", "status", "code" })
        {
            Check.True(root.TryGetProperty(required, out _), $"Problem missing required '{required}'");
        }

        Check.Equal(ProblemTypeBase + expectedCode, root.GetProperty("type").GetString(), "Problem type");
        Check.Equal(expectedCode, root.GetProperty("code").GetString(), "Problem code");
        Check.Equal(expectedStatus, root.GetProperty("status").GetInt32(), "Problem status");
        Check.True(root.GetProperty("title").GetString() is { Length: > 0 }, "Problem title non-empty");
        if (root.TryGetProperty("detail", out var detail))
        {
            Check.True(detail.GetString() is { Length: > 0 }, "Problem detail non-empty");
        }

        if (root.TryGetProperty("instance", out var instance))
        {
            Check.True(instance.GetString() is { Length: > 0 }, "Problem instance non-empty");
        }

        if (expectWwwAuthenticate)
        {
            Check.True(response.WwwAuthenticate.Contains("Bearer", StringComparison.Ordinal), "WWW-Authenticate Bearer challenge");
        }

        return root.Clone();
    }

    private static bool HasErrorPointer(JsonElement problem, string pointer)
    {
        if (!problem.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in errors.EnumerateArray())
        {
            if (item.TryGetProperty("pointer", out var value) && string.Equals(value.GetString(), pointer, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildStorageJson(string connectionString, int maxQueueDepth)
    {
        return "{\"connectionString\":\"" + JsonStringBody(connectionString) + "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
            "\"limits\":{\"maxQueueDepth\":" + maxQueueDepth.ToString(CultureInfo.InvariantCulture) +
            ",\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";
    }

    private static string BuildStorageSettingsJson(string connectionString, int maxQueueDepth) =>
        "{\"store\":{\"connectionString\":\"" + JsonStringBody(connectionString) +
        "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2},\"limits\":{\"maxQueueDepth\":" +
        maxQueueDepth.ToString(CultureInfo.InvariantCulture) +
        ",\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";

    private static string JsonStringBody(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string BuildHostConfig(
        int port,
        string engineKey,
        string wrongScopeKey,
        string disabledKey,
        string storageJson)
    {
        var keys = "[" +
            "{\"id\":\"synthetic-engine\",\"sha256\":\"" + Sha256Hex(engineKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-other-scope\",\"sha256\":\"" + Sha256Hex(wrongScopeKey) + "\",\"scopes\":[\"other-scope\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-disabled\",\"sha256\":\"" + Sha256Hex(disabledKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":false}" +
            "]";
        return "{\"bindAddress\":\"127.0.0.1\",\"port\":" + port.ToString(CultureInfo.InvariantCulture) +
            ",\"maxRequestBodyBytes\":" + MaxRequestBodyBytes.ToString(CultureInfo.InvariantCulture) +
            ",\"serviceKeys\":" + keys + ",\"storage\":" + storageJson + "}";
    }

    private static string BuildHostConfigWithoutStorage(
        int port,
        string engineKey,
        string wrongScopeKey,
        string disabledKey)
    {
        var keys = "[" +
            "{\"id\":\"synthetic-engine\",\"sha256\":\"" + Sha256Hex(engineKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-other-scope\",\"sha256\":\"" + Sha256Hex(wrongScopeKey) + "\",\"scopes\":[\"other-scope\"],\"enabled\":true}," +
            "{\"id\":\"synthetic-disabled\",\"sha256\":\"" + Sha256Hex(disabledKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":false}" +
            "]";
        return "{\"bindAddress\":\"127.0.0.1\",\"port\":" + port.ToString(CultureInfo.InvariantCulture) +
            ",\"maxRequestBodyBytes\":" + MaxRequestBodyBytes.ToString(CultureInfo.InvariantCulture) +
            ",\"serviceKeys\":" + keys + "}";
    }

    private static string BuildCreateJobJson(
        long attachmentId,
        string digest,
        int sourceRevision,
        string mime,
        long byteLength,
        string? associationId,
        string configVersion,
        string bodyKey,
        bool includeBodyKey = true)
    {
        var request = new JsonObject
        {
            ["attachmentId"] = attachmentId,
            ["originalDigest"] = digest,
            ["sourceRevision"] = sourceRevision,
            ["mime"] = mime,
            ["byteLength"] = byteLength,
            ["configVersion"] = configVersion,
            ["callbackUrl"] = null,
        };
        if (associationId is not null)
        {
            request["associationId"] = associationId;
        }

        if (includeBodyKey && bodyKey.Length > 0)
        {
            request["idempotencyKey"] = bodyKey;
        }

        return request.ToJsonString();
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];

    private static async Task<int> CountReadyLogsAsync(string containerName, string tempDir)
    {
        var logs = await RunProcessAsync("docker", new[] { "logs", containerName }, tempDir, 30);
        return Regex.Matches(logs.Output, "database system is ready to accept connections").Count;
    }

    private sealed record HostLogSnapshot(string Name, IReadOnlyList<string> Stdout, IReadOnlyList<string> Stderr);

    private static async Task<HostLogSnapshot> StopAndCaptureLogsAsync(string name, HostProcess host)
    {
        var stopped = await host.StopAsync();
        Check.True(stopped, $"{name} exited on stop");
        var snapshot = new HostLogSnapshot(name, host.StdoutLines.ToArray(), host.StderrLines.ToArray());
        await host.DisposeAsync();
        return snapshot;
    }

    private static async Task<int> CountJobsAsync(string connectionString) =>
        await ScalarIntAsync(connectionString, "SELECT count(*)::int FROM ocr.\"Jobs\"");

    private static async Task<int> CountJobsByKeyAsync(string connectionString, string key) =>
        await ScalarIntAsync(connectionString, "SELECT count(*)::int FROM ocr.\"Jobs\" WHERE idempotency_key = @key", ("key", key));

    private static async Task<int> PendingDepthAsync(string connectionString) =>
        await ScalarIntAsync(connectionString, "SELECT count(*)::int FROM ocr.\"Jobs\" WHERE state IN ('queued', 'running')");

    private static async Task<string?> ReadJobRowTextAsync(string connectionString, string jobId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT row_to_json(j)::text FROM ocr.\"Jobs\" AS j WHERE job_id = @id";
        command.Parameters.AddWithValue("id", jobId);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : (string)value;
    }

    private static async Task<int> ScalarIntAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarStringAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task ExecAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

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

    private static int PickFreeEphemeralPort(int exclude)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (port != exclude)
            {
                return port;
            }
        }

        throw new CheckFailure("Could not allocate a distinct ephemeral loopback port.");
    }

    private static long MetricValue(string metrics, string seriesPrefix)
    {
        foreach (var line in metrics.Split('\n'))
        {
            if (line.StartsWith(seriesPrefix + " ", StringComparison.Ordinal))
            {
                return long.Parse(line[(seriesPrefix.Length + 1)..].Trim(), CultureInfo.InvariantCulture);
            }
        }

        throw new CheckFailure($"Metric series missing: {seriesPrefix}");
    }

    private static async Task<bool> WaitPortClosedAsync(int port)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            if (!listeners.Any(endpoint => endpoint.Port == port))
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private static string RandomKey()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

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