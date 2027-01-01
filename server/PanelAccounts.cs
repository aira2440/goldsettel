using System.Security.Cryptography;
using System.Text.Json;

// AUTH-01 (revision 4.13, 2027-01-01): additive panel account and credential storage/validation only.
// Panel accounts are independent of Telegram numeric ids (no Telegram id is required or stored).
// No routes, UI, login/auth path, session/token, legacy key fallback, Owner bootstrap/recovery,
// scope/approval matrix or role-authorization change lives here; the existing 64-character
// access-key authentication, StaffDirectory and role gates remain unchanged until their separately
// approved replacement cards. Only salted PBKDF2-HMAC-SHA256 material (salt, parameters, derived
// hash) is persisted; raw passwords are never stored, logged or audited.
//
// AUTH-04 (revision 4.17, 2027-01-01): panel account credential lifecycle, additional non-Owner
// roles and explicit customer/group scope admin backend. Trailing optional CustomerScope/GroupScope
// members are added to the AUTH-01 PanelAccount shape (older projections load them as null; no
// schema/DDL change, CurrentSchemaVersion stays 23). Admin routes are Owner-only (retaining the
// existing staff-management authority) and every mutation is a sensitive operation that uses the
// existing exact-intent approval middleware plus the in-panel independent Manager channel
// (APR-01 second actor session, no Passkey, no self-approval). The Owner role is never grantable;
// the Owner account stays Owner-only and cannot be reset/disabled or have its role/scope changed;
// no legacy access key is issued for panel accounts and the legacy /api/staff directory is
// untouched. The one-time temporary password is returned once by the issuing response only and
// only its PBKDF2 hash material is persisted; no password, hash, token or key is logged or audited.
// Panel-session actors resolve their object scope only from the explicit panel-account scope
// (Manager -> CustomerScope; Operator/Accountant -> GroupScope); no implicit all-groups/all-customers
// scope and no Telegram-keyed fallback exists.

