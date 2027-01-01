using System.Data.Common;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Storage;
using Microsoft.Net.Http.Headers;

namespace GoldSettle.Ocr.Host;

/// <summary>Per-host OCR-18 input upload runtime. Disabled when no explicit validated input staging directory is configured.</summary>
public sealed class InputApiRuntime
{
    public static InputApiRuntime Disabled { get; } = new(null, null, 0);

    public JobInputStaging? Staging { get; }

    public OcrLimits? Limits { get; }

    public long MaxRequestBodyBytes { get; }

    internal InputApiRuntime(JobInputStaging? staging, OcrLimits? limits, long maxRequestBodyBytes)
    {
        Staging = staging;
        Limits = limits;
        MaxRequestBodyBytes = maxRequestBodyBytes;
    }

    public bool IsConfigured => Staging is not null && Limits is not null;
}

/// <summary>
/// OCR-18 internal authenticated raw input upload <c>PUT /v1/jobs/{jobId}/input</c> using the existing
/// <c>goldsettle-engine</c> service Bearer scope and loopback/private bind. The raw stream is validated against
/// the durable job's registered MIME/byteLength/originalDigest plus magic-byte sniffing and the configured
/// input cap/Host body limit, then atomically staged as a read-only service-only temporary file. First upload
/// and identical same-bytes replay both return 204 without changing state; unknown job 404; non-queued job or
/// conflicting/corrupt existing staging 409; invalid header/body/digest/size/MIME 400; too large 413; missing/
/// invalid auth or scope 401/403 (existing ServiceAuthMiddleware). No raw bytes, digests, values or keys are
/// logged, echoed or persisted in the OCR database; no external egress, vault key, GoldSettle database access
/// or OCR decision/policy logic exists here.
/// </summary>
public static class InputApiWiring
{
    private const string InputRoute = "/v1/jobs/{jobId}/input";

    /// <summary>
    /// Builds the input runtime. When configured, the explicit validated staging directory is created and
    /// protected for the service account (any failure throws fail-closed before the listener starts).
    /// </summary>
    public static InputApiRuntime Create(OcrHostSettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        if (settings.InputStagingDirectory is null)
        {
            return InputApiRuntime.Disabled;
        }

        if (settings.Storage is null)
        {
            throw new InvalidOperationException("Input staging requires storage configuration.");
        }

        var staging = new JobInputStaging(settings.InputStagingDirectory);
        return new InputApiRuntime(staging, settings.Storage.Limits, settings.MaxRequestBodyBytes);
    }

    /// <summary>
    /// Startup orphan sweep of staging files for missing/terminal jobs and abandoned temporary uploads.
    /// Returns none when input staging is disabled; store errors propagate so callers can fail closed
    /// without deleting anything when the durable job state cannot be observed.
    /// </summary>
    public static async Task<JobInputSweepResult> SweepStartupOrphansAsync(
        JobApiRuntime jobs,
        InputApiRuntime input,
        CancellationToken cancellationToken = default)
    {
        if (jobs is null)
        {
            throw new ArgumentNullException(nameof(jobs));
        }

        if (input is null)
        {
            throw new ArgumentNullException(nameof(input));
        }

        if (jobs.Store is null || input.Staging is null)
        {
            return new JobInputSweepResult(0, 0, 0);
        }

        return await input.Staging.SweepOrphansAsync(jobs.Store, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Handles <c>PUT /v1/jobs/{jobId}/input</c>. Authentication/scope is enforced by ServiceAuthMiddleware.</summary>
    public static async Task HandlePutInputAsync(
        HttpContext context,
        JobApiRuntime jobs,
        InputApiRuntime input,
        MetricsRegistry metrics)
    {
        var jobId = context.Request.RouteValues["jobId"]?.ToString();
        if (!ContractValidation.IsValidJobId(jobId))
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/jobId", "pattern", "Expected a job:<token> identifier."),
            });
            return;
        }

        if (jobs.Store is null || !input.IsConfigured || input.Staging is null || input.Limits is null)
        {
            await ProblemResponse.WriteServiceUnavailableAsync(context, "Input staging is not available.");
            return;
        }

