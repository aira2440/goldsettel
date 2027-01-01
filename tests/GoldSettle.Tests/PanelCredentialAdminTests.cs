using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

// AUTH-04 (revision 4.17, 2027-01-01) — real HTTP API + disposable PostgreSQL E2E for the panel
// account credential lifecycle, additional non-Owner roles and explicit customer/group scope
// admin backend with the owner-approved in-panel independent Manager approval channel.
// Synthetic data only; real ASP.NET HTTP pipeline (WebApplicationFactory<Program> through
// UseRouting/auth middleware/routes) and real PostgreSQL 18 task database (V01) via
// PanelAuthEnvironment. Owner E2E-only scope: G4 is NOT RUN; no unit, focused or full backend
// suite is executed for this card. No legacy access-key issuance/fallback for panel accounts.
public sealed class PanelCredentialAdminTests
{
    private const string OwnerPassword = "Synthetic-Admin-Owner-pass-1a2b";
    private const string ManagerPassword = "Synthetic-Admin-Manager-pass-3c4d";
    private const string Manager2Password = "Synthetic-Admin-Manager2-pass-5e6f";
    private const string OperatorPassword = "Synthetic-Admin-Operator-pass-7a8b";
    private const string AccountantPassword = "Synthetic-Admin-Accountant-pass-9c0d";
    private const string SupportPassword = "Synthetic-Admin-Support-pass-2e4f";

    private const string OwnerDisplay = "مالک آزمایشی مدیریت حساب";
    private const string ManagerDisplay = "مدیر آزمایشی مدیریت حساب";
    private const string Manager2Display = "مدیر دوم آزمایشی مدیریت حساب";
    private const string OperatorDisplay = "اپراتور آزمایشی مدیریت حساب";
    private const string AccountantDisplay = "حساب‌دار آزمایشی مدیریت حساب";
    private const string SupportDisplay = "پشتیبان آزمایشی مدیریت حساب";

    private const string CreateLabel = "ایجاد حساب پنل";
    private const string UpdateLabel = "ویرایش حساب پنل";
    private const string ResetLabel = "بازنشانی گذرواژهٔ حساب پنل";
    private const string DisableLabel = "غیرفعال‌سازی حساب پنل";
    private const string EnableLabel = "فعال‌سازی حساب پنل";
    private const string InPanelError = "تأیید مستقل توسط مدیر دیگر در پنل لازم است.";
    private const string TelegramRequiredError = "برای تأیید این عملیات، ربات تلگرام باید فعال باشد.";
    private const string ForbiddenError = "دسترسی مجاز نیست.";
    private const string InvalidRequestError = "درخواست معتبر نیست.";
    private const string AccountsRoute = "/api/panel-accounts";

    private static readonly string[] AccountViewProperties =
    [
        "active", "additionalRoles", "createdAt", "customerScope", "displayName", "groupScope",
        "hasCredential", "id", "mustChangePassword", "primaryRole", "updatedAt", "username", "version"
    ];

    private readonly record struct HttpResult(HttpStatusCode Status, string Raw, JsonElement Body, string? CacheControl);

    private sealed class AdminEnv : IDisposable
    {
        internal PanelAuthEnvironment Environment { get; } = new();
        internal PanelAccount Owner { get; }
        internal PanelAccount Manager { get; }
        internal PanelAccount Manager2 { get; }
        internal PanelAccount Operator { get; }
        internal PanelAccount Accountant { get; }
        internal PanelAccount Support { get; }
        internal HttpClient Client => Environment.Client;
        internal PanelAuthTestClock Clock => Environment.Clock;
        internal string Connection => Environment.Connection;
        internal Pilot Pilot => Environment.Pilot;

        internal AdminEnv()
        {
            Owner = Environment.AddAccount("owner.admin", OwnerDisplay, StaffRole.Owner, null, true, false, OwnerPassword);
            Manager = Environment.AddAccount("manager.admin", ManagerDisplay, StaffRole.Manager, null, true, false, ManagerPassword);
            Manager2 = Environment.AddAccount("manager2.admin", Manager2Display, StaffRole.Manager, null, true, false, Manager2Password);
            Operator = Environment.AddAccount("operator.admin", OperatorDisplay, StaffRole.Operator, null, true, false, OperatorPassword);
            Accountant = Environment.AddAccount("accountant.admin", AccountantDisplay, StaffRole.Accountant, null, true, false, AccountantPassword);
            Support = Environment.AddAccount("support.admin", SupportDisplay, StaffRole.Support, null, true, false, SupportPassword);
            Environment.Start();
        }

        public void Dispose() => Environment.Dispose();
    }

    private static async Task<HttpResult> Send(HttpClient client, HttpMethod method, string path, string? body = null,
        string? token = null, Guid? approvalId = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (approvalId is { } id) request.Headers.Add("X-GoldSettle-Approval", id.ToString());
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
        return new(response.StatusCode, raw, parsed, cacheControl);
    }

    private static async Task<string> LoginToken(AdminEnv env, string username, string password, string role) =>
        (await PanelAuthHttp.LoginAsync(env.Client, username, password, role)).GetProperty("sessionToken").GetString()!;

    private static string Json(object payload) => JsonSerializer.Serialize(payload);

    private static JsonElement Item(HttpResult list, string username) =>
        Assert.Single(list.Body.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("username").GetString() == username).Clone();

    private static async Task<JsonElement> ListItem(AdminEnv env, string token, string username)
    {
        var list = await Send(env.Client, HttpMethod.Get, AccountsRoute, token: token);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        return Item(list, username);
    }

    private static void AssertAccountViewShape(JsonElement view)
    {
        Assert.Equal(AccountViewProperties, PanelAuthLoginTests.PropertyNames(view));
        Assert.Equal(JsonValueKind.String, view.GetProperty("id").ValueKind);
        Assert.Equal(JsonValueKind.Array, view.GetProperty("additionalRoles").ValueKind);
        Assert.Equal(JsonValueKind.Array, view.GetProperty("customerScope").ValueKind);
        Assert.Equal(JsonValueKind.Array, view.GetProperty("groupScope").ValueKind);
    }

    private static void AssertNoAccountSecretMaterial(string raw, params string[] secrets)
    {
        foreach (var forbidden in new[] { "\"hash", "\"salt", "PBKDF2", "\"algorithm", "\"iterations", "accessKey", "\"key\"", "telegramUserId" })
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        foreach (var secret in secrets)
            Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
    }

    // In-panel challenge response: 403, no Telegram command or secret; returns the approval id.
    private static Guid ExpectChallenge(HttpResult response, string expectedAction, DateTimeOffset now)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal("no-store", response.CacheControl);
        Assert.Equal(new[] { "approval", "approvalRequired", "error" }, PanelAuthLoginTests.PropertyNames(response.Body));
        Assert.True(response.Body.GetProperty("approvalRequired").GetBoolean());
        Assert.Equal(InPanelError, response.Body.GetProperty("error").GetString());
        var approval = response.Body.GetProperty("approval");
        Assert.Equal(new[] { "action", "expires", "id" }, PanelAuthLoginTests.PropertyNames(approval));
        Assert.False(approval.TryGetProperty("command", out _));
        Assert.Equal(expectedAction, approval.GetProperty("action").GetString());
        Assert.Equal(now.AddMinutes(3), DateTimeOffset.Parse(approval.GetProperty("expires").GetString()!));
        var id = approval.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.DoesNotContain("/approve", response.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("command", response.Raw, StringComparison.OrdinalIgnoreCase);
        return id;
    }

