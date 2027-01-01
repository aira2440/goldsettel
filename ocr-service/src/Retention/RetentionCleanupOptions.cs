using System.Globalization;

namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Explicit retention cleanup settings. Every value is required and validated in the constructor; there are no
/// hidden defaults and no configurable retention window (the window is fixed at 30 days by <see cref="RetentionPolicy"/>).
/// <list type="bullet">
/// <item><description><see cref="Actor"/> — audit identity recorded in <c>ocr."CleanupRuns".actor</c> (for example the
/// cleanup/migration identity). Must be non-whitespace; never pass secret material.</description></item>
/// <item><description><see cref="BatchSize"/> — maximum rows deleted per statement (1..10000); the job loops batches
/// until a partial/empty batch is returned.</description></item>
/// <item><description><see cref="MaxRetriesPerBatch"/> — bounded retries per delete batch (0..5) before the failure is
/// recorded in the cleanup ledger and the next table is processed.</description></item>
/// </list>
/// </summary>
public sealed class RetentionCleanupOptions
{
    public const int MinBatchSize = 1;
    public const int MaxBatchSize = 10_000;
    public const int MinRetriesPerBatch = 0;
    public const int MaxRetriesPerBatchLimit = 5;
    public const int MaxActorLength = 128;

    public string Actor { get; }

    public int BatchSize { get; }

    public int MaxRetriesPerBatch { get; }

    public RetentionCleanupOptions(string actor, int batchSize, int maxRetriesPerBatch)
    {
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > MaxActorLength)
        {
            throw new ArgumentException($"actor: required non-whitespace value of at most {MaxActorLength} characters", nameof(actor));
        }

        if (actor.Any(char.IsControl))
        {
            throw new ArgumentException("actor: must not contain control characters", nameof(actor));
        }

        if (batchSize < MinBatchSize || batchSize > MaxBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), $"batchSize: must be in {MinBatchSize}..{MaxBatchSize}");
        }

        if (maxRetriesPerBatch < MinRetriesPerBatch || maxRetriesPerBatch > MaxRetriesPerBatchLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetriesPerBatch), $"maxRetriesPerBatch: must be in {MinRetriesPerBatch}..{MaxRetriesPerBatchLimit}");
        }

        Actor = actor;
        BatchSize = batchSize;
        MaxRetriesPerBatch = maxRetriesPerBatch;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"RetentionCleanupOptions(actor={Actor}, batchSize={BatchSize}, maxRetriesPerBatch={MaxRetriesPerBatch})");
}
