using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// Validation of frozen contract v1 inputs performed by the host. Validation issues carry
/// static pointers, codes and details only; raw request values are never echoed.
/// </summary>
public static partial class ContractValidation
{
    private const int IdempotencyKeyMinLength = 1;
    private const int IdempotencyKeyMaxLength = 200;

    private static readonly HashSet<string> AllowedCreateJobProperties = new(StringComparer.Ordinal)
    {
        "idempotencyKey", "attachmentId", "originalDigest", "sourceRevision", "mime",
        "byteLength", "associationId", "configVersion", "callbackUrl",
    };

    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.Ordinal)
    {
        "image/jpeg", "image/png", "image/webp", "application/pdf",
    };

    [GeneratedRegex("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    [GeneratedRegex("^job:[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex JobIdPattern();

    [GeneratedRegex("^rr:[A-Za-z0-9][A-Za-z0-9._-]*:v[1-9][0-9]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ReadingIdPattern();

    public static bool IsValidDigest(string? value) => value is not null && DigestPattern().IsMatch(value);

    public static bool IsValidJobId(string? value) => value is not null && JobIdPattern().IsMatch(value);

    public static bool IsValidReadingId(string? value) => value is not null && ReadingIdPattern().IsMatch(value);

    public static bool TryParsePositiveInteger(string? value, out long parsed)
    {
        parsed = 0;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parsed)
               && parsed >= 1;
    }

    /// <summary>Validates <c>POST /v1/jobs</c> headers and body per the frozen contract.</summary>
    public static List<ValidationIssue> ValidateCreateJobRequest(IHeaderDictionary headers, byte[] body)
    {
        var issues = new List<ValidationIssue>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
        }
        catch (JsonException)
        {
            issues.Add(new ValidationIssue("/", "json", "Request body is not valid JSON."));
            return Sort(issues);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new ValidationIssue("/", "type", "Expected a JSON object request body."));
                return Sort(issues);
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var present = new HashSet<string>(StringComparer.Ordinal);
            var unknownPropertyReported = false;
            string? bodyKey = null;
            var bodyKeyPresent = false;
            var bodyKeyValid = false;

            foreach (var property in root.EnumerateObject())
            {
                var name = property.Name;
                var value = property.Value;

                if (name == "readerVersion")
                {
                    issues.Add(new ValidationIssue(
                        "/readerVersion",
                        "additionalProperties",
                        "readerVersion is server-resolved and is not accepted in a create-job request."));
                    continue;
                }

                if (!AllowedCreateJobProperties.Contains(name))
                {
                    if (!unknownPropertyReported)
                    {
                        unknownPropertyReported = true;
                        issues.Add(new ValidationIssue(
                            "/",
                            "additionalProperties",
                            "Unknown request property is not allowed."));
                    }

                    continue;
                }

                if (!seen.Add(name))
                {
                    issues.Add(new ValidationIssue($"/{name}", "duplicate", "Duplicate property is not allowed."));
                    continue;
                }

                present.Add(name);

                switch (name)
                {
                    case "idempotencyKey":
                        bodyKeyPresent = true;
                        if (value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(new ValidationIssue("/idempotencyKey", "type", "Expected a string."));
                        }
                        else
                        {
                            var key = value.GetString() ?? string.Empty;
                            if (key.Length < IdempotencyKeyMinLength || key.Length > IdempotencyKeyMaxLength)
                            {
                                issues.Add(new ValidationIssue(
                                    "/idempotencyKey",
                                    key.Length < IdempotencyKeyMinLength ? "minLength" : "maxLength",
                                    "Idempotency key length is outside the allowed range."));
                            }
                            else
                            {
                                bodyKey = key;
                                bodyKeyValid = true;
                            }
                        }

                        break;

                    case "attachmentId":
                        if (!TryGetJsonInteger(value, out var attachmentId))
                        {
                            issues.Add(new ValidationIssue("/attachmentId", "type", "Expected an integer."));
                        }
                        else if (attachmentId < 1)
                        {
                            issues.Add(new ValidationIssue("/attachmentId", "minimum", "Value must be at least 1."));
                        }

                        break;

                    case "originalDigest":
                        if (value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(new ValidationIssue("/originalDigest", "type", "Expected a string."));
                        }
                        else if (!IsValidDigest(value.GetString()))
                        {
                            issues.Add(new ValidationIssue(
                                "/originalDigest",
                                "pattern",
                                "Expected a sha256:<64 lowercase hex> digest."));
                        }

                        break;

                    case "sourceRevision":
                        if (!TryGetJsonInteger(value, out var sourceRevision))
                        {
                            issues.Add(new ValidationIssue("/sourceRevision", "type", "Expected an integer."));
                        }
                        else if (sourceRevision < 0)
                        {
                            issues.Add(new ValidationIssue("/sourceRevision", "minimum", "Value must be at least 0."));
                        }

                        break;

                    case "mime":
                        if (value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(new ValidationIssue("/mime", "type", "Expected a string."));
                        }
                        else if (!AllowedMimeTypes.Contains(value.GetString() ?? string.Empty))
                        {
                            issues.Add(new ValidationIssue("/mime", "enum", "Value is not a supported MIME type."));
                        }

                        break;

                    case "byteLength":
                        if (!TryGetJsonInteger(value, out var byteLength))
                        {
                            issues.Add(new ValidationIssue("/byteLength", "type", "Expected an integer."));
                        }
                        else if (byteLength < 1)
                        {
                            issues.Add(new ValidationIssue("/byteLength", "minimum", "Value must be at least 1."));
                        }

                        break;

                    case "associationId":
                        if (value.ValueKind == JsonValueKind.Null)
                        {
                            break;
                        }

                        if (value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(new ValidationIssue("/associationId", "type", "Expected a string or null."));
                        }
                        else if ((value.GetString() ?? string.Empty).Length < 1)
                        {
                            issues.Add(new ValidationIssue("/associationId", "minLength", "Value must not be empty."));
                        }

                        break;

                    case "configVersion":
                        if (value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(new ValidationIssue("/configVersion", "type", "Expected a string."));
                        }
                        else if ((value.GetString() ?? string.Empty).Length < 1)
                        {
                            issues.Add(new ValidationIssue("/configVersion", "minLength", "Value must not be empty."));
                        }

                        break;

                    case "callbackUrl":
                        if (value.ValueKind != JsonValueKind.Null)
                        {
                            issues.Add(new ValidationIssue(
                                "/callbackUrl",
                                "const",
                                "Reserved callbackUrl must be null in contract v1."));
                        }

                        break;
                }
            }

            foreach (var required in new[] { "attachmentId", "originalDigest", "sourceRevision", "mime", "byteLength", "configVersion" })
            {
                if (!present.Contains(required))
                {
                    issues.Add(new ValidationIssue($"/{required}", "required", "Field is required."));
                }
            }

            ValidateIdempotency(headers, bodyKeyPresent, bodyKeyValid, bodyKey, issues);
        }

        return Sort(issues);
    }

    private static void ValidateIdempotency(
        IHeaderDictionary headers,
        bool bodyKeyPresent,
        bool bodyKeyValid,
        string? bodyKey,
        List<ValidationIssue> issues)
    {
        StringValues headerValues = headers["Idempotency-Key"];
        var headerPresent = headerValues.Count > 0;
        var headerKeyValid = false;
        string? headerKey = null;

        if (headerPresent)
        {
            if (headerValues.Count > 1)
            {
                issues.Add(new ValidationIssue(
                    "/idempotencyKey",
                    "idempotency-key",
                    "Exactly one Idempotency-Key header is allowed."));
            }
            else
            {
                var raw = headerValues[0] ?? string.Empty;
                if (raw.Length < IdempotencyKeyMinLength || raw.Length > IdempotencyKeyMaxLength)
                {
                    issues.Add(new ValidationIssue(
                        "/idempotencyKey",
                        raw.Length < IdempotencyKeyMinLength ? "minLength" : "maxLength",
                        "Idempotency key length is outside the allowed range."));
                }
                else
                {
                    headerKey = raw;
                    headerKeyValid = true;
                }
            }
        }

        if (!headerPresent && !bodyKeyPresent)
        {
            issues.Add(new ValidationIssue(
                "/idempotencyKey",
                "idempotency-key",
                "Provide Idempotency-Key header or idempotencyKey body field."));
            return;
        }

        if (headerKeyValid && bodyKeyValid
            && !string.Equals(headerKey, bodyKey, StringComparison.Ordinal))
        {
            issues.Add(new ValidationIssue(
                "/idempotencyKey",
                "idempotency-key",
                "Idempotency-Key header and idempotencyKey body value must match."));
        }
    }

    private static bool TryGetJsonInteger(JsonElement element, out long value)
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

        if (raw.Length - start > 1 && raw[start] == '0')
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

        return long.TryParse(
            raw,
            System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture,
            out value);
    }

    private static List<ValidationIssue> Sort(List<ValidationIssue> issues)
    {
        var distinct = new List<ValidationIssue>();
        var keys = new HashSet<(string, string, string)>();
        foreach (var issue in issues)
        {
            if (keys.Add((issue.Pointer, issue.Code, issue.Detail ?? string.Empty)))
            {
                distinct.Add(issue);
            }
        }

        distinct.Sort(static (left, right) =>
        {
            var compare = string.CompareOrdinal(left.Pointer, right.Pointer);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.CompareOrdinal(left.Code, right.Code);
            return compare != 0 ? compare : string.CompareOrdinal(left.Detail, right.Detail);
        });

        return distinct;
    }
}