    // Starts the exact-intent in-panel challenge, verifies the independent Manager inbox lists it and
    // the Manager approves it, then retries the identical request with the approval id.
    private static async Task<HttpResult> ApproveAndRetry(AdminEnv env, string requesterToken, string approverToken,
        HttpMethod method, string path, string body, string expectedAction)
    {
        var start = await Send(env.Client, method, path, body, requesterToken);
        var id = ExpectChallenge(start, expectedAction, env.Clock.GetUtcNow());
        var inbox = await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: approverToken);
        Assert.Equal(HttpStatusCode.OK, inbox.Status);
        var item = Assert.Single(inbox.Body.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == id).Clone();
        Assert.Equal(expectedAction, item.GetProperty("operation").GetString());
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.DoesNotContain("code", inbox.Raw, StringComparison.OrdinalIgnoreCase);
        var approve = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id}/approve", "{}", approverToken);
        Assert.Equal(HttpStatusCode.NoContent, approve.Status);
        return await Send(env.Client, method, path, body, requesterToken, id);
    }

    private static async Task<HttpResult> CreateAccount(AdminEnv env, string ownerToken, string managerToken,
        string username, string displayName, string primaryRole, string[]? additionalRoles = null,
        string[]? customerScope = null, long[]? groupScope = null)
    {
        var body = Json(new Dictionary<string, object?>
        {
            ["username"] = username,
            ["displayName"] = displayName,
            ["primaryRole"] = primaryRole,
            ["additionalRoles"] = additionalRoles ?? [],
            ["customerScope"] = customerScope ?? [],
            ["groupScope"] = groupScope ?? []
        });
        var result = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post, AccountsRoute, body, CreateLabel);
        Assert.Equal(HttpStatusCode.Created, result.Status);
        return result;
    }

    private static async Task<string> ForceChange(AdminEnv env, string username, string temporaryPassword, string newPassword, string role)
    {
        var login = await PanelAuthHttp.LoginAsync(env.Client, username, temporaryPassword, role);
        Assert.True(login.GetProperty("mustChangePassword").GetBoolean());
        var token = login.GetProperty("sessionToken").GetString()!;
        var change = await PanelAuthHttp.SendAsync(env.Client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(temporaryPassword, newPassword), token);
        Assert.Equal(HttpStatusCode.OK, change.Status);
        Assert.False(change.Body.GetProperty("mustChangePassword").GetBoolean());
        return token;
    }

    private static string[] AuditRows(HttpResult ownerState, string kind) =>
        ownerState.Body.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == kind)
            .Select(row => row.GetProperty("outcome").GetString()!)
            .ToArray();

    // E2E-AUTH04-1: full credential/role/scope lifecycle through the real API + disposable PG:
    // temporary password shown once / hash only / forced change, additional non-Owner roles,
    // explicit customer/group scope, update/reset/disable/enable, immediate session revocation,
    // audit without secrets and persistence across restart.
    [StageFact]
    public async Task Auth04_CreateLifecycleTempPasswordHashOnlyForcedChangeResetDisableEnableAndAudit()
    {
        using var env = new AdminEnv();
        var ownerToken = await LoginToken(env, "owner.admin", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.admin", ManagerPassword, "manager");

        // Owner-only listing view: all seeded panel accounts, no secret/hash/key/Telegram fields.
        var initial = await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, initial.Status);
        Assert.Equal("no-store", initial.CacheControl);
        Assert.Equal(new[] { "items" }, PanelAuthLoginTests.PropertyNames(initial.Body));
        var seeded = initial.Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(6, seeded.Length);
        Assert.All(seeded, AssertAccountViewShape);
        AssertNoAccountSecretMaterial(initial.Raw);
        var seededOwner = Item(initial, "owner.admin");
        Assert.Equal("owner", seededOwner.GetProperty("primaryRole").GetString());
        Assert.True(seededOwner.GetProperty("active").GetBoolean());
        Assert.True(seededOwner.GetProperty("hasCredential").GetBoolean());
        Assert.Empty(seededOwner.GetProperty("customerScope").EnumerateArray());

        // Create (sensitive): Owner session receives an in-panel challenge (no Telegram command);
        // after the independent Manager approves, the exact retry creates the account and returns the
        // server-generated one-time temporary password once.
        var createBody = Json(new Dictionary<string, object?>
        {
            ["username"] = "  Operator.New  ",
            ["displayName"] = " اپراتور تازه ",
            ["primaryRole"] = "operator",
            ["additionalRoles"] = new[] { "accountant", "support" },
            ["customerScope"] = new[] { "0012", " 0021 " },
            ["groupScope"] = new[] { -1201 },
            ["telegramUserId"] = 999
        });
        // Unknown field (telegramUserId) is rejected by the strict route parser after the exact-intent
        // approval is consumed; nothing is created.
        var unknownField = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post, AccountsRoute, createBody, CreateLabel);
        Assert.Equal(HttpStatusCode.BadRequest, unknownField.Status);
        Assert.Equal(InvalidRequestError, unknownField.Body.GetProperty("error").GetString());
        Assert.Equal(6, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());

        var created = await CreateAccount(env, ownerToken, managerToken, "  Operator.New  ", " اپراتور تازه ",
            "operator", ["accountant", "support"], ["0012", " 0021 "], [-1201]);
        Assert.Equal(new[] { "account", "temporaryPassword" }, PanelAuthLoginTests.PropertyNames(created.Body));
        var temporaryPassword = created.Body.GetProperty("temporaryPassword").GetString()!;
        Assert.Matches(@"\A[A-Za-z0-9_-]{32}\z", temporaryPassword);
        var accountView = created.Body.GetProperty("account");
        AssertAccountViewShape(accountView);
        AssertNoAccountSecretMaterial(created.Raw);
        Assert.Single(created.Raw.Split(temporaryPassword, StringSplitOptions.None)[1..]);
        var accountId = accountView.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, accountId);
        Assert.Equal("operator.new", accountView.GetProperty("username").GetString());
        Assert.Equal("اپراتور تازه", accountView.GetProperty("displayName").GetString());
        Assert.Equal("operator", accountView.GetProperty("primaryRole").GetString());
        Assert.Equal(new[] { "accountant", "support" },
            accountView.GetProperty("additionalRoles").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(new[] { "0012", "0021" },
            accountView.GetProperty("customerScope").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(new[] { -1201L },
            accountView.GetProperty("groupScope").EnumerateArray().Select(item => item.GetInt64()).ToArray());
        Assert.True(accountView.GetProperty("active").GetBoolean());
        Assert.True(accountView.GetProperty("hasCredential").GetBoolean());
        Assert.True(accountView.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(1, accountView.GetProperty("version").GetInt64());
        var createdAt = DateTimeOffset.Parse(accountView.GetProperty("createdAt").GetString()!);
        Assert.Equal(env.Clock.GetUtcNow(), createdAt);
        Assert.Equal(createdAt, DateTimeOffset.Parse(accountView.GetProperty("updatedAt").GetString()!));

        // The one-time password is never listed again; listing exposes only the hash-backed status.
        var listed = await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken);
        Assert.Equal(7, listed.Body.GetProperty("items").GetArrayLength());
        var listedAccount = Item(listed, "operator.new");
        AssertAccountViewShape(listedAccount);
        Assert.Equal(accountId, listedAccount.GetProperty("id").GetGuid());
        Assert.True(listedAccount.GetProperty("hasCredential").GetBoolean());
        Assert.True(listedAccount.GetProperty("mustChangePassword").GetBoolean());
        AssertNoAccountSecretMaterial(listed.Raw, temporaryPassword, OwnerPassword, ManagerPassword);

        // Only PBKDF2 hash material is persisted and the audit row carries no secret.
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, temporaryPassword, ownerToken, managerToken);
        var persisted = PanelAuthLoginTests.DumpPersistedText(env.Connection);
        Assert.Contains(persisted, text => text.Contains("PBKDF2-HMAC-SHA256", StringComparison.Ordinal));
        Assert.DoesNotContain(persisted, text => text.Contains(temporaryPassword, StringComparison.Ordinal));
        var stored = env.Pilot.Snapshot().PanelAccounts.Single(item => item.Id == accountId);
        Assert.Equal(new[] { "0012", "0021" }, stored.CustomerScope ?? []);
        Assert.Equal(new[] { -1201L }, stored.GroupScope ?? []);
        Assert.NotNull(env.Pilot.Snapshot().PanelCredentials.Single(item => item.AccountId == accountId));
        var ownerState = await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken);
        Assert.Contains(AuditRows(ownerState, "panel_account_created"),
            row => row.Contains($"account={accountId:D}", StringComparison.Ordinal) &&
                row.Contains("username=operator.new", StringComparison.Ordinal) &&
                row.Contains("role=operator", StringComparison.Ordinal));
        Assert.DoesNotContain(AuditRows(ownerState, "panel_account_created"), row => row.Contains(temporaryPassword, StringComparison.Ordinal));

        // Forced change on first login: only session/password-change/logout are allowed; the selected
        // role must be server-authorized (primary or additional non-Owner; Owner/Manager rejected).
        foreach (var (role, expected) in new[] { ("manager", HttpStatusCode.Unauthorized), ("owner", HttpStatusCode.Unauthorized) })
        {
            var denied = await Send(env.Client, HttpMethod.Post, "/api/auth/login",
                PanelAuthHttp.LoginJson("operator.new", temporaryPassword, role));
            Assert.Equal(expected, denied.Status);
        }
        var tempLogin = await PanelAuthHttp.LoginAsync(env.Client, "operator.new", temporaryPassword, "operator");
        Assert.True(tempLogin.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("operator", tempLogin.GetProperty("role").GetString());
        var tempToken = tempLogin.GetProperty("sessionToken").GetString()!;
        var gatedList = await Send(env.Client, HttpMethod.Get, AccountsRoute, token: tempToken);
        Assert.Equal(HttpStatusCode.Forbidden, gatedList.Status);
        Assert.True(gatedList.Body.GetProperty("passwordChangeRequired").GetBoolean());
        var gatedState = await Send(env.Client, HttpMethod.Get, "/api/state", token: tempToken);
        Assert.Equal(HttpStatusCode.Forbidden, gatedState.Status);
        Assert.True(gatedState.Body.GetProperty("passwordChangeRequired").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: tempToken)).Status);
        const string OperatorNewPassword = "Synthetic-New-Operator-pass-a1b2";
        var changed = await PanelAuthHttp.SendAsync(env.Client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(temporaryPassword, OperatorNewPassword), tempToken);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.False(changed.Body.GetProperty("mustChangePassword").GetBoolean());
        var session = await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: tempToken);
        Assert.Equal(HttpStatusCode.OK, session.Status);
        Assert.False(session.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.new", temporaryPassword, "operator"))).Status);
        var operatorToken = await LoginToken(env, "operator.new", OperatorNewPassword, "operator");
        var accountantToken = await LoginToken(env, "operator.new", OperatorNewPassword, "accountant");
        var supportToken = await LoginToken(env, "operator.new", OperatorNewPassword, "support");

        // Update (sensitive): display name, additional non-Owner roles and explicit scope; the account
        // version advances and every existing session is revoked immediately.
        var updateBody = Json(new Dictionary<string, object?>
        {
            ["displayName"] = "اپراتور ویرایش‌شده",
            ["additionalRoles"] = new[] { "accountant" },
            ["customerScope"] = new[] { "0012" },
            ["groupScope"] = new[] { -1201 },
            ["expectedVersion"] = 1
        });
        var updated = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put, $"{AccountsRoute}/{accountId}", updateBody, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, updated.Status);
        Assert.Equal(new[] { "account" }, PanelAuthLoginTests.PropertyNames(updated.Body));
        var updatedView = updated.Body.GetProperty("account");
        Assert.Equal("اپراتور ویرایش‌شده", updatedView.GetProperty("displayName").GetString());
        Assert.Equal(new[] { "accountant" }, updatedView.GetProperty("additionalRoles").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(new[] { "0012" }, updatedView.GetProperty("customerScope").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(2, updatedView.GetProperty("version").GetInt64());
        Assert.False(updatedView.GetProperty("mustChangePassword").GetBoolean());
        foreach (var revoked in new[] { operatorToken, accountantToken, supportToken, tempToken })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: revoked)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/state", token: revoked)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.new", OperatorNewPassword, "support"))).Status);
        var operatorToken2 = await LoginToken(env, "operator.new", OperatorNewPassword, "operator");
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: operatorToken2)).Status);

        // Explicit scope and additional roles can be cleared; empty scope is stored as null (no
        // implicit all-groups/all-customers scope placeholder).
        var clearBody = Json(new Dictionary<string, object?>
        {
            ["additionalRoles"] = Array.Empty<string>(),
            ["customerScope"] = Array.Empty<string>(),
            ["groupScope"] = Array.Empty<long>(),
            ["expectedVersion"] = 2
        });
        var cleared = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put, $"{AccountsRoute}/{accountId}", clearBody, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, cleared.Status);
        Assert.Empty(cleared.Body.GetProperty("account").GetProperty("additionalRoles").EnumerateArray());
        Assert.Empty(cleared.Body.GetProperty("account").GetProperty("customerScope").EnumerateArray());
        Assert.Empty(cleared.Body.GetProperty("account").GetProperty("groupScope").EnumerateArray());
        Assert.Equal(3, cleared.Body.GetProperty("account").GetProperty("version").GetInt64());
        var clearedStored = env.Pilot.Snapshot().PanelAccounts.Single(item => item.Id == accountId);
        Assert.Null(clearedStored.AdditionalRoles);
        Assert.Null(clearedStored.CustomerScope);
        Assert.Null(clearedStored.GroupScope);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: operatorToken2)).Status);

        // Credential reset (sensitive): new one-time temporary password, prior credential invalidated,
        // all sessions revoked immediately, MustChangePassword forced again.
        var operatorToken3 = await LoginToken(env, "operator.new", OperatorNewPassword, "operator");
        var reset = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/credential/reset", Json(new Dictionary<string, object?> { ["expectedVersion"] = 3 }), ResetLabel);
        Assert.Equal(HttpStatusCode.OK, reset.Status);
        Assert.Equal(new[] { "account", "temporaryPassword" }, PanelAuthLoginTests.PropertyNames(reset.Body));
        var resetTemp = reset.Body.GetProperty("temporaryPassword").GetString()!;
        Assert.Matches(@"\A[A-Za-z0-9_-]{32}\z", resetTemp);
        Assert.NotEqual(temporaryPassword, resetTemp);
        AssertNoAccountSecretMaterial(reset.Raw);
        Assert.Single(reset.Raw.Split(resetTemp, StringSplitOptions.None)[1..]);
        var resetView = reset.Body.GetProperty("account");
        Assert.True(resetView.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(4, resetView.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: operatorToken3)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.new", OperatorNewPassword, "operator"))).Status);
        var resetLogin = await PanelAuthHttp.LoginAsync(env.Client, "operator.new", resetTemp, "operator");
        Assert.True(resetLogin.GetProperty("mustChangePassword").GetBoolean());
        const string OperatorResetPassword = "Synthetic-Reset-Operator-pass-c3d4";
        var resetToken = await ForceChange(env, "operator.new", resetTemp, OperatorResetPassword, "operator");
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: resetToken)).Status);

        // Disable (sensitive): session revoked immediately, login generic 401; repeat/stale are 409.
        var disableBody = Json(new Dictionary<string, object?> { ["expectedVersion"] = 4 });
        var disabled = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/disable", disableBody, DisableLabel);
        Assert.Equal(HttpStatusCode.OK, disabled.Status);
        var disabledView = disabled.Body.GetProperty("account");
        Assert.False(disabledView.GetProperty("active").GetBoolean());
        Assert.True(disabledView.GetProperty("hasCredential").GetBoolean());
        Assert.Equal(5, disabledView.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: resetToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/state", token: resetToken)).Status);
        var inactiveLogin = await Send(env.Client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("operator.new", OperatorResetPassword, "operator"));
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveLogin.Status);
        Assert.True(inactiveLogin.Body.TryGetProperty("error", out _));
        // Stale version conflict and already-inactive state conflict.
        var staleDisable = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/disable", disableBody, DisableLabel);
        Assert.Equal(HttpStatusCode.Conflict, staleDisable.Status);
        var alreadyDisabled = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/disable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 5 }), DisableLabel);
        Assert.Equal(HttpStatusCode.Conflict, alreadyDisabled.Status);
        Assert.Equal("حساب پنل غیرفعال است.", alreadyDisabled.Body.GetProperty("error").GetString());

        // Enable (sensitive): reactivation restores login with the same credential and never clears
        // MustChangePassword or recreates/removes the credential.
        var enabled = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/enable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 5 }), EnableLabel);
        Assert.Equal(HttpStatusCode.OK, enabled.Status);
        var enabledView = enabled.Body.GetProperty("account");
        Assert.True(enabledView.GetProperty("active").GetBoolean());
        Assert.True(enabledView.GetProperty("hasCredential").GetBoolean());
        Assert.False(enabledView.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(6, enabledView.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{accountId}/enable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 5 }), EnableLabel)).Status);
        var enabledToken = await LoginToken(env, "operator.new", OperatorResetPassword, "operator");
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: enabledToken)).Status);

        // Reactivation does not bypass MustChangePassword and never recreates/removes a credential:
        // an account still holding its one-time temporary password stays forced-change gated after
        // disable + enable and its credential/version content is preserved.
        var tempCreate = await CreateAccount(env, ownerToken, managerToken, "operator.temp", "اپراتور موقت",
            "operator", null, ["0012"], null);
        var tempAccountId = tempCreate.Body.GetProperty("account").GetProperty("id").GetGuid();
        var pendingTemp = tempCreate.Body.GetProperty("temporaryPassword").GetString()!;
        var credentialsBefore = env.Pilot.Snapshot().PanelCredentials.Single(item => item.AccountId == tempAccountId);
        var tempDisabled = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{tempAccountId}/disable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 1 }), DisableLabel);
        Assert.Equal(HttpStatusCode.OK, tempDisabled.Status);
        var tempEnabled = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{tempAccountId}/enable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 2 }), EnableLabel);
        Assert.Equal(HttpStatusCode.OK, tempEnabled.Status);
        Assert.True(tempEnabled.Body.GetProperty("account").GetProperty("mustChangePassword").GetBoolean());
        Assert.True(tempEnabled.Body.GetProperty("account").GetProperty("hasCredential").GetBoolean());
        var credentialsAfter = env.Pilot.Snapshot().PanelCredentials.Single(item => item.AccountId == tempAccountId);
        Assert.Equal(credentialsBefore with { }, credentialsAfter);
        var tempEnabledLogin = await PanelAuthHttp.LoginAsync(env.Client, "operator.temp", pendingTemp, "operator");
        Assert.True(tempEnabledLogin.GetProperty("mustChangePassword").GetBoolean());
        var tempEnabledToken = tempEnabledLogin.GetProperty("sessionToken").GetString()!;
        var tempGated = await Send(env.Client, HttpMethod.Get, "/api/state", token: tempEnabledToken);
        Assert.Equal(HttpStatusCode.Forbidden, tempGated.Status);
        Assert.True(tempGated.Body.GetProperty("passwordChangeRequired").GetBoolean());

        // Audit: lifecycle rows present with account id/username and no password/token/hash material.
        ownerState = await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken);
        Assert.Contains(AuditRows(ownerState, "panel_account_updated"),
            row => row.Contains($"account={accountId:D}", StringComparison.Ordinal) && row.Contains("version=2", StringComparison.Ordinal));
        // The forced first-login change advanced the credential from v1 to v2, so the admin reset
        // issues credential v3 (new salted hash, MustChangePassword=true).
        Assert.Contains(AuditRows(ownerState, "panel_account_credential_reset"),
            row => row.Contains($"account={accountId:D}", StringComparison.Ordinal) && row.Contains("credentialVersion=3", StringComparison.Ordinal));
        Assert.Contains(AuditRows(ownerState, "panel_account_disabled"),
            row => row.Contains($"account={accountId:D}", StringComparison.Ordinal));
        Assert.Contains(AuditRows(ownerState, "panel_account_enabled"),
            row => row.Contains($"account={accountId:D}", StringComparison.Ordinal));
        var allAudit = ownerState.Raw;
        foreach (var secret in new[] { temporaryPassword, resetTemp, OperatorNewPassword, OperatorResetPassword, OwnerPassword, ManagerPassword })
            Assert.DoesNotContain(secret, allAudit, StringComparison.Ordinal);

        // Persistence across restart: the old session is invalid, scope/roles/credential persist and
        // the stored password works; the legacy staff directory is untouched (no legacy key issued).
        env.Environment.Restart();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Environment.Client, HttpMethod.Get, "/api/auth/session", token: enabledToken)).Status);
        var ownerToken2 = await LoginToken(env, "owner.admin", OwnerPassword, "owner");
        var restarted = await ListItem(env, ownerToken2, "operator.new");
        Assert.Equal(6, restarted.GetProperty("version").GetInt64());
        Assert.True(restarted.GetProperty("active").GetBoolean());
        Assert.True(restarted.GetProperty("hasCredential").GetBoolean());
        Assert.False(restarted.GetProperty("mustChangePassword").GetBoolean());
        Assert.Empty(restarted.GetProperty("additionalRoles").EnumerateArray());
        Assert.Empty(restarted.GetProperty("customerScope").EnumerateArray());
        Assert.Empty(restarted.GetProperty("groupScope").EnumerateArray());
        Assert.Empty(env.Pilot.Snapshot().StaffDirectory ?? []);
        var legacyKeyRead = await Send(env.Environment.Client, HttpMethod.Get, AccountsRoute, token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, legacyKeyRead.Status);
        Assert.Equal(8, legacyKeyRead.Body.GetProperty("items").GetArrayLength());
        var staff = await Send(env.Environment.Client, HttpMethod.Get, "/api/staff", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, staff.Status);
        var staffItem = Assert.Single(staff.Body.GetProperty("items").EnumerateArray());
        Assert.Equal("101", staffItem.GetProperty("telegramUserId").GetString());
        Assert.DoesNotContain("operator.new", staff.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("operator.temp", staff.Raw, StringComparison.Ordinal);
        var restartedOperatorToken = await LoginToken(env, "operator.new", OperatorResetPassword, "operator");
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: restartedOperatorToken)).Status);
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, temporaryPassword, resetTemp,
            OperatorNewPassword, OperatorResetPassword, pendingTemp);
    }

    // E2E-AUTH04-2: independent authorized Manager approval inside the panel with the existing
    // scope/authority retained: no self-approval, no Owner role grant/elevation, no legacy key
    // fallback into the in-panel channel, exact-intent single-use approval, audit without secrets.
    [StageFact]
    public async Task Auth04_IndependentManagerApprovalNoSelfApprovalNoElevationAndLegacyBoundary()
    {
        using var env = new AdminEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.admin", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.admin", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.admin", Manager2Password, "manager");
        var operatorToken = await LoginToken(env, "operator.admin", OperatorPassword, "operator");
        var accountantToken = await LoginToken(env, "accountant.admin", AccountantPassword, "accountant");
        var supportToken = await LoginToken(env, "support.admin", SupportPassword, "support");

        // Role gates retained: only an Owner session/key may read or request panel-account admin;
        // Manager/Operator/Accountant/Support sessions are 403 (no authority broadening). Anonymous 401.
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Put })
        {
            var path = method == HttpMethod.Put ? $"{AccountsRoute}/{Guid.NewGuid()}" : AccountsRoute;
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, method, path, method == HttpMethod.Get ? null : "{}")).Status);
            foreach (var denied in new[] { managerToken, operatorToken, accountantToken, supportToken })
                Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, method, path, method == HttpMethod.Get ? null : "{}", denied)).Status);
        }
        var createBody = Json(new Dictionary<string, object?>
        {
            ["username"] = "operator.created",
            ["displayName"] = "اپراتور ساخته‌شده با تأیید",
            ["primaryRole"] = "operator"
        });

        // Unapproved create: in-panel challenge only (no Telegram command/secret); nothing changes.
        var start = await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, ownerToken);
        var approvalId = ExpectChallenge(start, CreateLabel, t0);
        Assert.Equal(6, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());
        // Premature retry while pending is the unchanged 403 approvalPending and changes nothing.
        var pending = await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.Forbidden, pending.Status);
        Assert.True(pending.Body.GetProperty("approvalPending").GetBoolean());

        // Inbox eligibility: Manager sessions only; Owner/Operator/Accountant/Support sessions and the
        // legacy 64-character Owner key are rejected (no legacy fallback into the in-panel channel).
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: BaselineTests.OwnerToken)).Status);
        foreach (var denied in new[] { ownerToken, operatorToken, accountantToken, supportToken })
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: denied)).Status);
        var managerInbox = await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken);
        Assert.Equal(HttpStatusCode.OK, managerInbox.Status);
        var inboxItem = Assert.Single(managerInbox.Body.GetProperty("items").EnumerateArray()).Clone();
        Assert.Equal(new[] { "expiresAt", "id", "operation", "requestedAt", "requestedBy", "status" }, PanelAuthLoginTests.PropertyNames(inboxItem));
        Assert.Equal(approvalId, inboxItem.GetProperty("id").GetGuid());
        Assert.Equal(CreateLabel, inboxItem.GetProperty("operation").GetString());
        Assert.Equal("pending", inboxItem.GetProperty("status").GetString());
        Assert.Equal(t0, DateTimeOffset.Parse(inboxItem.GetProperty("requestedAt").GetString()!));
        Assert.Equal(t0.AddMinutes(3), DateTimeOffset.Parse(inboxItem.GetProperty("expiresAt").GetString()!));
        var requestedBy = inboxItem.GetProperty("requestedBy");
        Assert.Equal(env.Owner.Id, requestedBy.GetProperty("accountId").GetGuid());
        Assert.Equal("owner", requestedBy.GetProperty("role").GetString());
        Assert.Equal(OwnerDisplay, requestedBy.GetProperty("displayName").GetString());
        Assert.Single((await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).Body.GetProperty("items").EnumerateArray());
        Assert.DoesNotContain("requestSha256", managerInbox.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("code", managerInbox.Raw, StringComparison.OrdinalIgnoreCase);

        // No self-approval: the Owner requester cannot approve/reject its own request; non-Manager
        // sessions and legacy keys cannot approve either (no Passkey field accepted).
        foreach (var denied in new[] { ownerToken, operatorToken, accountantToken, supportToken,
                     BaselineTests.OwnerToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/reject", "{}", denied)).Status);
        }
        Assert.Single((await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).Body.GetProperty("items").EnumerateArray());
        var approve = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, approve.Status);
        Assert.Empty((await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).Body.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", manager2Token)).Status);

        // Exact intent: a changed body never reuses the approved challenge and creates nothing.
        var changedBody = Json(new Dictionary<string, object?>
        {
            ["username"] = "operator.changed",
            ["displayName"] = "اپراتور ساخته‌شده با تأیید",
            ["primaryRole"] = "operator"
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, changedBody, ownerToken, approvalId)).Status);
        Assert.Equal(6, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());

        // The requester's exact retry consumes the approval once and creates the account.
        var applied = await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.Created, applied.Status);
        var createdId = applied.Body.GetProperty("account").GetProperty("id").GetGuid();
        var createdTemp = applied.Body.GetProperty("temporaryPassword").GetString()!;
        Assert.Equal(7, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());
        // Single use: the consumed approval can never be replayed or re-approved.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, ownerToken, approvalId)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken)).Status);
        Assert.Equal(7, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());

        // Every other lifecycle mutation also requires the independent Manager approval: an
        // unapproved reset/disable/enable/update challenge and leave state unchanged; a second
        // Manager account (manager2) independently approves an update.
        var resetBody = Json(new Dictionary<string, object?> { ["expectedVersion"] = 1 });
        var unapprovedReset = await Send(env.Client, HttpMethod.Post, $"{AccountsRoute}/{createdId}/credential/reset", resetBody, ownerToken);
        ExpectChallenge(unapprovedReset, ResetLabel, env.Clock.GetUtcNow());
        var unapprovedDisable = await Send(env.Client, HttpMethod.Post, $"{AccountsRoute}/{createdId}/disable", resetBody, ownerToken);
        ExpectChallenge(unapprovedDisable, DisableLabel, env.Clock.GetUtcNow());
        var unapprovedEnable = await Send(env.Client, HttpMethod.Post, $"{AccountsRoute}/{createdId}/enable", resetBody, ownerToken);
        ExpectChallenge(unapprovedEnable, EnableLabel, env.Clock.GetUtcNow());
        var updateBody = Json(new Dictionary<string, object?>
        {
            ["displayName"] = "اپراتور به‌روزرسانی‌شده",
            ["expectedVersion"] = 1
        });
        var unapprovedUpdate = await Send(env.Client, HttpMethod.Put, $"{AccountsRoute}/{createdId}", updateBody, ownerToken);
        ExpectChallenge(unapprovedUpdate, UpdateLabel, env.Clock.GetUtcNow());
        var stillPending = await ListItem(env, ownerToken, "operator.created");
        Assert.Equal(1, stillPending.GetProperty("version").GetInt64());
        Assert.True(stillPending.GetProperty("active").GetBoolean());
        Assert.True(stillPending.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("اپراتور ساخته‌شده با تأیید", stillPending.GetProperty("displayName").GetString());
        // Superseding: a new request by the same actor retires prior pending challenges.
        var approvedUpdate = await ApproveAndRetry(env, ownerToken, manager2Token, HttpMethod.Put, $"{AccountsRoute}/{createdId}", updateBody, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, approvedUpdate.Status);
        Assert.Equal(2, approvedUpdate.Body.GetProperty("account").GetProperty("version").GetInt64());
        Assert.Equal("اپراتور به‌روزرسانی‌شده", approvedUpdate.Body.GetProperty("account").GetProperty("displayName").GetString());
        // The earlier pending reset/disable/enable were superseded: approval/replay no longer works.
        foreach (var retired in new[] { unapprovedReset, unapprovedDisable, unapprovedEnable })
            Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post,
                $"/api/approvals/{retired.Body.GetProperty("approval").GetProperty("id").GetGuid()}/approve", "{}", managerToken)).Status);

        // Manager approving on one challenge gains no requester authority: it cannot consume an
        // Owner-only mutation as itself (manager token on the panel-account route is 403), and no
        // Owner role elevation is possible in the channel.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, managerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("owner.admin", OwnerPassword, "manager"))).Status);

        // Legacy boundary preserved: legacy 64-char Owner key can read (unchanged GET auth) but its
        // sensitive mutation keeps the unchanged Telegram-only behavior (no in-panel fallback).
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: BaselineTests.OwnerToken)).Status);
        var legacyMutation = await Send(env.Client, HttpMethod.Post, AccountsRoute, createBody, BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyMutation.Status);
        Assert.Equal(TelegramRequiredError, legacyMutation.Body.GetProperty("error").GetString());
        Assert.False(legacyMutation.Body.TryGetProperty("approvalRequired", out _));
        Assert.Equal(7, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/staff", token: BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/staff", token: ownerToken)).Status);
        Assert.Null(typeof(PanelAccount).GetProperty("TelegramId"));
        Assert.Empty(env.Pilot.Snapshot().StaffDirectory ?? []);

        // Audit: issued/approved/consumed for the challenge with requester/approver identity; no
        // code, token, password or hash material in audit or persisted PostgreSQL state.
        var state = await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken);
        var audit = state.Body.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "sensitive_approval" &&
                row.GetProperty("outcome").GetString()!.Contains(approvalId.ToString(), StringComparison.Ordinal))
            .Select(row => row.GetProperty("outcome").GetString()!).ToArray();
        Assert.Contains(audit, outcome => outcome.EndsWith(";outcome=issued", StringComparison.Ordinal));
        Assert.Contains(audit, outcome => outcome.EndsWith(";outcome=consumed", StringComparison.Ordinal));
        var approved = Assert.Single(audit, outcome => outcome.EndsWith(";outcome=approved", StringComparison.Ordinal));
        Assert.Contains($"requesterAccount={env.Owner.Id:D}", approved, StringComparison.Ordinal);
        Assert.Contains("requesterRole=owner", approved, StringComparison.Ordinal);
        Assert.Contains($"approverAccount={env.Manager.Id:D}", approved, StringComparison.Ordinal);
        Assert.Contains("approverRole=manager", approved, StringComparison.Ordinal);
        Assert.Contains($"operation={CreateLabel}", approved, StringComparison.Ordinal);
        Assert.All(audit, outcome => Assert.DoesNotContain("code=", outcome, StringComparison.OrdinalIgnoreCase));
        Assert.All(audit, outcome => Assert.DoesNotContain(createdTemp, outcome, StringComparison.Ordinal));
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, createdTemp, ownerToken, managerToken, manager2Token);
    }

    // E2E-AUTH04-3: negative role/grant/validation paths plus explicit customer/group scope
    // enforcement for panel sessions (no implicit all-groups/all-customers scope, no Owner role
    // grant, Owner account protected, no legacy key issuance, existing authority retained).
    [StageFact]
    public async Task Auth04_NegativeRoleScopeOwnerGrantsValidationAndExplicitScopeEnforcement()
    {
        using var env = new AdminEnv();
        var ownerToken = await LoginToken(env, "owner.admin", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.admin", ManagerPassword, "manager");
        var operatorToken = await LoginToken(env, "operator.admin", OperatorPassword, "operator");
        var supportToken = await LoginToken(env, "support.admin", SupportPassword, "support");
        var ownerView = await ListItem(env, ownerToken, "owner.admin");
        var ownerId = ownerView.GetProperty("id").GetGuid();

        // Seed accounts without explicit scope fail closed for object scope (no implicit all scope).
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get,
            "/api/groups/-1201/members", token: operatorToken)).Status);
        var unscopedOperatorState = await Send(env.Client, HttpMethod.Get, "/api/state", token: operatorToken);
        Assert.Equal(HttpStatusCode.OK, unscopedOperatorState.Status);
        Assert.Empty(unscopedOperatorState.Body.GetProperty("state").GetProperty("messages").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get,
            "/api/policies?customer=0012&due=2026-01-15", token: managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get,
            "/api/policies?customer=0012&due=2026-01-15", token: supportToken)).Status);

        // Invalid create payloads: strict parsing rejects unknown/legacy identity fields, owner role,
        // bad additional roles/scope with 400 and never creates anything.
        var validCreate = new Dictionary<string, object?>
        {
            ["username"] = "scoped.manager",
            ["displayName"] = "مدیر دامنه‌دار آزمایشی",
            ["primaryRole"] = "manager",
            ["customerScope"] = new[] { "0012" }
        };
        var baseJson = Json(validCreate);
        var invalidBodies = new List<string>
        {
            baseJson.Replace("\"primaryRole\":\"manager\"", "\"primaryRole\":\"owner\"", StringComparison.Ordinal),
            baseJson.Replace("\"primaryRole\":\"manager\"", "\"primaryRole\":\"admin\"", StringComparison.Ordinal),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["additionalRoles"] = new[] { "owner" } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["additionalRoles"] = new[] { "accountant", "accountant" } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["additionalRoles"] = new[] { "operator" } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["additionalRoles"] = "accountant" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["additionalRoles"] = new[] { "lead" } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["customerScope"] = new[] { "   " } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["customerScope"] = new[] { 12 } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["customerScope"] = "0012" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["groupScope"] = new[] { 1201 } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["groupScope"] = new[] { "abc" } }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["groupScope"] = "-1201" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["accessKey"] = new string('a', 64) }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["key"] = "synthetic" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["token"] = "synthetic" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["telegramId"] = 501 }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد", ["primaryRole"] = "operator", ["configSource"] = "legacy" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = "بد" }),
            Json(new Dictionary<string, object?> { ["username"] = "", ["displayName"] = "بد", ["primaryRole"] = "operator" }),
            Json(new Dictionary<string, object?> { ["username"] = "bad.one", ["displayName"] = " ", ["primaryRole"] = "operator" }),
            "not-json"
        };
        foreach (var bad in invalidBodies)
        {
            var direct = await Send(env.Client, HttpMethod.Post, AccountsRoute, bad, ownerToken);
            if (bad == "not-json")
            {
                Assert.Equal(HttpStatusCode.BadRequest, direct.Status);
                continue;
            }
            if (direct.Status == HttpStatusCode.BadRequest)
                continue; // rejected by the middleware before a challenge (never mutates)
            var retried = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post, AccountsRoute, bad, CreateLabel);
            Assert.Equal(HttpStatusCode.BadRequest, retried.Status);
        }
        Assert.Equal(6, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());

        // Duplicate JSON keys and non-object bodies fail closed at the approval boundary (403, no
        // challenge, no mutation).
        var duplicateKey = "{\"username\":\"dup.one\",\"displayName\":\"تکراری\",\"primaryRole\":\"operator\",\"primaryRole\":\"operator\"}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, duplicateKey, ownerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, "[]", ownerToken)).Status);

        // Duplicate username (normalized) is a 409 state conflict, and creates nothing.
        var duplicateUsername = Json(new Dictionary<string, object?>
        {
            ["username"] = " OPERATOR.ADMIN ",
            ["displayName"] = "تکراری",
            ["primaryRole"] = "operator"
        });
        var dup = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post, AccountsRoute, duplicateUsername, CreateLabel);
        Assert.Equal(HttpStatusCode.Conflict, dup.Status);
        Assert.Equal(6, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: ownerToken)).Body.GetProperty("items").GetArrayLength());

        // Explicit Manager CustomerScope: only the scoped customer is reachable; a Manager never
        // gains Owner admin authority or any implicit all-customers scope.
        var managerCreate = await CreateAccount(env, ownerToken, managerToken, "scoped.manager", "مدیر دامنه‌دار آزمایشی",
            "manager", null, ["0012"], null);
        var managerId = managerCreate.Body.GetProperty("account").GetProperty("id").GetGuid();
        var managerTemp = managerCreate.Body.GetProperty("temporaryPassword").GetString()!;
        const string ScopedManagerPassword = "Synthetic-Scoped-Manager-pass-d5e6";
        await ForceChange(env, "scoped.manager", managerTemp, ScopedManagerPassword, "manager");
        var scopedManagerToken = await LoginToken(env, "scoped.manager", ScopedManagerPassword, "manager");
        var scopedPolicy = await Send(env.Client, HttpMethod.Get, "/api/policies?customer=0012&due=2026-01-15", token: scopedManagerToken);
        Assert.Equal(HttpStatusCode.OK, scopedPolicy.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get,
            "/api/policies?customer=0021&due=2026-01-15", token: scopedManagerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/customers", token: scopedManagerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: scopedManagerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, AccountsRoute, baseJson, scopedManagerToken)).Status);

        // Clearing the explicit customer scope revokes the session immediately and leaves the
        // Manager with no customer access at all (no implicit all-customers scope).
        var clearManagerScope = Json(new Dictionary<string, object?> { ["customerScope"] = Array.Empty<string>(), ["expectedVersion"] = 1 });
        var clearedManager = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", clearManagerScope, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, clearedManager.Status);
        Assert.Empty(clearedManager.Body.GetProperty("account").GetProperty("customerScope").EnumerateArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: scopedManagerToken)).Status);
        var scopedManagerToken2 = await LoginToken(env, "scoped.manager", ScopedManagerPassword, "manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get,
            "/api/policies?customer=0012&due=2026-01-15", token: scopedManagerToken2)).Status);

        // Explicit Operator GroupScope: only the scoped group is reachable; clearing it revokes the
        // session immediately and removes all group/message access (no implicit all-groups scope).
        var operatorCreate = await CreateAccount(env, ownerToken, managerToken, "scoped.operator", "اپراتور دامنه‌دار آزمایشی",
            "operator", null, null, [-1201]);
        var operatorId = operatorCreate.Body.GetProperty("account").GetProperty("id").GetGuid();
        var operatorTemp = operatorCreate.Body.GetProperty("temporaryPassword").GetString()!;
        const string ScopedOperatorPassword = "Synthetic-Scoped-Operator-pass-f7a8";
        await ForceChange(env, "scoped.operator", operatorTemp, ScopedOperatorPassword, "operator");
        var scopedOperatorToken = await LoginToken(env, "scoped.operator", ScopedOperatorPassword, "operator");
        var scopedMembers = await Send(env.Client, HttpMethod.Get, "/api/groups/-1201/members", token: scopedOperatorToken);
        Assert.Equal(HttpStatusCode.OK, scopedMembers.Status);
        var scopedState = await Send(env.Client, HttpMethod.Get, "/api/state", token: scopedOperatorToken);
        Assert.Equal(HttpStatusCode.OK, scopedState.Status);
        var scopedMessages = scopedState.Body.GetProperty("state").GetProperty("messages").EnumerateArray().ToArray();
        Assert.NotEmpty(scopedMessages);
        Assert.All(scopedMessages, row => Assert.Equal(-1201, row.GetProperty("chatId").GetInt64()));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/customers", token: scopedOperatorToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, AccountsRoute, token: scopedOperatorToken)).Status);
        var clearOperatorScope = Json(new Dictionary<string, object?> { ["groupScope"] = Array.Empty<long>(), ["expectedVersion"] = 1 });
        var clearedOperator = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{operatorId}", clearOperatorScope, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, clearedOperator.Status);
        Assert.Empty(clearedOperator.Body.GetProperty("account").GetProperty("groupScope").EnumerateArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: scopedOperatorToken)).Status);
        var scopedOperatorToken2 = await LoginToken(env, "scoped.operator", ScopedOperatorPassword, "operator");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/groups/-1201/members", token: scopedOperatorToken2)).Status);
        var clearedState = await Send(env.Client, HttpMethod.Get, "/api/state", token: scopedOperatorToken2);
        Assert.Equal(HttpStatusCode.OK, clearedState.Status);
        Assert.Empty(clearedState.Body.GetProperty("state").GetProperty("messages").EnumerateArray());

        // Update/version/unknown-id negative paths (each with a valid approval; no mutation on error).
        var updateOwnerRole = Json(new Dictionary<string, object?> { ["primaryRole"] = "owner", ["expectedVersion"] = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateOwnerRole, UpdateLabel)).Status);
        var updateOwnerAdditional = Json(new Dictionary<string, object?> { ["additionalRoles"] = new[] { "owner" }, ["expectedVersion"] = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateOwnerAdditional, UpdateLabel)).Status);
        var updateSameAsPrimary = Json(new Dictionary<string, object?> { ["primaryRole"] = "operator", ["additionalRoles"] = new[] { "operator" }, ["expectedVersion"] = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateSameAsPrimary, UpdateLabel)).Status);
        var updateNoField = Json(new Dictionary<string, object?> { ["expectedVersion"] = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateNoField, UpdateLabel)).Status);
        var updateNoVersion = Json(new Dictionary<string, object?> { ["displayName"] = "بدون نسخه" });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateNoVersion, UpdateLabel)).Status);
        var updateZeroVersion = Json(new Dictionary<string, object?> { ["displayName"] = "نسخه صفر", ["expectedVersion"] = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateZeroVersion, UpdateLabel)).Status);
        var updateStringVersion = Json(new Dictionary<string, object?> { ["displayName"] = "نسخه متن", ["expectedVersion"] = "2" });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateStringVersion, UpdateLabel)).Status);
        var updateUnknownField = Json(new Dictionary<string, object?> { ["displayName"] = "ناشناخته", ["telegramUserId"] = 502, ["expectedVersion"] = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateUnknownField, UpdateLabel)).Status);
        var updateStale = Json(new Dictionary<string, object?> { ["displayName"] = "نسخه کهنه", ["expectedVersion"] = 1 });
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{managerId}", updateStale, UpdateLabel)).Status);
        var unknownId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
            $"{AccountsRoute}/{unknownId}", Json(new Dictionary<string, object?> { ["displayName"] = "گمشده", ["expectedVersion"] = 1 }), UpdateLabel)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{unknownId}/credential/reset", Json(new Dictionary<string, object?> { ["expectedVersion"] = 1 }), ResetLabel)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{unknownId}/disable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 1 }), DisableLabel)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{unknownId}/enable", Json(new Dictionary<string, object?> { ["expectedVersion"] = 1 }), EnableLabel)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{managerId}/credential/reset", Json(new Dictionary<string, object?> { ["expectedVersion"] = 2, ["extra"] = true }), ResetLabel)).Status);
        var unchangedManager = await ListItem(env, ownerToken, "scoped.manager");
        Assert.Equal(2, unchangedManager.GetProperty("version").GetInt64());
        Assert.Equal("مدیر دامنه‌دار آزمایشی", unchangedManager.GetProperty("displayName").GetString());
        Assert.Equal("manager", unchangedManager.GetProperty("primaryRole").GetString());
        Assert.True(unchangedManager.GetProperty("active").GetBoolean());
        Assert.False(unchangedManager.GetProperty("mustChangePassword").GetBoolean());

        // Owner account protection: Owner role is never grantable and the Owner account cannot be
        // reset/disabled/role-changed/scope-changed; only its display name may be edited.
        var ownerVersion = ownerView.GetProperty("version").GetInt64();
        var ownerVersionBody = Json(new Dictionary<string, object?> { ["expectedVersion"] = ownerVersion });
        var ownerReset = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{ownerId}/credential/reset", ownerVersionBody, ResetLabel);
        Assert.Equal(HttpStatusCode.BadRequest, ownerReset.Status);
        Assert.Equal("بازنشانی گذرواژه برای حساب مالک مجاز نیست.", ownerReset.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{ownerId}/disable", ownerVersionBody, DisableLabel)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Post,
            $"{AccountsRoute}/{ownerId}/enable", ownerVersionBody, EnableLabel)).Status);
        foreach (var forbiddenChange in new[]
                 {
                     Json(new Dictionary<string, object?> { ["primaryRole"] = "operator", ["expectedVersion"] = ownerVersion }),
                     Json(new Dictionary<string, object?> { ["additionalRoles"] = new[] { "manager" }, ["expectedVersion"] = ownerVersion }),
                     Json(new Dictionary<string, object?> { ["customerScope"] = new[] { "0012" }, ["expectedVersion"] = ownerVersion }),
                     Json(new Dictionary<string, object?> { ["groupScope"] = new[] { -1201 }, ["expectedVersion"] = ownerVersion }),
                     Json(new Dictionary<string, object?> { ["active"] = false, ["expectedVersion"] = ownerVersion })
                 })
            Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put,
                $"{AccountsRoute}/{ownerId}", forbiddenChange, UpdateLabel)).Status);
        var ownerStill = await ListItem(env, ownerToken, "owner.admin");
        Assert.Equal("owner", ownerStill.GetProperty("primaryRole").GetString());
        Assert.True(ownerStill.GetProperty("active").GetBoolean());
        Assert.Equal(ownerVersion, ownerStill.GetProperty("version").GetInt64());
        // Owner display name edit is the single allowed Owner update; the account version bumps and
        // the Owner session is revoked immediately (AUTH-02 per-version session semantics).
        var ownerRename = Json(new Dictionary<string, object?> { ["displayName"] = "مالک تغییرنام‌یافته", ["expectedVersion"] = ownerVersion });
        var renamed = await ApproveAndRetry(env, ownerToken, managerToken, HttpMethod.Put, $"{AccountsRoute}/{ownerId}", ownerRename, UpdateLabel);
        Assert.Equal(HttpStatusCode.OK, renamed.Status);
        Assert.Equal("مالک تغییرنام‌یافته", renamed.Body.GetProperty("account").GetProperty("displayName").GetString());
        Assert.Equal("owner", renamed.Body.GetProperty("account").GetProperty("primaryRole").GetString());
        Assert.True(renamed.Body.GetProperty("account").GetProperty("active").GetBoolean());
        Assert.Equal(ownerVersion + 1, renamed.Body.GetProperty("account").GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: ownerToken)).Status);
        var ownerToken2 = await LoginToken(env, "owner.admin", OwnerPassword, "owner");
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/auth/session", token: ownerToken2)).Status);

        // No legacy key issuance for panel accounts and legacy staff directory preserved: the
        // legacy Owner key still reads /api/staff (configured Owner only) and the panel accounts are
        // absent from it; the response of every panel-account mutation is secret/key-free.
        Assert.Empty(env.Pilot.Snapshot().StaffDirectory ?? []);
        var staff = await Send(env.Client, HttpMethod.Get, "/api/staff", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, staff.Status);
        Assert.Equal("101", Assert.Single(staff.Body.GetProperty("items").EnumerateArray()).GetProperty("telegramUserId").GetString());
        Assert.DoesNotContain("scoped.manager", staff.Raw, StringComparison.Ordinal);
        AssertNoAccountSecretMaterial(managerCreate.Raw);
        AssertNoAccountSecretMaterial(operatorCreate.Raw);
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, OperatorPassword,
            SupportPassword, managerTemp, ScopedManagerPassword, operatorTemp, ScopedOperatorPassword, ownerToken2);
    }
}