sealed record PanelAccount(Guid Id, string Username, string DisplayName, StaffRole PrimaryRole,
    StaffRole[]? AdditionalRoles = null, bool Active = true, long Version = 1,
    DateTimeOffset CreatedAt = default, DateTimeOffset UpdatedAt = default,
    string[]? CustomerScope = null, long[]? GroupScope = null);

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
            // AUTH-04: explicit customer/group scope (independent of Telegram). Stored only as a
            // non-empty normalized unique list or null; no implicit empty/all scope placeholder.
            if (account.CustomerScope is { } customerScope)
            {
                if (customerScope.Length == 0) throw Invalid("panel account customer scope is empty.");
                var scopedCustomers = new HashSet<string>(StringComparer.Ordinal);
                foreach (var customer in customerScope)
                {
                    if (string.IsNullOrWhiteSpace(customer) || customer.Length > 128 ||
                        !string.Equals(customer, customer.Trim(), StringComparison.Ordinal) ||
                        customer.Any(char.IsControl) || !scopedCustomers.Add(customer))
                        throw Invalid("panel account customer scope is invalid or duplicated.");
                }
            }
            if (account.GroupScope is { } groupScope)
            {
                if (groupScope.Length == 0) throw Invalid("panel account group scope is empty.");
                var scopedGroups = new HashSet<long>();
                foreach (var chat in groupScope)
                    if (chat >= 0 || !scopedGroups.Add(chat))
                        throw Invalid("panel account group scope is invalid or duplicated.");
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

// AUTH-04: user-facing validation for the Owner-only panel-account admin routes. Invalid input is
// rejected with a 400 PilotException; the persisted-state invariants stay enforced by
// PanelAccountRules.Validate. No password/composition/lockout policy is invented.
static class PanelAccountAdminRules
{
    internal const string OwnerRoleForbiddenMessage = "نقش مالک قابل تخصیص نیست؛ حساب مالک فقط از راه‌اندازی اولیه شناخته می‌شود.";
    internal const string InvalidRoleMessage = "نقش پنل معتبر نیست.";
    internal const string OwnerProtectedMessage = "حساب مالک قابل تغییر نقش، دامنه یا وضعیت فعال‌سازی نیست؛ فقط نام نمایشی قابل ویرایش است.";
    internal const string CredentialOwnerProtectedMessage = "بازنشانی گذرواژه برای حساب مالک مجاز نیست.";

    internal static StaffRole AssignableRole(string? value)
    {
        if (!PanelAuth.TryParseRole(value, out var role)) throw new PilotException(InvalidRoleMessage);
        if (role == StaffRole.Owner) throw new PilotException(OwnerRoleForbiddenMessage);
        return role;
    }

    internal static StaffRole[] CleanAdditionalRoles(StaffRole primaryRole, StaffRole[]? roles)
    {
        roles ??= [];
        var seen = new HashSet<StaffRole>();
        foreach (var role in roles)
        {
            if (!Enum.IsDefined(role)) throw new PilotException(InvalidRoleMessage);
            if (role == StaffRole.Owner) throw new PilotException("نقش مالک به‌عنوان نقش اضافه قابل تخصیص نیست.");
            if (role == primaryRole) throw new PilotException("نقش اضافه نمی‌تواند با نقش اصلی یکسان باشد.");
            if (!seen.Add(role)) throw new PilotException("نقش‌های اضافه نباید تکراری باشند.");
        }
        return [.. roles];
    }

    // Explicit customer scope: trimmed non-empty unique codes (no implicit empty/all scope stored).
    internal static string[] CleanCustomerScope(string[]? values)
    {
        if (values is null) return [];
        var result = new List<string>();
        foreach (var raw in values)
        {
            var value = (raw ?? "").Trim();
            if (value.Length is < 1 or > 128 || value.Any(char.IsControl))
                throw new PilotException("کد مشتری دامنهٔ حساب پنل معتبر نیست.");
            if (!result.Contains(value, StringComparer.Ordinal)) result.Add(value);
        }
        return [.. result];
    }

    // Explicit group scope: negative Telegram group chat ids only, unique; app channels are never
    // added to or bypassed by this scope.
    internal static long[] CleanGroupScope(long[]? values)
    {
        if (values is null) return [];
        var result = new List<long>();
        foreach (var chat in values)
        {
            if (chat >= 0) throw new PilotException("شناسهٔ گروه دامنهٔ حساب پنل معتبر نیست.");
            if (!result.Contains(chat)) result.Add(chat);
        }
        return [.. result];
    }

    internal static string CleanDisplayName(string? value)
    {
        var name = (value ?? "").Trim();
        if (name.Length is < 1 or > PanelAccountRules.MaxDisplayNameLength)
            throw new PilotException("نام نمایشی باید بین ۱ تا ۱۰۰ نویسه باشد.");
        if (name.Any(char.IsControl)) throw new PilotException("نام نمایشی معتبر نیست.");
        return name;
    }

    internal static string CleanUsername(string? value)
    {
        var normalized = PanelAccountRules.NormalizeUsername(value ?? "");
        if (normalized.Length is < 1 or > PanelAccountRules.MaxUsernameLength ||
            normalized.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
            throw new PilotException("نام کاربری حساب پنل معتبر نیست.");
        return normalized;
    }
}

sealed class PanelAccountNotFound : Exception;
sealed class PanelAccountConflict(string message) : Exception(message);

// Wire shapes (contract §4.4 with the AUTH-04 additive explicit customer/group scope fields; never
// a password, hash, session token, Telegram id, access key or config source).
sealed record PanelAccountView(Guid Id, string Username, string DisplayName, string PrimaryRole,
    string[] AdditionalRoles, bool Active, bool HasCredential, bool MustChangePassword, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string[] CustomerScope, long[] GroupScope);
sealed record PanelAccountListResult(PanelAccountView[] Items);
sealed record PanelAccountCreateResult(PanelAccountView Account, string TemporaryPassword);
sealed record PanelAccountUpdateResult(PanelAccountView Account);
sealed record PanelAccountCredentialResetResult(PanelAccountView Account, string TemporaryPassword);

sealed record PanelAccountCreateRequest(string Username, string DisplayName, StaffRole PrimaryRole,
    StaffRole[] AdditionalRoles, string[] CustomerScope, long[] GroupScope);
sealed record PanelAccountUpdateRequest(bool HasDisplayName, string? DisplayName,
    bool HasPrimaryRole, StaffRole PrimaryRole, bool HasAdditionalRoles, StaffRole[] AdditionalRoles,
    bool HasCustomerScope, string[] CustomerScope, bool HasGroupScope, long[] GroupScope,
    bool HasActive, bool Active, long ExpectedVersion);
sealed record PanelAccountVersionRequest(long ExpectedVersion);

// Strict request-shape parsing for the AUTH-04 admin routes: malformed JSON, non-object bodies,
// duplicate keys, unknown fields (including telegramUserId/telegramId/accessKey/key/token/configSource)
// and wrong field types are rejected with 400 and never fall back to another credential path.
static class PanelAccountRequests
{
    private static readonly string[] CreateFields = ["username", "displayName", "primaryRole", "additionalRoles", "customerScope", "groupScope"];
    private static readonly string[] UpdateFields = ["displayName", "primaryRole", "additionalRoles", "customerScope", "groupScope", "active", "expectedVersion"];
    private static readonly string[] VersionFields = ["expectedVersion"];

    internal static PanelAccountCreateRequest ParseCreate(JsonElement body)
    {
        var fields = ReadStrict(body, CreateFields);
        var username = RequireString(fields, "username");
        var displayName = RequireString(fields, "displayName");
        var primaryRole = PanelAccountAdminRules.AssignableRole(RequireString(fields, "primaryRole"));
        var additionalRoles = fields.TryGetValue("additionalRoles", out var additional)
            ? PanelAccountAdminRules.CleanAdditionalRoles(primaryRole, ParseRoles(additional)) : [];
        var customerScope = fields.TryGetValue("customerScope", out var customers)
            ? PanelAccountAdminRules.CleanCustomerScope(ParseStrings(customers)) : [];
        var groupScope = fields.TryGetValue("groupScope", out var groups)
            ? PanelAccountAdminRules.CleanGroupScope(ParseGroups(groups)) : [];
        return new(username, displayName, primaryRole, additionalRoles, customerScope, groupScope);
    }

    internal static PanelAccountUpdateRequest ParseUpdate(JsonElement body)
    {
        var fields = ReadStrict(body, UpdateFields);
        if (!fields.TryGetValue("expectedVersion", out var versionValue) ||
            versionValue.ValueKind != JsonValueKind.Number || !versionValue.TryGetInt64(out var expectedVersion) ||
            expectedVersion <= 0) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var hasDisplayName = fields.TryGetValue("displayName", out var displayNameValue);
        var displayName = hasDisplayName ? RequireString(displayNameValue) : null;
        var hasPrimary = fields.TryGetValue("primaryRole", out var primaryValue);
        var primary = hasPrimary ? PanelAccountAdminRules.AssignableRole(RequireString(primaryValue)) : default;
        var hasAdditional = fields.TryGetValue("additionalRoles", out var additionalValue);
        var additional = hasAdditional ? ParseRoles(additionalValue) : [];
        var hasCustomer = fields.TryGetValue("customerScope", out var customerValue);
        var customers = hasCustomer ? PanelAccountAdminRules.CleanCustomerScope(ParseStrings(customerValue)) : [];
        var hasGroup = fields.TryGetValue("groupScope", out var groupValue);
        var groups = hasGroup ? PanelAccountAdminRules.CleanGroupScope(ParseGroups(groupValue)) : [];
        var hasActive = fields.TryGetValue("active", out var activeValue);
        var active = hasActive && RequireBool(activeValue);
        if (!hasDisplayName && !hasPrimary && !hasAdditional && !hasCustomer && !hasGroup && !hasActive)
            throw new PilotException(PanelAuth.InvalidRequestMessage);
        return new(hasDisplayName, displayName, hasPrimary, primary, hasAdditional, additional,
            hasCustomer, customers, hasGroup, groups, hasActive, active, expectedVersion);
    }

    internal static PanelAccountVersionRequest ParseVersion(JsonElement body)
    {
        var fields = ReadStrict(body, VersionFields);
        if (!fields.TryGetValue("expectedVersion", out var versionValue) ||
            versionValue.ValueKind != JsonValueKind.Number || !versionValue.TryGetInt64(out var expectedVersion) ||
            expectedVersion <= 0) throw new PilotException(PanelAuth.InvalidRequestMessage);
        return new(expectedVersion);
    }

    private static Dictionary<string, JsonElement> ReadStrict(JsonElement body, string[] allowed)
    {
        if (body.ValueKind != JsonValueKind.Object) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !result.TryAdd(property.Name, property.Value))
                throw new PilotException(PanelAuth.InvalidRequestMessage);
        return result;
    }

    private static string RequireString(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out var value) ? RequireString(value) : throw new PilotException(PanelAuth.InvalidRequestMessage);

    private static string RequireString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? throw new PilotException(PanelAuth.InvalidRequestMessage)
            : throw new PilotException(PanelAuth.InvalidRequestMessage);

    private static bool RequireBool(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new PilotException(PanelAuth.InvalidRequestMessage)
    };

    private static StaffRole[] ParseRoles(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var roles = new List<StaffRole>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new PilotException(PanelAuth.InvalidRequestMessage);
            if (!PanelAuth.TryParseRole(item.GetString(), out var role)) throw new PilotException(PanelAccountAdminRules.InvalidRoleMessage);
            if (role == StaffRole.Owner) throw new PilotException("نقش مالک به‌عنوان نقش اضافه قابل تخصیص نیست.");
            roles.Add(role);
        }
        return [.. roles];
    }

    private static string[] ParseStrings(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new PilotException(PanelAuth.InvalidRequestMessage);
            items.Add(item.GetString() ?? throw new PilotException(PanelAuth.InvalidRequestMessage));
        }
        return [.. items];
    }

    private static long[] ParseGroups(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var items = new List<long>();
        foreach (var item in value.EnumerateArray())
            items.Add(CustomerIdentifiers.GroupId(item));
        return [.. items];
    }
}

