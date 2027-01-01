using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Storage;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// OCR-07C metadata-only Host wiring of the existing durable <see cref="JobStore"/> / <see cref="OcrWorker"/>
/// API. When the validated <c>storage</c> section is configured the Host builds the job store and worker
/// objects and exposes the frozen contract operations: <c>POST /v1/jobs</c> delegates to
/// <see cref="OcrWorker.EnqueueWithBackpressureAsync"/> (202 created / 200 duplicate / 409 conflict /
/// 429 bounded-queue backpressure) and <c>GET /v1/jobs/{jobId}</c> reads the durable row through
/// <see cref="JobStore.GetAsync"/>. No job or reading is fabricated, no input bytes are accepted or
/// delivered (Q-OCR-INPUT remains pending), and the worker loop is <b>never started</b> by this Host:
/// <see cref="OcrWorker.RunAsync"/> is not invoked and no hosted worker/pipeline/retention scheduler/real OCR
/// engine exists in this card. The processor passed to the constructed worker fails closed and is unreachable
/// while the loop is not run. When <c>storage</c> is absent the OCR-06A 503 placeholders are preserved.
/// </summary>
public static class JobApiWiring
{
    /// <summary>
    /// Server-resolved reader version saved at first acceptance for contract v1 (the <c>ReceiptReadingV2</c>
    /// reader). It is read-only and never accepted from a create-job request (ContractValidation rejects a
    /// client-supplied <c>readerVersion</c> property); a retry with the same idempotency key always maps to the
    /// reader version saved with the existing job (JobStore duplicate semantics). No new config or policy.
    /// </summary>
    public const string ServerResolvedReaderVersion = "receipt-v2";

    // Inert worker-loop options required by the existing OcrWorker constructor. The Host never calls RunAsync
    // (no hosted worker/pipeline in OCR-07C), so claim/lease/heartbeat/poll values have no runtime effect;
    // the effective admission controls come from the validated storage.limits section:
    // CanAcceptQueueDepth = OcrLimits.CanAcceptQueueDepth and JobTimeout = OcrLimits.JobTimeout.
    private const string InertWorkerId = "goldsettle-ocr-host";
    private static readonly TimeSpan InertLeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan InertHeartbeatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan InertPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Builds the job API runtime for the Host. Returns <see cref="JobApiRuntime.Disabled"/> when the optional
    /// <c>storage</c> section is absent so OCR-06A behaviour is unchanged. Construction performs no database
    /// connection (connections are opened per request), so an unreachable store never prevents startup and is
    /// reported fail-closed per request as 503 service-unavailable and on /health/ready as 503 not-ready.
    /// </summary>
    public static JobApiRuntime Create(OcrHostSettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        if (settings.Storage is null)
        {
            return JobApiRuntime.Disabled;
        }

        var storage = settings.Storage;
        Func<DbConnection> connectionFactory = () => OcrStoreConnection.Create(storage.Store, pooling: true);
        var store = new JobStore(connectionFactory, TimeProvider.System);
        var options = new OcrWorkerOptions
        {
            WorkerId = InertWorkerId,
            MaxConcurrency = 1,
            JobTimeout = storage.Limits.JobTimeout,
            LeaseDuration = InertLeaseDuration,
            HeartbeatInterval = InertHeartbeatInterval,
            PollInterval = InertPollInterval,
            CanAcceptQueueDepth = storage.Limits.CanAcceptQueueDepth,
            RetryPolicy = RetryPolicy.Default,
        };
        var worker = new OcrWorker(store, connectionFactory, options, ProcessorNotConfigured);
        return new JobApiRuntime(store, worker);
    }

    /// <summary>True for store/transport failures that map to 503 service-unavailable without leaking details.</summary>
    public static bool IsStoreUnavailable(Exception exception) => exception is DbException or TimeoutException;

    /// <summary>
    /// Builds the canonical <see cref="EnqueueRequest"/> from an already contract-validated create-job request
    /// (ContractValidation runs first). Resolves the idempotency key from the body field or the
    /// <c>Idempotency-Key</c> header (ContractValidation guarantees at least one and equality when both are
    /// present) and sets the server-resolved reader version. Returns false only on structural mismatch and
    /// never echoes raw values.
    /// </summary>
    public static bool TryBuildEnqueueRequest(IHeaderDictionary headers, byte[] body, out EnqueueRequest? request)
    {
        request = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            const int RequiredAttachment = 1 << 0;
            const int RequiredDigest = 1 << 1;
            const int RequiredRevision = 1 << 2;
            const int RequiredMime = 1 << 3;
            const int RequiredBytes = 1 << 4;
            const int RequiredConfig = 1 << 5;
            const int RequiredAll = RequiredAttachment | RequiredDigest | RequiredRevision | RequiredMime | RequiredBytes | RequiredConfig;

            var present = 0;
            long attachmentId = 0;
            long sourceRevision = 0;
            long byteLength = 0;
            string? originalDigest = null;
            string? mime = null;
            string? configVersion = null;
            string? associationId = null;
            string? bodyKey = null;
            var bodyKeyPresent = false;

            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "idempotencyKey":
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            return false;
                        }

