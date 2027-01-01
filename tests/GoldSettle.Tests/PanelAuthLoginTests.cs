using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

// AUTH-02 (revision 4.14, 2027-01-01) — real HTTP API + disposable PostgreSQL E2E for the
// username/password login, one server-authorized role per session (first-screen selection only),
// forced one-time temporary password change, absolute 12h non-sliding in-memory sessions, logout,
// generic 401 / no account enumeration and no legacy 64-character key fallback.
// Synthetic fixtures only; the existing 64-character access-key path stays unchanged until AUTH-08.
// Owner E2E-only scope: G4 is NOT RUN; no unit/focused/full backend suite is executed for this card.
public sealed class PanelAuthLoginTests
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly DateTimeOffset CreatedAt = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");
    internal static readonly DateTimeOffset DefaultStart = DateTimeOffset.Parse("2027-01-01T08:00:00Z");

    internal const string OwnerPassword = "Synthetic-Owner-Passphrase-1a2b";
    internal const string OperatorTempPassword = "Synthetic-Temp-Passphrase-3c4d";
    internal const string OperatorNewPassword = "Synthetic-New-Passphrase-5e6f";
    internal const string ManagerPassword = "Synthetic-Manager-Passphrase-7a8b";
    internal const string InactivePassword = "Synthetic-Inactive-Passphrase-9c0d";

    internal static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();

    internal static List<string> DumpPersistedText(string connection)
    {
        var text = new List<string>();
        using var conn = new NpgsqlConnection(connection);
        conn.Open();
        void Add(string sql)
        {
            using var command = new NpgsqlCommand(sql, conn);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                foreach (var value in Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).OfType<string>())
                    text.Add(value);
        }
        Add("""SELECT "SecurityProjection", "MediaProjection", "OriginalSnapshotBase64", "Counts", "SourceSha256", "AttachmentLinksSha256" FROM goldsettle."Checkpoints" """);
        Add("""SELECT "Evidence" FROM goldsettle."Audit" """);
        Add("""SELECT "Evidence" FROM goldsettle."Inbox" """);
        Add("""SELECT "Evidence" FROM goldsettle."Orders" """);
        Add("""SELECT "Evidence" FROM goldsettle."Entries" """);
        Add("""SELECT "Evidence" FROM goldsettle."Jobs" """);
        Add("""SELECT "Evidence" FROM goldsettle."Revisions" """);
        Add("""SELECT "Envelope" FROM goldsettle."Updates" """);
        Add("""SELECT "BusinessKey", "Status" FROM goldsettle."Outbox" """);
        return text;
    }

    internal static void AssertNoSecretsPersisted(string connection, params string[] secrets)
    {
        var persisted = DumpPersistedText(connection);
        Assert.NotEmpty(persisted);
        foreach (var secret in secrets)
        {
            Assert.False(string.IsNullOrEmpty(secret));
            Assert.All(persisted, value =>
            {
                Assert.DoesNotContain(secret, value, StringComparison.Ordinal);
                Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), value, StringComparison.Ordinal);
            });
        }
    }

    // E2E-AUTH02-1: login/role-on-first-screen + generic 401 + no account enumeration + strict
    // request shape (no legacy key field) + session view + two independent one-role sessions.
    [StageFact]
    public async Task PanelAuth_LoginRoleSelectionGenericUnauthorizedAndNoLegacyFallback()
    {
        using var env = new PanelAuthEnvironment();
        var owner = env.AddAccount("owner.demo", "مالک آزمایشی", StaffRole.Owner, [StaffRole.Manager], active: true, mustChangePassword: false, OwnerPassword);
        var op = env.AddAccount("operator.demo", "اپراتور آزمایشی", StaffRole.Operator, [StaffRole.Accountant, StaffRole.Support], active: true, mustChangePassword: true, OperatorTempPassword);
        env.AddAccount("manager.demo", "مدیر آزمایشی", StaffRole.Manager, null, active: true, mustChangePassword: false, ManagerPassword);
        env.AddAccount("inactive.demo", "غیرفعال آزمایشی", StaffRole.Operator, null, active: false, mustChangePassword: false, InactivePassword);
        env.Start();
        var client = env.Client;
        var t0 = env.Clock.GetUtcNow();

        // Owner username/password login with the owner role on the first screen only; Owner account has
        // Owner only even if a non-Owner additional role was persisted (Owner is never grantable).
        var ownerLogin = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("owner.demo", OwnerPassword, "owner"));
        Assert.Equal(HttpStatusCode.OK, ownerLogin.Status);
        Assert.Equal(new[] { "account", "expiresAt", "mustChangePassword", "role", "sessionToken" }, PropertyNames(ownerLogin.Body));
        Assert.Equal(new[] { "displayName", "id", "username" }, PropertyNames(ownerLogin.Body.GetProperty("account")));
        Assert.Equal("owner", ownerLogin.Body.GetProperty("role").GetString());
        Assert.False(ownerLogin.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(owner.Id, ownerLogin.Body.GetProperty("account").GetProperty("id").GetGuid());
        Assert.Equal("owner.demo", ownerLogin.Body.GetProperty("account").GetProperty("username").GetString());
        Assert.Equal("مالک آزمایشی", ownerLogin.Body.GetProperty("account").GetProperty("displayName").GetString());
        var ownerToken = ownerLogin.Body.GetProperty("sessionToken").GetString()!;
        Assert.StartsWith("gsps_", ownerToken, StringComparison.Ordinal);
        Assert.Equal(69, ownerToken.Length);
        Assert.False(ownerToken.Length == 64 && ownerToken.All(Uri.IsHexDigit));
        Assert.Equal(t0.AddHours(12), DateTimeOffset.Parse(ownerLogin.Body.GetProperty("expiresAt").GetString()!));
        Assert.Equal("no-store", ownerLogin.CacheControl);
        Assert.DoesNotContain(OwnerPassword, ownerLogin.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"salt", ownerLogin.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"hash", ownerLogin.Raw, StringComparison.OrdinalIgnoreCase);

        // Generic 401 with an identical body for wrong role, wrong password, unknown username and
        // inactive account (no account/role enumeration); role union is never accepted.
        var ownerWrongRole = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("owner.demo", OwnerPassword, "manager"));
        var wrongPassword = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.demo", "Synthetic-Wrong-Passphrase", "operator"));
        var unknownUsername = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("nobody.demo", OperatorTempPassword, "operator"));
        var opManager = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.demo", OperatorTempPassword, "manager"));
        var opOwner = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.demo", OperatorTempPassword, "owner"));
        var inactive = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("inactive.demo", InactivePassword, "operator"));
        foreach (var failure in new[] { ownerWrongRole, wrongPassword, unknownUsername, opManager, opOwner, inactive })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, failure.Status);
            Assert.Equal(new[] { "error" }, PropertyNames(failure.Body));
            Assert.False(string.IsNullOrWhiteSpace(failure.Body.GetProperty("error").GetString()));
            Assert.Equal(ownerWrongRole.Raw, failure.Raw);
        }
        Assert.DoesNotContain("owner.demo", ownerWrongRole.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("operator.demo", ownerWrongRole.Raw, StringComparison.Ordinal);

        // Additional non-Owner roles are accepted; each session carries exactly the one selected role.
        var opPrimary = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorTempPassword, "operator");
        var opAccountant = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorTempPassword, "accountant");
        var opSupport = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorTempPassword, "support");
        Assert.Equal("operator", opPrimary.GetProperty("role").GetString());
        Assert.Equal("accountant", opAccountant.GetProperty("role").GetString());
        Assert.Equal("support", opSupport.GetProperty("role").GetString());
        Assert.True(opPrimary.GetProperty("mustChangePassword").GetBoolean());
        Assert.True(opAccountant.GetProperty("mustChangePassword").GetBoolean());
        Assert.True(opSupport.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(op.Id, opPrimary.GetProperty("account").GetProperty("id").GetGuid());
        var tokens = new[]
        {
            ownerToken,
            opPrimary.GetProperty("sessionToken").GetString()!,
            opAccountant.GetProperty("sessionToken").GetString()!,
            opSupport.GetProperty("sessionToken").GetString()!
        };
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());

        // Username normalization is server-side (trim + lowercase) and does not change the account id.
        var normalized = await PanelAuthHttp.LoginAsync(client, " Operator.Demo ", OperatorTempPassword, "operator");
        Assert.Equal(op.Id, normalized.GetProperty("account").GetProperty("id").GetGuid());
        Assert.Equal("operator.demo", normalized.GetProperty("account").GetProperty("username").GetString());

        // GET /api/auth/session returns the selected role/account view and never the token or secret.
        var opToken = opPrimary.GetProperty("sessionToken").GetString()!;
        var accountantToken = opAccountant.GetProperty("sessionToken").GetString()!;
        var sessionOp = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: opToken);
        Assert.Equal(HttpStatusCode.OK, sessionOp.Status);
        Assert.Equal(new[] { "account", "expiresAt", "issuedAt", "mustChangePassword", "role" }, PropertyNames(sessionOp.Body));
        Assert.Equal("operator", sessionOp.Body.GetProperty("role").GetString());
        Assert.True(sessionOp.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(op.Id, sessionOp.Body.GetProperty("account").GetProperty("id").GetGuid());
        Assert.Equal(t0, DateTimeOffset.Parse(sessionOp.Body.GetProperty("issuedAt").GetString()!));
        Assert.Equal(t0.AddHours(12), DateTimeOffset.Parse(sessionOp.Body.GetProperty("expiresAt").GetString()!));
        Assert.Equal("no-store", sessionOp.CacheControl);
        Assert.DoesNotContain(opToken, sessionOp.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(OperatorTempPassword, sessionOp.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("salt", sessionOp.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", sessionOp.Raw, StringComparison.OrdinalIgnoreCase);
        var sessionAccountant = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: accountantToken);
        Assert.Equal(HttpStatusCode.OK, sessionAccountant.Status);
        Assert.Equal("accountant", sessionAccountant.Body.GetProperty("role").GetString());
        Assert.Equal(op.Id, sessionAccountant.Body.GetProperty("account").GetProperty("id").GetGuid());

        // 400 for malformed JSON, missing fields, unknown role values and any legacy key/token field
        // (unknown fields are rejected and never fall back to legacy access keys).
        var badRequests = new List<string>
        {
            "{",
            "[]",
            "",
            """{"username":"operator.demo","password":"x"}""",
            """{"username":"operator.demo","role":"operator"}""",
            """{"password":"x","role":"operator"}""",
            """{"username":"operator.demo","password":"x","role":"admin"}""",
            """{"username":"operator.demo","password":"x","role":"Owner"}""",
            """{"username":"operator.demo","password":"x","role":"operator","key":"synthetic"}""",
            """{"username":"operator.demo","password":"x","role":"operator","token":"synthetic"}""",
            """{"username":"operator.demo","password":"x","role":"operator","username":"operator.demo"}"""
        };
        badRequests.Add(JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["username"] = "operator.demo",
            ["password"] = "x",
            ["role"] = "operator",
            ["accessKey"] = BaselineTests.OwnerToken
        }));
        foreach (var body in badRequests)
        {
            var response = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.Status);
            Assert.Equal(new[] { "error" }, PropertyNames(response.Body));
        }

        // A legacy 64-character access key is never accepted by the new auth path (password or header).
        var legacyAsPassword = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("owner.demo", BaselineTests.OwnerToken, "owner"));
        Assert.Equal(HttpStatusCode.Unauthorized, legacyAsPassword.Status);
        var legacyOnSession = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, legacyOnSession.Status);
        var legacyOnLogout = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/logout", "{}", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, legacyOnLogout.Status);
        var legacyOnChange = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            """{"currentPassword":"x","newPassword":"y"}""", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, legacyOnChange.Status);

        // Unknown/legacy-shaped session token on the session endpoint is a generic 401.
        var unknownSession = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: "gsps_" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, unknownSession.Status);
        Assert.Equal(new[] { "error" }, PropertyNames(unknownSession.Body));

        // No session token, password or raw hash material is persisted by login/session handling.
        AssertNoSecretsPersisted(env.Connection, tokens.Concat(new[] { OwnerPassword, OperatorTempPassword }).ToArray());
        AssertNoSecretsPersisted(env.Connection, tokens.Select(token => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))).ToArray());
    }

    // E2E-AUTH02-2: forced one-time temporary password change gate, password change (revokes other
    // sessions, continues current session, no sliding expiry, persisted hash-only credential rotation),
    // generic wrong-current-password 401, logout and absolute 12h expiry boundary — no secrets in
    // persisted state/audit or responses.
    [StageFact]
    public async Task PanelAuth_ForcedChangePasswordChangeLogoutExpiryAndNoSecrets()
    {
        using var env = new PanelAuthEnvironment();
        var op = env.AddAccount("operator.demo", "اپراتور آزمایشی", StaffRole.Operator, [StaffRole.Accountant], active: true, mustChangePassword: true, OperatorTempPassword);
        env.Start();
        var client = env.Client;
        var t0 = env.Clock.GetUtcNow();

        var login = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorTempPassword, "operator");
        Assert.True(login.GetProperty("mustChangePassword").GetBoolean());
        var token1 = login.GetProperty("sessionToken").GetString()!;
        var secondLogin = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorTempPassword, "accountant");
        var token2 = secondLogin.GetProperty("sessionToken").GetString()!;
        Assert.NotEqual(token1, token2);

        // Forced-change gate: every authenticated panel endpoint except session/change/logout is 403.
        foreach (var path in new[] { "/api/state", "/api/customers", "/api/trades", "/api/auth/not-a-route" })
        {
            var blocked = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, path, token: token1);
            if (path == "/api/auth/not-a-route") { Assert.Equal(HttpStatusCode.NotFound, blocked.Status); continue; }
            Assert.Equal(HttpStatusCode.Forbidden, blocked.Status);
            Assert.True(blocked.Body.GetProperty("passwordChangeRequired").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(blocked.Body.GetProperty("error").GetString()));
        }
        var gatedPost = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/demo", "{}", token: token1);
        Assert.Equal(HttpStatusCode.Forbidden, gatedPost.Status);
        Assert.True(gatedPost.Body.GetProperty("passwordChangeRequired").GetBoolean());
        var sessionWhileForced = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token1);
        Assert.Equal(HttpStatusCode.OK, sessionWhileForced.Status);
        Assert.True(sessionWhileForced.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(t0, DateTimeOffset.Parse(sessionWhileForced.Body.GetProperty("issuedAt").GetString()!));
        Assert.Equal(t0.AddHours(12), DateTimeOffset.Parse(sessionWhileForced.Body.GetProperty("expiresAt").GetString()!));

        // Wrong current password: generic 401, account state not revealed, session stays valid.
        var wrongCurrent = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2("Synthetic-Wrong-Current", OperatorNewPassword), token: token1);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCurrent.Status);
        Assert.Equal(new[] { "error" }, PropertyNames(wrongCurrent.Body));
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token1)).Status);

        // Request shape/validation failures: unknown field 400, empty new password 400, unchanged password 400.
        var extraField = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            """{"currentPassword":"x","newPassword":"y","role":"owner"}""", token: token1);
        Assert.Equal(HttpStatusCode.BadRequest, extraField.Status);
        var emptyNew = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(OperatorTempPassword, "   "), token: token1);
        Assert.Equal(HttpStatusCode.BadRequest, emptyNew.Status);
        var samePassword = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(OperatorTempPassword, OperatorTempPassword), token: token1);
        Assert.Equal(HttpStatusCode.BadRequest, samePassword.Status);
        var malformedChange = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change", "{", token: token1);
        Assert.Equal(HttpStatusCode.BadRequest, malformedChange.Status);

        // Advance 11h: session is still valid, non-sliding expiry is unchanged.
        env.Clock.Advance(TimeSpan.FromHours(11));
        Assert.Equal(t0.AddHours(11), env.Clock.GetUtcNow());
        var changed = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(OperatorTempPassword, OperatorNewPassword), token: token1);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.Equal(new[] { "mustChangePassword" }, PropertyNames(changed.Body));
        Assert.False(changed.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.DoesNotContain(OperatorNewPassword, changed.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(OperatorTempPassword, changed.Raw, StringComparison.Ordinal);

        // Other sessions of the account are revoked immediately; the current session continues with
        // the same role and the original absolute expiry (password change does not extend the session).
        var revokedOther = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token2);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedOther.Status);
        var continued = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token1);
        Assert.Equal(HttpStatusCode.OK, continued.Status);
        Assert.False(continued.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("operator", continued.Body.GetProperty("role").GetString());
        Assert.Equal(t0, DateTimeOffset.Parse(continued.Body.GetProperty("issuedAt").GetString()!));
        Assert.Equal(t0.AddHours(12), DateTimeOffset.Parse(continued.Body.GetProperty("expiresAt").GetString()!));
        var stateAfterChange = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token1);
        Assert.Equal(HttpStatusCode.OK, stateAfterChange.Status);
        Assert.Equal("operator", stateAfterChange.Body.GetProperty("role").GetString());

        // The temporary password no longer works; the new password works with the cleared flag.
        var oldPasswordLogin = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.demo", OperatorTempPassword, "operator"));
        Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordLogin.Status);
        var newPasswordLogin = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorNewPassword, "operator");
        Assert.False(newPasswordLogin.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("operator", newPasswordLogin.GetProperty("role").GetString());
        var newPasswordAccountant = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorNewPassword, "accountant");
        Assert.Equal("accountant", newPasswordAccountant.GetProperty("role").GetString());
        var tokenAfterChange = newPasswordLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal(t0.AddHours(23), DateTimeOffset.Parse(newPasswordLogin.GetProperty("expiresAt").GetString()!));

        // Persisted credential is a new hash-only version (version 2, mustChange false); no secret appears.
        using (var connection = new NpgsqlConnection(env.Connection))
        {
            connection.Open();
            using var command = new NpgsqlCommand("""SELECT "SecurityProjection" FROM goldsettle."Checkpoints" """, connection);
            var projection = (string)command.ExecuteScalar()!;
            using var document = JsonDocument.Parse(projection);
            var credential = document.RootElement.GetProperty("panelCredentials").EnumerateArray()
                .Single(item => item.GetProperty("accountId").GetGuid() == op.Id);
            Assert.Equal(2, credential.GetProperty("version").GetInt64());
            Assert.False(credential.GetProperty("mustChangePassword").GetBoolean());
            Assert.Equal("PBKDF2-HMAC-SHA256", credential.GetProperty("algorithm").GetString());
            Assert.NotEmpty(credential.GetProperty("saltBase64").GetString()!);
            Assert.NotEmpty(credential.GetProperty("hashBase64").GetString()!);
        }
        AssertNoSecretsPersisted(env.Connection, OperatorTempPassword, OperatorNewPassword, token1, token2,
            newPasswordLogin.GetProperty("sessionToken").GetString()!, newPasswordAccountant.GetProperty("sessionToken").GetString()!);
        Assert.Contains(DumpPersistedText(env.Connection),
            value => value.Contains("panel_password_changed", StringComparison.Ordinal) && value.Contains(op.Id.ToString("D"), StringComparison.Ordinal) && value.Contains("operator.demo", StringComparison.Ordinal));
        Assert.DoesNotContain(DumpPersistedText(env.Connection), value => value.Contains(OperatorNewPassword, StringComparison.Ordinal) || value.Contains(OperatorTempPassword, StringComparison.Ordinal));

        // Absolute 12h boundary (non-sliding): at exactly issuedAt+12h the session is expired even
        // though it was used at +11h; a new login afterwards creates a fresh absolute 12h session.
        env.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(t0.AddHours(12), env.Clock.GetUtcNow());
        var expiredSession = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token1);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredSession.Status);
        Assert.Equal(new[] { "error" }, PropertyNames(expiredSession.Body));
        var expiredState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token1);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredState.Status);
        var relogin = await PanelAuthHttp.LoginAsync(client, "operator.demo", OperatorNewPassword, "operator");
        Assert.Equal(t0.AddHours(24), DateTimeOffset.Parse(relogin.GetProperty("expiresAt").GetString()!));
        var tokenRelogin = relogin.GetProperty("sessionToken").GetString()!;
        // Sessions created at +11h remain valid at +12h (they have their own absolute deadline).
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenAfterChange)).Status);

        // Logout: body validation then immediate revocation; logout is the only way to switch roles.
        var badLogout = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/logout", """{"role":"owner"}""", token: tokenRelogin);
        Assert.Equal(HttpStatusCode.BadRequest, badLogout.Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenRelogin)).Status);
        var logout = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/logout", "{}", token: tokenRelogin);
        Assert.Equal(HttpStatusCode.NoContent, logout.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenRelogin)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: tokenRelogin)).Status);
        var secondLogout = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/logout", "{}", token: tokenRelogin);
        Assert.Equal(HttpStatusCode.Unauthorized, secondLogout.Status);
    }
}

internal sealed class PanelAuthTestClock(DateTimeOffset start) : TimeProvider
{
    private readonly object sync = new();
    private DateTimeOffset now = start;
    public override DateTimeOffset GetUtcNow() { lock (sync) return now; }
    internal void Advance(TimeSpan by) { lock (sync) now += by; }
}

internal sealed class PanelAuthEnvironment : IDisposable
{
    private sealed record Seed(PanelAccount Account, bool MustChangePassword, string Password);

    private readonly StageTests.StageSandbox sandbox = new();
    private readonly List<Seed> seeds = [];
    private readonly PanelAuthTestClock clock;
    private string? previousConfig;
    private WebApplicationFactory<Program>? factory;
    private bool started;

    internal PanelAuthTestClock Clock => clock;
    internal string Connection => sandbox.Connection;
    internal string DataPath => sandbox.Root;
    internal HttpClient Client { get; private set; } = null!;
    internal Pilot Pilot => factory!.Services.GetRequiredService<Pilot>();

    internal PanelAuthEnvironment(DateTimeOffset? start = null) =>
        clock = new PanelAuthTestClock(start ?? PanelAuthLoginTests.DefaultStart);

    internal PanelAccount AddAccount(string username, string displayName, StaffRole primaryRole, StaffRole[]? additionalRoles,
        bool active, bool mustChangePassword, string password)
    {
        Assert.False(started, "Accounts must be added before Start().");
        var account = new PanelAccount(Guid.NewGuid(), PanelAccountRules.NormalizeUsername(username), displayName,
            primaryRole, additionalRoles, active, 1, PanelAuthLoginTests.CreatedAt, PanelAuthLoginTests.CreatedAt);
        seeds.Add(new(account, mustChangePassword, password));
        return account;
    }

    internal void Start()
    {
        Assert.False(started, "Environment already started.");
        started = true;
        var snapshotPath = sandbox.Snapshot();
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(snapshotPath), PanelAuthLoginTests.Json)!;
        foreach (var seed in seeds)
        {
            state.PanelAccounts.Add(seed.Account);
            state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), seed.Account.Id,
                seed.Password, seed.MustChangePassword, version: 1, createdAt: PanelAuthLoginTests.CreatedAt));
        }
        File.WriteAllText(snapshotPath, JsonSerializer.Serialize(state, PanelAuthLoginTests.Json));
        LegacyStage.Import(sandbox.Connection, snapshotPath);
        StartHost(activate: true);
    }

    // Simulates an application restart over the same persisted database: the previous host (and its
    // in-memory session registry) is disposed and a new host is created with fresh in-memory state.
    internal void Restart()
    {
        factory?.Dispose();
        factory = null;
        Client?.Dispose();
        StartHost(activate: false);
    }

    private void StartHost(bool activate)
    {
        var settings = new PilotSettings
        {
            DataPath = DataPath,
            StoreConnection = Connection,
            ActivateStagedStore = activate,
            Staff = [BaselineTests.OwnerAccount]
        };
        previousConfig ??= Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        var configPath = Path.Combine(DataPath, "host-config.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(settings, PanelAuthLoginTests.Json));
        Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", configPath);
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            }));
        Client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
    }

    public void Dispose()
    {
        try { Client?.Dispose(); } catch (ObjectDisposedException) { }
        try { factory?.Dispose(); } catch (ObjectDisposedException) { }
        Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", previousConfig);
        sandbox.Dispose();
    }
}

internal static class PanelAuthHttp
{
    internal static string LoginJson(string username, string password, string role) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["username"] = username,
            ["password"] = password,
            ["role"] = role
        });

    internal static string LoginJson2(string currentPassword, string newPassword) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["currentPassword"] = currentPassword,
            ["newPassword"] = newPassword
        });

    internal static async Task<(HttpStatusCode Status, string Raw, JsonElement Body, string? CacheControl)> SendAsync(
        HttpClient client, HttpMethod method, string path, string? body = null, string? token = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement parsed = default;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var document = JsonDocument.Parse(raw);
                parsed = document.RootElement.Clone();
            }
            catch (JsonException) { }
        }
        var cacheControl = response.Headers.TryGetValues("Cache-Control", out var values) ? string.Join(",", values) : null;
        return (response.StatusCode, raw, parsed, cacheControl);
    }

    internal static async Task<JsonElement> LoginAsync(HttpClient client, string username, string password, string role)
    {
        var response = await SendAsync(client, HttpMethod.Post, "/api/auth/login", LoginJson(username, password, role));
        Assert.Equal(HttpStatusCode.OK, response.Status);
        return response.Body;
    }
}
