using System.Net;
using System.Text.Json;
using GoldSettle.Ocr.Auth;
using GoldSettle.Ocr.Jobs;
using GoldSettle.Ocr.Retention;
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
        "bindAddress", "port", "maxRequestBodyBytes", "serviceKeys", "storage", "retention", "inputStagingDir",
    };

    private static readonly string[] AllowedStorageProperties =
    {
        "connectionString", "connectTimeoutSeconds", "commandTimeoutSeconds", "limits",
    };

    private static readonly string[] AllowedRetentionProperties =
    {
        "actor", "batchSize", "maxRetriesPerBatch",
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

    /// <summary>
    /// Explicit retention cleanup settings (OCR-14A): required when <c>storage</c> is configured and forbidden
    /// without it. Actor, batch size and bounded retries have no hidden defaults; the fixed 30-day derived-only
    /// policy remains in <see cref="RetentionPolicy"/>.
    /// </summary>
    public RetentionCleanupOptions? Retention { get; }

    /// <summary>
    /// Optional explicit protected temporary input staging directory (OCR-18). When present, storage and
    /// retention must also be configured and the bind address must be loopback or private; the directory is
    /// validated (outside repository/database data/backups/artifacts, dedicated service-only content) and must
    /// not be exposed publicly. The configured value is never echoed in errors or logs.
    /// </summary>
    public string? InputStagingDirectory { get; }

    private OcrHostSettings(
        IPAddress bindAddress,
        int port,
        int maxRequestBodyBytes,
        ServiceKeySet serviceKeys,
        OcrStorageSettings? storage,
        RetentionCleanupOptions? retention,
        string? inputStagingDirectory)
    {
        BindAddress = bindAddress;
        Port = port;
        MaxRequestBodyBytes = maxRequestBodyBytes;
        ServiceKeys = serviceKeys;
        Storage = storage;
        Retention = retention;
        InputStagingDirectory = inputStagingDirectory;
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
            RetentionCleanupOptions? retention = null;
            var retentionPresent = false;
            string? inputStagingDirectory = null;
            var inputStagingPresent = false;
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

                    case "retention":
                        retentionPresent = true;
                        if (TryParseRetentionSection(property.Value, out var parsedRetention, out var retentionErrors)
                            && parsedRetention is not null)
                        {
                            retention = parsedRetention;
                        }
                        else
                        {
                            issues.AddRange(retentionErrors);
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

                    case "inputStagingDir":
                        inputStagingPresent = true;
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            issues.Add("config.inputStagingDir: expected an absolute directory path string");
                        }
                        else
                        {
                            inputStagingDirectory = property.Value.GetString();
                        }

                        break;
                }
            }

            if (!serviceKeysPresent)
            {
                issues.Add("config.serviceKeys: required array");
            }

            if (storage is not null && !retentionPresent)
            {
                issues.Add("config.retention: required when config.storage is configured");
            }

            if (storage is null && retentionPresent)
            {
                issues.Add("config.retention: requires config.storage");
            }

            if (inputStagingPresent)
            {
                if (storage is null)
                {
                    issues.Add("config.inputStagingDir: requires config.storage");
                }
                else if (string.IsNullOrWhiteSpace(inputStagingDirectory))
                {
                    issues.Add("config.inputStagingDir: expected a non-whitespace absolute directory path");
                }
                else if (!JobInputStaging.TryValidateRootDirectory(inputStagingDirectory, out _))
                {
                    issues.Add("config.inputStagingDir: must be an absolute directory outside any repository, database data, backup and OCR artifact directories, containing only staging files");
                }

                if (!IsPrivateOrLoopback(bindAddress))
                {
                    issues.Add("config.bindAddress: must be loopback or private when config.inputStagingDir is configured");
                }
            }

            if (issues.Count > 0 || serviceKeys is null)
            {
                errors = issues;
                return false;
            }

            settings = new OcrHostSettings(bindAddress, port, maxRequestBodyBytes, serviceKeys, storage, retention, inputStagingDirectory);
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

    /// <summary>
    /// Parses the required <c>retention</c> section strictly (OCR-14A): allowed keys are <c>actor</c>,
    /// <c>batchSize</c> and <c>maxRetriesPerBatch</c>; all three are required with no hidden defaults.
    /// Errors are structural field paths only and never echo configured values.
    /// </summary>
    private static bool TryParseRetentionSection(JsonElement element, out RetentionCleanupOptions? options, out IReadOnlyList<string> errors)
    {
        options = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors = new[] { "config.retention: expected an object" };
            return false;
        }

        var issues = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? actor = null;
        long? batchSize = null;
        long? maxRetriesPerBatch = null;
        var actorSeen = false;
        var batchSizeSeen = false;
        var maxRetriesSeen = false;

        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                issues.Add("config.retention: duplicate property");
                continue;
            }

            if (!AllowedRetentionProperties.Contains(property.Name, StringComparer.Ordinal))
            {
                issues.Add("config.retention: unknown property");
                continue;
            }

            switch (property.Name)
            {
                case "actor":
                    actorSeen = true;
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        issues.Add("config.retention.actor: expected a string");
                    }
                    else
                    {
                        actor = property.Value.GetString();
                    }

                    break;

                case "batchSize":
                    batchSizeSeen = true;
                    if (TryGetJsonInteger(property.Value, out var parsedBatchSize)
                        && parsedBatchSize >= RetentionCleanupOptions.MinBatchSize
                        && parsedBatchSize <= RetentionCleanupOptions.MaxBatchSize)
                    {
                        batchSize = parsedBatchSize;
                    }
                    else
                    {
                        issues.Add($"config.retention.batchSize: expected an integer in {RetentionCleanupOptions.MinBatchSize}..{RetentionCleanupOptions.MaxBatchSize}");
                    }

                    break;

                case "maxRetriesPerBatch":
                    maxRetriesSeen = true;
                    if (TryGetJsonInteger(property.Value, out var parsedRetries)
                        && parsedRetries >= RetentionCleanupOptions.MinRetriesPerBatch
                        && parsedRetries <= RetentionCleanupOptions.MaxRetriesPerBatchLimit)
                    {
                        maxRetriesPerBatch = parsedRetries;
                    }
                    else
                    {
                        issues.Add($"config.retention.maxRetriesPerBatch: expected an integer in {RetentionCleanupOptions.MinRetriesPerBatch}..{RetentionCleanupOptions.MaxRetriesPerBatchLimit}");
                    }

                    break;
            }
        }

        if (!actorSeen)
        {
            issues.Add("config.retention.actor: required");
        }
        else if (actor is not null)
        {
            if (string.IsNullOrWhiteSpace(actor) || actor.Length > RetentionCleanupOptions.MaxActorLength)
            {
                issues.Add($"config.retention.actor: required non-whitespace value of at most {RetentionCleanupOptions.MaxActorLength} characters");
            }
            else if (actor.Any(char.IsControl))
            {
                issues.Add("config.retention.actor: must not contain control characters");
            }
        }

        if (!batchSizeSeen)
        {
            issues.Add("config.retention.batchSize: required");
        }

        if (!maxRetriesSeen)
        {
            issues.Add("config.retention.maxRetriesPerBatch: required");
        }

        if (issues.Count > 0 || actor is null || batchSize is null || maxRetriesPerBatch is null)
        {
            errors = issues;
            return false;
        }

        try
        {
            options = new RetentionCleanupOptions(actor, (int)batchSize.Value, (int)maxRetriesPerBatch.Value);
        }
        catch (ArgumentException)
        {
            errors = new[] { "config.retention: invalid value" };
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

    /// <summary>Loopback or private RFC 1918 / IPv6 ULA / link-local bind only (never wildcard or public).</summary>
    private static bool IsPrivateOrLoopback(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var octets = address.GetAddressBytes();
            return octets.Length == 4
                && (octets[0] == 10
                    || (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31)
                    || (octets[0] == 192 && octets[1] == 168)
                    || (octets[0] == 169 && octets[1] == 254)
                    || octets[0] == 127);
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal)
            {
                return true;
            }

            var octets = address.GetAddressBytes();
            return octets.Length == 16 && (octets[0] & 0xFE) == 0xFC;
        }

        return false;
    }
}