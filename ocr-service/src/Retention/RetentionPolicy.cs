namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Owner-approved 30-day retention policy for derived OCR artifacts (OQ-7 / OQ-7a, plan §8.1).
/// The window applies only to the standalone <c>ocr</c> service schema (processed images, annotations,
/// reports, transient readings and jobs). GoldSettle-side originals, consumed reading evidence, payment
/// records and audit history are never governed or deleted by this policy.
///
/// Terminal-state writers (for example <c>JobStore.CompleteAsync</c>/<c>FailAsync</c> for jobs and the
/// later reading/artifact/annotation/report writers) stamp <c>retention_start</c> = the instant the
/// record reaches a terminal state and <c>expires_at</c> = <c>retention_start + 30 days</c> using
/// <see cref="ComputeWindow"/>. The retention window is fixed at 30 days — it is not configurable.
/// </summary>
public static class RetentionPolicy
{
    public const int RetentionDays = 30;

    /// <summary>Fixed derived-artifact retention window: exactly 30 days.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(RetentionDays);

    /// <summary>
    /// Computes the persisted retention window for a record that reached its terminal state at
    /// <paramref name="terminalAt"/>: <c>retention_start</c> is that instant (normalized to UTC) and
    /// <c>expires_at</c> is exactly 30 days later. Matches <c>JobStore.DefaultRetentionWindow</c>.
    /// </summary>
    public static (DateTimeOffset RetentionStart, DateTimeOffset ExpiresAt) ComputeWindow(DateTimeOffset terminalAt)
    {
        var start = terminalAt.ToUniversalTime();
        return (start, start + Window);
    }

    /// <summary>
    /// Cleanup eligibility boundary (plan §8.1: <c>expires_at &lt;= now</c>). A record is expired once the
    /// clock is at or past its <c>expires_at</c>; before expiry it is never eligible. Null expiry is never
    /// eligible (un-stamped rows fail closed and are kept).
    /// </summary>
    public static bool IsExpired(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        expiresAt is not null && expiresAt.Value.ToUniversalTime() <= now.ToUniversalTime();
}
