using System.Data.Common;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GoldSettle.Ocr.Jobs;

/// <summary>Durable OCR job states persisted in <c>ocr."Jobs"</c> (CK_Jobs_state).</summary>
public enum JobState
{
    Queued,
    Running,
    Succeeded,
    Failed,
}

/// <summary>Contract failure classes persisted in <c>ocr."Jobs".failure_class</c> (CK_Jobs_failure_class).</summary>
public static class FailureClasses
{
    public const string ToolMissing = "tool-missing";
    public const string ToolTimeout = "tool-timeout";
    public const string ToolCrash = "tool-crash";
    public const string DecodeFailed = "decode-failed";
    public const string LimitsExceeded = "limits-exceeded";
    public const string ModelUnavailable = "model-unavailable";
    public const string ModelTimeout = "model-timeout";
    public const string Internal = "internal";

    public static readonly IReadOnlyList<string> All =
    [
        ToolMissing, ToolTimeout, ToolCrash, DecodeFailed, LimitsExceeded, ModelUnavailable, ModelTimeout, Internal,
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

/// <summary>Persisted durable OCR job row (synthetic-free metadata only; never raw receipt data).</summary>
public sealed record OcrJob(
    string JobId,
    string IdempotencyKey,
    long AttachmentId,
    string OriginalDigest,
    int SourceRevision,
    string Mime,
    long ByteLength,
    string? AssociationId,
    string ConfigVersion,
    string? ReaderVersion,
    JobState State,
    short Priority,
    int Attempts,
    string? FailureClass,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? HeartbeatAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? RetentionStart,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// Canonical create-job request accepted by the durable store. <see cref="ReaderVersion"/> is the
/// server-resolved reader version saved at first acceptance; <see cref="CallbackUrl"/> must be null
/// in contract v1 (external callbacks require separate owner approval).
/// </summary>
public sealed record EnqueueRequest(
    string IdempotencyKey,
    long AttachmentId,
    string OriginalDigest,
    int SourceRevision,
    string Mime,
    long ByteLength,
    string? AssociationId,
    string ConfigVersion,
    string? ReaderVersion,
    string? CallbackUrl = null,
    short Priority = 0);

public enum EnqueueStatus
{
    Created,
    Duplicate,
    Conflict,
}

/// <summary>Result of an idempotent enqueue: new job, duplicate existing job, or idempotency conflict.</summary>
public sealed record EnqueueResult(EnqueueStatus Status, OcrJob? Job)
{
    public bool IsCreated => Status == EnqueueStatus.Created;

    public bool IsDuplicate => Status == EnqueueStatus.Duplicate;

    public bool IsConflict => Status == EnqueueStatus.Conflict;
}

public enum JobTransitionReason
{
    InvalidState,
    LeaseOwnerMismatch,
    LeaseExpired,
    ConcurrentChange,
}

/// <summary>Input rejected by the store before any database write; messages are structural only.</summary>
public sealed class JobStoreValidationException : Exception
{
    public const string ErrorCode = "validation-failed";

    public string Code => ErrorCode;

    public JobStoreValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>Requested job id does not exist in <c>ocr."Jobs"</c>.</summary>
public sealed class JobNotFoundException : Exception
{
    public const string ErrorCode = "not-found";

    public string Code => ErrorCode;

    public JobNotFoundException()
        : base("job not found")
    {
    }
}

/// <summary>A lease-bound transition (heartbeat/complete/fail) was rejected without mutating the job row.</summary>
public sealed class JobTransitionException : Exception
{
    public JobTransitionReason Reason { get; }

    public JobTransitionException(JobTransitionReason reason, string message)
        : base(message)
    {
        Reason = reason;
    }
}

/// <summary>
/// Durable OCR job store and state machine (OCR-07A) over the standalone <c>ocr."Jobs"</c> table created by
/// migration 001 (OCR-06B). All timestamps come from the injected <see cref="TimeProvider"/> (deterministic
/// fake-clock tests), never from database <c>now()</c>. Connections are created through an injected
/// <see cref="Func{DbConnection}"/> so this project has no provider dependency; callers pass connections
/// produced by <c>GoldSettle.Ocr.Storage.OcrStoreConnection</c> (or any PostgreSQL ADO.NET provider).
///
/// State machine: <c>queued → running → succeeded | failed</c>. A running job holds a lease
/// (<c>lease_owner</c>, <c>lease_expires_at</c>, <c>heartbeat_at</c>). Only the current lease owner may
/// heartbeat/complete/fail, and only while the lease is unexpired; an expired running job is requeued to
/// <c>queued</c> by <see cref="RequeueExpiredAsync"/> (startup/restart recovery) and automatically by
/// <see cref="ClaimNextAsync"/> before claiming. Terminal transitions stamp the 30-day derived retention
/// window (<c>retention_start</c>/<c>expires_at</c>) and clear lease columns. Every operation is atomic
/// (single statement or single transaction) so a rejected or conflicting request leaves no partial state.
/// </summary>
public sealed class JobStore
{
    public const int MaxIdempotencyKeyLength = 200;
    public static readonly TimeSpan DefaultRetentionWindow = TimeSpan.FromDays(30);

    private const string JobColumns =
        "job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length, " +
        "association_id, config_version, reader_version, state, priority, attempts, failure_class, " +
        "lease_owner, lease_expires_at, heartbeat_at, created_at, started_at, finished_at, retention_start, expires_at";

    private static readonly string[] AllowedMimes =
    [
        "image/jpeg", "image/png", "image/webp", "application/pdf",
    ];

    private static readonly Regex JobIdFormat = new(@"^job:[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DigestFormat = new(@"^sha256:[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string EnqueueSql = """
        INSERT INTO ocr."Jobs" (
            job_id, idempotency_key, attachment_id, original_digest, source_revision, mime, byte_length,
            association_id, config_version, reader_version, state, priority, attempts, failure_class,
            lease_owner, lease_expires_at, heartbeat_at, created_at, started_at, finished_at,
            retention_start, expires_at)
        VALUES (
            @jobId, @idempotencyKey, @attachmentId, @originalDigest, @sourceRevision, @mime, @byteLength,
            @associationId, @configVersion, @readerVersion, 'queued', @priority, 0, NULL,
            NULL, NULL, NULL, @createdAt, NULL, NULL, NULL, NULL)
        ON CONFLICT (idempotency_key) DO NOTHING
        RETURNING
        """ + " " + JobColumns;

    private static readonly string SelectByIdSql =
        "SELECT " + JobColumns + " FROM ocr.\"Jobs\" WHERE job_id = @jobId";

    private static readonly string SelectByIdempotencyKeySql =
        "SELECT " + JobColumns + " FROM ocr.\"Jobs\" WHERE idempotency_key = @idempotencyKey";

    private static readonly string RequeueExpiredSql = """
        UPDATE ocr."Jobs"
        SET state = 'queued', lease_owner = NULL, lease_expires_at = NULL, heartbeat_at = NULL
        WHERE state = 'running' AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
        RETURNING job_id
        """;

    private static readonly string SelectNextQueuedSql =
        "SELECT " + JobColumns + " " + """
        FROM ocr."Jobs"
        WHERE state = 'queued'
        ORDER BY priority DESC, created_at, job_id
        FOR UPDATE SKIP LOCKED
        LIMIT 1
        """;

    private static readonly string ClaimSql = """
        UPDATE ocr."Jobs"
        SET state = 'running',
            lease_owner = @leaseOwner,
            lease_expires_at = @leaseExpiresAt,
            heartbeat_at = @now,
            attempts = attempts + 1,
            started_at = COALESCE(started_at, @now)
        WHERE job_id = @jobId
        RETURNING
        """ + " " + JobColumns;

    private static readonly string HeartbeatSql = """
        UPDATE ocr."Jobs"
        SET heartbeat_at = @now, lease_expires_at = @leaseExpiresAt
        WHERE job_id = @jobId
          AND state = 'running'
          AND lease_owner = @leaseOwner
          AND lease_expires_at > @now
        RETURNING
        """ + " " + JobColumns;

    private static readonly string CompleteSql = """
        UPDATE ocr."Jobs"
        SET state = 'succeeded',
            failure_class = NULL,
            finished_at = @now,
            retention_start = @now,
            expires_at = @expiresAt,
            lease_owner = NULL,
            lease_expires_at = NULL,
            heartbeat_at = NULL
        WHERE job_id = @jobId
          AND state = 'running'
          AND lease_owner = @leaseOwner
          AND lease_expires_at > @now
        RETURNING
        """ + " " + JobColumns;

    private static readonly string FailSql = """
        UPDATE ocr."Jobs"
        SET state = 'failed',
            failure_class = @failureClass,
            finished_at = @now,
            retention_start = @now,
            expires_at = @expiresAt,
            lease_owner = NULL,
            lease_expires_at = NULL,
            heartbeat_at = NULL
        WHERE job_id = @jobId
          AND state = 'running'
          AND lease_owner = @leaseOwner
          AND lease_expires_at > @now
        RETURNING
        """ + " " + JobColumns;

    private readonly Func<DbConnection> _connectionFactory;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retentionWindow;
    private readonly Func<string> _jobIdFactory;

    public JobStore(
        Func<DbConnection> connectionFactory,
        TimeProvider? clock = null,
        TimeSpan? retentionWindow = null,
        Func<string>? jobIdFactory = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _clock = clock ?? TimeProvider.System;
        _retentionWindow = retentionWindow ?? DefaultRetentionWindow;
        if (_retentionWindow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionWindow), "Retention window must be positive.");
        }

        _jobIdFactory = jobIdFactory ?? GenerateJobId;
    }

    /// <summary>
    /// Idempotent enqueue. A new key inserts one queued job. Repeating the same key with the same canonical
    /// client request returns the existing job unchanged (even if the caller's active readerVersion changed;
    /// the saved readerVersion is preserved). Reusing a key with a different canonical client field returns
    /// <see cref="EnqueueStatus.Conflict"/> and writes nothing. Invalid input throws before any connection is
    /// opened, leaving no partial state.
    /// </summary>
    public async Task<EnqueueResult> EnqueueAsync(EnqueueRequest request, CancellationToken cancellationToken = default)
    {
        ValidateEnqueueRequest(request);
        var now = UtcNow();
        var jobId = _jobIdFactory();
        if (string.IsNullOrEmpty(jobId) || !JobIdFormat.IsMatch(jobId))
        {
            throw new InvalidOperationException("Job id factory produced an id that violates the contract format.");
        }

        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            OcrJob? inserted;
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = EnqueueSql;
                AddParameter(insert, "@jobId", jobId);
                AddParameter(insert, "@idempotencyKey", request.IdempotencyKey);
                AddParameter(insert, "@attachmentId", request.AttachmentId);
                AddParameter(insert, "@originalDigest", request.OriginalDigest);
                AddParameter(insert, "@sourceRevision", request.SourceRevision);
                AddParameter(insert, "@mime", request.Mime);
                AddParameter(insert, "@byteLength", request.ByteLength);
                AddParameter(insert, "@associationId", request.AssociationId);
                AddParameter(insert, "@configVersion", request.ConfigVersion);
                AddParameter(insert, "@readerVersion", request.ReaderVersion);
                AddParameter(insert, "@priority", request.Priority);
                AddParameter(insert, "@createdAt", now);
                await using var reader = await insert.ExecuteReaderAsync(cancellationToken);
                inserted = await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
            }

            if (inserted is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new EnqueueResult(EnqueueStatus.Created, inserted);
            }

            var existing = await SelectByIdempotencyKeyAsync(connection, transaction, request.IdempotencyKey, cancellationToken);
            if (existing is null)
            {
                throw new InvalidOperationException("Idempotency lookup failed after an insert conflict.");
            }

            var matches = MatchesCanonicalRequest(existing, request);
            await transaction.CommitAsync(cancellationToken);
            return matches
                ? new EnqueueResult(EnqueueStatus.Duplicate, existing)
                : new EnqueueResult(EnqueueStatus.Conflict, null);
        }
        catch
        {
            await RollbackQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>Reads a persisted job by id; returns null when unknown. Never returns stale cached state.</summary>
    public async Task<OcrJob?> GetAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ValidateJobIdArgument(jobId);
        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = SelectByIdSql;
        AddParameter(command, "@jobId", jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
    }

    /// <summary>
    /// Atomically requeues expired running leases and claims the next queued job (highest priority first,
    /// then oldest created_at, then job_id). Claiming sets the lease owner, lease expiry, heartbeat and
    /// increments attempts; the first start timestamp is preserved across requeues. Concurrent claimants
    /// never receive the same job (<c>FOR UPDATE SKIP LOCKED</c>). Returns null when no queued job exists.
    /// </summary>
    public async Task<OcrJob?> ClaimNextAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ValidateLeaseArguments(leaseOwner, leaseDuration);
        var now = UtcNow();
        var leaseExpiresAt = now.Add(leaseDuration);

        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await RequeueExpiredCoreAsync(connection, transaction, now, cancellationToken);

            OcrJob? candidate;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = SelectNextQueuedSql;
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                candidate = await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
            }

            if (candidate is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return null;
            }

            OcrJob? claimed;
            await using (var claim = connection.CreateCommand())
            {
                claim.Transaction = transaction;
                claim.CommandText = ClaimSql;
                AddParameter(claim, "@jobId", candidate.JobId);
                AddParameter(claim, "@leaseOwner", leaseOwner);
                AddParameter(claim, "@leaseExpiresAt", leaseExpiresAt);
                AddParameter(claim, "@now", now);
                await using var reader = await claim.ExecuteReaderAsync(cancellationToken);
                claimed = await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
            }

            if (claimed is null)
            {
                throw new InvalidOperationException("Claimed job was not returned by the update.");
            }

            await transaction.CommitAsync(cancellationToken);
            return claimed;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>
    /// Startup/restart recovery: returns expired running jobs (lease expiry at or before the clock, or a
    /// missing lease) to <c>queued</c>, clearing lease/heartbeat columns while preserving attempts and the
    /// original start time. Non-expired running and terminal jobs are untouched. Idempotent: a second call
    /// with the same clock returns an empty list.
    /// </summary>
    public async Task<IReadOnlyList<string>> RequeueExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = UtcNow();
        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            var requeued = await RequeueExpiredCoreAsync(connection, transaction, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            requeued.Sort(StringComparer.Ordinal);
            return requeued;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction);
            throw;
        }
    }

    /// <summary>
    /// Extends the lease of a running job only when called by its current lease owner and the lease has not
    /// expired. Updates <c>heartbeat_at</c> to the clock and <c>lease_expires_at</c> to now + duration.
    /// Rejections mutate nothing and raise <see cref="JobTransitionException"/> or <see cref="JobNotFoundException"/>.
    /// </summary>
    public async Task<OcrJob> HeartbeatAsync(string jobId, string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ValidateJobIdArgument(jobId);
        ValidateLeaseArguments(leaseOwner, leaseDuration);
        var now = UtcNow();
        var leaseExpiresAt = now.Add(leaseDuration);
        return await LeasedUpdateOrThrowAsync(
            jobId,
            leaseOwner,
            now,
            HeartbeatSql,
            command => AddParameter(command, "@leaseExpiresAt", leaseExpiresAt),
            cancellationToken);
    }

    /// <summary>
    /// Marks a running job owned by the current, unexpired lease as <c>succeeded</c>, records finished time and
    /// the derived retention window, and clears lease columns. Rejections mutate nothing.
    /// </summary>
    public async Task<OcrJob> CompleteAsync(string jobId, string leaseOwner, CancellationToken cancellationToken = default)
    {
        ValidateJobIdArgument(jobId);
        ValidateLeaseOwner(leaseOwner);
        var now = UtcNow();
        var expiresAt = now.Add(_retentionWindow);
        return await LeasedUpdateOrThrowAsync(
            jobId,
            leaseOwner,
            now,
            CompleteSql,
            command => AddParameter(command, "@expiresAt", expiresAt),
            cancellationToken);
    }

    /// <summary>
    /// Marks a running job owned by the current, unexpired lease as <c>failed</c> with a contract failure class,
    /// records finished time and the derived retention window, and clears lease columns. Rejections mutate nothing.
    /// </summary>
    public async Task<OcrJob> FailAsync(string jobId, string leaseOwner, string failureClass, CancellationToken cancellationToken = default)
    {
        ValidateJobIdArgument(jobId);
        ValidateLeaseOwner(leaseOwner);
        if (!FailureClasses.IsValid(failureClass))
        {
            throw new JobStoreValidationException("failureClass: unsupported contract failure class");
        }

        var now = UtcNow();
        var expiresAt = now.Add(_retentionWindow);
        return await LeasedUpdateOrThrowAsync(
            jobId,
            leaseOwner,
            now,
            FailSql,
            command =>
            {
                AddParameter(command, "@failureClass", failureClass);
                AddParameter(command, "@expiresAt", expiresAt);
            },
            cancellationToken);
    }

    private async Task<OcrJob> LeasedUpdateOrThrowAsync(
        string jobId,
        string leaseOwner,
        DateTimeOffset now,
        string sql,
        Action<DbCommand> bindExtra,
        CancellationToken cancellationToken)
    {
        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            OcrJob? updated;
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql;
                AddParameter(command, "@jobId", jobId);
                AddParameter(command, "@leaseOwner", leaseOwner);
                AddParameter(command, "@now", now);
                bindExtra(command);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                updated = await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
            }

            if (updated is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return updated;
            }

            var current = await SelectByIdAsync(connection, transaction, jobId, cancellationToken);
            throw ClassifyRejectedTransition(current, leaseOwner, now);
        }
        catch
        {
            await RollbackQuietlyAsync(transaction);
            throw;
        }
    }

    private static async Task<OcrJob?> SelectByIdempotencyKeyAsync(
        DbConnection connection,
        DbTransaction transaction,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SelectByIdempotencyKeySql;
        AddParameter(command, "@idempotencyKey", idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
    }

    private static async Task<OcrJob?> SelectByIdAsync(
        DbConnection connection,
        DbTransaction transaction,
        string jobId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SelectByIdSql;
        AddParameter(command, "@jobId", jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
    }

    private static async Task<List<string>> RequeueExpiredCoreAsync(
        DbConnection connection,
        DbTransaction transaction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = RequeueExpiredSql;
        AddParameter(command, "@now", now);
        var requeued = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            requeued.Add(reader.GetString(0));
        }

        return requeued;
    }

    private static Exception ClassifyRejectedTransition(OcrJob? current, string leaseOwner, DateTimeOffset now)
    {
        if (current is null)
        {
            return new JobNotFoundException();
        }

        if (current.State != JobState.Running)
        {
            return new JobTransitionException(JobTransitionReason.InvalidState, "job is not running");
        }

        if (!string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return new JobTransitionException(JobTransitionReason.LeaseOwnerMismatch, "lease owner does not match");
        }

        if (current.LeaseExpiresAt is null || current.LeaseExpiresAt <= now)
        {
            return new JobTransitionException(JobTransitionReason.LeaseExpired, "lease has expired");
        }

        return new JobTransitionException(JobTransitionReason.ConcurrentChange, "job changed concurrently");
    }

    private static bool MatchesCanonicalRequest(OcrJob existing, EnqueueRequest request) =>
        existing.AttachmentId == request.AttachmentId &&
        string.Equals(existing.OriginalDigest, request.OriginalDigest, StringComparison.Ordinal) &&
        existing.SourceRevision == request.SourceRevision &&
        string.Equals(existing.Mime, request.Mime, StringComparison.Ordinal) &&
        existing.ByteLength == request.ByteLength &&
        string.Equals(existing.AssociationId, request.AssociationId, StringComparison.Ordinal) &&
        string.Equals(existing.ConfigVersion, request.ConfigVersion, StringComparison.Ordinal);

    private static void ValidateEnqueueRequest(EnqueueRequest request)
    {
        if (request is null)
        {
            throw new JobStoreValidationException("request: required");
        }

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            throw new JobStoreValidationException("idempotencyKey: required, 1..200 non-whitespace characters");
        }

        if (request.AttachmentId <= 0)
        {
            throw new JobStoreValidationException("attachmentId: must be a positive integer");
        }

        if (string.IsNullOrEmpty(request.OriginalDigest) || !DigestFormat.IsMatch(request.OriginalDigest))
        {
            throw new JobStoreValidationException("originalDigest: must match sha256:<64 lowercase hex>");
        }

        if (request.SourceRevision < 0)
        {
            throw new JobStoreValidationException("sourceRevision: must be zero or positive");
        }

        if (string.IsNullOrEmpty(request.Mime) || !AllowedMimes.Contains(request.Mime, StringComparer.Ordinal))
        {
            throw new JobStoreValidationException("mime: unsupported media type");
        }

        if (request.ByteLength < 0)
        {
            throw new JobStoreValidationException("byteLength: must be zero or positive");
        }

        if (request.AssociationId is not null && string.IsNullOrWhiteSpace(request.AssociationId))
        {
            throw new JobStoreValidationException("associationId: must be null or non-whitespace");
        }

        if (string.IsNullOrWhiteSpace(request.ConfigVersion))
        {
            throw new JobStoreValidationException("configVersion: required");
        }

        if (string.IsNullOrWhiteSpace(request.ReaderVersion))
        {
            throw new JobStoreValidationException("readerVersion: required");
        }

        if (request.CallbackUrl is not null)
        {
            throw new JobStoreValidationException("callbackUrl: must be null in contract v1");
        }
    }

    private static void ValidateJobIdArgument(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId))
        {
            throw new JobStoreValidationException("jobId: required");
        }
    }

    private static void ValidateLeaseArguments(string leaseOwner, TimeSpan leaseDuration)
    {
        ValidateLeaseOwner(leaseOwner);
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new JobStoreValidationException("leaseDuration: must be positive");
        }
    }

    private static void ValidateLeaseOwner(string leaseOwner)
    {
        if (string.IsNullOrWhiteSpace(leaseOwner))
        {
            throw new JobStoreValidationException("leaseOwner: required");
        }
    }

    private DateTimeOffset UtcNow() => _clock.GetUtcNow().ToUniversalTime();

    private static string GenerateJobId() => "job:" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private static async Task RollbackQuietlyAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // The connection/transaction is disposed by the caller; rollback failure must not hide the original error.
        }
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static OcrJob ReadJob(DbDataReader reader) => new(
        JobId: reader.GetString(0),
        IdempotencyKey: reader.GetString(1),
        AttachmentId: reader.GetInt64(2),
        OriginalDigest: reader.GetString(3),
        SourceRevision: reader.GetInt32(4),
        Mime: reader.GetString(5),
        ByteLength: reader.GetInt64(6),
        AssociationId: reader.IsDBNull(7) ? null : reader.GetString(7),
        ConfigVersion: reader.GetString(8),
        ReaderVersion: reader.IsDBNull(9) ? null : reader.GetString(9),
        State: ParseState(reader.GetString(10)),
        Priority: reader.GetInt16(11),
        Attempts: reader.GetInt32(12),
        FailureClass: reader.IsDBNull(13) ? null : reader.GetString(13),
        LeaseOwner: reader.IsDBNull(14) ? null : reader.GetString(14),
        LeaseExpiresAt: reader.IsDBNull(15) ? null : ReadTimestamp(reader, 15),
        HeartbeatAt: reader.IsDBNull(16) ? null : ReadTimestamp(reader, 16),
        CreatedAt: ReadTimestamp(reader, 17),
        StartedAt: reader.IsDBNull(18) ? null : ReadTimestamp(reader, 18),
        FinishedAt: reader.IsDBNull(19) ? null : ReadTimestamp(reader, 19),
        RetentionStart: reader.IsDBNull(20) ? null : ReadTimestamp(reader, 20),
        ExpiresAt: reader.IsDBNull(21) ? null : ReadTimestamp(reader, 21));

    private static DateTimeOffset ReadTimestamp(DbDataReader reader, int ordinal)
    {
        var value = reader.GetDateTime(ordinal);
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static JobState ParseState(string value) => value switch
    {
        "queued" => JobState.Queued,
        "running" => JobState.Running,
        "succeeded" => JobState.Succeeded,
        "failed" => JobState.Failed,
        _ => throw new InvalidOperationException("Unexpected persisted job state."),
    };
}