using GoldSettle.Ocr.Auth;
using Microsoft.Extensions.Primitives;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// Outermost error boundary: maps unhandled failures to safe Problem Details responses without
/// leaking raw values or stack traces. Nothing from the request is logged.
/// </summary>
public sealed class ExceptionProblemMiddleware
{
    private readonly RequestDelegate _next;

    public ExceptionProblemMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, MetricsRegistry metrics)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Abort();
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413)
        {
            if (!context.Response.HasStarted)
            {
                metrics.RecordRejection("payload_too_large");
                await ProblemResponse.WriteAsync(
                    context,
                    413,
                    "payload-too-large",
                    "Request payload too large",
                    "Request exceeds the configured byte limit.");
            }
        }
        catch (BadHttpRequestException) when (!context.Response.HasStarted)
        {
            await ProblemResponse.WriteAsync(
                context,
                400,
                "validation-failed",
                "Request validation failed",
                "The request could not be processed.");
        }
        catch (Exception)
        {
            if (!context.Response.HasStarted)
            {
                await ProblemResponse.WriteAsync(
                    context,
                    500,
                    "internal",
                    "Internal server error",
                    "An internal error occurred.");
            }
            else
            {
                context.Abort();
            }
        }
    }
}

/// <summary>
/// Records PII-free request counters. The route label comes only from endpoint metadata
/// (a fixed template), never from the raw request path or query string.
/// </summary>
public sealed class MetricsMiddleware
{
    private readonly RequestDelegate _next;

    public MetricsMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, MetricsRegistry metrics)
    {
        try
        {
            await _next(context);
        }
        catch (BadHttpRequestException ex)
        {
            metrics.RecordRequest(context.Request.Method, RouteLabel(context), ex.StatusCode);
            throw;
        }
        catch (Exception)
        {
            metrics.RecordRequest(context.Request.Method, RouteLabel(context), 500);
            throw;
        }

        metrics.RecordRequest(context.Request.Method, RouteLabel(context), context.Response.StatusCode);
    }

    private static string RouteLabel(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<RouteLabelMetadata>()?.Route ?? "unmatched";
}

/// <summary>
/// Service-to-service Bearer authentication for <c>/metrics</c> and <c>/v1</c> operations.
/// Missing/invalid credential -> 401 unauthorized; valid credential without <c>goldsettle-engine</c>
/// scope -> 403 forbidden. Health probes stay unauthenticated.
/// </summary>
public sealed class ServiceAuthMiddleware
{
    private readonly RequestDelegate _next;

    public ServiceAuthMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, ServiceKeyAuthenticator authenticator, MetricsRegistry metrics)
    {
        if (!IsProtected(context))
        {
            await _next(context);
            return;
        }

        var headerValues = context.Request.Headers.Authorization;
        var values = new List<string>(headerValues.Count);
        for (var i = 0; i < headerValues.Count; i++)
        {
            values.Add(headerValues[i] ?? string.Empty);
        }

        var outcome = authenticator.Authenticate(values, out var principal);
        if (outcome == ServiceAuthOutcome.MissingCredential)
        {
            metrics.RecordAuthFailure("missing");
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await ProblemResponse.WriteAsync(
                context,
                401,
                "unauthorized",
                "Authentication required",
                "Missing or invalid service credential.",
                ProblemResponse.InstanceFor(context));
            return;
        }

        if (outcome == ServiceAuthOutcome.InvalidCredential)
        {
            metrics.RecordAuthFailure("invalid");
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await ProblemResponse.WriteAsync(
                context,
                401,
                "unauthorized",
                "Authentication required",
                "Missing or invalid service credential.",
                ProblemResponse.InstanceFor(context));
            return;
        }

        if (principal is null || !principal.HasScope(GoldSettle.Ocr.Auth.ServiceScopes.GoldSettleEngine))
        {
            metrics.RecordAuthFailure("forbidden");
            await ProblemResponse.WriteAsync(
                context,
                403,
                "forbidden",
                "Insufficient service scope",
                "The service credential is not scoped for this operation.",
                ProblemResponse.InstanceFor(context));
            return;
        }

        await _next(context);
    }

    private static bool IsProtected(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ServiceAuthMetadata>() is not null)
        {
            return true;
        }

        var path = context.Request.Path;
        if (path.Value is null)
        {
            return false;
        }

        if (string.Equals(path.Value, "/metrics", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return path.StartsWithSegments(new PathString("/v1"), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Rejects requests whose declared Content-Length exceeds the configured byte limit with a
/// contract 413 <c>payload-too-large</c> Problem response before any body is read.
/// </summary>
public sealed class RequestSizeLimitMiddleware
{
    private readonly RequestDelegate _next;

    public RequestSizeLimitMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, OcrHostSettings settings, MetricsRegistry metrics)
    {
        if (context.Request.ContentLength is long length && length > settings.MaxRequestBodyBytes)
        {
            metrics.RecordRejection("payload_too_large");
            await ProblemResponse.WriteAsync(
                context,
                413,
                "payload-too-large",
                "Request payload too large",
                "Request exceeds the configured byte limit.",
                ProblemResponse.InstanceFor(context));
            return;
        }

        await _next(context);
    }
}

/// <summary>Bounded request body reader used by endpoints that accept a JSON body.</summary>
public static class RequestBodyReader
{
    public sealed record Result(bool TooLarge, bool Malformed, byte[] Body);

    public static async Task<Result> ReadBoundedAsync(HttpContext context, int maxBytes)
    {
        if (context.Request.ContentLength is long length && length > maxBytes)
        {
            return new Result(true, false, Array.Empty<byte>());
        }

        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
            {
                if (stream.Length + read > maxBytes)
                {
                    return new Result(true, false, Array.Empty<byte>());
                }

                stream.Write(buffer, 0, read);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413)
        {
            return new Result(true, false, Array.Empty<byte>());
        }
        catch (BadHttpRequestException)
        {
            return new Result(false, true, Array.Empty<byte>());
        }

        return new Result(false, false, stream.ToArray());
    }
}