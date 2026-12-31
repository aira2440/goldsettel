using System.Net;
using System.Text.Json;
using GoldSettle.Ocr.Auth;
using GoldSettle.Ocr.Storage;

namespace GoldSettle.Ocr.Host;

/// <summary>
/// Host settings loaded exclusively from an explicit settings file (no raw keys, no environment secrets).
/// The <c>serviceKeys</c> entries store only SHA-256 hashes of the service keys.
/// </summary>
public sealed class OcrHostSettings
{
    public const int DefaultPort = 5192;
    public const int DefaultMaxRequestBodyBytes = 1_048_576;
    public const int MaxAllowedRequestBodyBytes = 16 * 1024 * 1024;
    public const int MaxSettingsFileBytes = 64 * 1024;

    private static readonly string[] AllowedTopLevelProperties =
    {
        "bindAddress", "port", "maxRequestBodyBytes", "serviceKeys", "storage",
    };

    private static readonly string[] AllowedStorageProperties =
    {
        "connectionString", "connectTimeoutSeconds", "commandTimeoutSeconds", "limits",
    };

    public IPAddress BindAddress { get; }
    public int Port { get; }
    public int MaxRequestBodyBytes { get; }
    public ServiceKeySet ServiceKeys { get; }

    /// <summary>
    /// Optional OCR store settings (OCR-06B): when the <c>storage</c> section is present and valid the store
    /// readiness probe participates in <c>/health/ready</c>; when absent the host keeps the OCR-06A behaviour.
    /// Connection string values are never echoed or logged.
    /// </summary>
    public OcrStorageSettings? Storage { get; }

    private OcrHostSettings(IPAddress bindAddress, int port, int maxRequestBodyBytes, ServiceKeySet serviceKeys, OcrStorageSettings? storage)
    {
        BindAddress = bindAddress;
        Port = port;
        MaxRequestBodyBytes = maxRequestBodyBytes;
        ServiceKeys = serviceKeys;
        Storage = storage;
    }

    /// <summary>
    /// Loads and validates a settings file. Errors describe structural field locations only and never echo
    /// configured values. A missing, unreadable, malformed or invalid file fails closed.
    /// </summary>
    public static bool TryLoad(string configPath, out OcrHostSettings? settings, out IReadOnlyList<string> errors)
    {
        settings = null;
        var issues = new List<string>();

        string text;
        try
        {
            var info = new FileInfo(configPath);
            if (!info.Exists)
            {
                errors = new[] { "config: settings file not found" };
                return false;
            }

            if (info.Length > MaxSettingsFileBytes)
            {
                errors = new[] { "config: settings file exceeds the allowed size" };
                return false;
            }

            text = File.ReadAllText(configPath);
        }
        catch (Exception)
        {
            errors = new[] { "config: settings file cannot be read" };
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            errors = new[] { "config: invalid JSON" };
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors = new[] { "config: expected a JSON object" };
                return false;
            }

            var bindAddress = IPAddress.Loopback;
            var port = DefaultPort;
            var maxRequestBodyBytes = DefaultMaxRequestBodyBytes;
            ServiceKeySet? serviceKeys = null;
            var serviceKeysPresent = false;
            OcrStorageSettings? storage = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    issues.Add("config: duplicate property");
                    continue;
                }

                if (!AllowedTopLevelProperties.Contains(property.Name, StringComparer.Ordinal))
                {
                    issues.Add("config: unknown property");
                    continue;
                }

