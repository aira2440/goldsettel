using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using GoldSettle.Ocr.Auth;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Retention;
using GoldSettle.Ocr.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// Standalone OCR service host: unauthenticated health probes, service-Bearer protected
/// <c>/metrics</c> and <c>/v1</c> operations, contract Problem responses and bounded request bodies.
/// When the optional <c>storage</c> section is configured (OCR-07C) the existing durable job store/worker
/// API is wired for <c>POST /v1/jobs</c> and <c>GET /v1/jobs/{jobId}</c>; when an explicit validated
/// <c>inputStagingDir</c> is also configured, OCR-18 adds the internal authenticated raw input upload
/// <c>PUT /v1/jobs/{jobId}/input</c> backed by protected temporary staging and wires the same staging into
/// the worker input claim gate/deletion hooks. No hosted worker, pipeline, reading store, provider, model or
/// financial logic exists in this card.
/// When storage is configured, OCR-14A also registers the hosted daily retention scheduler that calls the
/// existing <see cref="RetentionCleanupJob.RunAsync"/> on <see cref="RetentionSchedule.NextDailyRunUtc"/>
/// with explicit configured actor/batch/retries (fixed 30-day derived-only policy unchanged).
/// </summary>
public static class OcrHostApp
{
    private const string ServiceUnavailableDetail = "Job processing is not available.";

