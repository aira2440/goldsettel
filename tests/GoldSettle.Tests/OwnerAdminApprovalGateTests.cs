using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

// APR-02B (revision 4.18 split of APR-02; 2027-01-01) — real HTTP API + disposable PostgreSQL E2E
// for the Owner/admin approval gate migration to the published APR-01 independent Manager in-panel
// approval channel. Synthetic data only; real ASP.NET HTTP pipeline (WebApplicationFactory<Program>
// through the real middleware/routes) and real PostgreSQL 18 task database (V01) via
// PanelAuthEnvironment. Owner E2E-only scope: G4 is NOT RUN; no unit, focused or full backend suite.
// Covers: authorised independent Manager approval of Owner/admin gates (panel operation, customer
// scoped and settlement-day close), rejection, authorisation/scope boundaries, no self-approval or
// privilege elevation, valid distinct Manager panel session (no Passkey), no legacy 64-character key
// fallback and no implicit Telegram fallback for migrated panel actions, exact-intent single-use
// consumption, live requester session revalidation, restart invalidation, audit without secrets and
// preservation of the existing financial control (18:00 Tehran settlement-day cutoff, C-03).
public sealed class OwnerAdminApprovalGateTests
{
    private const string OwnerPassword = "Synthetic-Gate-Owner-pass-1a2b";
    private const string OwnerNewPassword = "Synthetic-Gate-Owner-rotated-3a4b";
    private const string ManagerPassword = "Synthetic-Gate-Manager-pass-3c4d";
    private const string Manager2Password = "Synthetic-Gate-Manager2-pass-5e6f";
    private const string OperatorPassword = "Synthetic-Gate-Operator-pass-7a8b";
    private const string AccountantPassword = "Synthetic-Gate-Accountant-pass-9c0d";
    private const string SupportPassword = "Synthetic-Gate-Support-pass-1e2f";
    private const string OwnerDisplay = "مالک آزمایشی دروازه";
    private const string ManagerDisplay = "مدیر آزمایشی دروازه";
    private const string Manager2Display = "مدیر دوم آزمایشی دروازه";
    private const string OperatorDisplay = "اپراتور آزمایشی دروازه";
    private const string AccountantDisplay = "حسابدار آزمایشی دروازه";
    private const string SupportDisplay = "پشتیبان آزمایشی دروازه";
    private const string StatusRoute = "/api/customers/{0}/status";
    private const string MemberRoleLabel = "تعیین نقش عضو";
    private const string CloseLabel = "بستن روز";
    private const string AllocationSettingsLabel = "ثبت معیارهای تخصیص";
    private const string InPanelError = "تأیید مستقل توسط مدیر دیگر در پنل لازم است.";
    private const string TelegramRequiredError = "برای تأیید این عملیات، ربات تلگرام باید فعال باشد.";
    private const string ForbiddenError = "دسترسی مجاز نیست.";
    private const string CutoffError = "بستن روز از ساعت ۱۸ تهران به بعد ممکن است.";
    private const string StatusLabel = "تغییر وضعیت مشتری";
    private const string RoleBody = """{"role":1}""";

    private readonly record struct HttpResult(HttpStatusCode Status, string Raw, JsonElement Body, string? CacheControl);

    private sealed class GateEnv : IDisposable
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

