using System.Security.Cryptography;
using System.Text;

namespace GoldSettle.Ocr.Auth;

public enum ServiceAuthOutcome
{
    MissingCredential,
    InvalidCredential,
    Authenticated,
}

/// <summary>Authenticated service principal (identifier and scopes only; never the raw key).</summary>
public sealed record ServicePrincipal(string KeyId, IReadOnlyList<string> Scopes)
{
    public bool HasScope(string scope)
    {
        foreach (var value in Scopes)
        {
            if (string.Equals(value, scope, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Service-to-service Bearer authenticator. Accepts only <c>Authorization: Bearer &lt;64 lowercase hex&gt;</c>
/// and compares the SHA-256 hash of the presented candidate against stored hashes with fixed-time comparison.
/// Raw keys are never logged, stored or returned.
/// </summary>
public sealed class ServiceKeyAuthenticator
{
    private const string BearerPrefix = "Bearer ";

    private readonly ServiceKeyEntry[] _enabledKeys;

    public ServiceKeyAuthenticator(ServiceKeySet keySet)
    {
        var enabled = new List<ServiceKeyEntry>();
        foreach (var key in keySet.Keys)
        {
            if (key.Enabled)
            {
                enabled.Add(key);
            }
        }

        _enabledKeys = enabled.ToArray();
    }

    /// <summary>Number of enabled credentials available for authentication (never exposes hashes or keys).</summary>
    public int EnabledKeyCount => _enabledKeys.Length;

    public ServiceAuthOutcome Authenticate(IReadOnlyList<string> authorizationHeaderValues, out ServicePrincipal? principal)
    {
        principal = null;

        if (authorizationHeaderValues.Count == 0)
        {
            return ServiceAuthOutcome.MissingCredential;
        }

        if (authorizationHeaderValues.Count != 1)
        {
            return ServiceAuthOutcome.InvalidCredential;
        }

        var header = authorizationHeaderValues[0];
        if (string.IsNullOrEmpty(header))
        {
            return ServiceAuthOutcome.InvalidCredential;
        }

        if (header.Length != BearerPrefix.Length + ServiceKeyFormat.RawKeyLength
            || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return ServiceAuthOutcome.InvalidCredential;
        }

        var token = header[BearerPrefix.Length..];
        if (!ServiceKeyFormat.IsValidRawKey(token))
        {
            return ServiceAuthOutcome.InvalidCredential;
        }

        Span<byte> candidate = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(token), candidate);

        ServiceKeyEntry? matched = null;
        foreach (var key in _enabledKeys)
        {
            if (CryptographicOperations.FixedTimeEquals(candidate, key.HashBytes))
            {
                matched ??= key;
            }
        }

        CryptographicOperations.ZeroMemory(candidate);

        if (matched is null)
        {
            return ServiceAuthOutcome.InvalidCredential;
        }

        principal = new ServicePrincipal(matched.Id, matched.Scopes);
        return ServiceAuthOutcome.Authenticated;
    }
}