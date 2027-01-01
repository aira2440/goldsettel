using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;

namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Daily idempotent retention cleanup job for derived OCR artifacts (OQ-7 / OQ-7a; plan §8.1 / §8.2).
///
/// <para><b>Scope (derived OCR artifacts only):</b> deletes rows whose persisted retention window has elapsed
/// (<c>expires_at &lt;= now</c>, boundary inclusive) from the five derived tables in the standalone <c>ocr</c>
/// schema: <c>ocr."Artifacts"</c>, <c>ocr."Annotations"</c>, <c>ocr."Reports"</c>, <c>ocr."Readings"</c> and
/// <c>ocr."Jobs"</c> (terminal jobs only). <c>ocr."CleanupRuns"</c> and <c>ocr."PolicySnapshots"</c> are
/// audit-retained and are never deleted. The job never references, connects to or deletes from the GoldSettle
/// application schema/database, so GoldSettle originals, consumed reading evidence, payment records, financial
/// records and audit history are never touched.</para>
///
/// <para><b>Fail-closed guards:</b> only the fixed, statically defined table allow-list is used (no dynamic table
/// names); every delete requires a non-null <c>retention_start</c>, a non-null <c>expires_at</c> at or before the
/// injected clock cutoff, and — for jobs — a terminal state (<c>succeeded</c>/<c>failed</c>). Rows without a
/// stamped expiry (including queued/running jobs and un-stamped derived rows) are never deleted. A ledger row in
/// <c>ocr."CleanupRuns"</c> is written before any deletion; if that write fails, nothing is deleted.</para>
///
/// <para><b>Ledger:</b> every invocation appends its own <c>ocr."CleanupRuns"</c> row (<c>run_id</c>, <c>actor</c>,
/// <c>started_at</c>, <c>cutoff_at</c>, per-table <c>deleted_*</c> counts, <c>failures</c>, <c>finished_at</c>,
/// <c>failure_detail</c>). Migration 001 (OCR-06B, published) has no dedicated retry column, so retries and
/// structural failure entries are recorded in the <c>failure_detail</c> JSONB as
/// <c>{"retries": n, "errors": [{"table", "batch", "attempts", "error"}]}</c> where <c>error</c> is only the
/// exception type name plus optional SQLSTATE — never raw messages or row data. A failed batch is retried up to
/// <see cref="RetentionCleanupOptions.MaxRetriesPerBatch"/> times, then recorded and the next table continues.</para>
///
/// <para><b>Idempotency:</b> deletion is idempotent — a rerun at the same clock finds no eligible rows and deletes
/// nothing. The ledger is append-only, so each invocation records its own run row. Each batch uses
/// <c>FOR UPDATE SKIP LOCKED</c> in a fixed PK order, so overlapping runs cannot delete the same row twice.</para>
///
/// <para><b>Wiring:</b> connections are created through the injected <see cref="Func{DbConnection}"/> (callers pass
/// connections produced by <c>GoldSettle.Ocr.Storage.OcrStoreConnection</c>); this project has no provider or
/// schema dependency. Host scheduling is outside OCR-14 ownership — call <see cref="RunAsync"/> on
/// <see cref="RetentionSchedule.NextDailyRunUtc"/>.</para>
/// </summary>
public sealed class RetentionCleanupJob
{
    /// <summary>Derived <c>ocr</c> tables eligible for expiry cleanup (fixed allow-list; never audit tables).</summary>
    public static readonly IReadOnlyList<string> DeletableTables = ["Artifacts", "Annotations", "Reports", "Readings", "Jobs"];

    /// <summary>Audit-retained <c>ocr</c> tables that cleanup never deletes from.</summary>
    public static readonly IReadOnlyList<string> ProtectedTables = ["CleanupRuns", "PolicySnapshots"];

