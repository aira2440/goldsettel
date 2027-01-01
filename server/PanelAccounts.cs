using System.Security.Cryptography;

// AUTH-01 (revision 4.13, 2027-01-01): additive panel account and credential storage/validation only.
// Panel accounts are independent of Telegram numeric ids (no Telegram id is required or stored).
// No routes, UI, login/auth path, session/token, legacy key fallback, Owner bootstrap/recovery,
// scope/approval matrix or role-authorization change lives here; the existing 64-character
// access-key authentication, StaffDirectory and role gates remain unchanged until their separately
// approved replacement cards. Only salted PBKDF2-HMAC-SHA256 material (salt, parameters, derived
// hash) is persisted; raw passwords are never stored, logged or audited.

sealed record PanelAccount(Guid Id, string Username, string DisplayName, StaffRole PrimaryRole,
    StaffRole[]? AdditionalRoles = null, bool Active = true, long Version = 1,
    DateTimeOffset CreatedAt = default, DateTimeOffset UpdatedAt = default);

sealed record PanelCredential(Guid Id, Guid AccountId, string Algorithm, int Iterations,
    string SaltBase64, string HashBase64, bool MustChangePassword = true, long Version = 1,
    DateTimeOffset CreatedAt = default, DateTimeOffset UpdatedAt = default);

// Standard salted slow password derived-key helper (PBKDF2-HMAC-SHA256). The stored credential
// carries only the algorithm, iteration count, salt and derived hash (never plaintext or a
// reversible encoding of the password).
static class PanelPasswordHasher
{
    internal const string Algorithm = "PBKDF2-HMAC-SHA256";
    internal const int DefaultIterations = 600_000;
    internal const int MinIterations = 600_000;
    internal const int SaltBytes = 16;
    internal const int MaxSaltBytes = 64;
    internal const int HashBytes = 32;

    internal static PanelCredential CreateCredential(Guid credentialId, Guid accountId, string password,
        bool mustChangePassword, long version, DateTimeOffset createdAt, DateTimeOffset? updatedAt = null,
        int iterations = DefaultIterations)
    {
        if (credentialId == Guid.Empty || accountId == Guid.Empty)
            throw new ArgumentException("Credential and account ids are required.");
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("A non-empty password is required.", nameof(password));
        if (iterations < MinIterations)
            throw new ArgumentOutOfRangeException(nameof(iterations), $"PBKDF2 iterations must be at least {MinIterations}.");
        if (version < 1) throw new ArgumentOutOfRangeException(nameof(version), "Credential version must be at least 1.");
        if (createdAt == default) throw new ArgumentException("CreatedAt is required.", nameof(createdAt));
        var updated = updatedAt ?? createdAt;
        if (updated < createdAt) throw new ArgumentException("UpdatedAt cannot precede CreatedAt.", nameof(updatedAt));
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return new PanelCredential(credentialId, accountId, Algorithm, iterations,
            Convert.ToBase64String(salt), Convert.ToBase64String(hash), mustChangePassword, version, createdAt, updated);
    }

    // Constant-time verification against persisted material; malformed or unsupported material fails closed.
    internal static bool Verify(PanelCredential? credential, string? password)
    {
        if (credential is null || string.IsNullOrEmpty(password)) return false;
        if (!TryRead(credential, out var salt, out var hash)) return false;
        var derived = Rfc2898DeriveBytes.Pbkdf2(password, salt, credential.Iterations, HashAlgorithmName.SHA256, hash.Length);
        return CryptographicOperations.FixedTimeEquals(derived, hash);
    }

    internal static bool TryRead(PanelCredential credential, out byte[] salt, out byte[] hash)
    {
        salt = [];
        hash = [];
        if (!string.Equals(credential.Algorithm, Algorithm, StringComparison.Ordinal) ||
            credential.Iterations < MinIterations) return false;
        if (!TryDecode(credential.SaltBase64, out var decodedSalt) || decodedSalt.Length is < SaltBytes or > MaxSaltBytes)
            return false;
        if (!TryDecode(credential.HashBase64, out var decodedHash) || decodedHash.Length != HashBytes)
            return false;
        salt = decodedSalt;
        hash = decodedHash;
        return true;
    }