        internal GateEnv()
        {
            Owner = Environment.AddAccount("owner.gate", OwnerDisplay, StaffRole.Owner, null, true, false, OwnerPassword);
            Manager = Environment.AddAccount("manager.gate", ManagerDisplay, StaffRole.Manager, null, true, false, ManagerPassword);
            Manager2 = Environment.AddAccount("manager2.gate", Manager2Display, StaffRole.Manager, null, true, false, Manager2Password);
            Operator = Environment.AddAccount("operator.gate", OperatorDisplay, StaffRole.Operator, null, true, false, OperatorPassword);
            Accountant = Environment.AddAccount("accountant.gate", AccountantDisplay, StaffRole.Accountant, null, true, false, AccountantPassword);
            Support = Environment.AddAccount("support.gate", SupportDisplay, StaffRole.Support, null, true, false, SupportPassword);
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

    private static async Task<string> LoginToken(GateEnv env, string username, string password, string role) =>
        (await PanelAuthHttp.LoginAsync(env.Client, username, password, role)).GetProperty("sessionToken").GetString()!;

    private static async Task<(Guid Id, long Version, string Status)> Customer0012(GateEnv env, string ownerToken)
    {
        var list = await Send(env.Client, HttpMethod.Get, "/api/customers?search=0012", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        var item = Assert.Single(list.Body.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("kimiaCode").GetString() == "0012");
        return (item.GetProperty("id").GetGuid(), item.GetProperty("version").GetInt64(),
            item.GetProperty("status").GetString()!);
    }

    private static string StatusBody(string status, long version, string reason) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        { ["status"] = status, ["expectedVersion"] = version, ["reason"] = reason });

    // In-panel challenge response: 403, identical envelope flags, no Telegram command or secret.
    private static Guid ExpectInPanelChallenge(HttpResult response, string expectedAction, DateTimeOffset now)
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

    private static JsonElement Inbox(HttpResult response)
    {
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("no-store", response.CacheControl);
        Assert.Equal(new[] { "items" }, PanelAuthLoginTests.PropertyNames(response.Body));
        return response.Body.GetProperty("items");
    }

    private static string[] AuditOutcomes(HttpResult ownerState, Guid approvalId) =>
        ownerState.Body.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "sensitive_approval" &&
                row.GetProperty("outcome").GetString()!.Contains(approvalId.ToString(), StringComparison.Ordinal))
            .Select(row => row.GetProperty("outcome").GetString()!)
            .ToArray();

    // E2E-APR02B-1: the Owner/admin approval gates (Owner-only panel operation, owner-scoped
    // customer/group gate and the settlement-day close) are approved by an independent Manager panel
    // session through the published APR-01 channel (no Telegram command, no Passkey); the requester's
    // exact retry consumes the approval once and executes the real mutation; the existing 18:00 Tehran
    // cutoff financial control is preserved even with a valid approval; audit carries no secrets;
    // the legacy 64-character Owner key keeps the unchanged Telegram-only refusal (no in-panel fallback).
    [StageFact]
    public async Task OwnerAdmin_AuthorizedManagerApprovalMigratesOwnerAdminGatesAndPreservesFinancialCutoff()
    {
        using var env = new GateEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.gate", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.gate", Manager2Password, "manager");
        var operatorToken = await LoginToken(env, "operator.gate", OperatorPassword, "operator");
        var accountantToken = await LoginToken(env, "accountant.gate", AccountantPassword, "accountant");
        var supportToken = await LoginToken(env, "support.gate", SupportPassword, "support");

