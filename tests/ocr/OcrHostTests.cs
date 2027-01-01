#:package Npgsql@10.0.4
#:project ../../ocr-service/src/Storage/GoldSettle.Ocr.Storage.csproj

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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

// OCR-06A runnable HTTP API E2E (synthetic data only; loopback host; no database/provider).
// Single owned file: run with `dotnet run tests/ocr/OcrHostTests.cs`.
return await OcrHostE2E.RunAsync();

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
            if (text.Contains(secret, StringComparison.Ordinal))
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

internal sealed record ApiResponse(int Status, string? ContentType, string Body, string WwwAuthenticate);

internal sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;

    public ApiClient(int port)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(10),
        };
    }

    public Task<ApiResponse> GetAsync(string pathAndQuery, string? authorization = null) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, pathAndQuery), authorization);

    public Task<ApiResponse> DeleteAsync(string pathAndQuery, string? authorization = null) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Delete, pathAndQuery), authorization);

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

    public Task<ApiResponse> PostChunkedJsonAsync(string pathAndQuery, byte[] payload, string? authorization)
    {
        var content = new StreamContent(new NonSeekableStream(payload));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, pathAndQuery) { Content = content };
        request.Headers.TransferEncodingChunked = true;
        return SendAsync(request, authorization);
    }

    public async Task<ApiResponse> SendWithDuplicateAuthorizationAsync(string pathAndQuery, string first, string second)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        request.Headers.TryAddWithoutValidation("Authorization", first);
        request.Headers.TryAddWithoutValidation("Authorization", second);
        return await SendAsync(request, null);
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
            var contentType = response.Content?.Headers.ContentType?.ToString();
            var wwwAuthenticate = string.Join(", ", response.Headers.WwwAuthenticate.Select(item => item.ToString()));
            return new ApiResponse((int)response.StatusCode, contentType, body, wwwAuthenticate);
        }
    }

    public void Dispose() => _http.Dispose();
}

internal sealed class NonSeekableStream : Stream
{
    private readonly byte[] _data;
    private int _position;

    public NonSeekableStream(byte[] data) => _data = data;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var remaining = _data.Length - _position;
        var take = Math.Min(remaining, count);
        if (take <= 0)
        {
            return 0;
        }

