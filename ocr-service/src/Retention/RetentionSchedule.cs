namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Daily cadence helper for the retention cleanup job. The cleanup pass itself (<see cref="RetentionCleanupJob.RunAsync"/>)
/// is idempotent and safe to invoke more than once per day; the schedule simply names the next UTC day boundary
/// (00:00 UTC after <paramref name="now"/>) at which a daily run is due. Host wiring (calling the job on this
/// schedule) is outside OCR-14 ownership and remains a separate scoped change.
/// </summary>
public static class RetentionSchedule
{
    /// <summary>Returns the next 00:00 UTC instant strictly after <paramref name="now"/>.</summary>
    public static DateTimeOffset NextDailyRunUtc(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var todayMidnight = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
        return todayMidnight.AddDays(1);
    }
}
