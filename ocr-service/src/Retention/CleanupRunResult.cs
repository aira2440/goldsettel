namespace GoldSettle.Ocr.Retention;

/// <summary>
/// One failed delete batch recorded in the cleanup ledger (<c>ocr."CleanupRuns".failure_detail</c>).
/// <see cref="ErrorKind"/> is structural only (exception type name plus optional SQLSTATE) — raw error messages,
/// row values and receipt data are never recorded.
/// </summary>
public sealed record CleanupFailure(string Table, int BatchNumber, int Attempts, string ErrorKind);

/// <summary>
/// Result of one retention cleanup pass, mirroring the <c>ocr."CleanupRuns"</c> ledger row written for the run.
/// Counts are rows deleted from the <c>ocr</c> schema derived-artifact tables only.
/// </summary>
public sealed record CleanupRunResult(
    string RunId,
    string Actor,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    DateTimeOffset CutoffAt,
    long DeletedJobs,
    long DeletedReadings,
    long DeletedArtifacts,
    long DeletedAnnotations,
    long DeletedReports,
    long Failures,
    long Retries,
    IReadOnlyList<CleanupFailure> FailureDetails)
{
    public long TotalDeleted => checked(DeletedJobs + DeletedReadings + DeletedArtifacts + DeletedAnnotations + DeletedReports);

    public bool HasFailures => Failures > 0;
}