                switch (property.Name)
                {
                    case "bindAddress":
                        if (property.Value.ValueKind == JsonValueKind.String
                            && IPAddress.TryParse(property.Value.GetString(), out var parsedAddress)
                            && parsedAddress.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork
                                or System.Net.Sockets.AddressFamily.InterNetworkV6)
                        {
                            bindAddress = parsedAddress;
                        }
                        else
                        {
                            issues.Add("config.bindAddress: expected an IPv4 or IPv6 address literal");
                        }

                        break;

                    case "port":
                        if (TryGetJsonInteger(property.Value, out var parsedPort)
                            && parsedPort is >= 0 and <= 65535)
                        {
                            port = (int)parsedPort;
                        }
                        else
                        {
                            issues.Add("config.port: expected an integer in 0..65535");
                        }

                        break;

                    case "maxRequestBodyBytes":
                        if (TryGetJsonInteger(property.Value, out var parsedLimit)
                            && parsedLimit is >= 1 and <= MaxAllowedRequestBodyBytes)
                        {
                            maxRequestBodyBytes = (int)parsedLimit;
                        }
                        else
                        {
                            issues.Add($"config.maxRequestBodyBytes: expected an integer in 1..{MaxAllowedRequestBodyBytes}");
                        }

                        break;

                    case "storage":
                        if (TryParseStorageSection(property.Value, out var parsedStorage, out var storageErrors)
                            && parsedStorage is not null)
                        {
                            storage = parsedStorage;
                        }
                        else
                        {
                            issues.AddRange(storageErrors);
                        }

                        break;

                    case "serviceKeys":
                        serviceKeysPresent = true;
                        if (ServiceKeySet.TryParse(property.Value, out var parsedKeys, out var keyErrors)
                            && parsedKeys is not null)
                        {
                            serviceKeys = parsedKeys;
                        }
                        else
                        {
                            foreach (var keyError in keyErrors)
                            {
                                issues.Add($"config.{keyError}");
                            }
                        }

                        break;
                }
            }

            if (!serviceKeysPresent)
            {
                issues.Add("config.serviceKeys: required array");
            }

            if (issues.Count > 0 || serviceKeys is null)
            {
                errors = issues;
                return false;
            }

            settings = new OcrHostSettings(bindAddress, port, maxRequestBodyBytes, serviceKeys, storage);
            errors = Array.Empty<string>();
            return true;
        }
    }

    /// <summary>
    /// Parses the optional Host <c>storage</c> section strictly (OCR-06B approved wiring): allowed keys are
    /// <c>connectionString</c>, <c>connectTimeoutSeconds</c>, <c>commandTimeoutSeconds</c> and <c>limits</c>;
    /// the values are validated by <see cref="OcrStorageSettings"/> (same fail-closed rules and structural-only
    /// error messages; configured values are never echoed).
    /// </summary>
    private static bool TryParseStorageSection(JsonElement element, out OcrStorageSettings? storage, out IReadOnlyList<string> errors)
    {
        storage = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors = new[] { "config.storage: expected an object" };
            return false;
        }

        var hostIssues = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var storeParts = new List<string>();
        string? limitsRaw = null;

        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                hostIssues.Add("config.storage: duplicate property");
                continue;
            }

            if (!AllowedStorageProperties.Contains(property.Name, StringComparer.Ordinal))
            {
                hostIssues.Add("config.storage: unknown property");
                continue;
            }

            if (property.Name == "limits")
            {
                limitsRaw = property.Value.GetRawText();
            }
            else
            {
                storeParts.Add($"\"{property.Name}\":{property.Value.GetRawText()}");
            }
        }

        if (hostIssues.Count > 0)
        {
            errors = hostIssues;
            return false;
        }

        var normalized = "{\"store\":{" + string.Join(",", storeParts) + "}" +
            (limitsRaw is null ? string.Empty : ",\"limits\":" + limitsRaw) + "}";
        if (!OcrStorageSettings.TryParseJson(normalized, out storage, out var storageErrors) || storage is null)
        {
            var mapped = new List<string>(storageErrors.Count);
            foreach (var error in storageErrors)
            {
                mapped.Add(MapStorageError(error));
            }

            errors = mapped;
            return false;
        }

        errors = Array.Empty<string>();
        return true;
    }

    private static string MapStorageError(string error)
    {
        const string StorePrefix = "storage-config.store.";
        const string LimitsPrefix = "storage-config.limits.";
        if (error.StartsWith(StorePrefix, StringComparison.Ordinal))
        {
            return "config.storage." + error[StorePrefix.Length..];
        }

        if (error.StartsWith(LimitsPrefix, StringComparison.Ordinal))
        {
            return "config.storage.limits." + error[LimitsPrefix.Length..];
        }

        if (error.StartsWith("storage-config.", StringComparison.Ordinal))
        {
            return "config.storage." + error["storage-config.".Length..];
        }

        if (error.StartsWith("storage-config:", StringComparison.Ordinal))
        {
            return "config.storage:" + error["storage-config:".Length..];
        }

        return "config.storage: " + error;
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

        return long.TryParse(raw, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}