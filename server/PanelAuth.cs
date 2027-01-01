using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

// AUTH-02 (revision 4.14, 2027-01-01) — username/password panel login, one server-authorized
// role per session selected on the first login screen, and the absolute 12-hour non-sliding
// in-memory session registry (backend core only).
//
// This path authenticates ONLY panel accounts/credentials added by AUTH-01 plus in-memory
// sessions. It never accepts or falls back to the legacy 64-character access key, never reads
// Telegram data and adds no scope/approval fields, no Owner bootstrap/recovery, no password
// reset/issuance policy and no lockout/expiry policy beyond the approved absolute 12 hours.
// The existing 64-character access-key authentication (PanelIdentity/AuthenticatePanel) and
// business Telegram / customer-app paths are untouched until AUTH-08.
// Sessions live only in this Pilot instance's memory (never persisted); a restart clears them.

sealed class PanelAuthUnauthorized() : Exception(PanelAuth.UnauthorizedMessage);

sealed record PanelAuthAccountView(Guid Id, string Username, string DisplayName);
sealed record PanelAuthLoginResult(string SessionToken, string Role, bool MustChangePassword,
    DateTimeOffset ExpiresAt, PanelAuthAccountView Account);
sealed record PanelAuthSessionResult(PanelAuthAccountView Account, string Role, bool MustChangePassword,
    DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
sealed record PanelAuthPasswordChanged(bool MustChangePassword);

// Request-scoped view of the authenticated panel session (never carries the raw token or a secret).
sealed record PanelSessionContext(Guid SessionId, Guid AccountId, string Username, string DisplayName,
    StaffRole Role, bool MustChangePassword, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
sealed record PanelSessionAuthentication(StaffAccount Actor, PanelSessionContext Session);

sealed record PanelLoginRequest(string Username, string Password, StaffRole Role);
sealed record PanelPasswordChangeRequest(string CurrentPassword, string NewPassword);

// Route metadata for the new /api/auth endpoints. These endpoints are deliberately outside the
// legacy PanelAccess/PanelIdentity path: login is anonymous and session/logout/password-change
// accept only an in-memory panel session token (never a legacy access key).
sealed record PanelAuthPublic;
sealed record PanelSessionAccess;

static class PanelAuth
{
    internal const string SessionTokenPrefix = "gsps_";
    internal const string UnauthorizedMessage = "اطلاعات احراز هویت معتبر نیست یا نشست منقضی شده است.";
    internal const string InvalidRequestMessage = "درخواست معتبر نیست.";
    internal const string PasswordChangeRequiredMessage = "برای ادامه باید گذرواژه را تغییر دهید.";

    // A session token is server-generated, opaque, memory-only, and structurally distinct from the
    // legacy 64-character hex access key (prefix + 64 hex characters => 69 chars, not 71-char header).
    internal static bool IsPanelSessionHeader(string? header) =>
        header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) &&
        header.Length > 7 && header.AsSpan(7).StartsWith(SessionTokenPrefix, StringComparison.Ordinal);

    internal static bool TryParseRole(string? value, out StaffRole role)
    {
        switch (value)
        {
            case "owner": role = StaffRole.Owner; return true;
            case "manager": role = StaffRole.Manager; return true;
            case "operator": role = StaffRole.Operator; return true;
            case "accountant": role = StaffRole.Accountant; return true;
            case "support": role = StaffRole.Support; return true;
            default: role = default; return false;
        }
    }
}

// Strict request-shape parsing for the new auth endpoints: malformed JSON, missing fields,
// duplicate keys, unknown fields (including any legacy accessKey/key/token field) => 400.
static class PanelAuthRequests
{
    private static readonly string[] LoginFields = ["username", "password", "role"];
    private static readonly string[] PasswordChangeFields = ["currentPassword", "newPassword"];

    internal static async Task<JsonElement> ReadObjectAsync(HttpContext context, bool allowEmpty = false)
    {
        string text;
        try
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                leaveOpen: true);
            text = await reader.ReadToEndAsync(context.RequestAborted);
        }
        catch (IOException) { throw new PilotException(PanelAuth.InvalidRequestMessage); }
        if (string.IsNullOrWhiteSpace(text))
        {
            if (allowEmpty) return default;
            throw new PilotException(PanelAuth.InvalidRequestMessage);
        }
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new PilotException(PanelAuth.InvalidRequestMessage);
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw new PilotException(PanelAuth.InvalidRequestMessage); }
    }

    internal static PanelLoginRequest ParseLogin(JsonElement body)
    {
        RequireExactFields(body, LoginFields);
        var username = RequireString(body, "username");
        var password = RequireString(body, "password");
        var roleText = RequireString(body, "role");
        if (!PanelAuth.TryParseRole(roleText, out var role)) throw new PilotException(PanelAuth.InvalidRequestMessage);
        return new(username, password, role);
    }

    internal static PanelPasswordChangeRequest ParsePasswordChange(JsonElement body)
    {
        RequireExactFields(body, PasswordChangeFields);
        return new(RequireString(body, "currentPassword"), RequireString(body, "newPassword"));
    }

    internal static async Task ValidateEmptyObjectAsync(HttpContext context)
    {
        var body = await ReadObjectAsync(context, allowEmpty: true);
        if (body.ValueKind == JsonValueKind.Undefined) return;
        foreach (var _ in body.EnumerateObject()) throw new PilotException(PanelAuth.InvalidRequestMessage);
    }

    private static void RequireExactFields(JsonElement body, string[] allowed)
    {
        if (body.ValueKind != JsonValueKind.Object) throw new PilotException(PanelAuth.InvalidRequestMessage);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                throw new PilotException(PanelAuth.InvalidRequestMessage);
        foreach (var name in allowed)
            if (!seen.Contains(name)) throw new PilotException(PanelAuth.InvalidRequestMessage);
    }

    private static string RequireString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new PilotException(PanelAuth.InvalidRequestMessage);
        return value.GetString() ?? throw new PilotException(PanelAuth.InvalidRequestMessage);
    }
}

