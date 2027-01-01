using System.Diagnostics;
using System.Net.Http;

namespace GoldSettle.Ocr.Observability;

/// <summary>A readiness probe for one fixed OCR dependency; must never expose raw configuration details.</summary>
public interface IDependencyReadinessProbe
{
    ReadinessDependency Dependency { get; }

    ReadinessProbeResult Check();
}

/// <summary>Adapter probe; any exception or null result fails closed with the dependency's fixed unavailable reason.</summary>
public sealed class DelegateReadinessProbe : IDependencyReadinessProbe
{
    private readonly Func<ReadinessProbeResult> _check;

    public DelegateReadinessProbe(ReadinessDependency dependency, Func<ReadinessProbeResult> check)
    {
        if (!Enum.IsDefined(dependency))
        {
            throw new ArgumentOutOfRangeException(nameof(dependency), "dependency: unsupported readiness dependency");
        }

        Dependency = dependency;
        _check = check ?? throw new ArgumentNullException(nameof(check));
    }

    public ReadinessDependency Dependency { get; }

    public ReadinessProbeResult Check()
    {
        try
        {
            var result = _check();
            return result ?? ReadinessProbeResult.NotReady(DefaultUnavailableReason(Dependency));
        }
        catch (Exception)
        {
            return ReadinessProbeResult.NotReady(DefaultUnavailableReason(Dependency));
        }
    }

    internal static ReadinessReason DefaultUnavailableReason(ReadinessDependency dependency) => dependency switch
    {
        ReadinessDependency.Store => ReadinessReason.StoreUnavailable,
        ReadinessDependency.Tool => ReadinessReason.ToolUnavailable,
        ReadinessDependency.Model => ReadinessReason.ModelUnavailable,
        _ => ReadinessReason.Unknown,
    };
}

/// <summary>One local tool probe: executable plus verbatim arguments and bounded timeout (no shell).</summary>
public sealed record ToolCommandSpec(string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(FileName))
        {
            throw new ArgumentException("FileName: required", nameof(FileName));
        }

        if (Arguments is null)
        {
            throw new ArgumentException("Arguments: required", nameof(Arguments));
        }

        if (Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Timeout), "timeout must be positive");
        }
    }
}

/// <summary>
/// Tool availability probe: runs each configured local executable with its fixed arguments (no shell, bounded
/// output discard and timeout) and reports Ready only when every command exits 0. Output is never captured
/// or logged; failures report only <see cref="ReadinessReason.ToolUnavailable"/>.
/// </summary>
public sealed class ExecutableToolProbe : IDependencyReadinessProbe
{
    private readonly IReadOnlyList<ToolCommandSpec> _commands;

    public ExecutableToolProbe(IReadOnlyList<ToolCommandSpec> commands)
    {
        if (commands is null || commands.Count == 0)
        {
            throw new ArgumentException("commands: at least one tool command is required", nameof(commands));
        }

        foreach (var command in commands)
        {
            if (command is null)
            {
                throw new ArgumentException("commands: entries must not be null", nameof(commands));
            }

            command.Validate();
        }

        _commands = commands.ToArray();
    }

    public ReadinessDependency Dependency => ReadinessDependency.Tool;

    public ReadinessProbeResult Check()
    {
        foreach (var command in _commands)
        {
            if (!TryRun(command))
            {
                return ReadinessProbeResult.NotReady(ReadinessReason.ToolUnavailable);
            }
        }

        return ReadinessProbeResult.Ready;
    }

    private static bool TryRun(ToolCommandSpec spec)
    {
        Process? process = null;
        try
        {
            var info = new ProcessStartInfo(spec.FileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in spec.Arguments)
            {
                if (argument is null)
                {
                    return false;
                }

                info.ArgumentList.Add(argument);
            }

            process = Process.Start(info);
            if (process is null)
            {
                return false;
            }

            var stdoutDrain = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var stderrDrain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            using var timeout = new CancellationTokenSource(spec.Timeout);
            try
            {
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                KillTree(process);
                WaitForExitBounded(process);
                return false;
            }

            try
            {
                Task.WhenAll(stdoutDrain, stderrDrain).Wait(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // Output is discarded; drain failures are best-effort only.
            }

            return process.HasExited && process.ExitCode == 0;
        }
        catch (Exception)
        {
            KillTree(process);
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void KillTree(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Process already exited or could not be killed; probe still fails closed.
        }
    }

    private static void WaitForExitBounded(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.WaitForExit(5000);
            }
        }
        catch (Exception)
        {
            // Best effort only.
        }
    }
}

/// <summary>
/// Local model endpoint readiness probe. Loopback HTTP(S) only: non-loopback endpoints are rejected at
/// construction so readiness checks can never transfer data to an external provider. No response body is read
/// or logged; only a 2xx status within the timeout reports Ready.
/// </summary>
public sealed class ModelEndpointProbe : IDependencyReadinessProbe, IDisposable
{
    private readonly Uri _endpoint;
    private readonly TimeSpan _timeout;
    private readonly HttpClient _client;

