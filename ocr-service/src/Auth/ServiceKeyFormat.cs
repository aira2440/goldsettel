using System.Security.Cryptography;
using System.Text;

namespace GoldSettle.Ocr.Auth;

/// <summary>
/// Raw service-key format helpers following the GoldSettle access-key convention:
/// a raw 64-character lowercase hexadecimal key is issued once and only its
/// SHA-256 hash (lowercase hex) is persisted or configured.
/// </summary>
public static class ServiceKeyFormat
{
    public const int RawKeyLength = 64;
    public const int HashHexLength = 64;

    /// <summary>Returns true when <paramref name="value"/> is exactly 64 lowercase hex characters.</summary>
    public static bool IsValidRawKey(string? value)
    {
        if (value is null || value.Length != RawKeyLength)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Returns true when <paramref name="value"/> is a valid stored SHA-256 hash (64 lowercase hex).</summary>
    public static bool IsValidSha256Hex(string? value) => IsValidRawKey(value);

    /// <summary>
    /// Computes the lowercase hex SHA-256 hash of a raw key (UTF-8 bytes of the 64-character key).
    /// The raw key is never stored, logged or returned by this library.
    /// </summary>
    public static string ComputeSha256Hex(string rawKey)
    {
        if (!IsValidRawKey(rawKey))
        {
            throw new ArgumentException("Raw key must be 64 lowercase hexadecimal characters.", nameof(rawKey));
        }

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(rawKey), digest);
        return Convert.ToHexStringLower(digest);
    }
}