sealed partial class Pilot
{
    internal static readonly TimeSpan PanelSessionLifetime = TimeSpan.FromHours(12);
    private const int MaxNewPasswordLength = 1024;

    // In-memory session registry (never persisted, cleared by restart). Token hashes are memory-only.
    private sealed record PanelSession(Guid Id, string TokenHashKey, Guid AccountId, long AccountVersion,
        long CredentialVersion, StaffRole Role, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, long ActorKey);

    private readonly Dictionary<string, PanelSession> panelSessionsByTokenHash = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, PanelSession> panelSessionsById = [];
    private readonly Dictionary<long, Guid> panelSessionIdsByActorKey = [];

    // Fixed dummy material so unknown-username, missing-credential and wrong-password attempts run
    // the same slow PBKDF2 verification and return the same generic 401 (no account enumeration).
    private static readonly PanelCredential PanelLoginDummyCredential = new(Guid.Empty, Guid.Empty,
        PanelPasswordHasher.Algorithm, PanelPasswordHasher.DefaultIterations,
        Convert.ToBase64String(new byte[PanelPasswordHasher.SaltBytes]),
        Convert.ToBase64String(new byte[PanelPasswordHasher.HashBytes]),
        true, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    // Role authorization for panel accounts: primary role, or an additional non-Owner role.
    // Owner is authorized only for an Owner-primary account, and an Owner account holds Owner only
    // (Owner is never grantable; additional roles are non-Owner only).
    internal static bool PanelRoleAuthorized(PanelAccount account, StaffRole role)
    {
        if (!Enum.IsDefined(role)) return false;
        if (role == StaffRole.Owner) return account.PrimaryRole == StaffRole.Owner;
        if (account.PrimaryRole == StaffRole.Owner) return false;
        return account.PrimaryRole == role || (account.AdditionalRoles?.Contains(role) ?? false);
    }

    private static string PanelTokenHashKey(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private long AllocatePanelActorKey()
    {
        long key;
        do
        {
            var raw = RandomNumberGenerator.GetBytes(8);
            var magnitude = (long)(BitConverter.ToUInt64(raw, 0) & 0x3FFF_FFFF_FFFF_FFFFUL);
            if (magnitude == 0) magnitude = 1;
            key = -magnitude;
        }
        while (panelSessionIdsByActorKey.ContainsKey(key));
        return key;
    }

    private void RemovePanelSession(Guid sessionId)
    {
        if (!panelSessionsById.Remove(sessionId, out var session)) return;
        panelSessionsByTokenHash.Remove(session.TokenHashKey);
        panelSessionIdsByActorKey.Remove(session.ActorKey);
    }

    private void RemoveOtherPanelSessions(Guid accountId, Guid keepSessionId)
    {
        foreach (var other in panelSessionsById.Values
                     .Where(item => item.AccountId == accountId && item.Id != keepSessionId)
                     .Select(item => item.Id)
                     .ToArray())
            RemovePanelSession(other);
    }

    private (PanelAccount? Account, PanelCredential? Credential) PanelCredentialFor(Guid accountId)
    {
        var account = state.PanelAccounts.FirstOrDefault(item => item.Id == accountId);
        var credential = account is null ? null : state.PanelCredentials.FirstOrDefault(item => item.AccountId == accountId);
        return (account, credential);
    }

    internal PanelAuthLoginResult PanelLogin(string? username, string? password, StaffRole requestedRole)
    {
        lock (gate)
        {
            var normalized = PanelAccountRules.NormalizeUsername(username ?? "");
            var account = normalized.Length == 0
                ? null
                : state.PanelAccounts.FirstOrDefault(item => string.Equals(item.Username, normalized, StringComparison.Ordinal));
            var credential = account is null
                ? null
                : state.PanelCredentials.FirstOrDefault(item => item.AccountId == account.Id);
            // Always perform the slow verification (dummy material when the account/credential is
            // absent) so failures are uniform; only a fully authorized active account succeeds.
            var verified = PanelPasswordHasher.Verify(credential ?? PanelLoginDummyCredential, password);
            if (account is null || credential is null || !verified || !account.Active ||
                !PanelRoleAuthorized(account, requestedRole))
                throw new PanelAuthUnauthorized();
            var now = clock.GetUtcNow();
            var token = PanelAuth.SessionTokenPrefix +
                Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var session = new PanelSession(Guid.NewGuid(), PanelTokenHashKey(token), account.Id, account.Version,
                credential.Version, requestedRole, now, now.Add(PanelSessionLifetime), AllocatePanelActorKey());
            // One session carries exactly the one selected role; no role union and no second picker.
            panelSessionsByTokenHash[session.TokenHashKey] = session;
            panelSessionsById[session.Id] = session;
            panelSessionIdsByActorKey[session.ActorKey] = session.Id;
            return new PanelAuthLoginResult(token, StaffRoleKey(requestedRole), credential.MustChangePassword,
                session.ExpiresAt, new PanelAuthAccountView(account.Id, account.Username, account.DisplayName));
        }
    }

    // Per-request session resolution: token hash lookup + absolute expiry + live active account,
    // account/credential version and selected-role authorization checks. Any failure revokes the
    // session immediately and returns null (generic 401); legacy keys are never consulted here.
    internal PanelSessionAuthentication? AuthenticatePanelSession(string? header)
    {
        if (!PanelAuth.IsPanelSessionHeader(header)) return null;
        lock (gate)
        {
            var token = header![7..];
            if (!panelSessionsByTokenHash.TryGetValue(PanelTokenHashKey(token), out var session)) return null;
            if (clock.GetUtcNow() >= session.ExpiresAt)
            {
                RemovePanelSession(session.Id);
                return null;
            }
            var (account, credential) = PanelCredentialFor(session.AccountId);
            if (account is null || !account.Active || account.Version != session.AccountVersion ||
                credential is null || credential.Version != session.CredentialVersion ||
                !PanelRoleAuthorized(account, session.Role))
            {
                RemovePanelSession(session.Id);
                return null;
            }
            var actor = new StaffAccount(session.ActorKey, session.Role, "", account.Id, session.Id);
            var context = new PanelSessionContext(session.Id, account.Id, account.Username, account.DisplayName,
                session.Role, credential.MustChangePassword, session.IssuedAt, session.ExpiresAt);
            return new PanelSessionAuthentication(actor, context);
        }
    }

    internal PanelAuthSessionResult PanelSessionView(PanelSessionContext session) =>
        new(new PanelAuthAccountView(session.AccountId, session.Username, session.DisplayName),
            StaffRoleKey(session.Role), session.MustChangePassword, session.IssuedAt, session.ExpiresAt);

    internal PanelAuthPasswordChanged PanelChangePassword(Guid sessionId, string? currentPassword, string? newPassword)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            throw new PilotException("گذرواژهٔ جدید باید وارد شود.");
        if (newPassword.Length > MaxNewPasswordLength)
            throw new PilotException("گذرواژهٔ جدید بیش از حد مجاز طولانی است.");
        lock (gate)
        {
            if (!panelSessionsById.TryGetValue(sessionId, out var session) ||
                clock.GetUtcNow() >= session.ExpiresAt)
            {
                RemovePanelSession(sessionId);
                throw new PanelAuthUnauthorized();
            }
            var (account, credential) = PanelCredentialFor(session.AccountId);
            if (account is null || !account.Active || account.Version != session.AccountVersion ||
                credential is null || credential.Version != session.CredentialVersion ||
                !PanelRoleAuthorized(account, session.Role))
            {
                RemovePanelSession(sessionId);
                throw new PanelAuthUnauthorized();
            }
            // Wrong current password: generic 401, never reveals account state; session is kept.
            if (!PanelPasswordHasher.Verify(credential, currentPassword)) throw new PanelAuthUnauthorized();
            if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
                throw new PilotException("گذرواژهٔ جدید باید با گذرواژهٔ فعلی متفاوت باشد.");
            var now = clock.GetUtcNow();
            var updatedAt = now < credential.CreatedAt ? credential.CreatedAt : now;
            var nextVersion = credential.Version + 1;
            var replacement = PanelPasswordHasher.CreateCredential(credential.Id, account.Id, newPassword,
                mustChangePassword: false, version: nextVersion, createdAt: credential.CreatedAt, updatedAt: updatedAt);
            var credentialIndex = state.PanelCredentials.FindIndex(item => item.Id == credential.Id);
            SaveSecurity(() =>
            {
                state.PanelCredentials[credentialIndex] = replacement;
                // Audit records the account/role/version only — never a password, hash or token.
                Log("panel_password_changed", null, null,
                    $"account={account.Id:D};username={account.Username};role={StaffRoleKey(session.Role)};version={nextVersion}");
            });
            // All other sessions of this account are revoked immediately; the current session
            // continues only while the selected role is still authorized for an active account.
            RemoveOtherPanelSessions(account.Id, session.Id);
            var (liveAccount, liveCredential) = PanelCredentialFor(account.Id);
            if (liveAccount is null || !liveAccount.Active || liveCredential is null ||
                liveCredential.Version != nextVersion || !PanelRoleAuthorized(liveAccount, session.Role))
            {
                RemovePanelSession(session.Id);
                throw new PanelAuthUnauthorized();
            }
            var updated = session with { CredentialVersion = nextVersion };
            panelSessionsById[session.Id] = updated;
            panelSessionsByTokenHash[updated.TokenHashKey] = updated;
            return new PanelAuthPasswordChanged(false);
        }
    }

    internal void PanelLogout(Guid sessionId)
    {
        lock (gate)
        {
            if (!panelSessionsById.ContainsKey(sessionId)) throw new PanelAuthUnauthorized();
            RemovePanelSession(sessionId);
        }
    }

    // AUTH-02 internal verification seam (NOT an HTTP route; grants no authority and exposes no
    // action). It applies an authoritative panel account/credential state change on the live
    // instance through the same fail-closed validation/save boundary so immediate per-request
    // revocation (role change, deactivation, credential/account version) can be verified over real
    // HTTP before the approved admin routes of later cards exist. It is reachable only through
    // InternalsVisibleTo tests, never from a request.
    internal void MutatePanelAccountsForVerification(Action<PilotState> mutation)
    {
        lock (gate)
        {
            SaveSecurity(() =>
            {
                mutation(state);
                PanelAccountRules.Validate(state);
            });
        }
    }
}
