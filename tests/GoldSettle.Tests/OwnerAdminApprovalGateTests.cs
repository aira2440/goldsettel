using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
// Revision 4.21 continuation (owner approval 2027-01-01 22:41:37 Tehran, OWNER-DECISIONS §AO):
// E2E-APR02B-4..7 add real HTTP + disposable PostgreSQL positive/negative cases for the previously
// fail-closed Owner/admin handler guards in the owned extension files (AllocationSettings, Credit,
// ReviewQueue, PaymentSplits, ReceiveRequests, TimingCases, InstructionDispatch); E2E-APR02B-1..3
// are preserved unchanged. G4 remains NOT RUN.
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
        await Login(env.Client, username, password, role);

    private static async Task<string> Login(HttpClient client, string username, string password, string role) =>
        (await PanelAuthHttp.LoginAsync(client, username, password, role)).GetProperty("sessionToken").GetString()!;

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

    // ============================================================================================
    // APR-02B rev4.21 continuation (owner approval 2027-01-01 22:41:37 Tehran, OWNER-DECISIONS §AO;
    // narrow ownership extension). Real HTTP pipeline + disposable PostgreSQL E2E for the previously
    // fail-closed Owner/admin handler guards in the owned extension files (AllocationSettings,
    // Credit, ReviewQueue, PaymentSplits, ReceiveRequests, TimingCases, InstructionDispatch). Only
    // the existing authorized Owner-role panel session (live session, active account, credential
    // version, authorized Owner role) is admitted; every other panel role stays legacy-only (APR-03),
    // the Accountant-only creditor-balance confirm is not owned, no-intent routes stay default-deny
    // and the legacy 64-character key keeps the unchanged Telegram-only gate. Synthetic data only;
    // G4 is NOT RUN; no unit/focused/full backend suite is executed for this card.
    // ============================================================================================

    private const int ContinuationMessageId = 5;
    private const int ContinuationReviewMessageId = 6;
    private const int ContinuationOrderId = 2;
    private const string ContinuationCaseId = "synthetic-case-1";
    private const string ReviewLabel = "بررسی فیش";
    private const string SplitProposalLabel = "پیشنهاد تقسیم";
    private const string QueueSettingsLabel = "ثبت مدت هشدار عدم فعالیت صف";
    private const string CreditCeilingLabel = "تعیین سقف اعتبار مشتری";
    private const string ReceiveCreateLabel = "ثبت درخواست";
    private const string ReceiveChangeLabel = "تغییر درخواست";
    private const string TimingLabel = "تعیین تکلیف زمانی";
    private const string SendInstructionLabel = "ارسال دستور";
    private const string CancelInstructionLabel = "لغو دستور";
    private const string CreditorBalanceLabel = "تأیید مانده بستانکار مشتری";
    private static readonly DateTimeOffset ContinuationStart = PanelAuthLoginTests.DefaultStart;
    private static readonly DateOnly ContinuationDue = new(2027, 1, 2);
    private static readonly Guid ContinuationPlanId = Guid.Parse("7e2a6a4e-4d2b-4c8f-9a1d-1b2c3d4e5f60");
    private static readonly Guid ContinuationSplitPaymentId = Guid.Parse("25b8d0d4-6b3e-4d61-9c2f-0a1b2c3d4e5f");

    // Continuation environment: same real host/pipeline and disposable V01 task DB as GateEnv, but
    // with an explicit synthetic snapshot fixture (extra messages/orders/cases) and pilot settings.
    private sealed class ContinuationEnv : IDisposable
    {
        private readonly StageTests.StageSandbox sandbox = new();
        private readonly List<(PanelAccount Account, string Password)> seeds = [];
        private readonly PanelAuthTestClock clock = new(PanelAuthLoginTests.DefaultStart);
        private readonly Action<PilotState, string>? fixture;
        private readonly Func<PilotSettings, PilotSettings>? configure;
        private string? previousConfig;
        private WebApplicationFactory<Program>? factory;

        internal PanelAuthTestClock Clock => clock;
        internal string Connection => sandbox.Connection;
        internal string DataPath => sandbox.Root;
        internal HttpClient Client { get; private set; } = null!;
        internal Pilot Pilot => factory!.Services.GetRequiredService<Pilot>();
        internal PanelAccount Owner { get; }
        internal PanelAccount Manager { get; }
        internal PanelAccount Manager2 { get; }
        internal PanelAccount Operator { get; }
        internal PanelAccount Accountant { get; }
        internal PanelAccount Support { get; }

        internal ContinuationEnv(Action<PilotState, string>? fixture = null, Func<PilotSettings, PilotSettings>? configure = null)
        {
            this.fixture = fixture;
            this.configure = configure;
            Owner = AddAccount("owner.gate", OwnerDisplay, StaffRole.Owner, OwnerPassword);
            Manager = AddAccount("manager.gate", ManagerDisplay, StaffRole.Manager, ManagerPassword);
            Manager2 = AddAccount("manager2.gate", Manager2Display, StaffRole.Manager, Manager2Password);
            Operator = AddAccount("operator.gate", OperatorDisplay, StaffRole.Operator, OperatorPassword);
            Accountant = AddAccount("accountant.gate", AccountantDisplay, StaffRole.Accountant, AccountantPassword);
            Support = AddAccount("support.gate", SupportDisplay, StaffRole.Support, SupportPassword);
        }

        private PanelAccount AddAccount(string username, string display, StaffRole role, string password)
        {
            var account = new PanelAccount(Guid.NewGuid(), PanelAccountRules.NormalizeUsername(username), display,
                role, null, true, 1, PanelAuthLoginTests.CreatedAt, PanelAuthLoginTests.CreatedAt);
            seeds.Add((account, password));
            return account;
        }

        internal void Start()
        {
            var snapshotPath = sandbox.Snapshot();
            var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(snapshotPath), PanelAuthLoginTests.Json)!;
            fixture?.Invoke(state, DataPath);
            foreach (var (account, password) in seeds)
            {
                state.PanelAccounts.Add(account);
                state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), account.Id, password,
                    mustChangePassword: false, version: 1, createdAt: PanelAuthLoginTests.CreatedAt));
            }
            File.WriteAllText(snapshotPath, JsonSerializer.Serialize(state, PanelAuthLoginTests.Json));
            LegacyStage.Import(sandbox.Connection, snapshotPath);
            previousConfig ??= Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
            var settings = new PilotSettings
            {
                DataPath = DataPath,
                StoreConnection = Connection,
                ActivateStagedStore = true,
                Staff = [BaselineTests.OwnerAccount]
            };
            settings = configure?.Invoke(settings) ?? settings;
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

    // Synthetic core fixtures: explicit donor/receiver group bindings and one eligible live message
    // for the receive-request routes (Intent "request" is not a receipt intent, so no review case is
    // derived from it and EligibleReceiveSource is satisfied).
    private static void ContinuationCoreFixtures(PilotState state, string dataPath)
    {
        state.Bindings.Add(new(-1201, "0012", 1, 101, ContinuationStart));
        state.Bindings.Add(new(-1202, "0021", 1, 101, ContinuationStart));
        state.Groups.Add(new Group("0021", -1202, "synthetic receiver group", [101]));
        state.Messages.Add(new Incoming(ContinuationMessageId, -1202, 45, 101, "0021", "text",
            "synthetic receive source", ContinuationStart, "live", "review", Intent: "request"));
        state.Messages.Add(new Incoming(ContinuationReviewMessageId, -1201, 46, 101, "0012", "photo",
            "synthetic review receipt", ContinuationStart, "live", "review"));
    }

    // Synthetic direct-customer payment claim carrying a split proposal over the review message, so
    // the Owner-role panel session can read the split view (PaymentSplits.cs ReadSplit / ReviewScope).
    private static void ContinuationReviewScopeFixture(PilotState state, string dataPath)
    {
        ContinuationCoreFixtures(state, dataPath);
        state.PaymentClaims.Add(new PaymentClaim(ContinuationSplitPaymentId, 0, Guid.Empty, 0, 0, "r1", "pending", "کد پیگیری",
            new PaymentEvidence(ContinuationReviewMessageId, "original", 0, 0, 1, new ReceiptBox(0, 0, 1, 1), "digest", "region", []),
            new PaymentIdentity("MOCKBANK", "PAYA", "کد پیگیری", "123", new DateOnly(2027, 1, 1), new TimeOnly(12, 0), 5_500_000, 0, 1),
            ContinuationStart, FinancialState: "unposted",
            Split: new PaymentSplit([new SplitProposal(Guid.NewGuid(), 1, 5_000_000, 500_000,
                new SplitBasis(1, 5_500_000, 0, 0), "دلیل تقسیم آزمایشی", "101", ContinuationStart)]),
            ObligationCustomer: "0012"));
    }

    private static void ContinuationTimingFixture(PilotState state)
    {
        state.TimingCases.Add(new TimingCase(ContinuationCaseId, 3, "original", 0, 0,
            new TimingAssessment("BoundaryPending", null, null, null, ContinuationStart, null, ContinuationDue, null),
            null, null, "synthetic evidence", ContinuationStart));
    }

    // Synthetic reserved instruction: one approved receive request, one versioned order with an
    // allocation reservation and share, and the sealed destination evidence the dispatch text reads.
    private static void ContinuationInstructionFixture(PilotState state, string dataPath)
    {
        ContinuationCoreFixtures(state, dataPath);
        var t = ContinuationStart;
        var evidence = Convert.ToBase64String(new Originals(dataPath).Seal(JsonSerializer.SerializeToUtf8Bytes(
            new AccountIdentifierEvidence("synthetic-account-5", "SYNTHETIC-ACCOUNT-5"))));
        state.ReceiveRequests.Add(new ReceiveRequest(1, ContinuationMessageId, "0021",
            [new BankAccountVersion(1, "legacy", "••••0005", evidence, "مالک آزمایشی", "مدرک آزمایشی", "مدرک آزمایشی", "101", t, true, "MOCKBANK", "MOCKBANK")],
            [new ReceiveRevision(1, 0, 1, 10_000_000, "irr", ContinuationDue, new ReceiveLimits(false, null, null, null, null),
                "ورودی آزمایشی", "101", t, new Dictionary<string, ReceiveFieldInput>())],
            [new AccountApproval(1, 0, "مدرک آزمایشی", "101", t)],
            [], [], "approved"));
        state.Orders.Add(new Order(ContinuationOrderId, "0021", "0012", "2027-01-02", 1_000_000, 0, "synthetic destination",
            ContinuationMessageId, -1202, -1201, SendStatus: "pending", ReceiveRequestId: 1, AccountVersion: 1,
            AllocationAmountIrr: 10_000_000, AllocationPlanId: ContinuationPlanId));
        state.Allocations.Add(new AllocationReservation(ContinuationPlanId, Guid.NewGuid(), 101, 1, 1, ContinuationDue, null,
            new AllocationVersions(1, 0, new Dictionary<string, long>()),
            [new AllocationShare(ContinuationOrderId, "0012", -1201, 1, 10_000_000, 10_000_000, 1, t, "synthetic")], t));
    }

    // The legacy staging activation quarantines every imported row by design. The synthetic fixture
    // rows used by these E2E cases are explicitly released through the existing internal AUTH-02
    // verification seam (test-only, no HTTP route, grants no authority); no other row is touched.
    private static void ReleaseSyntheticQuarantine(Pilot pilot, int? messageId = null, int? orderId = null)
    {
        pilot.MutatePanelAccountsForVerification(state =>
        {
            if (messageId is int m)
            {
                var index = state.Messages.FindIndex(row => row.Id == m);
                state.Messages[index] = state.Messages[index] with { Quarantined = false };
            }
            if (orderId is int o)
            {
                var index = state.Orders.FindIndex(row => row.Id == o);
                state.Orders[index] = state.Orders[index] with { Quarantined = false, SendStatus = "pending" };
            }
        });
    }

    private static async Task<Guid> CustomerId(HttpClient client, string code, string ownerToken)
    {
        var list = await Send(client, HttpMethod.Get, $"/api/customers?search={code}", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        var item = Assert.Single(list.Body.GetProperty("items").EnumerateArray(), row => row.GetProperty("kimiaCode").GetString() == code);
        return item.GetProperty("id").GetGuid();
    }

    private static string PreviewBody(Guid preview) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["preview"] = preview });

    private static async Task<Guid> ApprovalChallenge(HttpClient client, HttpMethod method, string path, string body,
        string token, string label, DateTimeOffset now) =>
        ExpectInPanelChallenge(await Send(client, method, path, body, token), label, now);

    private static async Task Approve(HttpClient client, Guid approvalId, string managerToken)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken)).Status);
    }

    private static async Task<Guid> PreviewAllocationSettings(ContinuationEnv env, string ownerToken)
    {
        var preview = await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/preview",
            """{"criteriaOrder":["EarlierDueDate","Urgency","MinimumNumberOfPayments"],"expectedVersion":0}""", ownerToken);
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        return preview.Body.GetProperty("preview").GetGuid();
    }

    private static async Task<Guid> PreviewCreditCeiling(ContinuationEnv env, Guid customerId, string ownerToken, long expectedVersion)
    {
        var preview = await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/preview",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["amountIrr"] = 50_000_000L, ["expectedVersion"] = expectedVersion, ["reason"] = "سقف آزمایشی" }), ownerToken);
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        return preview.Body.GetProperty("preview").GetGuid();
    }

    // E2E-APR02B-4 (rev4.21 continuation): the existing authorized Owner-role panel session executes
    // the previously fail-closed Owner/admin handler mutations after an independent Manager approves
    // the exact body-bound intent: allocation criteria settings confirm, credit ceiling confirm,
    // Owner-role review-queue scope + queue-warning settings confirm, receive-request create and
    // change, and settlement-day timing case assignment. Each mutation is applied once and the
    // approval cannot be replayed.
    [StageFact]
    public async Task OwnerAdmin_ContinuationOwnerPanelSessionExecutesApprovedOwnerAdminMutations()
    {
        using var env = new ContinuationEnv((state, path) =>
        {
            ContinuationCoreFixtures(state, path);
            ContinuationTimingFixture(state);
        });
        env.Start();
        ReleaseSyntheticQuarantine(env.Pilot, messageId: ContinuationMessageId);
        ReleaseSyntheticQuarantine(env.Pilot, messageId: ContinuationReviewMessageId);
        var ownerToken = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var managerToken = await Login(env.Client, "manager.gate", ManagerPassword, "manager");

        // --- AllocationSettings.cs: /api/allocation/settings/confirm (Owner+Manager sensitive gate). ---
        var allocationPreview = await PreviewAllocationSettings(env, ownerToken);
        var allocationBody = PreviewBody(allocationPreview);
        var allocationChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm",
            allocationBody, ownerToken, AllocationSettingsLabel, env.Clock.GetUtcNow());
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        var earlyAllocation = await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, ownerToken, allocationChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, earlyAllocation.Status);
        Assert.True(earlyAllocation.Body.GetProperty("approvalPending").GetBoolean());
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        await Approve(env.Client, allocationChallenge, managerToken);
        var allocationApplied = await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, ownerToken, allocationChallenge);
        Assert.Equal(HttpStatusCode.OK, allocationApplied.Status);
        var allocation = Assert.Single(env.Pilot.Snapshot().AllocationCriteriaSettings);
        Assert.Equal(1, allocation.Version);
        Assert.Equal(new[] { "EarlierDueDate", "Urgency", "MinimumNumberOfPayments" }, allocation.CriteriaOrder);
        Assert.Equal(1, allocationApplied.Body.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, ownerToken, allocationChallenge)).Status);

        // --- Credit.cs: /api/customers/{id}/credit-ceiling/confirm (Owner+Manager sensitive gate). ---
        var customerId = await CustomerId(env.Client, "0012", ownerToken);
        var creditPreview = await PreviewCreditCeiling(env, customerId, ownerToken, 0);
        var creditBody = PreviewBody(creditPreview);
        var creditChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm",
            creditBody, ownerToken, CreditCeilingLabel, env.Clock.GetUtcNow());
        Assert.Empty(env.Pilot.Snapshot().CreditCeilings);
        await Approve(env.Client, creditChallenge, managerToken);
        var creditApplied = await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", creditBody, ownerToken, creditChallenge);
        Assert.Equal(HttpStatusCode.OK, creditApplied.Status);
        var ceiling = Assert.Single(env.Pilot.Snapshot().CreditCeilings);
        Assert.Equal("0012", ceiling.Customer);
        Assert.Equal(50_000_000, ceiling.CeilingIrr);
        Assert.Equal(1, ceiling.Version);
        Assert.Equal(1, creditApplied.Body.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", creditBody, ownerToken, creditChallenge)).Status);

        // --- ReviewQueue.cs: the Owner-role panel session passes ReviewScope (queue read) and the
        //     Owner/admin queue-warning settings gate executes through the approved exact retry. ---
        var queue = await Send(env.Client, HttpMethod.Get, "/api/review/queue", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, queue.Status);
        var queuedItem = Assert.Single(queue.Body.EnumerateArray());
        Assert.Equal(ContinuationReviewMessageId, queuedItem.GetProperty("messageId").GetInt32());
        var queuePreview = await Send(env.Client, HttpMethod.Post, "/api/review/queue/settings/preview",
            """{"warningMinutes":30,"expectedVersion":0}""", ownerToken);
        Assert.Equal(HttpStatusCode.OK, queuePreview.Status);
        var queueBody = PreviewBody(queuePreview.Body.GetProperty("preview").GetGuid());
        var queueChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/review/queue/settings/confirm",
            queueBody, ownerToken, QueueSettingsLabel, env.Clock.GetUtcNow());
        Assert.Empty(env.Pilot.Snapshot().QueueWarningSettings);
        await Approve(env.Client, queueChallenge, managerToken);
        var queueApplied = await Send(env.Client, HttpMethod.Post, "/api/review/queue/settings/confirm", queueBody, ownerToken, queueChallenge);
        Assert.Equal(HttpStatusCode.OK, queueApplied.Status);
        var warningSettings = Assert.Single(env.Pilot.Snapshot().QueueWarningSettings);
        Assert.Equal(30, warningSettings.WarningMinutes);
        Assert.Equal(1, warningSettings.Version);

        // --- ReceiveRequests.cs: /api/receive-requests then /api/receive-requests/{id} (Owner+Operator
        //     sensitive gates) for the Owner-role panel session. ---
        var receiveDraft = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["messageId"] = ContinuationMessageId, ["sourceRevision"] = 0, ["kind"] = "legacy",
            ["identifier"] = "synthetic-account-5", ["actualOwner"] = "مالک آزمایشی",
            ["ownerSource"] = "مدرک آزمایشی", ["identifierSource"] = "مدرک آزمایشی",
            ["amount"] = "1000000", ["unit"] = "toman", ["due"] = "2027-01-03", ["split"] = false,
            ["source"] = "ورودی آزمایشی"
        });
        var createChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/receive-requests",
            receiveDraft, ownerToken, ReceiveCreateLabel, env.Clock.GetUtcNow());
        Assert.Empty(env.Pilot.Snapshot().ReceiveRequests);
        await Approve(env.Client, createChallenge, managerToken);
        var created = await Send(env.Client, HttpMethod.Post, "/api/receive-requests", receiveDraft, ownerToken, createChallenge);
        Assert.Equal(HttpStatusCode.OK, created.Status);
        var request = Assert.Single(env.Pilot.Snapshot().ReceiveRequests);
        Assert.Equal(1, request.Id);
        Assert.Equal(ContinuationMessageId, request.MessageId);
        Assert.Equal("draft", request.Status);
        Assert.Equal(10_000_000, request.Revisions[^1].TotalIrr);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/receive-requests", receiveDraft, ownerToken, createChallenge)).Status);

        var freezeBody = """{"action":"freeze","expectedVersion":1,"reason":"توقف آزمایشی"}""";
        var changeChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/receive-requests/1",
            freezeBody, ownerToken, ReceiveChangeLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, changeChallenge, managerToken);
        var changed = await Send(env.Client, HttpMethod.Post, "/api/receive-requests/1", freezeBody, ownerToken, changeChallenge);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        var frozen = Assert.Single(env.Pilot.Snapshot().ReceiveRequests);
        Assert.Equal("cancelled", frozen.Status);
        Assert.Equal(2, frozen.Revisions.Length);
        Assert.Contains(frozen.Holds, hold => hold.Reason == "توقف آزمایشی");

        // --- TimingCases.cs: /api/settlement-day/cases/{id} (Owner+Operator+Manager sensitive gate). ---
        var assignBody = """{"expectedVersion":1,"action":"assign","reason":"تخصیص آزمایشی","target":"101"}""";
        var timingChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/settlement-day/cases/{ContinuationCaseId}",
            assignBody, ownerToken, TimingLabel, env.Clock.GetUtcNow());
        Assert.Equal(1, Assert.Single(env.Pilot.Snapshot().TimingCases).Version);
        await Approve(env.Client, timingChallenge, managerToken);
        var timingApplied = await Send(env.Client, HttpMethod.Post, $"/api/settlement-day/cases/{ContinuationCaseId}", assignBody, ownerToken, timingChallenge);
        Assert.Equal(HttpStatusCode.NoContent, timingApplied.Status);
        var timingCase = Assert.Single(env.Pilot.Snapshot().TimingCases);
        Assert.Equal(101, timingCase.Owner);
        Assert.Equal("claimed", timingCase.Status);
        Assert.Equal(2, timingCase.Version);
        Assert.Contains(timingCase.Actions!, action => action.Action == "assign" && action.Role == StaffRole.Owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/settlement-day/cases/{ContinuationCaseId}", assignBody, ownerToken, timingChallenge)).Status);

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, ownerToken, managerToken);
    }

    // E2E-APR02B-5 (rev4.21 continuation): InstructionDispatch.cs — the Owner-only instruction send
    // and cancellation routes and the dispatch worker accept the live authorized Owner-role panel
    // session (existing Owner authority) and execute the real reservation/cancellation mutations;
    // the approval is consumed once and no legacy key is involved.
    [StageFact]
    public async Task OwnerAdmin_ContinuationOwnerPanelSessionDispatchesAndCancelsInstruction()
    {
        using var env = new ContinuationEnv(ContinuationInstructionFixture, settings => settings with { InstructionDispatchEnabled = true });
        env.Start();
        ReleaseSyntheticQuarantine(env.Pilot, messageId: ContinuationMessageId, orderId: ContinuationOrderId);
        var ownerToken = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var managerToken = await Login(env.Client, "manager.gate", ManagerPassword, "manager");
        Order Current() => env.Pilot.Snapshot().Orders.Single(order => order.Id == ContinuationOrderId);

        var sendChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/send",
            "{}", ownerToken, SendInstructionLabel, env.Clock.GetUtcNow());
        Assert.Equal("pending", Current().SendStatus);
        var pendingSend = await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/send", "{}", ownerToken, sendChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, pendingSend.Status);
        Assert.True(pendingSend.Body.GetProperty("approvalPending").GetBoolean());
        Assert.Equal("pending", Current().SendStatus);
        await Approve(env.Client, sendChallenge, managerToken);
        var queued = await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/send", "{}", ownerToken, sendChallenge);
        Assert.Equal(HttpStatusCode.OK, queued.Status);
        Assert.Equal("queued", queued.Body.GetProperty("status").GetString());
        var queuedOrder = Current();
        Assert.Equal("queued", queuedOrder.SendStatus);
        Assert.True(queuedOrder.QueuedBy is < 0); // live panel-session actor key, never the legacy Telegram owner id
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/send", "{}", ownerToken, sendChallenge)).Status);

        // The existing dispatch worker sends the queued instruction for the live Owner panel session.
        var sent = new List<(long Chat, string Text)>();
        Assert.True(await env.Pilot.DispatchNextInstruction((chat, text, _) => { sent.Add((chat, text)); return Task.FromResult(901L); }, default));
        var instruction = Assert.Single(sent);
        Assert.Equal(-1201L, instruction.Chat);
        Assert.Contains($"GS-{ContinuationOrderId}", instruction.Text);
        Assert.Contains("۱۸ تهران", instruction.Text);
        var confirmedOrder = Current();
        Assert.Equal("confirmed", confirmedOrder.SendStatus);
        Assert.Equal(901L, confirmedOrder.TelegramMessage);

        // Cancellation request then confirmation, each through its own independent Manager approval.
        var cancelRequestBody = """{"action":"request","reason":"دلیل لغو آزمایشی"}""";
        var cancelRequestChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/cancellation",
            cancelRequestBody, ownerToken, CancelInstructionLabel, env.Clock.GetUtcNow());
        Assert.Null(Current().Cancellation);
        await Approve(env.Client, cancelRequestChallenge, managerToken);
        var cancelRequested = await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/cancellation", cancelRequestBody, ownerToken, cancelRequestChallenge);
        Assert.Equal(HttpStatusCode.OK, cancelRequested.Status);
        var pendingCancellation = Current();
        Assert.Equal("cancellationPending", pendingCancellation.InstructionStatus);
        Assert.Equal("queued", pendingCancellation.Cancellation!.NoticeStatus);
        Assert.Null(pendingCancellation.Cancellation.VerifiedAt);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/cancellation", cancelRequestBody, ownerToken, cancelRequestChallenge)).Status);

        // The cancellation notice is dispatched by the same worker for the live Owner panel session.
        sent.Clear();
        Assert.True(await env.Pilot.DispatchNextInstruction((chat, text, _) => { sent.Add((chat, text)); return Task.FromResult(902L); }, default));
        var notice = Assert.Single(sent);
        Assert.Equal(-1201L, notice.Chat);
        Assert.Contains($"GS-{ContinuationOrderId}", notice.Text);
        Assert.Contains("پرداخت نکنید", notice.Text);
        Assert.Equal("confirmed", Current().Cancellation!.NoticeStatus);

        var confirmBody = """{"action":"confirm","reason":"دلیل لغو آزمایشی","evidence":"مدرک آزمایشی بررسی نبود پرداخت","noPaymentInFlight":true}""";
        var confirmChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/cancellation",
            confirmBody, ownerToken, CancelInstructionLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, confirmChallenge, managerToken);
        var confirmed = await Send(env.Client, HttpMethod.Post, $"/api/order/{ContinuationOrderId}/cancellation", confirmBody, ownerToken, confirmChallenge);
        Assert.Equal(HttpStatusCode.OK, confirmed.Status);
        Assert.Equal("cancelled", confirmed.Body.GetProperty("status").GetString());
        var cancelledOrder = Current();
        Assert.Equal("cancelled", cancelledOrder.InstructionStatus);
        Assert.NotNull(cancelledOrder.Cancellation!.VerifiedAt);
        Assert.Equal(10_000_000, env.Pilot.Snapshot().Allocations.Single().Shares.Single(share => share.OrderId == ContinuationOrderId).ReleasedIrr);

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, OperatorPassword,
            AccountantPassword, SupportPassword, ownerToken, managerToken);
    }

    // E2E-APR02B-6 (rev4.21 continuation): negative boundaries for the extended Owner/admin handler
    // guards — other panel roles are NOT migrated (APR-03), self-approval is rejected, stale/revoked
    // Owner sessions cannot consume an approval, a changed/wrong intent is rejected without consuming
    // the approval, the legacy 64-character key keeps the unchanged Telegram-only gate, the
    // Accountant-only creditor-balance confirm stays outside the Owner/admin path, and no denial
    // mutates state.
    [StageFact]
    public async Task OwnerAdmin_ContinuationNegativesUnauthorizedStaleRevokedSelfWrongIntentLegacyKey()
    {
        using var env = new ContinuationEnv((state, path) => ContinuationCoreFixtures(state, path));
        env.Start();
        var ownerToken = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var ownerSecond = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var managerToken = await Login(env.Client, "manager.gate", ManagerPassword, "manager");
        var manager2Token = await Login(env.Client, "manager2.gate", Manager2Password, "manager");
        var operatorToken = await Login(env.Client, "operator.gate", OperatorPassword, "operator");
        var accountantToken = await Login(env.Client, "accountant.gate", AccountantPassword, "accountant");
        var supportToken = await Login(env.Client, "support.gate", SupportPassword, "support");
        var customerId = await CustomerId(env.Client, "0012", ownerToken);

        // --- Role gates retained before any approval (no broadening): non-eligible roles are 403
        //     without an in-panel challenge on Owner-only gates. ---
        var allocationBody = PreviewBody(Guid.NewGuid());
        foreach (var denied in new[] { operatorToken, accountantToken, supportToken, managerToken })
        {
            var gate = await Send(env.Client, HttpMethod.Post, "/api/groups/-1201/members/303/role", RoleBody, denied);
            Assert.Equal(HttpStatusCode.Forbidden, gate.Status);
            Assert.False(gate.Body.TryGetProperty("approvalRequired", out _));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody)).Status);

        // --- Self-approval and non-Manager approvers on an extended Owner/admin gate (credit confirm). ---
        var creditPreview = await PreviewCreditCeiling(env, customerId, ownerToken, 0);
        var creditBody = PreviewBody(creditPreview);
        var creditChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm",
            creditBody, ownerToken, CreditCeilingLabel, env.Clock.GetUtcNow());
        foreach (var denied in new[] { ownerToken, ownerSecond, operatorToken, accountantToken, supportToken, BaselineTests.OwnerToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{creditChallenge}/approve", "{}", denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{creditChallenge}/reject", "{}", denied)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{creditChallenge}/approve", "{}")).Status);
        Assert.Empty(env.Pilot.Snapshot().CreditCeilings);
        await Approve(env.Client, creditChallenge, managerToken);

        // --- Changed/wrong intent is rejected and does not consume the approval; the exact retry
        //     then consumes it once. A Manager's panel session on the same gate stays legacy-only. ---
        var wrongBody = PreviewBody(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", wrongBody, ownerToken, creditChallenge)).Status);
        Assert.Empty(env.Pilot.Snapshot().CreditCeilings);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", creditBody, ownerToken, creditChallenge)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        var creditApplied = await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", creditBody, ownerToken, creditChallenge);
        Assert.Equal(HttpStatusCode.OK, creditApplied.Status);
        Assert.Equal(50_000_000, Assert.Single(env.Pilot.Snapshot().CreditCeilings).CeilingIrr);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", creditBody, ownerToken, creditChallenge)).Status);
        var managerChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm",
            creditBody, managerToken, CreditCeilingLabel, env.Clock.GetUtcNow());
        // The Manager's own second session cannot approve it; the independent second Manager can,
        // and the Manager panel session is still legacy-only on the handler (403, no ceiling change).
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerChallenge}/approve", "{}", managerToken)).Status);
        await Approve(env.Client, managerChallenge, manager2Token);
        var managerRetry = await Send(env.Client, HttpMethod.Post, $"/api/customers/{customerId}/credit-ceiling/confirm", creditBody, managerToken, managerChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, managerRetry.Status);
        Assert.Equal(50_000_000, Assert.Single(env.Pilot.Snapshot().CreditCeilings).CeilingIrr);

        // --- A panel Operator on the Owner+Operator receive-request gate (same in-panel channel,
        //     but Operator paths are APR-03 scope): approved exact retry still fails closed 403 and
        //     no receive request is created. ---
        var receiveDraft = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["messageId"] = ContinuationMessageId, ["sourceRevision"] = 0, ["kind"] = "legacy",
            ["identifier"] = "synthetic-account-5", ["actualOwner"] = "مالک آزمایشی",
            ["ownerSource"] = "مدرک آزمایشی", ["identifierSource"] = "مدرک آزمایشی",
            ["amount"] = "1000000", ["unit"] = "toman", ["due"] = "2027-01-03", ["split"] = false,
            ["source"] = "ورودی آزمایشی"
        });
        var operatorChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/receive-requests",
            receiveDraft, operatorToken, ReceiveCreateLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, operatorChallenge, managerToken);
        var operatorRetry = await Send(env.Client, HttpMethod.Post, "/api/receive-requests", receiveDraft, operatorToken, operatorChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, operatorRetry.Status);
        Assert.Empty(env.Pilot.Snapshot().ReceiveRequests);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/receive-requests", receiveDraft, operatorToken, operatorChallenge)).Status);

        // --- Legacy 64-character key keeps the unchanged Telegram-only gate (no in-panel challenge,
        //     no approvalRequired, no mutation) on the extended Owner/admin routes. ---
        foreach (var (path, body) in new[]
        {
            ("/api/allocation/settings/confirm", allocationBody),
            ($"/api/customers/{customerId}/credit-ceiling/confirm", creditBody),
            ("/api/receive-requests", receiveDraft),
            ("/api/review/queue/settings/confirm", allocationBody)
        })
        {
            var legacy = await Send(env.Client, HttpMethod.Post, path, body, BaselineTests.OwnerToken);
            Assert.Equal(HttpStatusCode.Forbidden, legacy.Status);
            Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(legacy.Body));
            Assert.Equal(TelegramRequiredError, legacy.Body.GetProperty("error").GetString());
        }
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        Assert.Empty(env.Pilot.Snapshot().ReceiveRequests);
        Assert.Empty(env.Pilot.Snapshot().QueueWarningSettings);
        Assert.Equal(50_000_000, Assert.Single(env.Pilot.Snapshot().CreditCeilings).CeilingIrr);

        // --- Revoked requester session: logout invalidates the live Owner session, the approved
        //     challenge cannot be consumed (old token 401, approve 409, new session 403) and no
        //     allocation settings are written. ---
        var logoutOwner = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var allocationPreview = await PreviewAllocationSettings(env, logoutOwner);
        var allocationConfirm = PreviewBody(allocationPreview);
        var logoutChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm",
            allocationConfirm, logoutOwner, AllocationSettingsLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, logoutChallenge, managerToken);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, "/api/auth/logout", "{}", logoutOwner)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationConfirm, logoutOwner, logoutChallenge)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{logoutChallenge}/approve", "{}", managerToken)).Status);
        var ownerAfterLogout = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationConfirm, ownerAfterLogout, logoutChallenge)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);

        // --- Stale credential version (external rotation): the approved Owner/admin challenge is
        //     invalidated, the retry is 401 and no allocation settings are written. ---
        var allocationPreview2 = await PreviewAllocationSettings(env, ownerAfterLogout);
        var allocationConfirm2 = PreviewBody(allocationPreview2);
        var staleChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm",
            allocationConfirm2, ownerAfterLogout, AllocationSettingsLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, staleChallenge, managerToken);
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelCredentials.FindIndex(item => item.AccountId == env.Owner.Id);
            var current = state.PanelCredentials[index];
            state.PanelCredentials[index] = PanelPasswordHasher.CreateCredential(current.Id, current.AccountId,
                OwnerPassword, mustChangePassword: false, version: current.Version + 1, createdAt: current.CreatedAt,
                updatedAt: current.CreatedAt.AddMinutes(1));
        });
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{staleChallenge}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationConfirm2, ownerAfterLogout, staleChallenge)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        var ownerFresh = await Login(env.Client, "owner.gate", OwnerPassword, "owner");

        // --- CreditorBalance.cs is NOT owned (Accountant-only confirm, no Owner role): an Owner
        //     panel session is refused at the role gate without an in-panel challenge; an Accountant
        //     panel session (APR-03, unchanged) still fails closed 403 after approval; no mutation. ---
        var paymentId = Guid.NewGuid();
        var creditorBody = """{"amountIrr":0,"expectedVersion":1,"reason":"رد آزمایشی"}""";
        var ownerCreditor = await Send(env.Client, HttpMethod.Post, $"/api/payment-splits/{paymentId}/creditor-balance/confirm", creditorBody, ownerFresh);
        Assert.Equal(HttpStatusCode.Forbidden, ownerCreditor.Status);
        Assert.False(ownerCreditor.Body.TryGetProperty("approvalRequired", out _));
        var accountantChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/payment-splits/{paymentId}/creditor-balance/confirm",
            creditorBody, accountantToken, CreditorBalanceLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, accountantChallenge, managerToken);
        var accountantRetry = await Send(env.Client, HttpMethod.Post, $"/api/payment-splits/{paymentId}/creditor-balance/confirm", creditorBody, accountantToken, accountantChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, accountantRetry.Status);
        Assert.Empty(env.Pilot.Snapshot().CreditorBalances);

        // --- No-intent default-deny routes stay default-deny (no challenge, no approvalRequired,
        //     no mutation) even for the Owner panel session. ---
        var legacyOrder = await Send(env.Client, HttpMethod.Post, "/api/order", """{"messageId":1}""", ownerFresh);
        Assert.Equal(HttpStatusCode.Forbidden, legacyOrder.Status);
        Assert.False(legacyOrder.Body.TryGetProperty("approvalRequired", out _));
        var deliver = await Send(env.Client, HttpMethod.Post, "/api/deliver", "{}", ownerFresh);
        Assert.Equal(HttpStatusCode.Forbidden, deliver.Status);
        Assert.False(deliver.Body.TryGetProperty("approvalRequired", out _));
        Assert.Single(env.Pilot.Snapshot().Orders);
        Assert.Single(env.Pilot.Snapshot().Entries);

        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, AccountantPassword, SupportPassword, ownerToken, ownerSecond, ownerFresh, managerToken,
            operatorToken, accountantToken, supportToken);
    }

    // E2E-APR02B-7 (rev4.21 continuation): ReviewScope admits only the live Owner-role panel session
    // for the Owner-role review queue routes; the legacy Telegram-keyed claim capacity and the
    // non-Owner panel Operator path are unchanged (APR-03 scope), and the split-approver matrix is
    // not broadened.
    [StageFact]
    public async Task OwnerAdmin_ContinuationReviewScopeAdmitsOnlyOwnerPanelSessionAndKeepsLegacyPolicies()
    {
        using var env = new ContinuationEnv(ContinuationReviewScopeFixture,
            settings => settings with { ReviewQueue = new ReviewPolicy(true, 600, new() { [101] = 4 }) });
        env.Start();
        ReleaseSyntheticQuarantine(env.Pilot, messageId: ContinuationReviewMessageId);
        var ownerToken = await Login(env.Client, "owner.gate", OwnerPassword, "owner");
        var managerToken = await Login(env.Client, "manager.gate", ManagerPassword, "manager");
        var operatorToken = await Login(env.Client, "operator.gate", OperatorPassword, "operator");

        // Review queue read: the Owner-role panel session sees the synthetic review case (message 3)
        // through ReviewScope; the Operator panel session remains outside ReviewScope.
        var ownerQueue = await Send(env.Client, HttpMethod.Get, "/api/review/queue", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, ownerQueue.Status);
        Assert.Equal(ContinuationReviewMessageId, Assert.Single(ownerQueue.Body.EnumerateArray()).GetProperty("messageId").GetInt32());
        var operatorQueue = await Send(env.Client, HttpMethod.Get, "/api/review/queue", token: operatorToken);
        Assert.Equal(HttpStatusCode.OK, operatorQueue.Status);
        Assert.Empty(operatorQueue.Body.EnumerateArray());

        // /api/review/queue/{id} claim: the Owner panel session passes the legacy ReviewScope guard
        // and reaches the unchanged Telegram-id-keyed claim-capacity policy (409 ReviewConflict, no
        // claim created); the panel Operator session is still refused by the legacy-only guard (403).
        const string claimBody = """{"slipId":"original","expectedVersion":0,"action":"claim"}""";
        var ownerClaimChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}",
            claimBody, ownerToken, ReviewLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, ownerClaimChallenge, managerToken);
        var ownerClaim = await Send(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}", claimBody, ownerToken, ownerClaimChallenge);
        Assert.Equal(HttpStatusCode.Conflict, ownerClaim.Status);
        var operatorClaimChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}",
            claimBody, operatorToken, ReviewLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, operatorClaimChallenge, managerToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}", claimBody, operatorToken, operatorClaimChallenge)).Status);
        Assert.Null(Assert.Single(env.Pilot.Snapshot().Messages, row => row.Id == ContinuationReviewMessageId).Reviews);

        // /api/review/queue/{id}/split proposal: the Owner panel session passes ReviewScope and then
        // fails on the existing claim-ownership precondition (409, no split); the Operator remains 403.
        var splitBody = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["action"] = "propose", ["key"] = Guid.NewGuid(), ["expectedVersion"] = 0, ["reason"] = "دلیل تقسیم آزمایشی",
            ["slipId"] = "original", ["reviewVersion"] = 0, ["ordinaryIrr"] = "5000000", ["extraIrr"] = "500000"
        });
        var ownerSplitChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}/split",
            splitBody, ownerToken, SplitProposalLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, ownerSplitChallenge, managerToken);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}/split", splitBody, ownerToken, ownerSplitChallenge)).Status);
        var operatorSplitChallenge = await ApprovalChallenge(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}/split",
            splitBody, operatorToken, SplitProposalLabel, env.Clock.GetUtcNow());
        await Approve(env.Client, operatorSplitChallenge, managerToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/review/queue/{ContinuationReviewMessageId}/split", splitBody, operatorToken, operatorSplitChallenge)).Status);
        Assert.Single(env.Pilot.Snapshot().PaymentClaims);

        // /api/payment-splits/{paymentId} (ReadSplit / PaymentSplits.cs): the Owner-role panel session
        // passes the legacy ReviewScope guard inside CanReadSplit and reads the split view of the
        // direct-customer claim; the panel Operator session stays outside ReviewScope (403, APR-03).
        var ownerSplitRead = await Send(env.Client, HttpMethod.Get, $"/api/payment-splits/{ContinuationSplitPaymentId}", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, ownerSplitRead.Status);
        Assert.Equal(ContinuationSplitPaymentId, ownerSplitRead.Body.GetProperty("paymentId").GetGuid());
        Assert.Equal("split_held", ownerSplitRead.Body.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, $"/api/payment-splits/{ContinuationSplitPaymentId}", token: operatorToken)).Status);

        // /api/payment-splits/{paymentId} (ChangeSplit / PaymentSplits.cs) is not broadened: the
        // split-approver matrix stays the existing Telegram-id configuration (no new approver), so
        // the Owner panel session receives no in-panel challenge (403 without approvalRequired) and
        // no claim/split is created.
        var changeSplitBody = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["action"] = "approve", ["key"] = Guid.NewGuid(), ["expectedVersion"] = 1, ["reason"] = "تأیید تقسیم آزمایشی"
        });
        var splitApprove = await Send(env.Client, HttpMethod.Post, $"/api/payment-splits/{Guid.NewGuid()}", changeSplitBody, ownerToken);
        Assert.Equal(HttpStatusCode.Forbidden, splitApprove.Status);
        Assert.False(splitApprove.Body.TryGetProperty("approvalRequired", out _));
        var unchangedClaim = Assert.Single(env.Pilot.Snapshot().PaymentClaims);
        Assert.Null(unchangedClaim.Split!.Approval);
        Assert.Null(unchangedClaim.Split.NonPayment);
    }
}
