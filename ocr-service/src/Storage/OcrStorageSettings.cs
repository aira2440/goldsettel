using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace GoldSettle.Ocr.Storage;

/// <summary>Store connection settings (connection string is secret material and is never echoed or logged).</summary>
public sealed class OcrStoreSettings
{
    public string ConnectionString { get; }
    public int ConnectTimeoutSeconds { get; }
    public int CommandTimeoutSeconds { get; }

    internal OcrStoreSettings(string connectionString, int connectTimeoutSeconds, int commandTimeoutSeconds)
    {
        ConnectionString = connectionString;
        ConnectTimeoutSeconds = connectTimeoutSeconds;
        CommandTimeoutSeconds = commandTimeoutSeconds;
    }

    /// <summary>Never returns the connection string or any part of it.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"OcrStoreSettings(connectTimeoutSeconds={ConnectTimeoutSeconds}, commandTimeoutSeconds={CommandTimeoutSeconds}, connectionString=<redacted>)");
}

/// <summary>
/// Bounded service limits (queue, job timeout, page/byte caps). Every limit is configured explicitly in the
/// storage settings file; there are no hidden policy defaults (fail closed when a value is missing or out of range).
/// </summary>
public sealed class OcrLimits
{
    public const int QueueDepthMin = 1;
    public const int QueueDepthMax = 1_000_000;
    public const int JobTimeoutSecondsMin = 1;
    public const int JobTimeoutSecondsMax = 600;
    public const int PagesMin = 1;
    public const int PagesMax = 64;
    public const int ImageDimensionPxMin = 64;
    public const int ImageDimensionPxMax = 16_384;
    public const int BytesMin = 1;
    public const int BytesMax = 268_435_456;

    public int MaxQueueDepth { get; }
    public int JobTimeoutSeconds { get; }
    public int MaxPages { get; }
    public int MaxImageDimensionPx { get; }
    public int MaxInputBytes { get; }
    public int MaxArtifactBytes { get; }

    internal OcrLimits(int maxQueueDepth, int jobTimeoutSeconds, int maxPages, int maxImageDimensionPx, int maxInputBytes, int maxArtifactBytes)
    {
        MaxQueueDepth = maxQueueDepth;
        JobTimeoutSeconds = jobTimeoutSeconds;
        MaxPages = maxPages;
        MaxImageDimensionPx = maxImageDimensionPx;
        MaxInputBytes = maxInputBytes;
        MaxArtifactBytes = maxArtifactBytes;
    }

    public TimeSpan JobTimeout => TimeSpan.FromSeconds(JobTimeoutSeconds);

    /// <summary>True when another job may be queued; at or above the configured depth the service applies backpressure.</summary>
    public bool CanAcceptQueueDepth(long currentQueueDepth) =>
        currentQueueDepth >= 0 && currentQueueDepth < MaxQueueDepth;

    /// <summary>Deterministic input cap evaluation; returns <see cref="LimitViolation.None"/> when all caps hold.</summary>
    public LimitViolation CheckInputCaps(long byteLength, int pages, int widthPx, int heightPx)
    {
        if (byteLength < 0 || byteLength > MaxInputBytes)
        {
            return LimitViolation.InputBytesExceeded;
        }

        if (pages < 1 || pages > MaxPages)
        {
            return LimitViolation.PagesExceeded;
        }

        if (widthPx < 1 || heightPx < 1 || widthPx > MaxImageDimensionPx || heightPx > MaxImageDimensionPx)
        {
            return LimitViolation.ImageDimensionsExceeded;
        }

        return LimitViolation.None;
    }

    /// <summary>True when a single derived artifact fits the configured artifact byte cap.</summary>
    public bool FitsArtifactCap(long byteLength) => byteLength >= 0 && byteLength <= MaxArtifactBytes;

    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"OcrLimits(maxQueueDepth={MaxQueueDepth}, jobTimeoutSeconds={JobTimeoutSeconds}, maxPages={MaxPages}, maxImageDimensionPx={MaxImageDimensionPx}, maxInputBytes={MaxInputBytes}, maxArtifactBytes={MaxArtifactBytes})");
}

public enum LimitViolation
{
    None,
    InputBytesExceeded,
    PagesExceeded,
    ImageDimensionsExceeded,
}