    private const string ArtifactsDeleteSql = """
        WITH victims AS (
            SELECT artifact_id
            FROM ocr."Artifacts"
            WHERE expires_at IS NOT NULL
              AND retention_start IS NOT NULL
              AND expires_at <= @now
            ORDER BY expires_at, artifact_id
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM ocr."Artifacts" AS target
        USING victims
        WHERE target.artifact_id = victims.artifact_id
        """;

    private const string AnnotationsDeleteSql = """
        WITH victims AS (
            SELECT annotation_id
            FROM ocr."Annotations"
            WHERE expires_at IS NOT NULL
              AND retention_start IS NOT NULL
              AND expires_at <= @now
            ORDER BY expires_at, annotation_id
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM ocr."Annotations" AS target
        USING victims
        WHERE target.annotation_id = victims.annotation_id
        """;

    private const string ReportsDeleteSql = """
        WITH victims AS (
            SELECT report_id
            FROM ocr."Reports"
            WHERE expires_at IS NOT NULL
              AND retention_start IS NOT NULL
              AND expires_at <= @now
            ORDER BY expires_at, report_id
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM ocr."Reports" AS target
        USING victims
        WHERE target.report_id = victims.report_id
        """;

    private const string ReadingsDeleteSql = """
        WITH victims AS (
            SELECT reading_id
            FROM ocr."Readings"
            WHERE expires_at IS NOT NULL
              AND retention_start IS NOT NULL
              AND expires_at <= @now
            ORDER BY expires_at, reading_id
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM ocr."Readings" AS target
        USING victims
        WHERE target.reading_id = victims.reading_id
        """;

    private const string JobsDeleteSql = """
        WITH victims AS (
            SELECT job_id
            FROM ocr."Jobs"
            WHERE expires_at IS NOT NULL
              AND retention_start IS NOT NULL
              AND expires_at <= @now
              AND state IN ('succeeded', 'failed')
            ORDER BY expires_at, job_id
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
        )
        DELETE FROM ocr."Jobs" AS target
        USING victims
        WHERE target.job_id = victims.job_id
        """;

    private const string InsertLedgerStartSql = """
        INSERT INTO ocr."CleanupRuns" (
            run_id, actor, started_at, finished_at, cutoff_at,
            deleted_jobs, deleted_readings, deleted_artifacts, deleted_annotations, deleted_reports,
            failures, failure_detail)
        VALUES (@runId, @actor, @startedAt, NULL, @cutoffAt, 0, 0, 0, 0, 0, 0, NULL)
        """;

    private const string UpdateLedgerProgressSql = """
        UPDATE ocr."CleanupRuns"
        SET deleted_jobs = @deletedJobs,
            deleted_readings = @deletedReadings,
            deleted_artifacts = @deletedArtifacts,
            deleted_annotations = @deletedAnnotations,
            deleted_reports = @deletedReports,
            failures = @failures,
            failure_detail = CAST(@failureDetail AS jsonb)
        WHERE run_id = @runId
        """;

    private const string UpdateLedgerFinalSql = """
        UPDATE ocr."CleanupRuns"
        SET finished_at = @finishedAt,
            deleted_jobs = @deletedJobs,
            deleted_readings = @deletedReadings,
            deleted_artifacts = @deletedArtifacts,
            deleted_annotations = @deletedAnnotations,
            deleted_reports = @deletedReports,
            failures = @failures,
            failure_detail = CAST(@failureDetail AS jsonb)
        WHERE run_id = @runId
        """;

    private static readonly TableSpec[] TableSpecs =
    [
        new("Artifacts", ArtifactsDeleteSql),
        new("Annotations", AnnotationsDeleteSql),
        new("Reports", ReportsDeleteSql),
        new("Readings", ReadingsDeleteSql),
        new("Jobs", JobsDeleteSql),
    ];

    private readonly Func<DbConnection> _connectionFactory;
    private readonly RetentionCleanupOptions _options;
    private readonly TimeProvider _clock;
    private readonly Func<string> _runIdFactory;

