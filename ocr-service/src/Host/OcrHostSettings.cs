using System.Net;
using System.Text.Json;
using GoldSettle.Ocr.Auth;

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
        "bindAddress", "port", "maxRequestBodyBytes", "serviceKeys",
    };

    public IPAddress BindAddress { get; }
    public int Port { get; }
    public int MaxRequestBodyBytes { get; }
    public ServiceKeySet ServiceKeys { get; }

    private OcrHostSettings(IPAddress bindAddress, int port, int maxRequestBodyBytes, ServiceKeySet serviceKeys)
    {
        BindAddress = bindAddress;
        Port = port;
        MaxRequestBodyBytes = maxRequestBodyBytes;
        ServiceKeys = serviceKeys;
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

            settings = new OcrHostSettings(bindAddress, port, maxRequestBodyBytes, serviceKeys);
            errors = Array.Empty<string>();
            return true;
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

        return long.TryParse(raw, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}