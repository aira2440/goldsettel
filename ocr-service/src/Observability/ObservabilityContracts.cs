namespace GoldSettle.Ocr.Observability;

/// <summary>Fixed dependencies whose readiness composes the OCR service readiness state.</summary>
public enum ReadinessDependency
{
    Store,
    Tool,
    Model,
}

/// <summary>Fixed, sanitized readiness reasons. Never carries raw paths, endpoints or exception text.</summary>
public enum ReadinessReason
{
    Ready,
    StoreUnavailable,
    StoreSchemaIncomplete,
    ToolUnavailable,
    ModelUnavailable,
    Unknown,
}

/// <summary>Result of one dependency readiness probe; Ready is true only with <see cref="ReadinessReason.Ready"/>.</summary>
public sealed record ReadinessProbeResult
{
    private ReadinessProbeResult(bool isReady, ReadinessReason reason)
    {
        IsReady = isReady;
        Reason = reason;
    }

    public bool IsReady { get; }

    public ReadinessReason Reason { get; }

    public static ReadinessProbeResult Ready { get; } = new(true, ReadinessReason.Ready);

    public static ReadinessProbeResult NotReady(ReadinessReason reason)
    {
        if (reason == ReadinessReason.Ready)
        {
            throw new ArgumentException("reason: not-ready result requires a non-ready reason", nameof(reason));
        }

        return new ReadinessProbeResult(false, reason);
    }
}

/// <summary>One sanitized dependency status in a readiness snapshot.</summary>
public sealed record DependencyReadinessEntry(ReadinessDependency Dependency, bool IsReady, ReadinessReason Reason);

/// <summary>Composite readiness snapshot. Overall readiness is true only when every dependency is ready.</summary>
public sealed record ReadinessSnapshot(
    bool IsReady,
    ReadinessReason Reason,
    IReadOnlyList<DependencyReadinessEntry> Dependencies);

/// <summary>Fixed job attempt outcomes (no identifiers or request data).</summary>
public enum JobOutcomeKind
{
    Succeeded,
    Failed,
    Retried,
    Cancelled,
    Backpressured,
}

/// <summary>Reading outcome vocabulary frozen by the OCR contract v1 (see ocr-service-contract.md §6).</summary>
public enum ReadingOutcome
{
    Review,
    Unavailable,
    Unsupported,
    Timeout,
    Unreadable,
    Disabled,
}

/// <summary>Fixed unavailable component classes used for the PII-free unavailable-tools metric.</summary>
public enum UnavailableComponent
{
    Tool,
    Model,
    Store,
}

/// <summary>Fixed model load states for the PII-free model load metric.</summary>
public enum ModelLoadState
{
    Unloaded,
    Loading,
    Loaded,
    Unavailable,
}

/// <summary>
/// PII-free reading observation sample. Carries only fixed enums/flags that the contract already defines
/// (outcome, second pass, review requirement, auto-approval eligibility flag, failure class and unavailable
/// component classes). No receipt values, identifiers, digests, paths or messages are accepted.
/// </summary>
public sealed record ReadingObservation(
    ReadingOutcome Outcome,
    bool SecondPassUsed,
    bool ReviewRequired,
    bool AutoApprovalEligible,
    string? FailureClass = null,
    IReadOnlyList<UnavailableComponent>? Unavailable = null);

internal static class ObservabilityLabels
{
    public static string Label(ReadinessDependency dependency) => dependency switch
    {
        ReadinessDependency.Store => "store",
        ReadinessDependency.Tool => "tool",
        ReadinessDependency.Model => "model",
        _ => throw new ArgumentOutOfRangeException(nameof(dependency), "dependency: unsupported readiness dependency"),
    };

    public static string Label(ReadinessReason reason) => reason switch
    {
        ReadinessReason.Ready => "ready",
        ReadinessReason.StoreUnavailable => "store-unavailable",
        ReadinessReason.StoreSchemaIncomplete => "store-schema-incomplete",
        ReadinessReason.ToolUnavailable => "tool-unavailable",
        ReadinessReason.ModelUnavailable => "model-unavailable",
        ReadinessReason.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), "reason: unsupported readiness reason"),
    };

    public static string Label(JobOutcomeKind outcome) => outcome switch
    {
        JobOutcomeKind.Succeeded => "succeeded",
        JobOutcomeKind.Failed => "failed",
        JobOutcomeKind.Retried => "retried",
        JobOutcomeKind.Cancelled => "cancelled",
        JobOutcomeKind.Backpressured => "backpressured",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), "outcome: unsupported job outcome"),
    };

    public static string Label(ReadingOutcome outcome) => outcome switch
    {
        ReadingOutcome.Review => "review",
        ReadingOutcome.Unavailable => "unavailable",
        ReadingOutcome.Unsupported => "unsupported",
        ReadingOutcome.Timeout => "timeout",
        ReadingOutcome.Unreadable => "unreadable",
        ReadingOutcome.Disabled => "disabled",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), "outcome: unsupported reading outcome"),
    };

    public static string Label(UnavailableComponent component) => component switch
    {
        UnavailableComponent.Tool => "tool",
        UnavailableComponent.Model => "model",
        UnavailableComponent.Store => "store",
        _ => throw new ArgumentOutOfRangeException(nameof(component), "component: unsupported unavailable component"),
    };

    public static string Label(ModelLoadState state) => state switch
    {
        ModelLoadState.Unloaded => "unloaded",
        ModelLoadState.Loading => "loading",
        ModelLoadState.Loaded => "loaded",
        ModelLoadState.Unavailable => "unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(state), "state: unsupported model load state"),
    };
}