    public RetentionCleanupJob(
        Func<DbConnection> connectionFactory,
        RetentionCleanupOptions options,
        TimeProvider? clock = null,
        Func<string>? runIdFactory = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? TimeProvider.System;
        _runIdFactory = runIdFactory ?? GenerateRunId;
    }

    /// <summary>
    /// Executes one idempotent cleanup pass at the injected clock instant: stamps the ledger, deletes expired
    /// derived OCR rows in bounded batches from the fixed allow-list tables, and finalizes the ledger row.
    /// Exceptions from deleting are contained per table (recorded in the ledger as failures/retries); an exception
    /// from writing the ledger itself fails the run closed.
    /// </summary>
    public async Task<CleanupRunResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var startedAt = UtcNow();
        var cutoffAt = startedAt;
        var runId = _runIdFactory();
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 200)
        {
            throw new InvalidOperationException("Retention cleanup run id factory produced an empty or overlong run id.");
        }

        // Fail closed: the ledger row is written before any deletion; if it cannot be written, nothing is deleted.
        await InsertLedgerStartAsync(runId, startedAt, cutoffAt, cancellationToken);

        var counts = new TableCounts();
        var failures = new List<CleanupFailure>();
        long retries = 0;

        try
        {
            foreach (var spec in TableSpecs)
            {
                var (deleted, tableFailures, tableRetries) = await CleanupTableAsync(spec, cutoffAt, cancellationToken);
                counts.Set(spec.TableName, deleted);
                failures.AddRange(tableFailures);
                retries += tableRetries;
                await UpdateLedgerProgressAsync(runId, counts, failures, retries, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                await UpdateLedgerFinalAsync(runId, UtcNow(), counts, failures, retries, CancellationToken.None);
            }
            catch
            {
                // The started ledger row (finished_at NULL) remains as evidence; the cancellation is rethrown.
            }

            throw;
        }

        var finishedAt = UtcNow();
        await UpdateLedgerFinalAsync(runId, finishedAt, counts, failures, retries, cancellationToken);
        return new CleanupRunResult(
            runId,
            _options.Actor,
            startedAt,
            finishedAt,
            cutoffAt,
            counts.Jobs,
            counts.Readings,
            counts.Artifacts,
            counts.Annotations,
            counts.Reports,
            failures.Count,
            retries,
            failures);
    }

    private async Task<(long Deleted, List<CleanupFailure> Failures, long Retries)> CleanupTableAsync(
        TableSpec spec,
        DateTimeOffset cutoffAt,
        CancellationToken cancellationToken)
    {
        long deleted = 0;
        long retries = 0;
        var failures = new List<CleanupFailure>();
        var batchNumber = 0;
        var maxAttempts = 1 + _options.MaxRetriesPerBatch;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            batchNumber++;
            long affected = 0;
            Exception? lastError = null;
            var attempts = 0;

            while (attempts < maxAttempts)
            {
                attempts++;
                if (attempts > 1)
                {
                    retries++;
                }

                try
                {
                    affected = await DeleteBatchAsync(spec, cutoffAt, _options.BatchSize, cancellationToken);
                    lastError = null;
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            if (lastError is not null)
            {
                failures.Add(new CleanupFailure(spec.TableName, batchNumber, attempts, ClassifyError(lastError)));
                break;
            }

            deleted += affected;
            if (affected < _options.BatchSize)
            {
                break;
            }
        }

        return (deleted, failures, retries);
    }

    private async Task<long> DeleteBatchAsync(TableSpec spec, DateTimeOffset cutoffAt, int batchSize, CancellationToken cancellationToken)
    {
        await using var connection = OpenConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = spec.DeleteSql;
        AddParameter(command, "@now", cutoffAt);
        AddParameter(command, "@batchSize", batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task InsertLedgerStartAsync(string runId, DateTimeOffset startedAt, DateTimeOffset cutoffAt, CancellationToken cancellationToken)
    {
        await using var connection = OpenConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = InsertLedgerStartSql;
        AddParameter(command, "@runId", runId);
        AddParameter(command, "@actor", _options.Actor);
        AddParameter(command, "@startedAt", startedAt);
        AddParameter(command, "@cutoffAt", cutoffAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private Task UpdateLedgerProgressAsync(
        string runId,
        TableCounts counts,
        IReadOnlyList<CleanupFailure> failures,
        long retries,
        CancellationToken cancellationToken) =>
        UpdateLedgerAsync(UpdateLedgerProgressSql, runId, finishedAt: null, counts, failures, retries, cancellationToken);

    private Task UpdateLedgerFinalAsync(
        string runId,
        DateTimeOffset finishedAt,
        TableCounts counts,
        IReadOnlyList<CleanupFailure> failures,
        long retries,
        CancellationToken cancellationToken) =>
        UpdateLedgerAsync(UpdateLedgerFinalSql, runId, finishedAt, counts, failures, retries, cancellationToken);

    private async Task UpdateLedgerAsync(
        string sql,
        string runId,
        DateTimeOffset? finishedAt,
        TableCounts counts,
        IReadOnlyList<CleanupFailure> failures,
        long retries,
        CancellationToken cancellationToken)
    {
        await using var connection = OpenConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (finishedAt is not null)
        {
            AddParameter(command, "@finishedAt", finishedAt.Value);
        }

        AddParameter(command, "@runId", runId);
        AddParameter(command, "@deletedJobs", counts.Jobs);
        AddParameter(command, "@deletedReadings", counts.Readings);
        AddParameter(command, "@deletedArtifacts", counts.Artifacts);
        AddParameter(command, "@deletedAnnotations", counts.Annotations);
        AddParameter(command, "@deletedReports", counts.Reports);
        AddParameter(command, "@failures", (long)failures.Count);
        AddParameter(command, "@failureDetail", BuildFailureDetailJson(retries, failures));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbConnection OpenConnection() =>
        _connectionFactory() ?? throw new InvalidOperationException("Connection factory returned null.");

    private DateTimeOffset UtcNow() => _clock.GetUtcNow().ToUniversalTime();

    private static string? BuildFailureDetailJson(long retries, IReadOnlyList<CleanupFailure> failures)
    {
        if (failures.Count == 0 && retries == 0)
        {
            return null;
        }

        // Written with Utf8JsonWriter (reflection-free, trim/AOT-safe): only structural fields, never raw messages.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("retries", retries);
            writer.WriteStartArray("errors");
            foreach (var failure in failures)
            {
                writer.WriteStartObject();
                writer.WriteString("table", failure.Table);
                writer.WriteNumber("batch", failure.BatchNumber);
                writer.WriteNumber("attempts", failure.Attempts);
                writer.WriteString("error", failure.ErrorKind);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string ClassifyError(Exception exception)
    {
        var typeName = exception.GetType().Name;
        var sqlState = (exception as DbException)?.SqlState;
        return string.IsNullOrEmpty(sqlState) ? typeName : typeName + ":" + sqlState;
    }

    private static string GenerateRunId() => "cleanup:" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private sealed record TableSpec(string TableName, string DeleteSql);

    private sealed class TableCounts
    {
        public long Artifacts { get; private set; }

        public long Annotations { get; private set; }

        public long Reports { get; private set; }

        public long Readings { get; private set; }

        public long Jobs { get; private set; }

        public void Set(string tableName, long deleted)
        {
            switch (tableName)
            {
                case "Artifacts":
                    Artifacts = deleted;
                    break;
                case "Annotations":
                    Annotations = deleted;
                    break;
                case "Reports":
                    Reports = deleted;
                    break;
                case "Readings":
                    Readings = deleted;
                    break;
                case "Jobs":
                    Jobs = deleted;
                    break;
                default:
                    throw new InvalidOperationException("Unexpected cleanup table.");
            }
        }
    }
}
