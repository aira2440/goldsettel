using System.Text.Json;

namespace GoldSettle.Ocr.Auth;

/// <summary>A configured service credential. Only the SHA-256 hash of the raw key is held.</summary>
public sealed class ServiceKeyEntry
{
    public string Id { get; }
    public IReadOnlyList<string> Scopes { get; }
    public bool Enabled { get; }
    internal byte[] HashBytes { get; }

    internal ServiceKeyEntry(string id, byte[] hashBytes, IReadOnlyList<string> scopes, bool enabled)
    {
        Id = id;
        HashBytes = hashBytes;
        Scopes = scopes;
        Enabled = enabled;
    }
}

/// <summary>Validated, hash-only set of configured service credentials.</summary>
public sealed class ServiceKeySet
{
    public const int MaxIdLength = 64;
    public const int MaxScopeLength = 64;

    private readonly ServiceKeyEntry[] _keys;

    private ServiceKeySet(ServiceKeyEntry[] keys)
    {
        _keys = keys;
    }

    public IReadOnlyList<ServiceKeyEntry> Keys => _keys;

    /// <summary>True when at least one enabled credential is configured; readiness fails closed otherwise.</summary>
    public bool HasEnabledKeys
    {
        get
        {
            foreach (var key in _keys)
            {
                if (key.Enabled)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Parses the <c>serviceKeys</c> array from host configuration. The array entries hold only
    /// <c>id</c>, <c>sha256</c> (stored hash), <c>scopes</c> and optional <c>enabled</c>.
    /// Error messages contain structural paths only and never echo configured values.
    /// </summary>
    public static bool TryParse(JsonElement element, out ServiceKeySet? keySet, out IReadOnlyList<string> errors)
    {
        var issues = new List<string>();
        keySet = null;

        if (element.ValueKind != JsonValueKind.Array)
        {
            errors = new[] { "serviceKeys: expected an array" };
            return false;
        }

        var entries = new List<ServiceKeyEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;

        foreach (var item in element.EnumerateArray())
        {
            var path = $"serviceKeys[{index}]";
            index++;

            if (item.ValueKind != JsonValueKind.Object)
            {
                issues.Add($"{path}: expected an object");
                continue;
            }

            string? id = null;
            string? sha256 = null;
            List<string>? scopes = null;
            var scopesPresent = false;
            var enabled = true;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var entryValid = true;

            foreach (var property in item.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    issues.Add($"{path}: duplicate property");
                    entryValid = false;
                    continue;
                }

                switch (property.Name)
                {
                    case "id":
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            id = property.Value.GetString();
                        }
                        else
                        {
                            issues.Add($"{path}.id: expected a string");
                            entryValid = false;
                        }

                        break;

                    case "sha256":
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            sha256 = property.Value.GetString();
                        }
                        else
                        {
                            issues.Add($"{path}.sha256: expected a string");
                            entryValid = false;
                        }

                        break;

                    case "scopes":
                        scopesPresent = true;
                        if (property.Value.ValueKind != JsonValueKind.Array)
                        {
                            issues.Add($"{path}.scopes: expected an array");
                            entryValid = false;
                            break;
                        }

                        scopes = new List<string>();
                        var scopeIndex = 0;
                        foreach (var scopeValue in property.Value.EnumerateArray())
                        {
                            if (scopeValue.ValueKind == JsonValueKind.String
                                && IsValidScope(scopeValue.GetString()))
                            {
                                scopes.Add(scopeValue.GetString()!);
                            }
                            else
                            {
                                issues.Add($"{path}.scopes[{scopeIndex}]: expected a valid scope string");
                                entryValid = false;
                            }

                            scopeIndex++;
                        }

                        break;

                    case "enabled":
                        if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            enabled = property.Value.GetBoolean();
                        }
                        else
                        {
                            issues.Add($"{path}.enabled: expected a boolean");
                            entryValid = false;
                        }

                        break;

                    default:
                        issues.Add($"{path}: unknown property");
                        entryValid = false;
                        break;
                }
            }

            if (id is null || !IsValidId(id))
            {
                issues.Add($"{path}.id: expected 1..{MaxIdLength} characters from A-Z a-z 0-9 . _ -");
                entryValid = false;
            }
            else if (!ids.Add(id))
            {
                issues.Add($"{path}.id: duplicate id");
                entryValid = false;
            }

            if (sha256 is null || !ServiceKeyFormat.IsValidSha256Hex(sha256))
            {
                issues.Add($"{path}.sha256: expected 64 lowercase hex characters");
                entryValid = false;
            }
            else if (!hashes.Add(sha256))
            {
                issues.Add($"{path}.sha256: duplicate key hash");
                entryValid = false;
            }

            if (!scopesPresent)
            {
                issues.Add($"{path}.scopes: expected an array");
                entryValid = false;
            }

            if (!entryValid || id is null || sha256 is null || scopes is null)
            {
                continue;
            }

            entries.Add(new ServiceKeyEntry(id, Convert.FromHexString(sha256), scopes.ToArray(), enabled));
        }

        if (issues.Count > 0)
        {
            errors = issues;
            return false;
        }

        keySet = new ServiceKeySet(entries.ToArray());
        errors = Array.Empty<string>();
        return true;
    }

    private static bool IsValidId(string value)
    {
        if (value.Length is < 1 or > MaxIdLength)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!IsIdChar(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIdChar(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';

    private static bool IsValidScope(string? value)
    {
        if (value is null || value.Length is < 1 or > MaxScopeLength)
        {
            return false;
        }

        if (!((value[0] >= 'a' && value[0] <= 'z') || (value[0] >= '0' && value[0] <= '9')))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-'))
            {
                return false;
            }
        }

        return true;
    }
}