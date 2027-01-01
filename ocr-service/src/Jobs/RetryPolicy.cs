namespace GoldSettle.Ocr.Jobs;

/// <summary>Temporality of a contract failure class under the bounded job retry policy.</summary>
public enum FailureTemporality
{
    Transient,
    Permanent,
}

/// <summary>
/// Bounded OCR job retry policy (OCR-07B) over the frozen contract failure classes
/// (<see cref="FailureClasses"/>) and the approved OCR plan §4 rule ("Retries: transient (tool crash, model
/// not loaded) ≤2 with backoff; permanent (unsupported, decode, limits, conflicts) no retry").
///
/// Classification recorded as an interpretation in <c>handoffs/OCR-07B.md</c>:
/// <list type="bullet">
/// <item><description><b>transient</b> (bounded retry — at most <see cref="MaxTransientRetries"/> = 2 retries,
/// i.e. 3 attempts total, exponential backoff): <c>tool-crash</c> and <c>model-unavailable</c> (named by the
/// plan), plus <c>tool-timeout</c>, <c>model-timeout</c> and unclassified <c>internal</c>.</description></item>
/// <item><description><b>permanent</b> (never retried; the failure class is recorded on the terminal job row):
/// <c>tool-missing</c>, <c>decode-failed</c>, <c>limits-exceeded</c>.</description></item>
/// </list>
/// Unknown or invalid failure classes fail closed as permanent (never retried).
/// </summary>
public sealed class RetryPolicy
{
    /// <summary>Hard upper bound on transient retries (2 retries → at most 3 attempts per job).</summary>
    public const int MaxTransientRetries = 2;

    public static readonly TimeSpan DefaultBaseBackoff = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultMaxBackoff = TimeSpan.FromSeconds(4);

    private static readonly string[] TransientClasses =
    [
        FailureClasses.ToolCrash,
        FailureClasses.ModelUnavailable,
        FailureClasses.ToolTimeout,
        FailureClasses.ModelTimeout,
        FailureClasses.Internal,
    ];

    private static readonly string[] PermanentClasses =
    [
        FailureClasses.ToolMissing,
        FailureClasses.DecodeFailed,
        FailureClasses.LimitsExceeded,
    ];

    /// <summary>Default policy: 2 transient retries, 1 s base backoff doubling per retry up to 4 s.</summary>
    public static RetryPolicy Default { get; } = new(DefaultBaseBackoff, DefaultMaxBackoff, MaxTransientRetries);

    /// <summary>Number of transient retries allowed after a failed attempt (0..2).</summary>
    public int MaxRetries { get; }

    /// <summary>Backoff applied after the first failed transient attempt.</summary>
    public TimeSpan BaseBackoff { get; }

    /// <summary>Upper bound for any single backoff interval.</summary>
    public TimeSpan MaxBackoff { get; }

    public RetryPolicy(TimeSpan baseBackoff, TimeSpan? maxBackoff = null, int maxRetries = MaxTransientRetries)
    {
        if (baseBackoff <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(baseBackoff), "Base backoff must be positive.");
        }

        if (maxRetries < 0 || maxRetries > MaxTransientRetries)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetries), "Max retries must be within the bounded policy (0..2).");
        }

        var cap = maxBackoff ?? DefaultCap(baseBackoff, maxRetries);
        if (cap < baseBackoff)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBackoff), "Max backoff must not be less than the base backoff.");
        }

        MaxRetries = maxRetries;
        BaseBackoff = baseBackoff;
        MaxBackoff = cap;
    }

    /// <summary>True only for the contract failure classes that may be retried (bounded by <see cref="MaxRetries"/>).</summary>
    public static bool IsTransient(string? failureClass) =>
        failureClass is not null && TransientClasses.Contains(failureClass, StringComparer.Ordinal);

    /// <summary>True only for the contract failure classes that are never retried.</summary>
    public static bool IsPermanent(string? failureClass) =>
        failureClass is not null && PermanentClasses.Contains(failureClass, StringComparer.Ordinal);

    /// <summary>Classifies a valid contract failure class; an invalid class is rejected.</summary>
    public static FailureTemporality Classify(string failureClass)
    {
        RequireValidFailureClass(failureClass);
        return IsTransient(failureClass) ? FailureTemporality.Transient : FailureTemporality.Permanent;
    }

    /// <summary>True when a valid failure class is transient and the failed attempt still has retry budget.</summary>
    public bool ShouldRetry(string failureClass, int failedAttempt)
    {
        RequireValidFailureClass(failureClass);
        if (failedAttempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), "Failed attempt number must be 1 or greater.");
        }

        return IsTransient(failureClass) && failedAttempt <= MaxRetries;
    }

    /// <summary>Backoff after a failed attempt: base × 2^(failedAttempt-1), capped at <see cref="MaxBackoff"/>.</summary>
    public TimeSpan GetBackoff(int failedAttempt)
    {
        if (failedAttempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), "Failed attempt number must be 1 or greater.");
        }

        var exponent = Math.Min(failedAttempt - 1, 30);
        var ticks = BaseBackoff.Ticks * Math.Pow(2, exponent);
        var capped = Math.Min(ticks, MaxBackoff.Ticks);
        return TimeSpan.FromTicks((long)capped);
    }

    private static void RequireValidFailureClass(string failureClass)
    {
        if (!FailureClasses.IsValid(failureClass))
        {
            throw new ArgumentException("failureClass: unsupported contract failure class", nameof(failureClass));
        }
    }

    private static TimeSpan DefaultCap(TimeSpan baseBackoff, int maxRetries)
    {
        var factor = 1L << Math.Max(0, maxRetries - 1);
        if (baseBackoff.Ticks > TimeSpan.MaxValue.Ticks / factor)
        {
            return TimeSpan.MaxValue;
        }

        return TimeSpan.FromTicks(baseBackoff.Ticks * factor);
    }
}