    private static bool TryDecode(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(value)) return false;
        try
        {
            var decoded = Convert.FromBase64String(value);
            // Require canonical base64 (no hidden whitespace or non-canonical padding).
            if (!string.Equals(Convert.ToBase64String(decoded), value, StringComparison.Ordinal)) return false;
            bytes = decoded;
            return true;
        }
        catch (FormatException) { return false; }
    }
}

// Fail-closed validation of persisted panel accounts/credentials: malformed, duplicated,
// unnormalized or ambiguous data throws InvalidDataException and is never silently dropped,
// repaired or merged. Additional roles exclude Owner; Owner is never grantable as an additional role.
static class PanelAccountRules
{
    internal const int MaxUsernameLength = 64;
    internal const int MaxDisplayNameLength = 100;

    // Canonical username form used for uniqueness: trimmed and invariant lowercase.
    internal static string NormalizeUsername(string username) => username.Trim().ToLowerInvariant();

    internal static void Validate(IReadOnlyList<PanelAccount>? accounts, IReadOnlyList<PanelCredential>? credentials)
    {
        accounts ??= [];
        credentials ??= [];
        var accountIds = new HashSet<Guid>();
        var usernames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var account in accounts)
        {
            if (account is null) throw Invalid("panel accounts contain an empty entry.");
            if (account.Id == Guid.Empty || !accountIds.Add(account.Id))
                throw Invalid("panel account id is missing or duplicated.");
            if (account.Username is null) throw Invalid("panel account username is missing.");
            var normalized = NormalizeUsername(account.Username);
            if (normalized.Length is < 1 or > MaxUsernameLength ||
                normalized.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
                throw Invalid("panel account username is invalid.");
            if (!string.Equals(account.Username, normalized, StringComparison.Ordinal))
                throw Invalid("panel account username is not normalized.");
            if (!usernames.Add(account.Username)) throw Invalid("panel account username is duplicated.");
            if (account.DisplayName is null || account.DisplayName.Length is < 1 or > MaxDisplayNameLength ||
                !string.Equals(account.DisplayName, account.DisplayName.Trim(), StringComparison.Ordinal))
                throw Invalid("panel account display name is invalid.");
            if (!Enum.IsDefined(account.PrimaryRole)) throw Invalid("panel account primary role is not defined.");
            var additional = account.AdditionalRoles ?? [];
            var seen = new HashSet<StaffRole>();
            foreach (var role in additional)
            {
                if (!Enum.IsDefined(role)) throw Invalid("panel account additional role is not defined.");
                if (role == StaffRole.Owner) throw Invalid("Owner is never grantable as an additional panel role.");
                if (role == account.PrimaryRole) throw Invalid("panel account additional role repeats the primary role.");
                if (!seen.Add(role)) throw Invalid("panel account additional roles are not unique.");
            }
            if (account.Version < 1) throw Invalid("panel account version is invalid.");
            if (account.CreatedAt == default || account.UpdatedAt == default || account.UpdatedAt < account.CreatedAt)
                throw Invalid("panel account timestamps are invalid.");
        }
        var credentialIds = new HashSet<Guid>();
        var credentialAccounts = new HashSet<Guid>();
        foreach (var credential in credentials)
        {
            if (credential is null) throw Invalid("panel credentials contain an empty entry.");
            if (credential.Id == Guid.Empty || !credentialIds.Add(credential.Id))
                throw Invalid("panel credential id is missing or duplicated.");
            if (credential.AccountId == Guid.Empty || !credentialAccounts.Add(credential.AccountId))
                throw Invalid("panel credential account id is missing or duplicated (one credential per account).");
            if (!accountIds.Contains(credential.AccountId))
                throw Invalid("panel credential references an unknown account.");
            if (!PanelPasswordHasher.TryRead(credential, out _, out _))
                throw Invalid("panel credential hash material or parameters are invalid.");
            if (credential.Version < 1) throw Invalid("panel credential version is invalid.");
            if (credential.CreatedAt == default || credential.UpdatedAt == default || credential.UpdatedAt < credential.CreatedAt)
                throw Invalid("panel credential timestamps are invalid.");
        }
    }

    internal static void Validate(PilotState state) => Validate(state.PanelAccounts, state.PanelCredentials);

    private static InvalidDataException Invalid(string message) => new("Panel account storage is invalid: " + message);
}