    /// <summary>
    /// Builds the standalone Host application. The optional <paramref name="timeProvider"/> is a DI seam for a
    /// test harness only; production callers (<c>Program</c>) omit it and always use <see cref="TimeProvider.System"/>.
    /// </summary>
    public static WebApplication Build(OcrHostSettings settings, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var clock = timeProvider ?? TimeProvider.System;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            EnvironmentName = "Production",
        });

        // No framework or request logging: raw headers, bodies, paths and credentials are never logged.
        builder.Logging.ClearProviders();

        builder.WebHost.UseUrls(FormatUrl(settings.BindAddress, settings.Port));
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            // Backstop only; the app-level limit below enforces the exact configured byte cap.
            options.Limits.MaxRequestBodySize = (long)settings.MaxRequestBodyBytes + 64 * 1024;
        });

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(settings.ServiceKeys);
        builder.Services.AddSingleton(new ServiceKeyAuthenticator(settings.ServiceKeys));
        builder.Services.AddSingleton(new MetricsRegistry());
        builder.Services.AddSingleton(clock);
        // OCR-18 input staging runtime (disabled when inputStagingDir is absent) and OCR-07C metadata-only
        // job API wiring; the same staging instance is attached to the existing worker for its claim gate/deletion hooks.
        var inputRuntime = InputApiWiring.Create(settings);
        var jobRuntime = JobApiWiring.Create(settings);
        if (inputRuntime.Staging is not null)
        {
            jobRuntime.Worker?.AttachInputStaging(inputRuntime.Staging);
        }

        builder.Services.AddSingleton(inputRuntime);
        builder.Services.AddSingleton(jobRuntime);

        // OCR-14A retention hosting: registered only when storage is configured; explicit actor/batch/retries are
        // required by the settings parser (no hidden defaults), and storage without retention fails closed.
        if (settings.Storage is not null)
        {
            if (settings.Retention is null)
            {
                throw new InvalidOperationException("Retention configuration is required when storage is configured.");
            }

            var storage = settings.Storage;
            var retentionOptions = settings.Retention;
            Func<DbConnection> connectionFactory = () => OcrStoreConnection.Create(storage.Store, pooling: true);
            var retentionHosting = new RetentionHosting(connectionFactory, retentionOptions, clock);
            builder.Services.AddSingleton(retentionHosting);
            builder.Services.AddSingleton<IHostedService>(new RetentionHostedService(retentionHosting));
        }

        var readinessProbes = new List<IReadinessProbe>
        {
            new ServiceKeyReadinessProbe(settings.ServiceKeys),
        };
        if (settings.Storage is not null)
        {
            // OCR-06B approved wiring: when the storage section is configured, /health/ready also requires the
            // OCR store (fresh connection + migrated ocr schema); any store outage fails closed with 503 not-ready.
            readinessProbes.Add(new StoreReadinessProbeAdapter(new OcrStoreReadinessProbe(settings.Storage)));
        }

        builder.Services.AddSingleton<IReadinessProbe[]>(readinessProbes.ToArray());

        var app = builder.Build();

        app.UseMiddleware<ExceptionProblemMiddleware>();
        app.UseRouting();
        app.UseMiddleware<MetricsMiddleware>();
        app.UseMiddleware<ServiceAuthMiddleware>();
        app.UseMiddleware<RequestSizeLimitMiddleware>();

        app.MapGet("/health/live", HealthLiveAsync)
            .WithMetadata(new RouteLabelMetadata("/health/live"));
        app.MapGet("/health/ready", HealthReadyAsync)
            .WithMetadata(new RouteLabelMetadata("/health/ready"));
        app.MapGet("/metrics", MetricsAsync)
            .WithMetadata(new RouteLabelMetadata("/metrics"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapPost("/v1/jobs", CreateJobAsync)
            .WithMetadata(new RouteLabelMetadata("/v1/jobs"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapGet("/v1/jobs/{jobId}", GetJobAsync)
            .WithMetadata(new RouteLabelMetadata("/v1/jobs/{jobId}"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapPut("/v1/jobs/{jobId}/input", InputApiWiring.HandlePutInputAsync)
            .WithMetadata(new RouteLabelMetadata("/v1/jobs/{jobId}/input"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapGet("/v1/readings/{readingId}", GetReadingAsync)
            .WithMetadata(new RouteLabelMetadata("/v1/readings/{readingId}"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapGet("/v1/readings", ListReadingsAsync)
            .WithMetadata(new RouteLabelMetadata("/v1/readings"))
            .WithMetadata(ServiceAuthMetadata.Instance);
        app.MapFallback(FallbackAsync);

        return app;
    }

    private static Task HealthLiveAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    private static Task HealthReadyAsync(HttpContext context, IReadinessProbe[] probes, MetricsRegistry metrics)
    {
        var ready = EvaluateReadiness(probes);
        metrics.SetReady(ready);
        if (ready)
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }

        return ProblemResponse.WriteAsync(
            context,
            503,
            "not-ready",
            "Service not ready",
            "Required service dependencies are not ready.",
            ProblemResponse.InstanceFor(context));
    }

    private static Task MetricsAsync(HttpContext context, IReadinessProbe[] probes, MetricsRegistry metrics)
    {
        metrics.SetReady(EvaluateReadiness(probes));
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
        return context.Response.WriteAsync(metrics.Render(), Encoding.UTF8, context.RequestAborted);
    }

    private static async Task CreateJobAsync(HttpContext context, OcrHostSettings settings, MetricsRegistry metrics, JobApiRuntime jobs)
    {
        if (!IsJsonContentType(context.Request.ContentType))
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/", "content-type", "Expected an application/json request body."),
            });
            return;
        }

        var read = await RequestBodyReader.ReadBoundedAsync(context, settings.MaxRequestBodyBytes);
        if (read.TooLarge)
        {
            metrics.RecordRejection("payload_too_large");
            await WritePayloadTooLargeAsync(context);
            return;
        }

        if (read.Malformed)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/", "json", "Request body could not be read."),
            });
            return;
        }

        var issues = ContractValidation.ValidateCreateJobRequest(context.Request.Headers, read.Body);
        if (issues.Count > 0)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, issues);
            return;
        }

        if (!jobs.IsConfigured)
        {
            // Storage not configured: OCR-06A behaviour preserved. No job id or state is fabricated here;
            // the caller keeps the original in review.
            await ProblemResponse.WriteServiceUnavailableAsync(context, ServiceUnavailableDetail);
            return;
        }

        if (!JobApiWiring.TryBuildEnqueueRequest(context.Request.Headers, read.Body, out var request) || request is null)
        {
            metrics.RecordRejection("validation_failed");
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/", "json", "Request body could not be read."),
            });
            return;
        }

        WorkerEnqueueResult result;
        try
        {
            // Existing bounded-queue admission (OCR-07B): resolves existing keys (duplicate/conflict) and
            // rejects a new key with Backpressure at the configured limits.maxQueueDepth without writing.
            result = await jobs.Worker!.EnqueueWithBackpressureAsync(request, context.RequestAborted);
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
            // Store outage/unavailable schema: fail closed, never fabricate a job id or state.
            await ProblemResponse.WriteServiceUnavailableAsync(context, "Job storage is not available.");
            return;
        }

        switch (result.Status)
        {
            case WorkerEnqueueStatus.Created:
                await JobApiWiring.WriteCreateJobResponseAsync(context, StatusCodes.Status202Accepted, result.Job);
                break;

            case WorkerEnqueueStatus.Duplicate:
                await JobApiWiring.WriteCreateJobResponseAsync(context, StatusCodes.Status200OK, result.Job);
                break;

            case WorkerEnqueueStatus.Conflict:
                await JobApiWiring.WriteIdempotencyConflictAsync(context);
                break;

            case WorkerEnqueueStatus.Backpressure:
                await JobApiWiring.WriteBackpressureAsync(context);
                break;

            default:
                throw new InvalidOperationException("Unsupported enqueue status.");
        }
    }

    private static async Task GetJobAsync(HttpContext context, JobApiRuntime jobs)
    {
        var jobId = context.Request.RouteValues["jobId"]?.ToString();
        if (!ContractValidation.IsValidJobId(jobId))
        {
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/jobId", "pattern", "Expected a job:<token> identifier."),
            });
            return;
        }

        if (jobs.Store is null)
        {
            await ProblemResponse.WriteServiceUnavailableAsync(context, "Job storage is not available.");
            return;
        }

        OcrJob? job;
        try
        {
            job = await jobs.Store.GetAsync(jobId!, context.RequestAborted);
        }
        catch (JobStoreValidationException ex)
        {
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

        await JobApiWiring.WriteJobResponseAsync(context, job);
    }

    private static async Task GetReadingAsync(HttpContext context)
    {
        var readingId = context.Request.RouteValues["readingId"]?.ToString();
        if (!ContractValidation.IsValidReadingId(readingId))
        {
            await ProblemResponse.WriteValidationAsync(context, new[]
            {
                new ValidationIssue("/readingId", "pattern", "Expected an rr:<token>:v<version> identifier."),
            });
            return;
        }

        await ProblemResponse.WriteServiceUnavailableAsync(context, "Reading storage is not available.");
    }

    private static async Task ListReadingsAsync(HttpContext context)
    {
        var issues = new List<ValidationIssue>();

        var attachmentValues = context.Request.Query["attachmentId"];
        if (attachmentValues.Count == 0)
        {
            issues.Add(new ValidationIssue("/attachmentId", "required", "Query parameter is required."));
        }
        else if (attachmentValues.Count != 1 || !ContractValidation.TryParsePositiveInteger(attachmentValues[0], out _))
        {
            issues.Add(new ValidationIssue("/attachmentId", "pattern", "Expected a positive integer attachmentId."));
        }

        var digestValues = context.Request.Query["originalDigest"];
        if (digestValues.Count == 0)
        {
            issues.Add(new ValidationIssue("/originalDigest", "required", "Query parameter is required."));
        }
        else if (digestValues.Count != 1 || !ContractValidation.IsValidDigest(digestValues[0]))
        {
            issues.Add(new ValidationIssue("/originalDigest", "pattern", "Expected a sha256:<64 lowercase hex> digest."));
        }

        if (issues.Count > 0)
        {
            await ProblemResponse.WriteValidationAsync(context, issues);
            return;
        }

        await ProblemResponse.WriteServiceUnavailableAsync(context, "Reading storage is not available.");
    }

    private static Task FallbackAsync(HttpContext context) =>
        ProblemResponse.WriteAsync(
            context,
            404,
            "not-found",
            "Resource not found",
            "The requested resource does not exist.");

    private static async Task WritePayloadTooLargeAsync(HttpContext context) =>
        await ProblemResponse.WriteAsync(
            context,
            413,
            "payload-too-large",
            "Request payload too large",
            "Request exceeds the configured byte limit.",
            ProblemResponse.InstanceFor(context));

    private static bool EvaluateReadiness(IReadinessProbe[] probes)
    {
        foreach (var probe in probes)
        {
            try
            {
                if (!probe.IsReady())
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType) || !MediaTypeHeaderValue.TryParse(contentType, out var parsed))
        {
            return false;
        }

        return string.Equals(parsed.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adapts the Storage readiness probe to the Host readiness contract (fail closed on any exception).</summary>
    private sealed class StoreReadinessProbeAdapter : IReadinessProbe
    {
        private readonly OcrStoreReadinessProbe _probe;

        public StoreReadinessProbeAdapter(OcrStoreReadinessProbe probe)
        {
            _probe = probe;
        }

        public bool IsReady()
        {
            try
            {
                return _probe.IsReady();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private static string FormatUrl(IPAddress address, int port)
    {
        var host = address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{address.ToString()}]"
            : address.ToString();
        return string.Create(CultureInfo.InvariantCulture, $"http://{host}:{port}");
    }
}

/// <summary>Host adapter for the host-agnostic OCR-14A daily retention scheduler.</summary>
internal sealed class RetentionHostedService : BackgroundService
{
    private readonly RetentionHosting _hosting;

    public RetentionHostedService(RetentionHosting hosting)
    {
        _hosting = hosting;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => _hosting.RunAsync(stoppingToken);
}