        Array.Copy(_data, _position, buffer, offset, take);
        _position += take;
        return take;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Read(buffer, offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var remaining = _data.Length - _position;
        var take = Math.Min(remaining, buffer.Length);
        if (take <= 0)
        {
            return ValueTask.FromResult(0);
        }

        _data.AsSpan(_position, take).CopyTo(buffer.Span);
        _position += take;
        return ValueTask.FromResult(take);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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

    public static HostProcess Start(string dllPath, string configPath, bool configViaEnvironment = false)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(dllPath);
        if (configViaEnvironment)
        {
            info.Environment["GOLDSETTLE_OCR_CONFIG"] = configPath;
        }
        else
        {
            info.ArgumentList.Add("--config");
            info.ArgumentList.Add(configPath);
        }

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
        var delay = Task.Delay(TimeSpan.FromSeconds(25));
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

internal static class OcrHostE2E
{
    private const string ProblemTypeBase = "https://schemas.goldsettle.invalid/ocr/problems/";
    private const int MaxRequestBodyBytes = 4096;

    public static async Task<int> RunAsync()
    {
        var repoRoot = FindRepoRoot();
        var hostProject = Path.Combine(repoRoot, "ocr-service", "src", "Host", "GoldSettle.Ocr.Host.csproj");
        var hostDll = Path.Combine(repoRoot, "ocr-service", "src", "Host", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Host.dll");

        var build = await RunProcessAsync("dotnet", new[] { "build", hostProject, "--nologo", "-v", "q" }, repoRoot, 180);
        Check.True(build.ExitCode == 0, $"Host build failed (exit {build.ExitCode}): {build.Output}");
        Check.True(File.Exists(hostDll), "Host executable assembly was not produced.");
        Console.WriteLine("Host build: exit=0");

        var tempDir = Path.Combine(Path.GetTempPath(), "gs-ocr-host-e2e-" + Guid.NewGuid().ToString("N"));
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
        var unknownKey = RandomKey();
        var marker = "SYNTH-ECHO-MARKER-7001";
        var allSecrets = new[] { engineKey, wrongScopeKey, disabledKey, unknownKey };

        var configPath = Path.Combine(tempDir, "host1.json");
        var configJson = $$"""
            {
              "bindAddress": "127.0.0.1",
              "port": 0,
              "maxRequestBodyBytes": {{MaxRequestBodyBytes}},
              "serviceKeys": [
                { "id": "synthetic-engine", "sha256": "{{Sha256Hex(engineKey)}}", "scopes": ["goldsettle-engine"], "enabled": true },
                { "id": "synthetic-other-scope", "sha256": "{{Sha256Hex(wrongScopeKey)}}", "scopes": ["other-scope"], "enabled": true },
                { "id": "synthetic-disabled", "sha256": "{{Sha256Hex(disabledKey)}}", "scopes": ["goldsettle-engine"], "enabled": false }
              ]
            }
            """;
        await File.WriteAllTextAsync(configPath, configJson);

        var runner = new CheckRunner();
        var engineAuth = "Bearer " + engineKey;
        var otherScopeAuth = "Bearer " + wrongScopeKey;
        var disabledAuth = "Bearer " + disabledKey;
        var digestValid = "sha256:" + new string('0', 60) + "9001";

        await runner.RunAsync("config-hash-only", async () =>
        {
            var stored = await File.ReadAllTextAsync(configPath);
            Check.NoLeak(stored, "config file", allSecrets);
            Check.True(stored.Contains(Sha256Hex(engineKey), StringComparison.Ordinal), "config stores the engine key SHA-256 hash");
            Check.True(engineKey.Length == 64 && engineKey.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), "synthetic raw key format");
        });

        HostProcess? host1 = null;
        try
        {
            host1 = HostProcess.Start(hostDll, configPath);
            await host1.WaitForListeningAsync();
            Console.WriteLine($"Host1 listening on loopback port {host1.Port}");
            using var api = new ApiClient(host1.Port);
            var host1Process = host1;

            await runner.RunAsync("health-live-unauthenticated-204", async () =>
            {
                var response = await api.GetAsync("/health/live");
                Check.Equal(204, response.Status, "GET /health/live");
                Check.Equal(string.Empty, response.Body, "GET /health/live body");
            });

            await runner.RunAsync("health-ready-204", async () =>
            {
                var response = await api.GetAsync("/health/ready");
                Check.Equal(204, response.Status, "GET /health/ready");
                Check.Equal(string.Empty, response.Body, "GET /health/ready body");
            });

            await runner.RunAsync("metrics-missing-auth-401", async () =>
            {
                var response = await api.GetAsync("/metrics");
                AssertProblem(response, 401, "unauthorized", expectWwwAuthenticate: true);
                Check.NoLeak(response.Body, "401 body", allSecrets);
                Check.NoLeak(response.Body, "401 body", "Bearer", "Authorization");
            });

            await runner.RunAsync("metrics-invalid-auth-401", async () =>
            {
                var invalidHeaders = new[]
                {
                    "Bearer not-a-key",
                    "Bearer " + engineKey.ToUpperInvariant(),
                    "Bearer " + unknownKey,
                    "Bearer",
                    "Bearer  " + engineKey,
                    "Basic c3ludGhldGljOm90aGVy",
                };
                foreach (var header in invalidHeaders)
                {
                    var response = await api.GetAsync("/metrics", header);
                    AssertProblem(response, 401, "unauthorized", expectWwwAuthenticate: true);
                }

                var duplicate = await api.SendWithDuplicateAuthorizationAsync("/metrics", engineAuth, otherScopeAuth);
                AssertProblem(duplicate, 401, "unauthorized", expectWwwAuthenticate: true);
            });

            await runner.RunAsync("metrics-disabled-key-401", async () =>
            {
                var response = await api.GetAsync("/metrics", disabledAuth);
                AssertProblem(response, 401, "unauthorized", expectWwwAuthenticate: true);
            });

            await runner.RunAsync("metrics-wrong-scope-403", async () =>
            {
                var response = await api.GetAsync("/metrics", otherScopeAuth);
                AssertProblem(response, 403, "forbidden");
                Check.NoLeak(response.Body, "403 body", allSecrets);
            });

            await runner.RunAsync("metrics-valid-key-200-pii-free", async () =>
            {
                var response = await api.GetAsync("/metrics", engineAuth);
                Check.Equal(200, response.Status, "GET /metrics authorized");
                Check.True(response.ContentType?.Contains("text/plain", StringComparison.OrdinalIgnoreCase) == true, $"metrics content type ({response.ContentType})");
                Check.True(response.Body.Contains("# TYPE goldsettle_ocr_http_requests_total counter", StringComparison.Ordinal), "requests counter exposition");
                Check.True(response.Body.Contains("goldsettle_ocr_auth_failures_total{reason=\"missing\"}", StringComparison.Ordinal), "missing auth counter");
                Check.True(response.Body.Contains("goldsettle_ocr_auth_failures_total{reason=\"invalid\"}", StringComparison.Ordinal), "invalid auth counter");
                Check.True(response.Body.Contains("goldsettle_ocr_auth_failures_total{reason=\"forbidden\"}", StringComparison.Ordinal), "forbidden auth counter");
                Check.True(MetricValue(response.Body, "goldsettle_ocr_ready") == 1, "readiness gauge after /health/ready");
                Check.NoLeak(response.Body, "metrics body", allSecrets);
                Check.NoLeak(response.Body, "metrics body", "Bearer", "Authorization");
            });

            await runner.RunAsync("metrics-lowercase-bearer-scheme-200", async () =>
            {
                var response = await api.GetAsync("/metrics", "bearer " + engineKey);
                Check.Equal(200, response.Status, "lowercase bearer scheme accepted");
            });

            await runner.RunAsync("v1-auth-enforced-401-403", async () =>
            {
                var missing = await api.GetAsync("/v1/jobs/job:9001");
                AssertProblem(missing, 401, "unauthorized", expectWwwAuthenticate: true);
                var forbidden = await api.GetAsync("/v1/jobs/job:9001", otherScopeAuth);
                AssertProblem(forbidden, 403, "forbidden");
                var disabled = await api.GetAsync("/v1/jobs/job:9001", disabledAuth);
                AssertProblem(disabled, 401, "unauthorized", expectWwwAuthenticate: true);
            });

            await runner.RunAsync("v1-get-job-valid-503-no-fabrication", async () =>
            {
                var response = await api.GetAsync("/v1/jobs/job:9001", engineAuth);
                AssertProblem(response, 503, "service-unavailable");
                Check.NoLeak(response.Body, "503 body", "job:9001");
                Check.NoLeak(response.Body, "503 body", allSecrets);
            });

            await runner.RunAsync("v1-get-job-invalid-id-400-no-echo", async () =>
            {
                var response = await api.GetAsync("/v1/jobs/bad-" + marker, engineAuth);
                var problem = AssertProblem(response, 400, "validation-failed");
                Check.True(HasErrorPointer(problem, "/jobId"), "error pointer /jobId");
                Check.NoLeak(response.Body, "400 body", marker);
            });

            await runner.RunAsync("v1-get-reading-valid-503-and-invalid-400", async () =>
            {
                var valid = await api.GetAsync("/v1/readings/rr:9001:v1", engineAuth);
                AssertProblem(valid, 503, "service-unavailable");
                Check.NoLeak(valid.Body, "503 body", "rr:9001:v1");

                var invalid = await api.GetAsync("/v1/readings/bad-" + marker, engineAuth);
                var problem = AssertProblem(invalid, 400, "validation-failed");
                Check.True(HasErrorPointer(problem, "/readingId"), "error pointer /readingId");
                Check.NoLeak(invalid.Body, "400 body", marker);
            });

            await runner.RunAsync("v1-readings-list-validation", async () =>
            {
                var missing = await api.GetAsync("/v1/readings", engineAuth);
                var missingProblem = AssertProblem(missing, 400, "validation-failed");
                Check.True(HasErrorPointer(missingProblem, "/attachmentId"), "missing attachmentId pointer");
                Check.True(HasErrorPointer(missingProblem, "/originalDigest"), "missing originalDigest pointer");

                var invalid = await api.GetAsync($"/v1/readings?attachmentId=0&originalDigest=sha256:{marker}", engineAuth);
                var invalidProblem = AssertProblem(invalid, 400, "validation-failed");
                Check.True(HasErrorPointer(invalidProblem, "/attachmentId"), "invalid attachmentId pointer");
                Check.True(HasErrorPointer(invalidProblem, "/originalDigest"), "invalid originalDigest pointer");
                Check.NoLeak(invalid.Body, "400 body", marker);

                var duplicate = await api.GetAsync($"/v1/readings?attachmentId=9001&attachmentId=9002&originalDigest={digestValid}", engineAuth);
                var duplicateProblem = AssertProblem(duplicate, 400, "validation-failed");
                Check.True(HasErrorPointer(duplicateProblem, "/attachmentId"), "duplicate attachmentId pointer");

                var valid = await api.GetAsync($"/v1/readings?attachmentId=9001&originalDigest={digestValid}", engineAuth);
                AssertProblem(valid, 503, "service-unavailable");
                Check.NoLeak(valid.Body, "503 body", digestValid);
            });

            await runner.RunAsync("v1-create-job-valid-503-idempotency-forms", async () =>
            {
                var requestJson = BuildCreateJobJson(marker);
                var headerKey = "synthetic-ocr-job-9001-r3-v1";

                var both = await api.PostJsonAsync("/v1/jobs", requestJson, engineAuth, headerKey);
                AssertProblem(both, 503, "service-unavailable");
                Check.NoLeak(both.Body, "503 body", headerKey);
                Check.NoLeak(both.Body, "503 body", "9001");
                Check.NoLeak(both.Body, "503 body", allSecrets);

                var bodyOnly = await api.PostJsonAsync("/v1/jobs", requestJson, engineAuth);
                AssertProblem(bodyOnly, 503, "service-unavailable");

                var headerOnlyJson = BuildCreateJobJson(marker, includeIdempotencyKey: false);
                var headerOnly = await api.PostJsonAsync("/v1/jobs", headerOnlyJson, engineAuth, headerKey);
                AssertProblem(headerOnly, 503, "service-unavailable");
            });

            await runner.RunAsync("v1-create-job-validation-400", async () =>
            {
                var headerKey = "synthetic-ocr-job-9001-r3-v1";

                async Task Expect400(string label, string json, string? header, string pointer, string? expectedCode = null)
                {
                    var response = await api.PostJsonAsync("/v1/jobs", json, engineAuth, header);
                    var problem = AssertProblem(response, 400, "validation-failed");
                    Check.True(HasErrorPointer(problem, pointer), $"{label}: pointer {pointer}");
                    if (expectedCode is not null)
                    {
                        Check.True(HasErrorCode(problem, pointer, expectedCode), $"{label}: code {expectedCode}");
                    }

                    Check.NoLeak(response.Body, label, marker);
                    Check.NoLeak(response.Body, label, allSecrets);
                }

                var missingDigest = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                missingDigest.Remove("originalDigest");
                await Expect400("missing-originalDigest", missingDigest.ToJsonString(), headerKey, "/originalDigest", "required");

                var nonNullCallback = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                nonNullCallback["callbackUrl"] = "https://callback.invalid/" + marker;
                await Expect400("non-null-callbackUrl", nonNullCallback.ToJsonString(), headerKey, "/callbackUrl", "const");

                var readerVersion = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                readerVersion["readerVersion"] = "receipt-v2";
                await Expect400("server-resolved-readerVersion", readerVersion.ToJsonString(), headerKey, "/readerVersion", "additionalProperties");

                var unknownProperty = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                unknownProperty[marker] = "value";
                await Expect400("unknown-property", unknownProperty.ToJsonString(), headerKey, "/", "additionalProperties");

                var badDigest = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                badDigest["originalDigest"] = "sha256:" + marker;
                await Expect400("invalid-digest", badDigest.ToJsonString(), headerKey, "/originalDigest", "pattern");

                var badMime = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                badMime["mime"] = "text/plain";
                await Expect400("invalid-mime", badMime.ToJsonString(), headerKey, "/mime", "enum");

                var negativeRevision = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                negativeRevision["sourceRevision"] = -1;
                await Expect400("negative-sourceRevision", negativeRevision.ToJsonString(), headerKey, "/sourceRevision", "minimum");

                var zeroAttachment = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                zeroAttachment["attachmentId"] = 0;
                await Expect400("zero-attachmentId", zeroAttachment.ToJsonString(), headerKey, "/attachmentId", "minimum");

                var fractionalBytes = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                fractionalBytes["byteLength"] = 1.5;
                await Expect400("non-integer-byteLength", fractionalBytes.ToJsonString(), headerKey, "/byteLength", "type");

                var emptyConfig = JsonNode.Parse(BuildCreateJobJson(marker))!.AsObject();
                emptyConfig["configVersion"] = "";
                await Expect400("empty-configVersion", emptyConfig.ToJsonString(), headerKey, "/configVersion", "minLength");

                await Expect400("idempotency-mismatch", BuildCreateJobJson(marker), "other-idempotency-key", "/idempotencyKey", "idempotency-key");

                var noIdempotencyJson = BuildCreateJobJson(marker, includeIdempotencyKey: false);
                await Expect400("idempotency-missing", noIdempotencyJson, null, "/idempotencyKey", "idempotency-key");

                await Expect400("idempotency-header-too-long", BuildCreateJobJson(marker), new string('k', 201), "/idempotencyKey", "maxLength");

                await Expect400("malformed-json", "{\"attachmentId\":" + marker, headerKey, "/", "json");

                await Expect400("non-object-json", "[]", headerKey, "/", "type");

                var wrongContentType = await api.PostJsonAsync("/v1/jobs", BuildCreateJobJson(marker), engineAuth, headerKey, "text/plain");
                var wrongProblem = AssertProblem(wrongContentType, 400, "validation-failed");
                Check.True(HasErrorPointer(wrongProblem, "/"), "content-type pointer /");
                Check.NoLeak(wrongContentType.Body, "content-type body", marker);
            });

            await runner.RunAsync("request-size-limit-content-length-413", async () =>
            {
                var oversized = BuildCreateJobJson(marker) + new string(' ', MaxRequestBodyBytes);
                var response = await api.PostJsonAsync("/v1/jobs", oversized, engineAuth, "synthetic-ocr-job-9001-r3-v1");
                AssertProblem(response, 413, "payload-too-large");
                Check.NoLeak(response.Body, "413 body", "synthetic-ocr-job-9001-r3-v1");
                Check.NoLeak(response.Body, "413 body", allSecrets);

                var unauthenticated = await api.PostJsonAsync("/v1/jobs", oversized, null, "synthetic-ocr-job-9001-r3-v1");
                AssertProblem(unauthenticated, 401, "unauthorized", expectWwwAuthenticate: true);
            });

            await runner.RunAsync("request-size-limit-chunked-413", async () =>
            {
                var oversized = Encoding.UTF8.GetBytes(BuildCreateJobJson(marker) + new string(' ', MaxRequestBodyBytes));
                Check.True(oversized.Length > MaxRequestBodyBytes, "chunked payload exceeds limit");
                var response = await api.PostChunkedJsonAsync("/v1/jobs", oversized, engineAuth);
                AssertProblem(response, 413, "payload-too-large");
                Check.NoLeak(response.Body, "413 body", allSecrets);
            });

            await runner.RunAsync("unknown-routes-404-problem", async () =>
            {
                var unknownAuthorized = await api.GetAsync("/v1/unknown-" + marker, engineAuth);
                AssertProblem(unknownAuthorized, 404, "not-found");
                Check.NoLeak(unknownAuthorized.Body, "404 body", marker);

                var unknownUnauthorized = await api.GetAsync("/v1/unknown-" + marker);
                AssertProblem(unknownUnauthorized, 401, "unauthorized", expectWwwAuthenticate: true);

                var deleteReading = await api.DeleteAsync("/v1/readings/rr:9001:v1", engineAuth);
                AssertProblem(deleteReading, 404, "not-found");

                var getJobs = await api.GetAsync("/v1/jobs", engineAuth);
                AssertProblem(getJobs, 404, "not-found");

                var outside = await api.GetAsync("/not-contract-" + marker);
                AssertProblem(outside, 404, "not-found");
                Check.NoLeak(outside.Body, "404 body", marker);
            });

            await runner.RunAsync("metrics-final-counters-pii-free", async () =>
            {
                var response = await api.GetAsync("/metrics", engineAuth);
                Check.Equal(200, response.Status, "GET /metrics");
                var metrics = response.Body;
                Check.True(MetricValue(metrics, "goldsettle_ocr_auth_failures_total{reason=\"missing\"}") >= 3, "missing auth counter >= 3");
                Check.True(MetricValue(metrics, "goldsettle_ocr_auth_failures_total{reason=\"invalid\"}") >= 6, "invalid auth counter >= 6");
                Check.True(MetricValue(metrics, "goldsettle_ocr_auth_failures_total{reason=\"forbidden\"}") >= 2, "forbidden auth counter >= 2");
                Check.True(MetricValue(metrics, "goldsettle_ocr_request_rejections_total{reason=\"payload_too_large\"}") >= 2, "payload_too_large counter >= 2");
                Check.True(MetricValue(metrics, "goldsettle_ocr_request_rejections_total{reason=\"validation_failed\"}") >= 10, "validation_failed counter >= 10");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"GET\",route=\"/health/live\",status=\"204\"}") >= 1, "health/live request counter");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"GET\",route=\"/v1/jobs/{jobId}\",status=\"401\"}") >= 1, "route /v1/jobs/{jobId} 401 counter");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"GET\",route=\"/v1/jobs/{jobId}\",status=\"403\"}") >= 1, "route /v1/jobs/{jobId} 403 counter");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"POST\",route=\"/v1/jobs\",status=\"413\"}") >= 1, "route /v1/jobs 413 counter");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"POST\",route=\"/v1/jobs\",status=\"503\"}") >= 1, "route /v1/jobs 503 counter");
                Check.True(MetricValue(metrics, "goldsettle_ocr_http_requests_total{method=\"GET\",route=\"unmatched\",status=\"404\"}") >= 1, "unmatched 404 counter");
                Check.True(metrics.Contains("route=\"unmatched\"", StringComparison.Ordinal), "unmatched route label present");
                Check.NoLeak(metrics, "metrics", allSecrets);
                Check.NoLeak(metrics, "metrics", marker);
                Check.NoLeak(metrics, "metrics", "Bearer", "Authorization", "job:9001", "synthetic-ocr-job-9001-r3-v1", "/v1/unknown-");
            });

            await runner.RunAsync("host1-stop-and-log-safety", async () =>
            {
                var stopped = await host1Process.StopAsync();
                Check.True(stopped, "host1 exited after stop");
                Check.True(await IsPortClosedAsync(host1Process.Port), "host1 port released after stop");

                var stdout = host1Process.StdoutText;
                var stderr = host1Process.StderrText;
                var combined = stdout + "\n" + stderr;
                Check.NoLeak(combined, "host1 logs", allSecrets);
                Check.NoLeak(combined, "host1 logs", marker, "Bearer", "Authorization", "synthetic-ocr-job-9001-r3-v1", "job:9001", "rr:9001:v1");
                Check.True(host1Process.StdoutLines.Count == 1 && host1Process.StdoutLines[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), $"host1 stdout contains only the listening line (lines={host1Process.StdoutLines.Count})");
                Check.Equal(0, host1Process.StderrLines.Count, "host1 stderr empty");
            });
        }
        finally
        {
            if (host1 is not null)
            {
                await host1.DisposeAsync();
            }
        }

        // Host 2: valid config with no service keys (fail-closed readiness) started via environment config variable.
        var config2Path = Path.Combine(tempDir, "host2.json");
        await File.WriteAllTextAsync(config2Path, $$"""
            {
              "bindAddress": "127.0.0.1",
              "port": 0,
              "serviceKeys": []
            }
            """);
        HostProcess? host2 = null;
        try
        {
            host2 = HostProcess.Start(hostDll, config2Path, configViaEnvironment: true);
            await host2.WaitForListeningAsync();
            using var api2 = new ApiClient(host2.Port);
            var host2Process = host2;

            await runner.RunAsync("host2-not-ready-and-fail-closed-auth", async () =>
            {
                var live = await api2.GetAsync("/health/live");
                Check.Equal(204, live.Status, "host2 /health/live");

                var ready = await api2.GetAsync("/health/ready");
                AssertProblem(ready, 503, "not-ready");
                Check.NoLeak(ready.Body, "not-ready body", allSecrets);

                var metrics = await api2.GetAsync("/metrics", engineAuth);
                AssertProblem(metrics, 401, "unauthorized", expectWwwAuthenticate: true);

                var jobs = await api2.GetAsync("/v1/jobs/job:9001", engineAuth);
                AssertProblem(jobs, 401, "unauthorized", expectWwwAuthenticate: true);

                var stopped = await host2Process.StopAsync();
                Check.True(stopped, "host2 exited after stop");
                var combined = host2Process.StdoutText + "\n" + host2Process.StderrText;
                Check.NoLeak(combined, "host2 logs", allSecrets);
                Check.True(host2Process.StdoutLines.Count == 1 && host2Process.StdoutLines[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), "host2 stdout contains only the listening line");
                Check.Equal(0, host2Process.StderrLines.Count, "host2 stderr empty");
            });
        }
        finally
        {
            if (host2 is not null)
            {
                await host2.DisposeAsync();
            }
        }

        await runner.RunAsync("invalid-config-fails-closed", async () =>
        {
            var badHashPath = Path.Combine(tempDir, "bad-hash.json");
            await File.WriteAllTextAsync(badHashPath, $$"""
                {
                  "serviceKeys": [
                    { "id": "bad", "sha256": "INVALID-HASH-{{marker}}", "scopes": ["goldsettle-engine"] }
                  ]
                }
                """);
            var badHash = await RunProcessAsync("dotnet", new[] { hostDll, "--config", badHashPath }, tempDir, 30);
            Check.Equal(2, badHash.ExitCode, "invalid hash config exit code");
            Check.True(!badHash.Output.Contains("listening on", StringComparison.Ordinal), "invalid config must not listen");
            Check.True(badHash.Output.Contains("configuration error", StringComparison.Ordinal), "invalid config reports configuration error");
            Check.NoLeak(badHash.Output, "invalid config output", marker);

            var unknownPropertyPath = Path.Combine(tempDir, "unknown-property.json");
            await File.WriteAllTextAsync(unknownPropertyPath, $$"""
                {
                  "apiKey": "{{engineKey}}",
                  "serviceKeys": []
                }
                """);
            var unknownProperty = await RunProcessAsync("dotnet", new[] { hostDll, "--config", unknownPropertyPath }, tempDir, 30);
            Check.Equal(2, unknownProperty.ExitCode, "unknown property config exit code");
            Check.NoLeak(unknownProperty.Output, "unknown property output", allSecrets);
            Check.True(!unknownProperty.Output.Contains("listening on", StringComparison.Ordinal), "unknown property config must not listen");

            var noArg = await RunProcessAsync("dotnet", new[] { hostDll }, tempDir, 30);
            Check.Equal(2, noArg.ExitCode, "missing config argument exit code");
            Check.True(noArg.Output.Contains("configuration error", StringComparison.Ordinal), "missing config reports configuration error");

            var missingFile = await RunProcessAsync("dotnet", new[] { hostDll, "--config", Path.Combine(tempDir, "missing.json") }, tempDir, 30);
            Check.Equal(2, missingFile.ExitCode, "missing config file exit code");
            Check.True(!missingFile.Output.Contains("listening on", StringComparison.Ordinal), "missing config file must not listen");
        });

        await RunStoreReadinessChecksAsync(hostDll, tempDir, runner, engineAuth, engineKey, allSecrets, marker);

        var failed = runner.Failed;
        var passed = runner.Passed;
        Console.WriteLine($"OCR_HOST_E2E: {(failed == 0 ? "PASS" : "FAIL")} passed={passed} failed={failed} skipped=0");
        return failed == 0 ? 0 : 1;
    }

    private sealed class HostStoreState
    {
        public bool ContainerStarted;
        public bool ContainerRemoved;
        public int Port;
        public string AdminConnectionString = string.Empty;
        public string TargetConnectionString = string.Empty;
        public HostProcess? Host;
    }

    // OCR-06B approved Host wiring E2E: real Host process with a `storage` section against an isolated
    // disposable PostgreSQL container: healthy (/health/ready 204 after migration) -> PostgreSQL outage
    // (fail-closed 503 not-ready, /health/live stays 204, readiness gauge 0) -> recovery (204 again).
    private static async Task RunStoreReadinessChecksAsync(
        string hostDll,
        string tempDir,
        CheckRunner runner,
        string engineAuth,
        string engineKey,
        string[] allSecrets,
        string marker)
    {
        var containerName = "gs-ocr06b-host-e2e-" + Guid.NewGuid().ToString("N")[..10];
        var disposablePassword = RandomKey();
        var secrets = allSecrets.Append(disposablePassword).ToArray();
        var targetDbName = "goldsettle_ocr_test_ocr06b";
        var hostConfigPath = Path.Combine(tempDir, "host3-storage.json");
        var state = new HostStoreState();

        await using var containerGuard = new DisposableContainerGuard(containerName, tempDir, state);

        await runner.RunAsync("host3-store-setup-disposable-db", async () =>
        {
            // Fixed free loopback host port: Docker Desktop reassigns an ephemeral host port on
            // container restart, so outage -> recovery requires a fixed published host port.
            var probeListener = new TcpListener(IPAddress.Loopback, 0);
            probeListener.Start();
            var storePort = ((IPEndPoint)probeListener.LocalEndpoint).Port;
            probeListener.Stop();

            var run = await RunProcessAsync(
                "docker",
                new[]
                {
                    "run", "-d", "--name", containerName,
                    "-e", "POSTGRES_USER=ocr_test_admin",
                    "-e", "POSTGRES_PASSWORD=" + disposablePassword,
                    "-e", "POSTGRES_DB=postgres",
                    "-p", $"127.0.0.1:{storePort}:5432",
                    "postgres:18-alpine",
                },
                tempDir,
                120);
            Check.Equal(0, run.ExitCode, "disposable PostgreSQL container start exit code");
            state.ContainerStarted = true;

            var portResult = await RunProcessAsync("docker", new[] { "port", containerName, "5432/tcp" }, tempDir, 30);
            Check.Equal(0, portResult.ExitCode, "disposable PostgreSQL port lookup exit code");
            Check.True(portResult.Output.Contains($":{storePort}", StringComparison.Ordinal), "disposable PostgreSQL publishes the fixed loopback port");
            state.Port = storePort;

            // Wait for the real server: the first "ready to accept connections" log belongs to the
            // init temp server (socket only); the TCP server logs it a second time.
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

            state.AdminConnectionString = $"Host=127.0.0.1;Port={state.Port};Database=postgres;Username=ocr_test_admin;Password={disposablePassword};Timeout=10;Pooling=false";
            state.TargetConnectionString = $"Host=127.0.0.1;Port={state.Port};Database={targetDbName};Username=ocr_test_admin;Password={disposablePassword};Timeout=5;Pooling=false";

            await using var admin = new NpgsqlConnection(state.AdminConnectionString);
            await admin.OpenAsync();
            Check.Equal("postgres", (string?)await new NpgsqlCommand("SELECT current_database()", admin).ExecuteScalarAsync(), "disposable admin database");
            await new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{targetDbName}\" WITH (FORCE)", admin) { CommandTimeout = 120 }.ExecuteNonQueryAsync();
            await new NpgsqlCommand($"CREATE DATABASE \"{targetDbName}\"", admin) { CommandTimeout = 120 }.ExecuteNonQueryAsync();
        });

        await runner.RunAsync("host3-store-config-hash-only", async () =>
        {
            Check.True(state.TargetConnectionString.Length > 0, "host3 store setup did not complete");
            var config = BuildHost3Config(state.TargetConnectionString, engineKey);
            await File.WriteAllTextAsync(hostConfigPath, config);
            var stored = await File.ReadAllTextAsync(hostConfigPath);
            Check.True(stored.Contains(Sha256Hex(engineKey), StringComparison.Ordinal), "host3 config stores only the engine key hash");
            Check.NoLeak(stored, "host3 config file", new[] { engineKey });
            Check.True(stored.Contains("\"storage\"", StringComparison.Ordinal), "host3 config carries the storage section");
        });

        await runner.RunAsync("host3-store-ready-fails-before-migration", async () =>
        {
            Check.True(File.Exists(hostConfigPath), "host3 config missing");
            state.Host = HostProcess.Start(hostDll, hostConfigPath);
            await state.Host.WaitForListeningAsync();
            Console.WriteLine($"Host3 listening on loopback port {state.Host.Port}");
            using var api3 = new ApiClient(state.Host.Port);

            var ready = await api3.GetAsync("/health/ready");
            AssertProblem(ready, 503, "not-ready");
            Check.NoLeak(ready.Body, "host3 not-ready body", secrets);
            Check.True(!ready.Body.Contains($"{state.Port}", StringComparison.Ordinal), "not-ready body does not echo the store port");

            var live = await api3.GetAsync("/health/live");
            Check.Equal(204, live.Status, "host3 /health/live");

            var metrics = await api3.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metrics.Status, "host3 /metrics authorized");
            Check.Equal(0L, MetricValue(metrics.Body, "goldsettle_ocr_ready"), "readiness gauge 0 before migration");
            Check.NoLeak(metrics.Body, "host3 metrics", secrets);
        });

        await runner.RunAsync("host3-store-migration-then-healthy", async () =>
        {
            Check.True(state.TargetConnectionString.Length > 0 && state.Host is not null, "host3 not started");
            var storageOnly = BuildStorageOnlySettingsJson(state.TargetConnectionString, 1, 2);
            Check.True(OcrStorageSettings.TryParseJson(storageOnly, out var settings, out var errors) && settings is not null, $"storage settings parse for migration ({string.Join("|", errors)})");
            var migration = await OcrSchemaMigration.ApplyInitAsync(settings!);
            Check.Equal(33, migration.StatementCount, "host3 migration statement count");

            using var api3 = new ApiClient(state.Host!.Port);
            var ready = await api3.GetAsync("/health/ready");
            Check.Equal(204, ready.Status, "host3 /health/ready after migration");
            Check.Equal(string.Empty, ready.Body, "host3 /health/ready body");

            var live = await api3.GetAsync("/health/live");
            Check.Equal(204, live.Status, "host3 /health/live after migration");

            var metrics = await api3.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metrics.Status, "host3 /metrics authorized after migration");
            Check.Equal(1L, MetricValue(metrics.Body, "goldsettle_ocr_ready"), "readiness gauge 1 after migration");

            // Existing limits/auth/v1 contracts remain unchanged with storage configured.
            var metricsNoAuth = await api3.GetAsync("/metrics");
            AssertProblem(metricsNoAuth, 401, "unauthorized", expectWwwAuthenticate: true);

            var oversized = BuildCreateJobJson(marker) + new string(' ', MaxRequestBodyBytes);
            var tooLarge = await api3.PostJsonAsync("/v1/jobs", oversized, engineAuth, "synthetic-ocr-job-9001-r3-v1");
            AssertProblem(tooLarge, 413, "payload-too-large");
            Check.NoLeak(tooLarge.Body, "host3 413 body", secrets);

            var chunked = await api3.PostChunkedJsonAsync("/v1/jobs", Encoding.UTF8.GetBytes(oversized), engineAuth);
            AssertProblem(chunked, 413, "payload-too-large");

            var validJob = await api3.PostJsonAsync("/v1/jobs", BuildCreateJobJson(marker), engineAuth, "synthetic-ocr-job-9001-r3-v1");
            Check.Equal(202, validJob.Status, "host3 valid POST /v1/jobs created");
            Check.NoLeak(validJob.Body, "host3 202 body", secrets);

            var invalidJobId = await api3.GetAsync("/v1/jobs/not-a-job-id", engineAuth);
            AssertProblem(invalidJobId, 400, "validation-failed");
        });

        await runner.RunAsync("host3-store-outage-fail-closed", async () =>
        {
            Check.True(state.ContainerStarted && state.Host is not null, "host3 not started");
            var stop = await RunProcessAsync("docker", new[] { "stop", containerName }, tempDir, 60);
            Check.Equal(0, stop.ExitCode, "disposable PostgreSQL stop exit code");

            using var api3 = new ApiClient(state.Host!.Port);
            var stopwatch = Stopwatch.StartNew();
            var ready = await api3.GetAsync("/health/ready");
            stopwatch.Stop();
            AssertProblem(ready, 503, "not-ready");
            Check.NoLeak(ready.Body, "host3 outage not-ready body", secrets);
            Check.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), "outage readiness fails closed within the configured timeout");

            var live = await api3.GetAsync("/health/live");
            Check.Equal(204, live.Status, "host3 /health/live during store outage");

            var metrics = await api3.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metrics.Status, "host3 /metrics authorized during outage");
            Check.Equal(0L, MetricValue(metrics.Body, "goldsettle_ocr_ready"), "readiness gauge 0 during outage");
            Check.NoLeak(metrics.Body, "host3 outage metrics", secrets);

            var validJob = await api3.PostJsonAsync("/v1/jobs", BuildCreateJobJson(marker), engineAuth, "synthetic-ocr-job-9001-r3-v1");
            AssertProblem(validJob, 503, "service-unavailable");

            var liveAgain = await api3.GetAsync("/health/live");
            Check.Equal(204, liveAgain.Status, "host3 still alive after outage probe");
        });

        await runner.RunAsync("host3-store-recovery-ready", async () =>
        {
            Check.True(state.ContainerStarted && state.Host is not null, "host3 not started");
            var start = await RunProcessAsync("docker", new[] { "start", containerName }, tempDir, 60);
            Check.Equal(0, start.ExitCode, "disposable PostgreSQL start exit code");

            using var api3 = new ApiClient(state.Host!.Port);
            ApiResponse? ready = null;
            var lastStatus = 0;
            var deadline = DateTime.UtcNow.AddSeconds(180);
            while (DateTime.UtcNow < deadline)
            {
                var probe = await api3.GetAsync("/health/ready");
                lastStatus = probe.Status;
                if (probe.Status == 204)
                {
                    ready = probe;
                    break;
                }

                await Task.Delay(500);
            }

            if (ready is null)
            {
                var ps = await RunProcessAsync("docker", new[] { "ps", "-a", "--filter", "name=" + containerName, "--format", "{{.Status}}" }, tempDir, 30);
                var published = await RunProcessAsync("docker", new[] { "port", containerName, "5432/tcp" }, tempDir, 30);
                var direct = "n/a";
                try
                {
                    await using var c = new NpgsqlConnection(state.TargetConnectionString);
                    await c.OpenAsync();
                    direct = "connect-ok";
                }
                catch (Exception ex)
                {
                    direct = ex.GetType().Name;
                }

                throw new CheckFailure($"host3 /health/ready after store recovery (last status {lastStatus}, ps={ps.Output.Trim()}, port={published.Output.Trim()}, direct={direct})");
            }

            Check.True(ready is not null, "host3 /health/ready after store recovery");
            Check.Equal(204, ready!.Status, "host3 /health/ready after store recovery");
            Check.Equal(string.Empty, ready.Body, "host3 /health/ready recovery body");

            var metrics = await api3.GetAsync("/metrics", engineAuth);
            Check.Equal(200, metrics.Status, "host3 /metrics authorized after recovery");
            Check.Equal(1L, MetricValue(metrics.Body, "goldsettle_ocr_ready"), "readiness gauge 1 after recovery");

            await using var conn = new NpgsqlConnection(state.TargetConnectionString);
            await conn.OpenAsync();
            var tables = (int)(await new NpgsqlCommand("SELECT count(*)::int FROM information_schema.tables WHERE table_schema = 'ocr'", conn).ExecuteScalarAsync() ?? -1);
            Check.Equal(7, tables, "ocr schema tables persisted across the disposable PostgreSQL outage");
        });

        await runner.RunAsync("host3-store-invalid-config-fails-closed", async () =>
        {
            var storageMarker = "SYNTH-STORAGE-MARKER-9001";
            var validConn = state.TargetConnectionString;
            var cases = new (string Label, string Json)[]
            {
                ("storage-unknown-property", BuildRawHost3Config($"{{" +
                    $"\"connectionString\":\"{validConn}\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
                    $"\"limits\":{{\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}," +
                    $"\"extra\":\"{storageMarker}\"}}", engineKey)),
                ("storage-invalid-connection-string", BuildRawHost3Config($"{{" +
                    $"\"connectionString\":\"Host=127.0.0.1;Password={storageMarker};NotAKeyword=1\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
                    $"\"limits\":{{\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}}}", engineKey)),
                ("storage-limit-out-of-range", BuildHost3Config(validConn, engineKey, limitsOverride: "\"maxPages\":0")),
                ("storage-not-object", BuildRawHost3Config($"\"{storageMarker}\"", engineKey)),
                ("storage-missing-connection-string", BuildRawHost3Config($"{{" +
                    $"\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
                    $"\"limits\":{{\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}}}", engineKey)),
                ("storage-duplicate-property", BuildRawHost3Config($"{{" +
                    $"\"connectionString\":\"{validConn}\",\"connectionString\":\"{validConn}\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
                    $"\"limits\":{{\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}}}", engineKey)),
            };

            foreach (var (label, json) in cases)
            {
                var path = Path.Combine(tempDir, $"host3-bad-{label}.json");
                await File.WriteAllTextAsync(path, json);
                var result = await RunProcessAsync("dotnet", new[] { hostDll, "--config", path }, tempDir, 30);
                Check.Equal(2, result.ExitCode, $"invalid storage config '{label}' exit code");
                Check.True(!result.Output.Contains("listening on", StringComparison.Ordinal), $"invalid storage config '{label}' must not listen");
                Check.True(result.Output.Contains("configuration error", StringComparison.Ordinal), $"invalid storage config '{label}' reports configuration error");
                Check.NoLeak(result.Output, $"invalid storage config '{label}' output", secrets);
                Check.NoLeak(result.Output, $"invalid storage config '{label}' output", new[] { storageMarker, engineKey, validConn });
            }
        });

        await runner.RunAsync("host3-store-cleanup-and-logs", async () =>
        {
            Check.True(state.Host is not null, "host3 not started");
            var stopped = await state.Host!.StopAsync();
            Check.True(stopped, "host3 exited after stop");
            var combined = state.Host.StdoutText + "\n" + state.Host.StderrText;
            Check.NoLeak(combined, "host3 logs", secrets);
            Check.NoLeak(combined, "host3 logs", new[] { state.TargetConnectionString, state.AdminConnectionString, engineKey });
            Check.True(state.Host.StdoutLines.Count == 1 && state.Host.StdoutLines[0].StartsWith("ocr-host: listening on http://127.0.0.1:", StringComparison.Ordinal), "host3 stdout contains only the listening line");
            Check.Equal(0, state.Host.StderrLines.Count, "host3 stderr empty");
            await state.Host.DisposeAsync();
            state.Host = null;

            var remove = await RunProcessAsync("docker", new[] { "rm", "-f", containerName }, tempDir, 60);
            Check.Equal(0, remove.ExitCode, "disposable PostgreSQL remove exit code");
            state.ContainerRemoved = true;
            var inspect = await RunProcessAsync("docker", new[] { "inspect", containerName }, tempDir, 30);
            Check.True(inspect.ExitCode != 0, "disposable PostgreSQL container removed");
        });
    }

    private static async Task<int> CountReadyLogsAsync(string containerName, string tempDir)
    {
        var logs = await RunProcessAsync("docker", new[] { "logs", containerName }, tempDir, 30);
        return Regex.Matches(logs.Output, "database system is ready to accept connections").Count;
    }

    private static string BuildStorageOnlySettingsJson(string connectionString, int connectTimeoutSeconds, int commandTimeoutSeconds) =>
        "{\"store\":{\"connectionString\":\"" + connectionString + "\",\"connectTimeoutSeconds\":" + connectTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        ",\"commandTimeoutSeconds\":" + commandTimeoutSeconds.ToString(CultureInfo.InvariantCulture) +
        "},\"limits\":{\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216}}";

    private static string BuildHost3Config(string connectionString, string engineKey, string? limitsOverride = null) =>
        BuildRawHost3Config(
            "{\"connectionString\":\"" + connectionString + "\",\"connectTimeoutSeconds\":1,\"commandTimeoutSeconds\":2," +
            "\"limits\":{" +
            (limitsOverride ?? "\"maxQueueDepth\":500,\"jobTimeoutSeconds\":20,\"maxPages\":8,\"maxImageDimensionPx\":2400,\"maxInputBytes\":1048576,\"maxArtifactBytes\":16777216") +
            "}}",
            engineKey);

    private static string BuildRawHost3Config(string storageJson, string engineKey) =>
        "{\"bindAddress\":\"127.0.0.1\",\"port\":0,\"maxRequestBodyBytes\":" + MaxRequestBodyBytes.ToString(CultureInfo.InvariantCulture) +
        ",\"serviceKeys\":[{\"id\":\"synthetic-engine\",\"sha256\":\"" + Sha256Hex(engineKey) + "\",\"scopes\":[\"goldsettle-engine\"],\"enabled\":true}]," +
        "\"storage\":" + storageJson + "}";

    private sealed class DisposableContainerGuard : IAsyncDisposable
    {
        private readonly string _containerName;
        private readonly string _tempDir;
        private readonly HostStoreState _state;

        public DisposableContainerGuard(string containerName, string tempDir, HostStoreState state)
        {
            _containerName = containerName;
            _tempDir = tempDir;
            _state = state;
        }

        public async ValueTask DisposeAsync()
        {
            if (_state.Host is not null)
            {
                try
                {
                    await _state.Host.DisposeAsync();
                }
                catch (Exception)
                {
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

    private static string BuildCreateJobJson(string marker, bool includeIdempotencyKey = true)
    {
        _ = marker;
        var digest = "sha256:" + new string('0', 60) + "9001";
        var idempotency = includeIdempotencyKey
            ? ",\"idempotencyKey\":\"synthetic-ocr-job-9001-r3-v1\""
            : string.Empty;
        return $"{{\"attachmentId\":9001,\"originalDigest\":\"{digest}\",\"sourceRevision\":3,\"mime\":\"image/jpeg\",\"byteLength\":81234,\"associationId\":\"assoc:9001\",\"configVersion\":\"ocr-config-v1\",\"callbackUrl\":null{idempotency}}}";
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

        if (root.TryGetProperty("errors", out var errors))
        {
            Check.Equal(JsonValueKind.Array, errors.ValueKind, "Problem errors array");
            foreach (var item in errors.EnumerateArray())
            {
                Check.Equal(JsonValueKind.Object, item.ValueKind, "ValidationIssue object");
                foreach (var property in item.EnumerateObject())
                {
                    Check.True(property.Name is "pointer" or "code" or "detail", $"ValidationIssue property '{property.Name}'");
                }

                Check.True(item.TryGetProperty("pointer", out var pointer) && pointer.GetString() is { Length: > 0 }, "ValidationIssue pointer");
                Check.True(item.TryGetProperty("code", out var code) && code.GetString() is { Length: > 0 }, "ValidationIssue code");
                if (item.TryGetProperty("detail", out var issueDetail))
                {
                    Check.True(issueDetail.GetString() is { Length: > 0 }, "ValidationIssue detail");
                }
            }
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

    private static bool HasErrorCode(JsonElement problem, string pointer, string code)
    {
        if (!problem.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in errors.EnumerateArray())
        {
            if (item.TryGetProperty("pointer", out var p) && string.Equals(p.GetString(), pointer, StringComparison.Ordinal)
                && item.TryGetProperty("code", out var c) && string.Equals(c.GetString(), code, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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

    private static async Task<bool> IsPortClosedAsync(int port)
    {
        for (var attempt = 0; attempt < 20; attempt++)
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