        // --- Owner/admin gate: settlement-day close (financial control C-03: 18:00 Tehran cutoff). ---
        const string closeBody = """{"day":"2027-01-01","evidence":"synthetic close evidence"}""";
        var closeStart = await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken);
        var closeApproval = ExpectInPanelChallenge(closeStart, CloseLabel, t0);
        Assert.Empty(env.Pilot.Snapshot().DayClosures);
        // Premature retry while the challenge is pending: 403 approvalPending and no closure.
        var pending = await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken, closeApproval);
        Assert.Equal(HttpStatusCode.Forbidden, pending.Status);
        Assert.True(pending.Body.GetProperty("approvalPending").GetBoolean());
        Assert.Empty(env.Pilot.Snapshot().DayClosures);

        // Inbox eligibility: only independent Manager sessions see the Owner/admin request; no
        // digest, command, token or secret is exposed; other roles, legacy key and anonymous fail.
        var managerInbox = Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(new[] { "expiresAt", "id", "operation", "requestedAt", "requestedBy", "status" }, PanelAuthLoginTests.PropertyNames(managerInbox));
        Assert.Equal(closeApproval, managerInbox.GetProperty("id").GetGuid());
        Assert.Equal(CloseLabel, managerInbox.GetProperty("operation").GetString());
        var requestedBy = managerInbox.GetProperty("requestedBy");
        Assert.Equal(new[] { "accountId", "displayName", "role" }, PanelAuthLoginTests.PropertyNames(requestedBy));
        Assert.Equal(env.Owner.Id, requestedBy.GetProperty("accountId").GetGuid());
        Assert.Equal(OwnerDisplay, requestedBy.GetProperty("displayName").GetString());
        Assert.Equal("owner", requestedBy.GetProperty("role").GetString());
        Assert.Equal(t0, DateTimeOffset.Parse(managerInbox.GetProperty("requestedAt").GetString()!));
        Assert.Equal(t0.AddMinutes(3), DateTimeOffset.Parse(managerInbox.GetProperty("expiresAt").GetString()!));
        Assert.Equal("pending", managerInbox.GetProperty("status").GetString());
        Assert.DoesNotContain("requestSha256", managerInbox.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(closeApproval, Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).EnumerateArray()).GetProperty("id").GetGuid());
        foreach (var denied in new[] { ownerToken, operatorToken, accountantToken, supportToken, BaselineTests.OwnerToken })
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: denied)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox")).Status);

        // Approve body is exactly {} (no password/Passkey/WebAuthn/role field); malformed or extra
        // fields are 400 and the challenge stays pending.
        foreach (var bad in new[] { """{"password":"x"}""", """{"role":"owner"}""", """{"approved":true}""", "not-json", "[]" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/approve", bad, managerToken)).Status);
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());

        // No self-approval and no non-Manager/legacy approver: requester, other roles and the legacy
        // key are 403 (anonymous 401); the state is unchanged.
        foreach (var denied in new[] { ownerToken, operatorToken, accountantToken, supportToken, BaselineTests.OwnerToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/approve", "{}", denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/reject", "{}", denied)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/approve", "{}")).Status);

        // Independent Manager approves the exact intent once; approval never executes the mutation itself.
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/approve", "{}", managerToken)).Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/approve", "{}", manager2Token)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{closeApproval}/reject", "{}", manager2Token)).Status);
        Assert.Empty(env.Pilot.Snapshot().DayClosures);

        // Requester exact retry consumes the approval once; the existing 18:00 Tehran cutoff still
        // rejects the close before cutoff even with a valid independent Manager approval (financial
        // control preserved: an approval never bypasses a financial policy check).
        var early = await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken, closeApproval);
        Assert.Equal(HttpStatusCode.BadRequest, early.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(early.Body));
        Assert.Equal(CutoffError, early.Body.GetProperty("error").GetString());
        Assert.Empty(env.Pilot.Snapshot().DayClosures);
        // A failed mutation never restores the consumed approval.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken, closeApproval)).Status);
        var closeAudit = AuditOutcomes(await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken), closeApproval);
        Assert.Contains(closeAudit, outcome => outcome.EndsWith(";outcome=issued", StringComparison.Ordinal) &&
            outcome.Contains($"requesterAccount={env.Owner.Id:D}", StringComparison.Ordinal) &&
            outcome.Contains("requesterRole=owner", StringComparison.Ordinal) &&
            outcome.Contains($"operation={CloseLabel}", StringComparison.Ordinal));
        Assert.Contains(closeAudit, outcome => outcome.EndsWith(";outcome=approved", StringComparison.Ordinal) &&
            outcome.Contains($"approverAccount={env.Manager.Id:D}", StringComparison.Ordinal) &&
            outcome.Contains("approverRole=manager", StringComparison.Ordinal));
        Assert.Contains(closeAudit, outcome => outcome.EndsWith(";outcome=consumed", StringComparison.Ordinal) &&
            outcome.Contains($"approverAccount={env.Manager.Id:D}", StringComparison.Ordinal));
        Assert.DoesNotContain(closeAudit, outcome => outcome.Contains("/approve", StringComparison.OrdinalIgnoreCase) || outcome.Contains("code=", StringComparison.OrdinalIgnoreCase));

        // After the 18:00 Tehran cutoff the same Owner/admin gate succeeds through a new independent
        // Manager approval; the closure is persisted with the Owner/requester actor and consumed once.
        env.Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(31)); // 14:31Z = 18:01 Tehran
        var t1 = env.Clock.GetUtcNow();
        var secondCloseStart = await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken);
        var secondClose = ExpectInPanelChallenge(secondCloseStart, CloseLabel, t1);
        Assert.NotEqual(closeApproval, secondClose);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{secondClose}/approve", "{}", manager2Token)).Status);
        var closed = await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken, secondClose);
        Assert.Equal(HttpStatusCode.OK, closed.Status);
        Assert.Equal("2027-01-01", closed.Body.GetProperty("day").GetString());
        Assert.Equal(t1, DateTimeOffset.Parse(closed.Body.GetProperty("closedAt").GetString()!));
        var closure = Assert.Single(env.Pilot.Snapshot().DayClosures);
        Assert.Equal(new DateOnly(2027, 1, 1), closure.Day);
        Assert.Equal(StaffRole.Owner, closure.Role);
        Assert.Equal("synthetic close evidence", closure.Evidence);
        Assert.Equal(t1, closure.ClosedAt);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/settlement-day/close", closeBody, ownerToken, secondClose)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{secondClose}/approve", "{}", managerToken)).Status);

        // --- Owner/admin gate: group member role assignment (Owner-only panel operation). ---
        var roleStart = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/301/role", RoleBody, ownerToken);
        var roleApproval = ExpectInPanelChallenge(roleStart, MemberRoleLabel, t1);
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{roleApproval}/approve", "{}", managerToken)).Status);
        var roleApplied = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/301/role", RoleBody, ownerToken, roleApproval);
        Assert.Equal(HttpStatusCode.OK, roleApplied.Status);
        var group = env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201);
        Assert.Equal(StaffRole.Operator, group.Roles![301]);
        Assert.Contains(301L, group.Members);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/301/role", RoleBody, ownerToken, roleApproval)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/301/role", RoleBody, managerToken, roleApproval)).Status);
        Assert.Single(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles!);

        // No implicit Telegram fallback for migrated panel actions: the legacy 64-character Owner key
        // on the same Owner/admin gate keeps the exact unchanged Telegram-required refusal (no
        // in-panel challenge, no approvalRequired) and never mutates the group.
        var legacyStart = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/302/role", RoleBody, BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyStart.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(legacyStart.Body));
        Assert.Equal(TelegramRequiredError, legacyStart.Body.GetProperty("error").GetString());
        Assert.False(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles!.ContainsKey(302));

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, ownerToken, managerToken, manager2Token,
            operatorToken, accountantToken, supportToken);
    }

    // E2E-APR02B-2: rejection invalidates an Owner/admin challenge (audit-only escaped reason); role
    // gates and scope are retained before any approval (no broadening); a Manager cannot self-approve
    // its own request or elevate into an Owner-only gate; exact intent is bound (changed body fails
    // closed without consuming); no legacy 64-character key fallback and no implicit Telegram fallback
    // for migrated panel actions.
    [StageFact]
    public async Task OwnerAdmin_RejectionSelfApprovalRoleGatesNoElevationAndNoLegacyFallback()
    {
        using var env = new GateEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        var ownerSecondToken = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.gate", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.gate", Manager2Password, "manager");
        var operatorToken = await LoginToken(env, "operator.gate", OperatorPassword, "operator");
        var accountantToken = await LoginToken(env, "accountant.gate", AccountantPassword, "accountant");
        var supportToken = await LoginToken(env, "support.gate", SupportPassword, "support");

        // --- Rejection on an Owner/admin gate (group member role assignment). ---
        const string member302 = "/api/groups/-1201/members/302/role";
        var rejectionChallenge = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken), MemberRoleLabel, t0);
        // Reject body validation: only optional string reason (<=500, no control characters) is accepted.
        foreach (var bad in new[] { """{"reason":123}""", """{"reason":null}""", """{"reason":"a","extra":1}""",
                     """{"reason":"line\nbreak"}""", """{"password":"x"}""", "not-json", "[]" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{rejectionChallenge}/reject", bad, managerToken)).Status);
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        // The requester (same or second session), other roles and the legacy key cannot reject.
        foreach (var denied in new[] { ownerToken, ownerSecondToken, operatorToken, accountantToken, supportToken, BaselineTests.OwnerToken })
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{rejectionChallenge}/reject", "{}", denied)).Status);
        // Independent Manager rejects with a reason containing audit separators (audit-only, escaped).
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{rejectionChallenge}/reject", """{"reason":"synthetic reject; outcome=consumed"}""", manager2Token)).Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{rejectionChallenge}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{rejectionChallenge}/reject", "{}", managerToken)).Status);
        var rejectedRetry = await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken, rejectionChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, rejectedRetry.Status);
        Assert.False(rejectedRetry.Body.TryGetProperty("approvalPending", out _));
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);
        var rejectAudit = AuditOutcomes(await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken), rejectionChallenge);
        Assert.Contains(rejectAudit, outcome => outcome.EndsWith(";outcome=rejected", StringComparison.Ordinal) &&
            outcome.Contains($"approverAccount={env.Manager2.Id:D}", StringComparison.Ordinal) &&
            outcome.Contains("reason=synthetic reject%3B outcome%3Dconsumed", StringComparison.Ordinal) &&
            !outcome.Contains("synthetic reject; outcome=consumed", StringComparison.Ordinal));
        // A new identical Owner request starts a new challenge with a new id.
        var freshChallenge = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.NotEqual(rejectionChallenge, freshChallenge);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{freshChallenge}/reject", "{}", managerToken)).Status);

        // --- Authorisation/scope boundaries retained before any approval. ---
        foreach (var denied in new[] { operatorToken, accountantToken, supportToken, managerToken })
        {
            var deniedGate = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/303/role", RoleBody, denied);
            Assert.Equal(HttpStatusCode.Forbidden, deniedGate.Status);
            Assert.False(deniedGate.Body.TryGetProperty("approvalRequired", out _));
        }
        var ownerManagerOnly = await Send(env.Client, HttpMethod.Post, "/api/policies/confirm",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["preview"] = Guid.NewGuid() }), ownerToken);
        Assert.Equal(HttpStatusCode.Forbidden, ownerManagerOnly.Status);
        Assert.False(ownerManagerOnly.Body.TryGetProperty("approvalRequired", out _));
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);

        // --- No privilege elevation and exact intent on the Owner-only gate. ---
        var approvedId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvedId}/approve", "{}", manager2Token)).Status);
        // A Manager presenting the Owner's approved id on the Owner-only gate is rejected and does not
        // consume the approval; the state stays unchanged.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, member302, RoleBody, managerToken, approvedId)).Status);
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);
        // A changed body with the approved id is rejected and does not consume the approval.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, member302, """{"role":2}""", ownerToken, approvedId)).Status);
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);
        // The Owner's exact retry consumes the approval once and applies the real group mutation.
        var applied = await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken, approvedId);
        Assert.Equal(HttpStatusCode.OK, applied.Status);
        var group = env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201);
        Assert.Equal(StaffRole.Operator, group.Roles![302]);
        Assert.Contains(302L, group.Members);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, member302, RoleBody, ownerToken, approvedId)).Status);
        Assert.Single(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles!);

        // --- Self-approval is prohibited for a Manager's own Owner/Manager gate request. ---
        var allocationBody = JsonSerializer.Serialize(new Dictionary<string, object?> { ["preview"] = Guid.NewGuid() });
        var managerChallenge = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken), AllocationSettingsLabel, env.Clock.GetUtcNow());
        var managerSecondToken = await LoginToken(env, "manager.gate", ManagerPassword, "manager");
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerSecondToken)).EnumerateArray());
        foreach (var self in new[] { managerToken, managerSecondToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/approve", "{}", self)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/reject", "{}", self)).Status);
        }
        foreach (var denied in new[] { ownerToken, operatorToken, accountantToken, supportToken, BaselineTests.OwnerToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/approve", "{}", denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/reject", "{}", denied)).Status);
        }
        var otherManagerInbox = Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).EnumerateArray());
        Assert.Equal(managerChallenge, otherManagerInbox.GetProperty("id").GetGuid());
        Assert.Equal(env.Manager.Id, otherManagerInbox.GetProperty("requestedBy").GetProperty("accountId").GetGuid());
        Assert.Equal("manager", otherManagerInbox.GetProperty("requestedBy").GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/approve", "{}", manager2Token)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        // The approved retry reaches the route's own legacy-only actor guard and fails closed without a
        // mutation (non-owned route file; documented limitation); the approval is consumed once.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken, managerChallenge)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken, managerChallenge)).Status);

        // --- No legacy 64-character key fallback and no implicit Telegram fallback. ---
        // Legacy key on the Owner-only panel gate: unchanged Telegram-required refusal (no in-panel
        // challenge, no approvalRequired); legacy key on an owner-scoped customer gate with Telegram
        // offline: unchanged generic 403 without approvalRequired.
        var legacyPanel = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/305/role", RoleBody, BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyPanel.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(legacyPanel.Body));
        Assert.Equal(TelegramRequiredError, legacyPanel.Body.GetProperty("error").GetString());
        var customer = await Customer0012(env, ownerToken);
        var statusPath = string.Format(StatusRoute, customer.Id);
        var statusBody = StatusBody("INACTIVE", customer.Version, "synthetic legacy");
        var legacyCustomer = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyCustomer.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(legacyCustomer.Body));
        Assert.Equal(ForbiddenError, legacyCustomer.Body.GetProperty("error").GetString());
        // The legacy key cannot list/approve/reject or consume an in-panel Owner/admin approval; the
        // pending challenge stays owned by the requesting panel session and its exact retry succeeds.
        const string pendingPath = "/api/groups/-1201/members/305/role";
        var pendingId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, pendingPath, RoleBody, ownerToken), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{pendingId}/approve", "{}", BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{pendingId}/reject", "{}", BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{pendingId}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, pendingPath, RoleBody, BaselineTests.OwnerToken, pendingId)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Post, pendingPath, RoleBody, ownerToken, pendingId)).Status);
        Assert.Equal(StaffRole.Operator, env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles![305]);

        // The owner-scoped customer gate still works through independent Manager approval for the
        // panel-session Owner (unchanged scope/authority; no expansion).
        var statusStart = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken);
        var statusApproval = ExpectInPanelChallenge(statusStart, StatusLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{statusApproval}/approve", "{}", manager2Token)).Status);
        var statusApplied = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken, statusApproval);
        Assert.Equal(HttpStatusCode.OK, statusApplied.Status);
        Assert.Equal("INACTIVE", statusApplied.Body.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken, statusApproval)).Status);

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, ownerToken, ownerSecondToken, managerToken,
            manager2Token, operatorToken, accountantToken, supportToken);
    }

    // E2E-APR02B-3: the Owner/admin in-panel approval is bound to the exact live requesting panel
    // session (no consumption from a second session of the same Owner account); logout, credential
    // rotation and application restart invalidate sessions/challenges (old tokens 401, stale approval
    // ids 404/409); a credential change keeps only the current live session valid; the existing
    // 3-minute challenge lifetime is unchanged; no secrets are persisted.
    [StageFact]
    public async Task OwnerAdmin_RequesterSessionLivenessExactIntentAndRestart()
    {
        using var env = new GateEnv();
        var ownerToken = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.gate", ManagerPassword, "manager");
        Dictionary<long, StaffRole> Roles() => env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles ?? new Dictionary<long, StaffRole>();

        // The approval is bound to the exact requesting session: a second session of the same Owner
        // account cannot consume it, and the approval stays confirmed for the requesting session.
        var ownerSecondSession = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        const string path304 = "/api/groups/-1201/members/304/role";
        var id304 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path304, RoleBody, ownerToken), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id304}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path304, RoleBody, ownerSecondSession, id304)).Status);
        Assert.Null(env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Post, path304, RoleBody, ownerToken, id304)).Status);
        Assert.Equal(StaffRole.Operator, env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles![304]);

        // Logout invalidates the live requester session: the approved challenge is no longer pending
        // (approve 409), the old token is 401 and a new session of the same account cannot consume it.
        const string path306 = "/api/groups/-1201/members/306/role";
        var ownerThird = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        var id306 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path306, RoleBody, ownerThird), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id306}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, "/api/auth/logout", "{}", ownerThird)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, path306, RoleBody, ownerThird, id306)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id306}/approve", "{}", managerToken)).Status);
        Assert.False(Roles().ContainsKey(306));
        var ownerFourth = await LoginToken(env, "owner.gate", OwnerPassword, "owner");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path306, RoleBody, ownerFourth, id306)).Status);
        Assert.False(Roles().ContainsKey(306));

        // Password change rotates the credential version and keeps the current live session valid:
        // the Owner/admin gate approval bound to that session still executes once.
        const string path307 = "/api/groups/-1201/members/307/role";
        var id307 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path307, RoleBody, ownerFourth), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id307}/approve", "{}", managerToken)).Status);
        var changed = await Send(env.Client, HttpMethod.Post, "/api/auth/password/change", PanelAuthHttp.LoginJson2(OwnerPassword, OwnerNewPassword), ownerFourth);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Post, path307, RoleBody, ownerFourth, id307)).Status);
        Assert.Equal(StaffRole.Operator, env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles![307]);

        // A credential rotation outside the session (version bump) invalidates the Owner session:
        // the pending Owner/admin challenge disappears from the inbox, approve is 409, the retry is
        // 401 and no group mutation occurs; Owner authority returns only through a fresh login.
        const string path308 = "/api/groups/-1201/members/308/role";
        var id308 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path308, RoleBody, ownerFourth), MemberRoleLabel, env.Clock.GetUtcNow());
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelCredentials.FindIndex(item => item.AccountId == env.Owner.Id);
            var current = state.PanelCredentials[index];
            state.PanelCredentials[index] = PanelPasswordHasher.CreateCredential(current.Id, current.AccountId,
                OwnerNewPassword, mustChangePassword: false, version: current.Version + 1, createdAt: current.CreatedAt,
                updatedAt: current.CreatedAt.AddMinutes(1));
        });
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id308}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, path308, RoleBody, ownerFourth, id308)).Status);
        Assert.False(Roles().ContainsKey(308));

        // Application restart clears the in-memory session and challenge registry: old tokens are 401,
        // a pre-restart approval id is unknown (404) and the persisted state is unchanged.
        var ownerFifth = await LoginToken(env, "owner.gate", OwnerNewPassword, "owner");
        const string path309 = "/api/groups/-1201/members/309/role";
        var id309 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path309, RoleBody, ownerFifth), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id309}/approve", "{}", managerToken)).Status);
        env.Environment.Restart();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, path309, RoleBody, ownerFifth, id309)).Status);
        var ownerAfterRestart = await LoginToken(env, "owner.gate", OwnerNewPassword, "owner");
        var managerAfterRestart = await LoginToken(env, "manager.gate", ManagerPassword, "manager");
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id309}/approve", "{}", managerAfterRestart)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id309}/reject", "{}", managerAfterRestart)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path309, RoleBody, ownerAfterRestart, id309)).Status);
        Assert.False(Roles().ContainsKey(309));
        const string path310 = "/api/groups/-1201/members/310/role";
        var id310 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path310, RoleBody, ownerAfterRestart), MemberRoleLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id310}/approve", "{}", managerAfterRestart)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Post, path310, RoleBody, ownerAfterRestart, id310)).Status);
        Assert.Equal(StaffRole.Operator, env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles![310]);

        // Existing 3-minute challenge lifetime is unchanged: an expired Owner/admin challenge is no
        // longer pending, cannot be approved (409) and the requester retry fails closed.
        const string path311 = "/api/groups/-1201/members/311/role";
        var id311 = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path311, RoleBody, ownerAfterRestart), MemberRoleLabel, env.Clock.GetUtcNow());
        env.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerAfterRestart)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{id311}/approve", "{}", managerAfterRestart)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path311, RoleBody, ownerAfterRestart, id311)).Status);
        Assert.False(Roles().ContainsKey(311));

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, OwnerNewPassword, ManagerPassword,
            ownerToken, managerToken, ownerAfterRestart, managerAfterRestart);
    }
}