                        bodyKey = property.Value.GetString();
                        bodyKeyPresent = true;
                        break;

                    case "attachmentId":
                        if (!TryGetInteger(property.Value, out attachmentId))
                        {
                            return false;
                        }

                        present |= RequiredAttachment;
                        break;

                    case "originalDigest":
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            return false;
                        }

                        originalDigest = property.Value.GetString();
                        present |= RequiredDigest;
                        break;

                    case "sourceRevision":
                        if (!TryGetInteger(property.Value, out sourceRevision))
                        {
                            return false;
                        }

                        present |= RequiredRevision;
                        break;

                    case "mime":
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            return false;
                        }

                        mime = property.Value.GetString();
                        present |= RequiredMime;
                        break;

                    case "byteLength":
                        if (!TryGetInteger(property.Value, out byteLength))
                        {
                            return false;
                        }

                        present |= RequiredBytes;
                        break;

                    case "associationId":
                        if (property.Value.ValueKind == JsonValueKind.Null)
                        {
                            associationId = null;
                        }
                        else if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            associationId = property.Value.GetString();
                        }
                        else
                        {
                            return false;
                        }

                        break;

                    case "configVersion":
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            return false;
                        }

                        configVersion = property.Value.GetString();
                        present |= RequiredConfig;
                        break;

                    case "callbackUrl":
                        // Contract v1 requires callbackUrl to be null/omitted; ContractValidation enforces the
                        // 400 validation-failed response. Defensively refuse any non-null value here.
                        if (property.Value.ValueKind != JsonValueKind.Null)
                        {
                            return false;
                        }

                        break;

                    default:
                        return false;
                }
            }

            if (present != RequiredAll || sourceRevision < 0 || sourceRevision > int.MaxValue)
            {
                return false;
            }

            string? idempotencyKey = bodyKeyPresent ? bodyKey : null;
            if (idempotencyKey is null)
            {
                var headerValues = headers["Idempotency-Key"];
                if (headerValues.Count != 1)
                {
                    return false;
                }

                idempotencyKey = headerValues[0];
            }

            if (string.IsNullOrEmpty(idempotencyKey) || originalDigest is null || mime is null || configVersion is null)
            {
                return false;
            }

            request = new EnqueueRequest(
                IdempotencyKey: idempotencyKey,
                AttachmentId: attachmentId,
                OriginalDigest: originalDigest,
                SourceRevision: (int)sourceRevision,
                Mime: mime,
                ByteLength: byteLength,
                AssociationId: associationId,
                ConfigVersion: configVersion,
                ReaderVersion: ServerResolvedReaderVersion,
                CallbackUrl: null,
                Priority: 0);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Maps a store-side structural validation failure to a safe validation issue. Store messages are static
    /// structural texts (never raw input values); the leading token becomes the JSON Pointer when present.
    /// </summary>
    public static ValidationIssue ToValidationIssue(JobStoreValidationException exception)
    {
        var message = exception.Message;
        var separator = message.IndexOf(':', StringComparison.Ordinal);
        var pointer = separator > 0 ? "/" + message[..separator] : "/";
        return new ValidationIssue(pointer, "validation", message);
    }

    /// <summary>Contract JobState string (queued, running, succeeded, failed).</summary>
    public static string ToContractState(JobState state) => state switch
    {
        JobState.Queued => "queued",
        JobState.Running => "running",
        JobState.Succeeded => "succeeded",
        JobState.Failed => "failed",
        _ => throw new InvalidOperationException("Unsupported job state."),
    };

    /// <summary>
    /// Writes the frozen CreateJobResponse (<c>jobId</c>, <c>state</c>, <c>idempotencyKey</c>) for 202
    /// (created) or 200 (duplicate) with the <c>Location: /v1/jobs/{jobId}</c> header. Values come from the
    /// durable job row returned by the store; nothing is fabricated.
    /// </summary>
    public static Task WriteCreateJobResponseAsync(HttpContext context, int status, OcrJob? job)
    {
        if (job is null)
        {
            throw new InvalidOperationException("Enqueue result did not carry a durable job.");
        }

        context.Response.Headers.Location = "/v1/jobs/" + job.JobId;
        return WriteJsonAsync(context, status, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jobId", job.JobId);
            writer.WriteString("state", ToContractState(job.State));
            writer.WriteString("idempotencyKey", job.IdempotencyKey);
            writer.WriteEndObject();
        });
    }

    /// <summary>
    /// Writes the frozen Job schema for <c>GET /v1/jobs/{jobId}</c> strictly from the durable row: state,
    /// attempts, failure class (null unless failed), timings (queuedMs derived from persisted timestamps,
    /// readMs only when the job finished, passes 0 because no reading pass exists in this metadata-only card)
    /// and the saved server-resolved readerVersion. No additional properties, no fabricated reading values.
    /// </summary>
    public static Task WriteJobResponseAsync(HttpContext context, OcrJob job)
    {
        var now = TimeProvider.System.GetUtcNow();
        return WriteJsonAsync(context, StatusCodes.Status200OK, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jobId", job.JobId);
            writer.WriteString("state", ToContractState(job.State));
            writer.WriteNumber("attempts", job.Attempts);
            if (job.FailureClass is null)
            {
                writer.WriteNull("failureClass");
            }
            else
            {
                writer.WriteString("failureClass", job.FailureClass);
            }

            writer.WritePropertyName("timings");
            writer.WriteStartObject();
            writer.WriteNumber("queuedMs", QueuedMs(job, now));
            writer.WriteNumber("readMs", ReadMs(job));
            writer.WriteNumber("passes", 0);
            writer.WriteEndObject();
            writer.WriteNumber("attachmentId", job.AttachmentId);
            writer.WriteString("originalDigest", job.OriginalDigest);
            writer.WriteNumber("sourceRevision", job.SourceRevision);
            writer.WriteString("configVersion", job.ConfigVersion);
            writer.WriteString("readerVersion", job.ReaderVersion ?? ServerResolvedReaderVersion);
            writer.WriteEndObject();
        });
    }

    /// <summary>409 idempotency-conflict Problem: same idempotency key with a different canonical request.</summary>
    public static Task WriteIdempotencyConflictAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            409,
            "idempotency-conflict",
            "Idempotency key conflict",
            "The idempotency key was already used with a different request payload.",
            ProblemResponse.InstanceFor(context));

    /// <summary>429 backpressure Problem: bounded queue full; nothing written, dropped or mutated.</summary>
    public static Task WriteBackpressureAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            429,
            "backpressure",
            "Queue capacity exceeded",
            "The job was not accepted because the bounded queue is full; the original remains in manual review.",
            ProblemResponse.InstanceFor(context));

    /// <summary>404 not-found Problem: the requested job id does not exist in the durable store.</summary>
    public static Task WriteJobNotFoundAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            404,
            "not-found",
            "Resource not found",
            "The requested job does not exist.",
            ProblemResponse.InstanceFor(context));

    private static int QueuedMs(OcrJob job, DateTimeOffset now)
    {
        var end = job.StartedAt ?? (job.State == JobState.Queued ? now : job.FinishedAt ?? now);
        return ClampMilliseconds((end - job.CreatedAt).TotalMilliseconds);
    }

    private static int ReadMs(OcrJob job)
    {
        if (job.StartedAt is { } started && job.FinishedAt is { } finished)
        {
            return ClampMilliseconds((finished - started).TotalMilliseconds);
        }

        return 0;
    }

    private static int ClampMilliseconds(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || milliseconds <= 0)
        {
            return 0;
        }

        return milliseconds >= int.MaxValue ? int.MaxValue : (int)milliseconds;
    }

    private static async Task WriteJsonAsync(HttpContext context, int status, Action<Utf8JsonWriter> write)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        var bytes = buffer.ToArray();
        context.Response.ContentLength = bytes.Length;
        try
        {
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        }
        catch (Exception)
        {
            // Client disconnected; no raw data was logged or persisted.
        }
    }

    private static bool TryGetInteger(JsonElement element, out long value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        var raw = element.GetRawText();
        if (raw.Length == 0)
        {
            return false;
        }

        var start = raw[0] == '-' ? 1 : 0;
        if (start == raw.Length)
        {
            return false;
        }

        for (var i = start; i < raw.Length; i++)
        {
            if (raw[i] < '0' || raw[i] > '9')
            {
                return false;
            }
        }

        return long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    // No OCR processing pipeline exists in OCR-07C (Q-OCR-INPUT pending; no hosted worker/pipeline). The
    // worker loop is never started by the Host; this processor fails closed and never fabricates a reading.
    private static Task<JobExecutionOutcome> ProcessorNotConfigured(OcrJob job, CancellationToken cancellationToken) =>
        Task.FromException<JobExecutionOutcome>(
            new InvalidOperationException("No OCR processing pipeline is configured in this host."));
}

/// <summary>
/// Per-host job API runtime: the durable <see cref="JobStore"/> and the existing <see cref="OcrWorker"/>
/// used only for bounded-queue admission (<see cref="OcrWorker.EnqueueWithBackpressureAsync"/>). Disabled when
/// the optional <c>storage</c> section is not configured. The worker loop is never started by the Host.
/// </summary>
public sealed class JobApiRuntime
{
    public static JobApiRuntime Disabled { get; } = new(null, null);

    public JobStore? Store { get; }

    public OcrWorker? Worker { get; }

    internal JobApiRuntime(JobStore? store, OcrWorker? worker)
    {
        Store = store;
        Worker = worker;
    }

    public bool IsConfigured => Store is not null && Worker is not null;
}