/// <summary>
/// Storage-side OCR service settings loaded only from an explicit JSON settings file (or JSON text):
/// <code>
/// {
///   "store":  { "connectionString": "...", "connectTimeoutSeconds": 3, "commandTimeoutSeconds": 5 },
///   "limits": { "maxQueueDepth": 500, "jobTimeoutSeconds": 20, "maxPages": 8,
///               "maxImageDimensionPx": 2400, "maxInputBytes": 1048576, "maxArtifactBytes": 16777216 }
/// }
/// </code>
/// The file is parsed strictly: unknown/duplicate properties, wrong types and out-of-range values fail closed
/// with structural field-path errors only; configured values (including the connection string) are never echoed.
/// The storage settings file is separate from the Host settings file (OCR-06A owns the Host settings parser).
/// </summary>
public sealed class OcrStorageSettings
{
    public const int MaxSettingsFileBytes = 64 * 1024;
    public const int MinConnectTimeoutSeconds = 1;
    public const int MaxConnectTimeoutSeconds = 30;
    public const int MinCommandTimeoutSeconds = 1;
    public const int MaxCommandTimeoutSeconds = 120;

    private static readonly string[] AllowedTopLevelProperties = { "store", "limits" };
    private static readonly string[] AllowedStoreProperties = { "connectionString", "connectTimeoutSeconds", "commandTimeoutSeconds" };
    private static readonly string[] AllowedLimitProperties =
    {
        "maxQueueDepth", "jobTimeoutSeconds", "maxPages", "maxImageDimensionPx", "maxInputBytes", "maxArtifactBytes",
    };

    public OcrStoreSettings Store { get; }
    public OcrLimits Limits { get; }

    private OcrStorageSettings(OcrStoreSettings store, OcrLimits limits)
    {
        Store = store;
        Limits = limits;
    }

    /// <summary>Loads and validates a settings file. Missing/unreadable/malformed/invalid files fail closed.</summary>
    public static bool TryLoadFile(string configPath, out OcrStorageSettings? settings, out IReadOnlyList<string> errors)
    {
        settings = null;
        string text;
        try
        {
            var info = new FileInfo(configPath);
            if (!info.Exists)
            {
                errors = new[] { "storage-config: settings file not found" };
                return false;
            }

            if (info.Length > MaxSettingsFileBytes)
            {
                errors = new[] { "storage-config: settings file exceeds the allowed size" };
                return false;
            }

            text = File.ReadAllText(configPath);
        }
        catch (Exception)
        {
            errors = new[] { "storage-config: settings file cannot be read" };
            return false;
        }

        return TryParseJson(text, out settings, out errors);
    }

    /// <summary>Parses and validates settings JSON text. Errors are structural paths only, never values.</summary>
    public static bool TryParseJson(string json, out OcrStorageSettings? settings, out IReadOnlyList<string> errors)
    {
        settings = null;
        var issues = new List<string>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            errors = new[] { "storage-config: invalid JSON" };
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors = new[] { "storage-config: expected a JSON object" };
                return false;
            }