    public ModelEndpointProbe(Uri endpoint, TimeSpan timeout)
    {
        if (endpoint is null)
        {
            throw new ArgumentNullException(nameof(endpoint));
        }

        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) || !endpoint.IsLoopback)
        {
            throw new ArgumentException("endpoint: model readiness endpoint must be a loopback HTTP(S) URI", nameof(endpoint));
        }

        if (!string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new ArgumentException("endpoint: user info is not allowed", nameof(endpoint));
        }

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        }

        _endpoint = endpoint;
        _timeout = timeout;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = timeout,
        };
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public ReadinessDependency Dependency => ReadinessDependency.Model;

    public ReadinessProbeResult Check()
    {
        try
        {
            using var timeout = new CancellationTokenSource(_timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.IsSuccessStatusCode
                ? ReadinessProbeResult.Ready
                : ReadinessProbeResult.NotReady(ReadinessReason.ModelUnavailable);
        }
        catch (Exception)
        {
            return ReadinessProbeResult.NotReady(ReadinessReason.ModelUnavailable);
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>
/// Composite readiness evaluator over the three required OCR dependencies (store, tool, model). Fail closed:
/// every dependency is evaluated (no short circuit), exceptions/null results become unavailable, and overall
/// readiness is true only when all three dependencies are ready. Updates the PII-free gauges and optional safe
/// log on state changes.
/// </summary>
public sealed class DependencyReadinessEvaluator
{
    private static readonly ReadinessDependency[] Order =
    [
        ReadinessDependency.Store,
        ReadinessDependency.Tool,
        ReadinessDependency.Model,
    ];

    private readonly object _gate = new();
    private readonly Dictionary<ReadinessDependency, IDependencyReadinessProbe> _probes;
    private readonly OcrMetricsCollector? _metrics;
    private readonly SafeOperationalLog? _log;
    private bool? _lastReady;
    private readonly Dictionary<ReadinessDependency, bool> _lastDependencyReady = new();

    public DependencyReadinessEvaluator(
        IEnumerable<IDependencyReadinessProbe> probes,
        OcrMetricsCollector? metrics = null,
        SafeOperationalLog? log = null)
    {
        if (probes is null)
        {
            throw new ArgumentNullException(nameof(probes));
        }

        _probes = new Dictionary<ReadinessDependency, IDependencyReadinessProbe>();
        foreach (var probe in probes)
        {
            if (probe is null)
            {
                throw new ArgumentException("probes: entries must not be null", nameof(probes));
            }

            if (!_probes.TryAdd(probe.Dependency, probe))
            {
                throw new ArgumentException("probes: duplicate dependency probe", nameof(probes));
            }
        }

        foreach (var dependency in Order)
        {
            if (!_probes.ContainsKey(dependency))
            {
                throw new ArgumentException("probes: store, tool and model probes are all required", nameof(probes));
            }
        }

        _metrics = metrics;
        _log = log;
    }

    public ReadinessSnapshot Evaluate()
    {
        lock (_gate)
        {
            var entries = new List<DependencyReadinessEntry>(Order.Length);
            foreach (var dependency in Order)
            {
                ReadinessProbeResult? result = null;
                try
                {
                    result = _probes[dependency].Check();
                }
                catch (Exception)
                {
                    result = null;
                }

                if (result is null)
                {
                    result = ReadinessProbeResult.NotReady(DelegateReadinessProbe.DefaultUnavailableReason(dependency));
                }

                // Fail closed if a probe reports an inconsistent unknown reason set.
                if (result.IsReady && result.Reason != ReadinessReason.Ready)
                {
                    result = ReadinessProbeResult.NotReady(ReadinessReason.Unknown);
                }
                else if (!result.IsReady && result.Reason == ReadinessReason.Ready)
                {
                    result = ReadinessProbeResult.NotReady(ReadinessReason.Unknown);
                }

                entries.Add(new DependencyReadinessEntry(dependency, result.IsReady, result.Reason));
            }

            var overallReady = entries.All(entry => entry.IsReady);
            var overallReason = overallReady
                ? ReadinessReason.Ready
                : entries.First(entry => !entry.IsReady).Reason;
            var snapshot = new ReadinessSnapshot(overallReady, overallReason, entries.ToArray());

            if (_metrics is not null)
            {
                _metrics.SetReady(overallReady);
                foreach (var entry in entries)
                {
                    _metrics.RecordDependencyReadiness(entry.Dependency, entry.IsReady, entry.Reason);
                }
            }

            if (_log is not null && (_lastReady is null || _lastReady != overallReady))
            {
                _log.Record(SafeEventKind.ReadinessChanged, reason: overallReason, count: overallReady ? 1 : 0);
            }

            if (_log is not null)
            {
                foreach (var entry in entries)
                {
                    if (!entry.IsReady && (!_lastDependencyReady.TryGetValue(entry.Dependency, out var wasReady) || wasReady))
                    {
                        _log.Record(SafeEventKind.DependencyUnavailable, dependency: entry.Dependency, reason: entry.Reason);
                    }

                    _lastDependencyReady[entry.Dependency] = entry.IsReady;
                }
            }

            _lastReady = overallReady;
            return snapshot;
        }
    }
}