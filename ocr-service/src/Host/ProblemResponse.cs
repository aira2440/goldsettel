using System.Text;
using System.Text.Json;

namespace GoldSettle.Ocr.Host;

public sealed record ValidationIssue(string Pointer, string Code, string? Detail);

/// <summary>
/// Writes RFC 9457 <c>application/problem+json</c> responses matching the frozen OpenAPI
/// <c>Problem</c> schema. Bodies never echo raw input values, credentials or PII.
/// </summary>
public static class ProblemResponse
{
    private const string TypeBase = "https://schemas.goldsettle.invalid/ocr/problems/";

    public static string InstanceFor(HttpContext context)
    {
        var label = context.GetEndpoint()?.Metadata.GetMetadata<RouteLabelMetadata>();
        return label is null ? string.Empty : label.Route;
    }

    public static async Task WriteAsync(
        HttpContext context,
        int status,
        string code,
        string title,
        string? detail = null,
        string? instance = null,
        IReadOnlyList<ValidationIssue>? errors = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json; charset=utf-8";

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", TypeBase + code);
            writer.WriteString("title", title);
            writer.WriteNumber("status", status);
            if (!string.IsNullOrEmpty(detail))
            {
                writer.WriteString("detail", detail);
            }

            if (!string.IsNullOrEmpty(instance))
            {
                writer.WriteString("instance", instance);
            }

            writer.WriteString("code", code);
            if (errors is { Count: > 0 })
            {
                writer.WriteStartArray("errors");
                foreach (var issue in errors)
                {
                    writer.WriteStartObject();
                    writer.WriteString("pointer", issue.Pointer);
                    writer.WriteString("code", issue.Code);
                    if (!string.IsNullOrEmpty(issue.Detail))
                    {
                        writer.WriteString("detail", issue.Detail);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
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

    public static Task WriteValidationAsync(HttpContext context, IReadOnlyList<ValidationIssue> errors) =>
        WriteAsync(
            context,
            400,
            "validation-failed",
            "Request validation failed",
            "One or more request fields are missing or invalid.",
            InstanceFor(context),
            errors);

    public static Task WriteServiceUnavailableAsync(HttpContext context, string detail) =>
        WriteAsync(
            context,
            503,
            "service-unavailable",
            "Service unavailable",
            detail,
            InstanceFor(context));
}