            JsonElement? storeElement = null;
            JsonElement? limitsElement = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    issues.Add("storage-config: duplicate property");
                    continue;
                }

                if (!AllowedTopLevelProperties.Contains(property.Name, StringComparer.Ordinal))
                {
                    issues.Add("storage-config: unknown property");
                    continue;
                }

                switch (property.Name)
                {
                    case "store":
                        storeElement = property.Value;
                        break;
                    case "limits":
                        limitsElement = property.Value;
                        break;
                }
            }

            var store = ParseStore(storeElement, issues);
            var limits = ParseLimits(limitsElement, issues);

            if (issues.Count > 0 || store is null || limits is null)
            {
                errors = issues;
                return false;
            }

            settings = new OcrStorageSettings(store, limits);
            errors = Array.Empty<string>();
            return true;
        }
    }

    private static OcrStoreSettings? ParseStore(JsonElement? element, List<string> issues)
    {
        if (element is null)
        {
            issues.Add("storage-config.store: required object");
            return null;
        }

        if (element.Value.ValueKind != JsonValueKind.Object)
        {
            issues.Add("storage-config.store: expected an object");
            return null;
        }

        string? connectionString = null;
        long? connectTimeout = null;
        long? commandTimeout = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in element.Value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                issues.Add("storage-config.store: duplicate property");
                continue;
            }

            if (!AllowedStoreProperties.Contains(property.Name, StringComparer.Ordinal))
            {
                issues.Add("storage-config.store: unknown property");
                continue;
            }

            switch (property.Name)
            {
                case "connectionString":
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        var value = property.Value.GetString();
                        if (string.IsNullOrWhiteSpace(value) || !IsParsableConnectionString(value))
                        {
                            issues.Add("storage-config.store.connectionString: invalid connection string");
                        }
                        else
                        {
                            connectionString = value;
                        }
                    }
                    else
                    {
                        issues.Add("storage-config.store.connectionString: expected a string");
                    }

                    break;

                case "connectTimeoutSeconds":
                    connectTimeout = ParseBoundedInteger(
                        property.Value,
                        "storage-config.store.connectTimeoutSeconds",
                        MinConnectTimeoutSeconds,
                        MaxConnectTimeoutSeconds,
                        issues);
                    break;

                case "commandTimeoutSeconds":
                    commandTimeout = ParseBoundedInteger(
                        property.Value,
                        "storage-config.store.commandTimeoutSeconds",
                        MinCommandTimeoutSeconds,
                        MaxCommandTimeoutSeconds,
                        issues);
                    break;
            }
        }

        if (connectionString is null && !seen.Contains("connectionString"))
        {
            issues.Add("storage-config.store.connectionString: required string");
        }

        if (connectTimeout is null && !seen.Contains("connectTimeoutSeconds"))
        {
            issues.Add("storage-config.store.connectTimeoutSeconds: required integer");
        }

        if (commandTimeout is null && !seen.Contains("commandTimeoutSeconds"))
        {
            issues.Add("storage-config.store.commandTimeoutSeconds: required integer");
        }

        if (connectionString is null || connectTimeout is null || commandTimeout is null)
        {
            return null;
        }

        return new OcrStoreSettings(connectionString, (int)connectTimeout.Value, (int)commandTimeout.Value);
    }

    private static OcrLimits? ParseLimits(JsonElement? element, List<string> issues)
    {
        if (element is null)
        {
            issues.Add("storage-config.limits: required object");
            return null;
        }

        if (element.Value.ValueKind != JsonValueKind.Object)
        {
            issues.Add("storage-config.limits: expected an object");
            return null;
        }

        long? maxQueueDepth = null;
        long? jobTimeoutSeconds = null;
        long? maxPages = null;
        long? maxImageDimensionPx = null;
        long? maxInputBytes = null;
        long? maxArtifactBytes = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in element.Value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                issues.Add("storage-config.limits: duplicate property");
                continue;
            }

            if (!AllowedLimitProperties.Contains(property.Name, StringComparer.Ordinal))
            {
                issues.Add("storage-config.limits: unknown property");
                continue;
            }

            switch (property.Name)
            {
                case "maxQueueDepth":
                    maxQueueDepth = ParseBoundedInteger(property.Value, "storage-config.limits.maxQueueDepth", OcrLimits.QueueDepthMin, OcrLimits.QueueDepthMax, issues);
                    break;
                case "jobTimeoutSeconds":
                    jobTimeoutSeconds = ParseBoundedInteger(property.Value, "storage-config.limits.jobTimeoutSeconds", OcrLimits.JobTimeoutSecondsMin, OcrLimits.JobTimeoutSecondsMax, issues);
                    break;
                case "maxPages":
                    maxPages = ParseBoundedInteger(property.Value, "storage-config.limits.maxPages", OcrLimits.PagesMin, OcrLimits.PagesMax, issues);
                    break;
                case "maxImageDimensionPx":
                    maxImageDimensionPx = ParseBoundedInteger(property.Value, "storage-config.limits.maxImageDimensionPx", OcrLimits.ImageDimensionPxMin, OcrLimits.ImageDimensionPxMax, issues);
                    break;
                case "maxInputBytes":
                    maxInputBytes = ParseBoundedInteger(property.Value, "storage-config.limits.maxInputBytes", OcrLimits.BytesMin, OcrLimits.BytesMax, issues);
                    break;
                case "maxArtifactBytes":
                    maxArtifactBytes = ParseBoundedInteger(property.Value, "storage-config.limits.maxArtifactBytes", OcrLimits.BytesMin, OcrLimits.BytesMax, issues);
                    break;
            }
        }

        foreach (var required in AllowedLimitProperties)
        {
            if (!seen.Contains(required))
            {
                issues.Add($"storage-config.limits.{required}: required integer");
            }
        }

        if (maxQueueDepth is null || jobTimeoutSeconds is null || maxPages is null || maxImageDimensionPx is null || maxInputBytes is null || maxArtifactBytes is null)
        {
            return null;
        }

        return new OcrLimits(
            (int)maxQueueDepth.Value,
            (int)jobTimeoutSeconds.Value,
            (int)maxPages.Value,
            (int)maxImageDimensionPx.Value,
            (int)maxInputBytes.Value,
            (int)maxArtifactBytes.Value);
    }

    private static long? ParseBoundedInteger(JsonElement element, string path, int min, int max, List<string> issues)
    {
        if (!TryGetJsonInteger(element, out var value) || value < min || value > max)
        {
            issues.Add($"{path}: expected an integer in {min}..{max}");
            return null;
        }

        return value;
    }

    private static bool IsParsableConnectionString(string value)
    {
        try
        {
            _ = new NpgsqlConnectionStringBuilder(value);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Strict JSON integer: number token with optional leading '-', no leading zeros, no fraction/exponent.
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

        return long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }
}
