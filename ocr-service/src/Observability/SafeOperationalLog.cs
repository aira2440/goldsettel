using System.Text.Json;
using GoldSettle.Ocr.Jobs;

namespace GoldSettle.Ocr.Observability;

/// <summary>Fixed PII-free operational event vocabulary.</summary>
public enum SafeEventKind
{
    JobFailed,
    JobRetried,
    JobCancelled,
    BackpressureRejected,
    ReadinessChanged,
    DependencyUnavailable,
}

/// <summary>
/// PII-free structured operational log. Events contain only a fixed event name plus optional fixed-vocabulary
/// labels (failure class, dependency, readiness reason), counts and durations. There is no free-text API: raw
/// exception messages, job/attachment identifiers, digests, paths, keys and receipt values cannot be recorded.
/// </summary>
public sealed class SafeOperationalLog
{
    public const int DefaultCapacity = 4096;

    private readonly object _gate = new();
    private readonly Queue<string> _events = new();
    private readonly int _capacity;

    public SafeOperationalLog(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "capacity must be one or greater");
        }

        _capacity = capacity;
    }

    public void Record(
        SafeEventKind kind,
        string? failureClass = null,
        ReadinessDependency? dependency = null,
        ReadinessReason? reason = null,
        long? count = null,
        double? durationMs = null)
    {
        if (failureClass is not null && !FailureClasses.IsValid(failureClass))
        {
            throw new ArgumentException("failureClass: unsupported contract failure class", nameof(failureClass));
        }

        if (reason is not null && !Enum.IsDefined(reason.Value))
        {
            throw new ArgumentException("reason: unsupported readiness reason", nameof(reason));
        }

        if (dependency is not null && !Enum.IsDefined(dependency.Value))
        {
            throw new ArgumentException("dependency: unsupported readiness dependency", nameof(dependency));
        }

        if (count is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "count must be zero or positive");
        }

        if (durationMs is < 0 || (durationMs is not null && (double.IsNaN(durationMs.Value) || double.IsInfinity(durationMs.Value))))
        {
            throw new ArgumentOutOfRangeException(nameof(durationMs), "duration must be finite and non-negative");
        }

        var line = RenderLine(kind, failureClass, dependency, reason, count, durationMs);
        lock (_gate)
        {
            if (_events.Count == _capacity)
            {
                _events.Dequeue();
            }

            _events.Enqueue(line);
        }
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    public string Render() => string.Join('\n', Snapshot());

    private static string RenderLine(
        SafeEventKind kind,
        string? failureClass,
        ReadinessDependency? dependency,
        ReadinessReason? reason,
        long? count,
        double? durationMs)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("event", EventLabel(kind));
            if (failureClass is not null)
            {
                writer.WriteString("failureClass", failureClass);
            }

            if (dependency is not null)
            {
                writer.WriteString("dependency", ObservabilityLabels.Label(dependency.Value));
            }

            if (reason is not null)
            {
                writer.WriteString("reason", ObservabilityLabels.Label(reason.Value));
            }

            if (count is not null)
            {
                writer.WriteNumber("count", count.Value);
            }

            if (durationMs is not null)
            {
                writer.WriteNumber("durationMs", Math.Round(durationMs.Value, 3));
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string EventLabel(SafeEventKind kind) => kind switch
    {
        SafeEventKind.JobFailed => "job_failed",
        SafeEventKind.JobRetried => "job_retried",
        SafeEventKind.JobCancelled => "job_cancelled",
        SafeEventKind.BackpressureRejected => "backpressure_rejected",
        SafeEventKind.ReadinessChanged => "readiness_changed",
        SafeEventKind.DependencyUnavailable => "dependency_unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "event: unsupported safe event kind"),
    };
}