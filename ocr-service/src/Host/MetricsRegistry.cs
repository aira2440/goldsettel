using System.Globalization;
using System.Text;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// PII-free in-process metrics for the OCR service host. Labels are restricted to fixed,
/// sanitized values (HTTP method class, route template, status code, reason code); no raw
/// paths, query strings, headers, keys, receipts or request bodies are ever recorded.
/// </summary>
public sealed class MetricsRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Method, string Route, string Status), long> _requests = new();
    private readonly Dictionary<string, long> _authFailures = new(StringComparer.Ordinal)
    {
        ["missing"] = 0,
        ["invalid"] = 0,
        ["forbidden"] = 0,
    };
    private readonly Dictionary<string, long> _rejections = new(StringComparer.Ordinal)
    {
        ["payload_too_large"] = 0,
        ["validation_failed"] = 0,
    };
    private int _ready;

    public void RecordRequest(string method, string route, int status)
    {
        var key = (SanitizeMethod(method), SanitizeRoute(route), status.ToString(CultureInfo.InvariantCulture));
        lock (_gate)
        {
            _requests.TryGetValue(key, out var count);
            _requests[key] = count + 1;
        }
    }

    public void RecordAuthFailure(string reason)
    {
        if (!_authFailures.ContainsKey(reason))
        {
            return;
        }

        lock (_gate)
        {
            _authFailures[reason]++;
        }
    }

    public void RecordRejection(string reason)
    {
        if (!_rejections.ContainsKey(reason))
        {
            return;
        }

        lock (_gate)
        {
            _rejections[reason]++;
        }
    }

    public void SetReady(bool ready) => Volatile.Write(ref _ready, ready ? 1 : 0);

    public bool IsReady => Volatile.Read(ref _ready) == 1;

    public string Render()
    {
        var builder = new StringBuilder();

        builder.Append("# HELP goldsettle_ocr_http_requests_total PII-free HTTP request counter by sanitized method, route template and status code.\n");
        builder.Append("# TYPE goldsettle_ocr_http_requests_total counter\n");
        lock (_gate)
        {
            foreach (var entry in _requests.OrderBy(item => item.Key.Method, StringComparer.Ordinal)
                         .ThenBy(item => item.Key.Route, StringComparer.Ordinal)
                         .ThenBy(item => item.Key.Status, StringComparer.Ordinal))
            {
                builder.Append("goldsettle_ocr_http_requests_total{method=\"")
                    .Append(Escape(entry.Key.Method))
                    .Append("\",route=\"")
                    .Append(Escape(entry.Key.Route))
                    .Append("\",status=\"")
                    .Append(Escape(entry.Key.Status))
                    .Append("\"} ")
                    .Append(entry.Value.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        builder.Append("# HELP goldsettle_ocr_auth_failures_total Service authentication failures by reason.\n");
        builder.Append("# TYPE goldsettle_ocr_auth_failures_total counter\n");
        lock (_gate)
        {
            foreach (var entry in _authFailures.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                builder.Append("goldsettle_ocr_auth_failures_total{reason=\"")
                    .Append(Escape(entry.Key))
                    .Append("\"} ")
                    .Append(entry.Value.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        builder.Append("# HELP goldsettle_ocr_request_rejections_total Requests rejected before processing by reason.\n");
        builder.Append("# TYPE goldsettle_ocr_request_rejections_total counter\n");
        lock (_gate)
        {
            foreach (var entry in _rejections.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                builder.Append("goldsettle_ocr_request_rejections_total{reason=\"")
                    .Append(Escape(entry.Key))
                    .Append("\"} ")
                    .Append(entry.Value.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
            }
        }

        builder.Append("# HELP goldsettle_ocr_ready Current readiness state (1 ready, 0 not ready).\n");
        builder.Append("# TYPE goldsettle_ocr_ready gauge\n");
        builder.Append("goldsettle_ocr_ready ").Append(IsReady ? '1' : '0').Append('\n');

        return builder.ToString();
    }

    private static string SanitizeMethod(string? method)
    {
        if (string.IsNullOrEmpty(method))
        {
            return "other";
        }

        var upper = method.ToUpperInvariant();
        return upper is "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS" or "TRACE" or "CONNECT"
            ? upper
            : "other";
    }

    private static string SanitizeRoute(string? route)
    {
        if (string.IsNullOrEmpty(route) || route.Length > 64 || route[0] != '/')
        {
            return "unmatched";
        }

        foreach (var c in route)
        {
            var allowed = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
                          || c == '/' || c == '{' || c == '}' || c == '.' || c == '_' || c == '-';
            if (!allowed)
            {
                return "unmatched";
            }
        }

        return route;
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}