sealed partial class Pilot
{
    private const string StalePanelAccountMessage = "اطلاعات حساب پنل تغییر کرده است؛ فهرست را تازه کنید.";

    private void RequirePanelAccountOwner(StaffAccount actor)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
    }

    private PanelAccountView PanelAccountViewFor(PanelAccount account, PanelCredential? credential) =>
        new(account.Id, account.Username, account.DisplayName, StaffRoleKey(account.PrimaryRole),
            (account.AdditionalRoles ?? []).Select(StaffRoleKey).ToArray(), account.Active,
            credential is not null, credential?.MustChangePassword ?? false, account.Version,
            account.CreatedAt, account.UpdatedAt, account.CustomerScope ?? [], account.GroupScope ?? []);

    private PanelAccountView PanelAccountView(PanelAccount account) =>
        PanelAccountViewFor(account, state.PanelCredentials.FirstOrDefault(item => item.AccountId == account.Id));

    private PanelAccount FindPanelAccount(Guid id)
    {
        var account = state.PanelAccounts.FirstOrDefault(item => item.Id == id);
        return account ?? throw new PanelAccountNotFound();
    }

    private static PanelCredential CreatePanelAdminCredential(Guid accountId, string temporaryPassword,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, long version) =>
        PanelPasswordHasher.CreateCredential(Guid.NewGuid(), accountId, temporaryPassword,
            mustChangePassword: true, version: version, createdAt: createdAt, updatedAt: updatedAt);

    private static PanelCredential ResetPanelAdminCredential(PanelCredential? existing, Guid accountId,
        string temporaryPassword, DateTimeOffset now) => existing is null
        ? CreatePanelAdminCredential(accountId, temporaryPassword, now, now, 1)
        : PanelPasswordHasher.CreateCredential(existing.Id, accountId, temporaryPassword,
            mustChangePassword: true, version: checked(existing.Version + 1), createdAt: existing.CreatedAt,
            updatedAt: now < existing.CreatedAt ? existing.CreatedAt : now);

    internal PanelAccountListResult ListPanelAccounts(StaffAccount actor)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var views = state.PanelAccounts
                .OrderBy(item => StaffRoleRank(item.PrimaryRole))
                .ThenBy(item => item.Username, StringComparer.Ordinal)
                .ThenBy(item => item.Id)
                .Select(PanelAccountView)
                .ToArray();
            return new PanelAccountListResult(views);
        }
    }

    internal PanelAccountCreateResult CreatePanelAccount(StaffAccount actor, PanelAccountCreateRequest input)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var username = PanelAccountAdminRules.CleanUsername(input.Username);
            var displayName = PanelAccountAdminRules.CleanDisplayName(input.DisplayName);
            if (!Enum.IsDefined(input.PrimaryRole) || input.PrimaryRole == StaffRole.Owner)
                throw new PilotException(input.PrimaryRole == StaffRole.Owner
                    ? PanelAccountAdminRules.OwnerRoleForbiddenMessage : PanelAccountAdminRules.InvalidRoleMessage);
            var additionalRoles = PanelAccountAdminRules.CleanAdditionalRoles(input.PrimaryRole, input.AdditionalRoles);
            var customerScope = PanelAccountAdminRules.CleanCustomerScope(input.CustomerScope);
            var groupScope = PanelAccountAdminRules.CleanGroupScope(input.GroupScope);
            if (state.PanelAccounts.Any(item => string.Equals(item.Username, username, StringComparison.Ordinal)))
                throw new PanelAccountConflict("این نام کاربری قبلاً برای حساب پنل ثبت شده است.");
            var now = clock.GetUtcNow();
            var account = new PanelAccount(Guid.NewGuid(), username, displayName, input.PrimaryRole,
                additionalRoles.Length > 0 ? additionalRoles : null, true, 1, now, now,
                customerScope.Length > 0 ? customerScope : null, groupScope.Length > 0 ? groupScope : null);
            var temporaryPassword = PanelOwnerRecoveryCodec.NewTemporaryPassword();
            var credential = CreatePanelAdminCredential(account.Id, temporaryPassword, now, now, 1);
            SaveSecurity(() =>
            {
                state.PanelAccounts.Add(account);
                state.PanelCredentials.Add(credential);
                PanelAccountRules.Validate(state);
                Log("panel_account_created", null, null,
                    $"actor={actor.TelegramId};account={account.Id:D};username={account.Username};role={StaffRoleKey(account.PrimaryRole)};version={account.Version}");
            });
            return new PanelAccountCreateResult(PanelAccountViewFor(account, credential), temporaryPassword);
        }
    }

    internal PanelAccountUpdateResult UpdatePanelAccount(StaffAccount actor, Guid id, PanelAccountUpdateRequest input)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var index = state.PanelAccounts.FindIndex(item => item.Id == id);
            if (index < 0) throw new PanelAccountNotFound();
            var account = state.PanelAccounts[index];
            if (input.ExpectedVersion != account.Version) throw new PanelAccountConflict(StalePanelAccountMessage);
            var now = clock.GetUtcNow();
            var updatedAt = now < account.CreatedAt ? account.CreatedAt : now;
            PanelAccount updated;
            if (account.PrimaryRole == StaffRole.Owner)
            {
                // Owner account stays Owner-only: no role/additional-role/scope/active change and no
                // credential reset; only the display name may be edited (mirrors legacy /api/staff).
                if (input.HasPrimaryRole || input.HasAdditionalRoles || input.HasCustomerScope ||
                    input.HasGroupScope || input.HasActive)
                    throw new PilotException(PanelAccountAdminRules.OwnerProtectedMessage);
                var ownerName = PanelAccountAdminRules.CleanDisplayName(input.DisplayName);
                updated = account with { DisplayName = ownerName, Version = checked(account.Version + 1), UpdatedAt = updatedAt };
                SaveSecurity(() =>
                {
                    state.PanelAccounts[index] = updated;
                    PanelAccountRules.Validate(state);
                    Log("panel_account_updated", null, null,
                        $"actor={actor.TelegramId};account={updated.Id:D};username={updated.Username};role=owner;version={updated.Version};active=true");
                });
                RemoveOtherPanelSessions(updated.Id, Guid.Empty);
                return new PanelAccountUpdateResult(PanelAccountView(updated));
            }
            var displayName = input.HasDisplayName ? PanelAccountAdminRules.CleanDisplayName(input.DisplayName) : account.DisplayName;
            var primaryRole = input.HasPrimaryRole ? input.PrimaryRole : account.PrimaryRole;
            if (!Enum.IsDefined(primaryRole) || primaryRole == StaffRole.Owner)
                throw new PilotException(primaryRole == StaffRole.Owner
                    ? PanelAccountAdminRules.OwnerRoleForbiddenMessage : PanelAccountAdminRules.InvalidRoleMessage);
            var additionalRoles = PanelAccountAdminRules.CleanAdditionalRoles(primaryRole,
                input.HasAdditionalRoles ? input.AdditionalRoles : account.AdditionalRoles);
            var customerScope = PanelAccountAdminRules.CleanCustomerScope(
                input.HasCustomerScope ? input.CustomerScope : account.CustomerScope);
            var groupScope = PanelAccountAdminRules.CleanGroupScope(
                input.HasGroupScope ? input.GroupScope : account.GroupScope);
            var active = input.HasActive ? input.Active : account.Active;
            updated = account with
            {
                DisplayName = displayName,
                PrimaryRole = primaryRole,
                AdditionalRoles = additionalRoles.Length > 0 ? additionalRoles : null,
                Active = active,
                Version = checked(account.Version + 1),
                UpdatedAt = updatedAt,
                CustomerScope = customerScope.Length > 0 ? customerScope : null,
                GroupScope = groupScope.Length > 0 ? groupScope : null
            };
            SaveSecurity(() =>
            {
                state.PanelAccounts[index] = updated;
                PanelAccountRules.Validate(state);
                Log("panel_account_updated", null, null,
                    $"actor={actor.TelegramId};account={updated.Id:D};username={updated.Username};role={StaffRoleKey(updated.PrimaryRole)};version={updated.Version};active={(updated.Active ? "true" : "false")}");
            });
            // Any account change bumps the account version; sessions are also removed immediately so
            // deactivation/role/scope changes fail closed on the very next request (no fallback).
            RemoveOtherPanelSessions(updated.Id, Guid.Empty);
            return new PanelAccountUpdateResult(PanelAccountView(updated));
        }
    }

    internal PanelAccountCredentialResetResult ResetPanelAccountCredential(StaffAccount actor, Guid id, PanelAccountVersionRequest input)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var index = state.PanelAccounts.FindIndex(item => item.Id == id);
            if (index < 0) throw new PanelAccountNotFound();
            var account = state.PanelAccounts[index];
            if (input.ExpectedVersion != account.Version) throw new PanelAccountConflict(StalePanelAccountMessage);
            if (account.PrimaryRole == StaffRole.Owner)
                throw new PilotException(PanelAccountAdminRules.CredentialOwnerProtectedMessage);
            var now = clock.GetUtcNow();
            var temporaryPassword = PanelOwnerRecoveryCodec.NewTemporaryPassword();
            var credentialIndex = state.PanelCredentials.FindIndex(item => item.AccountId == account.Id);
            var existing = credentialIndex >= 0 ? state.PanelCredentials[credentialIndex] : null;
            var replacement = ResetPanelAdminCredential(existing, account.Id, temporaryPassword, now);
            var updated = account with
            {
                Version = checked(account.Version + 1),
                UpdatedAt = now < account.CreatedAt ? account.CreatedAt : now
            };
            SaveSecurity(() =>
            {
                state.PanelAccounts[index] = updated;
                if (credentialIndex >= 0) state.PanelCredentials[credentialIndex] = replacement;
                else state.PanelCredentials.Add(replacement);
                PanelAccountRules.Validate(state);
                Log("panel_account_credential_reset", null, null,
                    $"actor={actor.TelegramId};account={updated.Id:D};username={updated.Username};credentialVersion={replacement.Version};version={updated.Version}");
            });
            // The prior credential is invalidated and every session of the account is revoked now.
            RemoveOtherPanelSessions(updated.Id, Guid.Empty);
            return new PanelAccountCredentialResetResult(PanelAccountViewFor(updated, replacement), temporaryPassword);
        }
    }

    internal PanelAccountUpdateResult DisablePanelAccount(StaffAccount actor, Guid id, PanelAccountVersionRequest input)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var index = state.PanelAccounts.FindIndex(item => item.Id == id);
            if (index < 0) throw new PanelAccountNotFound();
            var account = state.PanelAccounts[index];
            if (input.ExpectedVersion != account.Version) throw new PanelAccountConflict(StalePanelAccountMessage);
            if (account.PrimaryRole == StaffRole.Owner) throw new PilotException(OwnerProtectedMessage);
            if (!account.Active) throw new PanelAccountConflict("حساب پنل غیرفعال است.");
            var now = clock.GetUtcNow();
            var updated = account with
            {
                Active = false,
                Version = checked(account.Version + 1),
                UpdatedAt = now < account.CreatedAt ? account.CreatedAt : now
            };
            SaveSecurity(() =>
            {
                state.PanelAccounts[index] = updated;
                PanelAccountRules.Validate(state);
                Log("panel_account_disabled", null, null,
                    $"actor={actor.TelegramId};account={updated.Id:D};username={updated.Username};version={updated.Version}");
            });
            RemoveOtherPanelSessions(updated.Id, Guid.Empty);
            return new PanelAccountUpdateResult(PanelAccountView(updated));
        }
    }

    internal PanelAccountUpdateResult EnablePanelAccount(StaffAccount actor, Guid id, PanelAccountVersionRequest input)
    {
        lock (gate)
        {
            RequirePanelAccountOwner(actor);
            var index = state.PanelAccounts.FindIndex(item => item.Id == id);
            if (index < 0) throw new PanelAccountNotFound();
            var account = state.PanelAccounts[index];
            if (input.ExpectedVersion != account.Version) throw new PanelAccountConflict(StalePanelAccountMessage);
            if (account.PrimaryRole == StaffRole.Owner) throw new PilotException(OwnerProtectedMessage);
            if (account.Active) throw new PanelAccountConflict("حساب پنل فعال است.");
            var now = clock.GetUtcNow();
            var updated = account with
            {
                Active = true,
                Version = checked(account.Version + 1),
                UpdatedAt = now < account.CreatedAt ? account.CreatedAt : now
            };
            SaveSecurity(() =>
            {
                state.PanelAccounts[index] = updated;
                PanelAccountRules.Validate(state);
                Log("panel_account_enabled", null, null,
                    $"actor={actor.TelegramId};account={updated.Id:D};username={updated.Username};version={updated.Version}");
            });
            // Reactivation does not bypass MustChangePassword and never recreates a credential.
            return new PanelAccountUpdateResult(PanelAccountView(updated));
        }
    }

    // AUTH-04 object-scope resolution for in-memory panel-session actors: the live session must
    // match the live active account/credential and selected role (same checks as request
    // middleware); legacy Telegram-keyed actors never resolve here (no fallback). Used by HasRole
    // (GroupScope) and ManagerScopeFor (CustomerScope).
    internal bool TryPanelAccountForActor(StaffAccount actor, out PanelAccount account)
    {
        account = null!;
        if (actor.PanelAccountId is not Guid accountId || actor.PanelSessionId is not Guid sessionId) return false;
        lock (gate)
        {
            if (!panelSessionsById.TryGetValue(sessionId, out var session) ||
                session.AccountId != accountId || session.Role != actor.Role ||
                clock.GetUtcNow() >= session.ExpiresAt) return false;
            var candidate = state.PanelAccounts.FirstOrDefault(item => item.Id == accountId);
            if (candidate is null || !candidate.Active || candidate.Version != session.AccountVersion) return false;
            var credential = state.PanelCredentials.FirstOrDefault(item => item.AccountId == accountId);
            if (credential is null || credential.Version != session.CredentialVersion ||
                credential.MustChangePassword || !PanelRoleAuthorized(candidate, session.Role)) return false;
            account = candidate;
            return true;
        }
    }
}