        OcrJob? job;
        try
        {
            job = await jobs.Store.GetAsync(jobId!, context.RequestAborted).ConfigureAwait(false);
        }
        catch (JobStoreValidationException ex)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[] { JobApiWiring.ToValidationIssue(ex) });
            return;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (JobApiWiring.IsStoreUnavailable(ex))
        {
            await ProblemResponse.WriteServiceUnavailableAsync(context, "Job storage is not available.");
            return;
        }

        if (job is null)
        {
            await JobApiWiring.WriteJobNotFoundAsync(context);
            return;
        }

        if (job.State != JobState.Queued)
        {
            await WriteConflictAsync(context);
            return;
        }

        if (job.ByteLength < 1)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/body", "byteLength", "The job byteLength is invalid for an input upload."),
            });
            return;
        }

        var maxInputBytes = (long)input.Limits.MaxInputBytes;
        if (job.ByteLength > maxInputBytes || job.ByteLength > input.MaxRequestBodyBytes)
        {
            metrics.RecordRejection("payload_too_large");
            await WritePayloadTooLargeAsync(context);
            return;
        }

        var declaredLength = context.Request.ContentLength;
        if (declaredLength is long length
            && (length > maxInputBytes || length > input.MaxRequestBodyBytes))
        {
            metrics.RecordRejection("payload_too_large");
            await WritePayloadTooLargeAsync(context);
            return;
        }

        var issues = new List<ValidationIssue>();
        if (!IsMatchingMime(context.Request.ContentType, job.Mime))
        {
            issues.Add(new ValidationIssue(
                "/Content-Type",
                "content-type",
                "Content-Type must equal the job registered MIME type."));
        }

        if (declaredLength is null)
        {
            issues.Add(new ValidationIssue(
                "/Content-Length",
                "content-length",
                "Content-Length header is required."));
        }
        else if (declaredLength.Value != job.ByteLength)
        {
            issues.Add(new ValidationIssue(
                "/Content-Length",
                "content-length",
                "Content-Length must equal the job byteLength."));
        }

        if (issues.Count > 0)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, issues);
            return;
        }

        if (declaredLength is not long uploadLength)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/Content-Length", "content-length", "Content-Length header is required."),
            });
            return;
        }

        JobInputWriteResult result;
        try
        {
            result = await input.Staging.StoreAsync(
                job,
                context.Request.Body,
                uploadLength,
                maxInputBytes,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }

        switch (result.Status)
        {
            case JobInputWriteStatus.Stored:
            case JobInputWriteStatus.AlreadyStored:
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;

            case JobInputWriteStatus.TooLarge:
                metrics.RecordRejection("payload_too_large");
                await WritePayloadTooLargeAsync(context);
                return;

            case JobInputWriteStatus.InvalidSize:
                metrics.RecordRejection("validation_failed");
                await ProblemResponse.WriteValidationAsync(context, new[]
                {
                    new ValidationIssue("/body", "byteLength", "Uploaded body size does not match the job byteLength."),
                });
                return;

            case JobInputWriteStatus.InvalidDigest:
                metrics.RecordRejection("validation_failed");
                await ProblemResponse.WriteValidationAsync(context, new[]
                {
                    new ValidationIssue("/body", "digest", "Uploaded body digest does not match the job originalDigest."),
                });
                return;

            case JobInputWriteStatus.InvalidMime:
                metrics.RecordRejection("validation_failed");
                await ProblemResponse.WriteValidationAsync(context, new[]
                {
                    new ValidationIssue("/body", "mime", "Uploaded body MIME does not match the job registered MIME."),
                });
                return;

            case JobInputWriteStatus.InvalidBody:
                metrics.RecordRejection("validation_failed");
                await ProblemResponse.WriteValidationAsync(context, new[]
                {
                    new ValidationIssue("/body", "body", "Request body could not be read."),
                });
                return;

            case JobInputWriteStatus.Conflict:
                await WriteConflictAsync(context);
                return;

            case JobInputWriteStatus.StorageError:
                await ProblemResponse.WriteServiceUnavailableAsync(context, "Input staging is not available.");
                return;

            default:
                await ProblemResponse.WriteServiceUnavailableAsync(context, "Input staging is not available.");
                return;
        }
    }

    private static bool IsMatchingMime(string? contentType, string expectedMime)
    {
        if (string.IsNullOrEmpty(contentType) || !MediaTypeHeaderValue.TryParse(contentType, out var parsed))
        {
            return false;
        }

        if (parsed.Parameters.Count != 0 || parsed.MediaType.Value is null)
        {
            return false;
        }

        return string.Equals(parsed.MediaType.Value, expectedMime, StringComparison.OrdinalIgnoreCase);
    }

    private static Task WriteConflictAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            409,
            "conflict",
            "Job input conflict",
            "The job is not queued or a conflicting input is already staged.",
            ProblemResponse.InstanceFor(context));

    private static Task WritePayloadTooLargeAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            413,
            "payload-too-large",
            "Request payload too large",
            "Request exceeds the configured byte limit.",
            ProblemResponse.InstanceFor(context));
}