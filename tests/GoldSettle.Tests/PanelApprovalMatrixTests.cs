using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

// APR-01 (revision 4.17, 2027-01-01) — real HTTP API + disposable PostgreSQL E2E for the in-panel
// independent approval channel backend. Synthetic data only; real ASP.NET HTTP pipeline
// (WebApplicationFactory<Program> through UseRouting/auth middleware/routes) and real PostgreSQL 18
// task database (V01) via PanelAuthEnvironment. Owner E2E-only scope: G4 is NOT RUN; no unit,
// focused or full backend suite is executed for this card.
// Covers: authorized independent Manager second-actor panel-session approval (no Passkey, no
// self-approval), exact-intent challenge binding, single-use consumption, approve/reject/cancel,
// audit without secrets, expiry/session/logout/restart behaviour, unchanged legacy Telegram-only
// behaviour and legacy 64-character key rejection on the new channel, and preserved role/scope gates.
public sealed class PanelApprovalMatrixTests
{
    private const string OwnerPassword = "Synthetic-Approval-Owner-pass-1a2b";
    private const string ManagerPassword = "Synthetic-Approval-Manager-pass-3c4d";
    private const string Manager2Password = "Synthetic-Approval-Manager2-pass-5e6f";
    private const string OperatorPassword = "Synthetic-Approval-Operator-pass-7a8b";
    private const string SupportPassword = "Synthetic-Approval-Support-pass-9c0d";
    private const string OwnerDisplay = "مالک آزمایشی تأیید";
    private const string ManagerDisplay = "مدیر آزمایشی تأیید";
    private const string Manager2Display = "مدیر دوم آزمایشی تأیید";
    private const string OperatorDisplay = "اپراتور آزمایشی تأیید";
    private const string SupportDisplay = "پشتیبان آزمایشی تأیید";
    private const string StatusRoute = "/api/customers/{0}/status";
    private const string StatusLabel = "تغییر وضعیت مشتری";
    private const string AllowLabel = "عضویت کارکنان";
    private const string AllocationSettingsLabel = "ثبت معیارهای تخصیص";
    private const string InPanelError = "تأیید مستقل توسط مدیر دیگر در پنل لازم است.";
    private const string TelegramRequiredError = "برای تأیید این عملیات، ربات تلگرام باید فعال باشد.";
    private const string ForbiddenError = "دسترسی مجاز نیست.";
    private const string InvalidRequestError = "درخواست معتبر نیست.";

    private readonly record struct HttpResult(HttpStatusCode Status, string Raw, JsonElement Body, string? CacheControl);

    private sealed class ApprovalEnv : IDisposable
    {
        internal PanelAuthEnvironment Environment { get; } = new();
        internal PanelAccount Owner { get; }
        internal PanelAccount Manager { get; }
        internal PanelAccount Manager2 { get; }
        internal PanelAccount Operator { get; }
        internal PanelAccount Support { get; }
        internal HttpClient Client => Environment.Client;
        internal PanelAuthTestClock Clock => Environment.Clock;
        internal string Connection => Environment.Connection;
        internal Pilot Pilot => Environment.Pilot;

        internal ApprovalEnv()
        {
            Owner = Environment.AddAccount("owner.approval", OwnerDisplay, StaffRole.Owner, null, true, false, OwnerPassword);
            Manager = Environment.AddAccount("manager.approval", ManagerDisplay, StaffRole.Manager, null, true, false, ManagerPassword);
            Manager2 = Environment.AddAccount("manager2.approval", Manager2Display, StaffRole.Manager, null, true, false, Manager2Password);
            Operator = Environment.AddAccount("operator.approval", OperatorDisplay, StaffRole.Operator, null, true, false, OperatorPassword);
            Support = Environment.AddAccount("support.approval", SupportDisplay, StaffRole.Support, null, true, false, SupportPassword);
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

    private static async Task<string> LoginToken(ApprovalEnv env, string username, string password, string role) =>
        (await PanelAuthHttp.LoginAsync(env.Client, username, password, role)).GetProperty("sessionToken").GetString()!;

    private static async Task<(Guid Id, long Version, string Status)> Customer0012(ApprovalEnv env, string ownerToken)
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

    // E2E-APR01-1: Owner session requests a customer status change; the challenge is in-panel only
    // (no Telegram command/secret); only an independent Manager session sees it in the inbox; approve
    // marks the exact intent, the requester's exact retry consumes it once and mutates, a changed
    // body or a replay fails closed, and the audit records issued/approved/consumed without secrets.
    [StageFact]
    public async Task Apr01_ManagerApprovesExactIntentOnceAndAuditHasNoSecrets()
    {
        using var env = new ApprovalEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.approval", Manager2Password, "manager");
        var operatorToken = await LoginToken(env, "operator.approval", OperatorPassword, "operator");
        var supportToken = await LoginToken(env, "support.approval", SupportPassword, "support");
        var customer = await Customer0012(env, ownerToken);
        Assert.Equal("ACTIVE", customer.Status);
        Assert.Equal(1, customer.Version);
        var path = string.Format(StatusRoute, customer.Id);
        var body = StatusBody("INACTIVE", customer.Version, "synthetic in-panel approval");

        var start = await Send(env.Client, HttpMethod.Post, path, body, ownerToken);
        var approvalId = ExpectInPanelChallenge(start, StatusLabel, t0);

        // Nothing changed while the exact-intent challenge is pending.
        var pendingCustomer = await Send(env.Client, HttpMethod.Get, $"/api/customers/{customer.Id}", token: ownerToken);
        Assert.Equal("ACTIVE", pendingCustomer.Body.GetProperty("status").GetString());
        Assert.Equal(1, pendingCustomer.Body.GetProperty("version").GetInt64());

        // While the challenge is pending, a premature retry with its id is 403 approvalPending and
        // changes nothing (existing pending-state contract preserved).
        var pendingRetry = await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.Forbidden, pendingRetry.Status);
        Assert.True(pendingRetry.Body.GetProperty("approvalPending").GetBoolean());

        // Inbox eligibility: only an active Manager panel session (never anonymous, legacy key, Owner,
        // Operator or Support); a second Manager session sees the same pending item.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: BaselineTests.OwnerToken)).Status);
        foreach (var denied in new[] { ownerToken, operatorToken, supportToken })
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: denied)).Status);
        var managerInbox = await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken);
        var item = Assert.Single(Inbox(managerInbox).EnumerateArray());
        Assert.Equal(new[] { "expiresAt", "id", "operation", "requestedAt", "requestedBy", "status" }, PanelAuthLoginTests.PropertyNames(item));
        Assert.Equal(approvalId, item.GetProperty("id").GetGuid());
        Assert.Equal(StatusLabel, item.GetProperty("operation").GetString());
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.Equal(t0, DateTimeOffset.Parse(item.GetProperty("requestedAt").GetString()!));
        Assert.Equal(t0.AddMinutes(3), DateTimeOffset.Parse(item.GetProperty("expiresAt").GetString()!));
        var requestedBy = item.GetProperty("requestedBy");
        Assert.Equal(new[] { "accountId", "displayName", "role" }, PanelAuthLoginTests.PropertyNames(requestedBy));
        Assert.Equal(env.Owner.Id, requestedBy.GetProperty("accountId").GetGuid());
        Assert.Equal(OwnerDisplay, requestedBy.GetProperty("displayName").GetString());
        Assert.Equal("owner", requestedBy.GetProperty("role").GetString());
        Assert.DoesNotContain("requestSha256", managerInbox.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("code", managerInbox.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(approvalId, Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).EnumerateArray())
            .GetProperty("id").GetGuid());

        // Approve body is exactly {} (or empty): any credential/password/role field is 400 and the
        // challenge stays pending (no self-approval or Passkey/WebAuthn field is accepted).
        foreach (var bad in new[] { "{\"password\":\"x\"}", "{\"role\":\"manager\"}", "{\"approved\":true}", "not-json", "[]" })
        {
            var invalid = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", bad, managerToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
            Assert.Equal(InvalidRequestError, invalid.Body.GetProperty("error").GetString());
        }
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());

        // Independent Manager approves; the item leaves both Managers' inboxes and is no longer pending.
        var approve = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, approve.Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", manager2Token)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/reject", "{}", manager2Token)).Status);

        // Exact intent: a changed body never reuses the approved challenge and changes nothing.
        var changed = StatusBody("BLOCKED", customer.Version, "changed synthetic body");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, changed, ownerToken, approvalId)).Status);
        Assert.Equal("ACTIVE", env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Status);

        // The requester's exact retry consumes the approval once and applies the mutation.
        var applied = await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.OK, applied.Status);
        Assert.Equal("INACTIVE", applied.Body.GetProperty("status").GetString());
        Assert.Equal(2, applied.Body.GetProperty("version").GetInt64());
        var persisted = env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012");
        Assert.Equal("INACTIVE", persisted.Status);
        Assert.Equal(2, persisted.Version);

        // Single use: the consumed approval can never be replayed or re-approved.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken)).Status);
        Assert.Equal(2, env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Version);

        // Audit: issued/approved/consumed with requester and approver account ids and roles, final
        // field outcome, no code/token/password or other secret; existing customer history format intact.
        var state = await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, state.Status);
        var audit = AuditOutcomes(state, approvalId);
        Assert.Contains(audit, outcome => outcome.EndsWith(";outcome=issued", StringComparison.Ordinal));
        Assert.Contains(audit, outcome => outcome.EndsWith(";outcome=consumed", StringComparison.Ordinal));
        var approved = Assert.Single(audit, outcome => outcome.EndsWith(";outcome=approved", StringComparison.Ordinal));
        Assert.Contains($"requesterAccount={env.Owner.Id:D}", approved, StringComparison.Ordinal);
        Assert.Contains("requesterRole=owner", approved, StringComparison.Ordinal);
        Assert.Contains($"approverAccount={env.Manager.Id:D}", approved, StringComparison.Ordinal);
        Assert.Contains("approverRole=manager", approved, StringComparison.Ordinal);
        Assert.Contains($"operation={StatusLabel}", approved, StringComparison.Ordinal);
        Assert.All(audit, outcome => Assert.DoesNotContain("code=", outcome, StringComparison.OrdinalIgnoreCase));
        var history = await Send(env.Client, HttpMethod.Get, $"/api/customers/{customer.Id}/history", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, history.Status);
        Assert.Contains("outcome=approved", history.Raw, StringComparison.Ordinal);

        // No password, session token or approval secret is persisted in the disposable PostgreSQL state.
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, Manager2Password,
            OperatorPassword, SupportPassword, ownerToken, managerToken, manager2Token, operatorToken, supportToken);
    }

    // E2E-APR01-2: no self-approval (same account, any session), non-Manager/legacy-key callers are
    // rejected, and existing role gates are retained: an approved Manager cannot execute an Owner-only
    // operation, while the Owner requester's own exact retry succeeds; a failed mutation never restores
    // the consumed approval.
    [StageFact]
    public async Task Apr01_NoSelfApprovalRoleGatesRetainedAndFailedMutationDoesNotRestoreApproval()
    {
        using var env = new ApprovalEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var managerSecondToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.approval", Manager2Password, "manager");
        var operatorToken = await LoginToken(env, "operator.approval", OperatorPassword, "operator");
        var supportToken = await LoginToken(env, "support.approval", SupportPassword, "support");

        // A Manager session raises a Manager-accessible sensitive panel operation challenge.
        var allocationBody = JsonSerializer.Serialize(new Dictionary<string, object?> { ["preview"] = Guid.NewGuid() });
        var managerStart = await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken);
        var managerApproval = ExpectInPanelChallenge(managerStart, AllocationSettingsLabel, t0);

        // No self-approval: the requester's own account, from its first or a second session, never
        // lists or approves/rejects its own request; non-Manager and legacy-key callers are rejected.
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerSecondToken)).EnumerateArray());
        foreach (var self in new[] { managerToken, managerSecondToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/approve", "{}", self)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/reject", "{}", self)).Status);
        }
        foreach (var denied in new[] { ownerToken, operatorToken, supportToken, BaselineTests.OwnerToken })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/approve", "{}", denied)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/reject", "{}", denied)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/approve", "{}")).Status);

        // A different Manager account lists and approves it; the requester's own retry is consumed once
        // and the non-owned route guard still fails the mutation closed (no settings change, no replay).
        var otherInbox = Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: manager2Token)).EnumerateArray());
        Assert.Equal(managerApproval, otherInbox.GetProperty("id").GetGuid());
        Assert.Equal(env.Manager.Id, otherInbox.GetProperty("requestedBy").GetProperty("accountId").GetGuid());
        Assert.Equal("manager", otherInbox.GetProperty("requestedBy").GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{managerApproval}/approve", "{}", manager2Token)).Status);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        var retry = await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken, managerApproval);
        Assert.True(retry.Status is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.BadRequest);
        Assert.Empty(env.Pilot.Snapshot().AllocationCriteriaSettings);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allocation/settings/confirm", allocationBody, managerToken, managerApproval)).Status);
        var managerAudit = AuditOutcomes(await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken), managerApproval);
        Assert.Contains(managerAudit, outcome => outcome.EndsWith(";outcome=consumed", StringComparison.Ordinal) &&
            outcome.Contains($"approverAccount={env.Manager2.Id:D}", StringComparison.Ordinal));

        // Existing role gates are retained before any approval: Operator/Manager cannot request an
        // Owner-only sensitive operation (403 without approvalRequired) and Owner cannot use the
        // Manager-only manager commands route.
        var customer = await Customer0012(env, ownerToken);
        var statusBody = StatusBody("INACTIVE", customer.Version, "synthetic role gate");
        var statusPath = string.Format(StatusRoute, customer.Id);
        foreach (var denied in new[] { operatorToken, managerToken, supportToken })
        {
            var deniedStatus = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, denied);
            Assert.Equal(HttpStatusCode.Forbidden, deniedStatus.Status);
            Assert.False(deniedStatus.Body.TryGetProperty("approvalRequired", out _));
        }
        var ownerManagerRoute = await Send(env.Client, HttpMethod.Post, "/api/policies/confirm",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["preview"] = Guid.NewGuid() }), ownerToken);
        Assert.Equal(HttpStatusCode.Forbidden, ownerManagerRoute.Status);
        Assert.False(ownerManagerRoute.Body.TryGetProperty("approvalRequired", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allow",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["chatId"] = "-1201", ["userId"] = "301", ["role"] = 1 }), operatorToken)).Status);

        // The approval is bound to the requesting session/authority: a Manager presenting the Owner's
        // approved id on the Owner-only route is rejected and does not consume it, the Owner's exact
        // retry then applies the change, and replay fails closed.
        var ownerStart = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken);
        var ownerApproval = ExpectInPanelChallenge(ownerStart, StatusLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{ownerApproval}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, statusPath, statusBody, managerToken, ownerApproval)).Status);
        Assert.Equal("ACTIVE", env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Status);
        var ownerApplied = await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken, ownerApproval);
        Assert.Equal(HttpStatusCode.OK, ownerApplied.Status);
        Assert.Equal("INACTIVE", ownerApplied.Body.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, statusPath, statusBody, ownerToken, ownerApproval)).Status);

        // A legacy 64-character key is never accepted by the new in-panel channel (no legacy fallback).
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{ownerApproval}/approve", "{}", BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{ownerApproval}/reject", "{}", BaselineTests.OwnerToken)).Status);
    }

    // E2E-APR01-3: reject invalidates the challenge (retry fails closed; a new operation/approval is
    // required), optional reason is audit-only and escaped, cancel stays the existing requester-only
    // no-op-safe route, unknown ids are 404, non-pending ids are 409 and strict body validation is 400.
    [StageFact]
    public async Task Apr01_RejectCancelUnknownConflictAndStrictValidation()
    {
        using var env = new ApprovalEnv();
        var ownerToken = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var manager2Token = await LoginToken(env, "manager2.approval", Manager2Password, "manager");
        var customer = await Customer0012(env, ownerToken);
        var path = string.Format(StatusRoute, customer.Id);
        var body = StatusBody("INACTIVE", customer.Version, "synthetic rejection flow");

        var start = await Send(env.Client, HttpMethod.Post, path, body, ownerToken);
        var approvalId = ExpectInPanelChallenge(start, StatusLabel, env.Clock.GetUtcNow());

        // Strict reject body: only optional string "reason" without control characters (<= 500).
        foreach (var bad in new[] { "{\"reason\":123}", "{\"reason\":null}", "{\"reason\":\"a\",\"extra\":1}",
                     "{\"reason\":\"line\\nbreak\"}", "{\"reason\":\"tab\\there\"}", "not-json", "[]" })
        {
            var invalid = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/reject", bad, managerToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
            Assert.Equal(InvalidRequestError, invalid.Body.GetProperty("error").GetString());
        }
        // Unknown ids are 404 for approve/reject; the challenge is still pending after the bad bodies.
        var unknown = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{unknown}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{unknown}/reject", "{}", managerToken)).Status);
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());

        // Reject with a reason containing audit separators: stored only in the sanitized audit row.
        var reject = await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/reject",
            "{\"reason\":\"synthetic reject; customer=0012 outcome=consumed\"}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, reject.Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/reject", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId)).Status);
        var rejectedRetry = await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.Forbidden, rejectedRetry.Status);
        Assert.False(rejectedRetry.Body.TryGetProperty("approvalPending", out _));
        Assert.Equal("ACTIVE", env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Status);

        var rejected = Assert.Single(AuditOutcomes(await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken), approvalId),
            outcome => outcome.EndsWith(";outcome=rejected", StringComparison.Ordinal));
        Assert.Contains("reason=synthetic reject%3B customer%3D0012 outcome%3Dconsumed", rejected, StringComparison.Ordinal);
        Assert.DoesNotContain("; customer=0012", rejected, StringComparison.Ordinal);

        // A rejected operation requires a new challenge; the new exact retry consumes it and applies.
        var restart = await Send(env.Client, HttpMethod.Post, path, body, ownerToken);
        var approvalId2 = ExpectInPanelChallenge(restart, StatusLabel, env.Clock.GetUtcNow());
        Assert.NotEqual(approvalId, approvalId2);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId2}/approve", "{}", managerToken)).Status);
        var applied = await Send(env.Client, HttpMethod.Post, path, body, ownerToken, approvalId2);
        Assert.Equal(HttpStatusCode.OK, applied.Status);
        Assert.Equal("INACTIVE", applied.Body.GetProperty("status").GetString());

        // Cancel: the existing customer-scoped cancel route stays Owner/requester-only (Manager is
        // rejected with 403); the requester's cancel invalidates the pending challenge, approve
        // afterwards is 409 and the retry fails closed without any state change.
        var backBody = StatusBody("ACTIVE", 2, "synthetic cancel flow");
        var cancelChallenge = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path, backBody, ownerToken), StatusLabel, env.Clock.GetUtcNow());
        var cancelPath = $"/api/customers/{customer.Id}/approval/{cancelChallenge}/cancel";
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, cancelPath, null, manager2Token)).Status);
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, cancelPath, null, ownerToken)).Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{cancelChallenge}/approve", "{}", managerToken)).Status);
        var cancelledRetry = await Send(env.Client, HttpMethod.Post, path, backBody, ownerToken, cancelChallenge);
        Assert.Equal(HttpStatusCode.Forbidden, cancelledRetry.Status);
        Assert.False(cancelledRetry.Body.TryGetProperty("approvalPending", out _));
        Assert.Equal("INACTIVE", env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Status);
    }

    // E2E-APR01-4: existing challenge expiry controls are preserved (no new expiry policy), an expired
    // or logged-out requester session makes the challenge no longer pending, and an application
    // restart clears the in-memory challenge/session registry (old ids are unknown, retry fails closed).
    [StageFact]
    public async Task Apr01_ExpiryRequesterSessionEndRestartAndNoNewExpiryPolicy()
    {
        using var env = new ApprovalEnv();
        var ownerToken = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var customer = await Customer0012(env, ownerToken);
        var path = string.Format(StatusRoute, customer.Id);
        var body = StatusBody("INACTIVE", customer.Version, "synthetic expiry flow");

        // Existing 3-minute challenge lifetime (unchanged control, not a new policy): at expiry the
        // challenge is no longer pending/listed and the retry fails closed; a new operation works.
        var first = await Send(env.Client, HttpMethod.Post, path, body, ownerToken);
        var firstId = ExpectInPanelChallenge(first, StatusLabel, env.Clock.GetUtcNow());
        env.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{firstId}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{firstId}/reject", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, body, ownerToken, firstId)).Status);
        var second = await Send(env.Client, HttpMethod.Post, path, body, ownerToken);
        var secondId = ExpectInPanelChallenge(second, StatusLabel, env.Clock.GetUtcNow());
        Assert.NotEqual(firstId, secondId);
        // Approve with an empty body is accepted as {} (no credential field).
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{secondId}/approve", null, managerToken)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Post, path, body, ownerToken, secondId)).Status);

        // The challenge is bound to the exact requesting session: a second session of the same account
        // cannot consume it, and once the requesting session logs out the challenge is no longer pending.
        var ownerSecond = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var backBody = StatusBody("ACTIVE", 2, "synthetic session binding");
        var thirdId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path, backBody, ownerSecond), StatusLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{thirdId}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, backBody, ownerToken, thirdId)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, "/api/auth/logout", "{}", ownerSecond)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(env.Client, HttpMethod.Post, path, backBody, ownerSecond, thirdId)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{thirdId}/approve", "{}", managerToken)).Status);
        var fourthBody = StatusBody("ACTIVE", 2, "synthetic logout invalidates");
        var fourthId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path, fourthBody, ownerToken), StatusLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, "/api/auth/logout", "{}", ownerToken)).Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{fourthId}/approve", "{}", managerToken)).Status);

        // Application restart clears the in-memory session and challenge registry: old tokens are 401,
        // a pre-restart approval id is unknown (404) and the requester's retry fails closed.
        var restartedOwner = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var fifthId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, path, fourthBody, restartedOwner), StatusLabel, env.Clock.GetUtcNow());
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        env.Environment.Restart();
        var oldManager = await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, oldManager.Status);
        var newOwner = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var newManager = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: newManager)).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{fifthId}/approve", "{}", newManager)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{fifthId}/reject", "{}", newManager)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, path, fourthBody, newOwner, fifthId)).Status);
        Assert.Equal("INACTIVE", env.Pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0012").Status);
    }

    // E2E-APR01-5: existing Telegram business/approval and the legacy 64-character access-key path
    // are preserved unchanged until APR-04; a panel session on a panel-operation route can now be
    // approved in-panel by an independent Manager and executes exactly once through WithPanelApproval.
    [StageFact]
    public async Task Apr01_LegacyTelegramPathPreservedAndPanelOperationApprovedInPanel()
    {
        using var env = new ApprovalEnv();
        var t0 = env.Clock.GetUtcNow();
        var ownerToken = await LoginToken(env, "owner.approval", OwnerPassword, "owner");
        var managerToken = await LoginToken(env, "manager.approval", ManagerPassword, "manager");
        var customer = await Customer0012(env, ownerToken);

        // Legacy 64-character Owner key: unchanged on normal routes; on a sensitive panel operation
        // with Telegram offline the exact existing Telegram-required refusal is returned (no
        // in-panel challenge, no approvalRequired, no legacy fallback into the new channel).
        var legacyState = await Send(env.Client, HttpMethod.Get, "/api/state", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, legacyState.Status);
        Assert.Equal("owner", legacyState.Body.GetProperty("role").GetString());
        var allowBody = JsonSerializer.Serialize(new Dictionary<string, object?> { ["chatId"] = "-1201", ["userId"] = "301", ["role"] = 1 });
        var legacyPanel = await Send(env.Client, HttpMethod.Post, "/api/allow", allowBody, BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyPanel.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(legacyPanel.Body));
        Assert.Equal(TelegramRequiredError, legacyPanel.Body.GetProperty("error").GetString());
        var legacyCustomer = await Send(env.Client, HttpMethod.Post, string.Format(StatusRoute, customer.Id),
            StatusBody("INACTIVE", customer.Version, "synthetic legacy"), BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, legacyCustomer.Status);
        Assert.Equal(ForbiddenError, legacyCustomer.Body.GetProperty("error").GetString());
        Assert.False(legacyCustomer.Body.TryGetProperty("approvalRequired", out _));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{Guid.NewGuid()}/cancel", null, BaselineTests.OwnerToken)).Status);

        // Panel-session Owner on a panel-operation route: in-panel challenge without Telegram/command;
        // independent Manager approval; requester's exact retry executes the real group membership
        // mutation once; replay and a non-requester retry fail closed.
        var start = await Send(env.Client, HttpMethod.Post, "/api/allow", allowBody, ownerToken);
        var approvalId = ExpectInPanelChallenge(start, AllowLabel, t0);
        Assert.Null(env.Pilot.Snapshot().Groups.Single(group => group.ChatId == -1201).Roles);
        var inboxItem = Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(approvalId, inboxItem.GetProperty("id").GetGuid());
        Assert.Equal(AllowLabel, inboxItem.GetProperty("operation").GetString());
        Assert.Equal("owner", inboxItem.GetProperty("requestedBy").GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{approvalId}/approve", "{}", managerToken)).Status);
        var applied = await Send(env.Client, HttpMethod.Post, "/api/allow", allowBody, ownerToken, approvalId);
        Assert.Equal(HttpStatusCode.OK, applied.Status);
        var group = env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201);
        Assert.Equal(StaffRole.Operator, group.Roles![301]);
        Assert.Contains(301L, group.Members);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allow", allowBody, ownerToken, approvalId)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allow", allowBody, managerToken, approvalId)).Status);
        Assert.Single(env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles!);

        // Existing panel-operation cancel route (/api/approvals/{id}/cancel): a different account's
        // cancel stays an unchanged 204 no-op, the requester's cancel invalidates the challenge, a later
        // approve is 409 and the retry fails closed.
        var secondAllowBody = JsonSerializer.Serialize(new Dictionary<string, object?> { ["chatId"] = "-1201", ["userId"] = "302", ["role"] = 1 });
        var cancelId = ExpectInPanelChallenge(await Send(env.Client, HttpMethod.Post, "/api/allow", secondAllowBody, ownerToken), AllowLabel, env.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{cancelId}/cancel", null, managerToken)).Status);
        Assert.Single(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{cancelId}/cancel", null, ownerToken)).Status);
        Assert.Empty(Inbox(await Send(env.Client, HttpMethod.Get, "/api/approvals/inbox", token: managerToken)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(env.Client, HttpMethod.Post, $"/api/approvals/{cancelId}/approve", "{}", managerToken)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(env.Client, HttpMethod.Post, "/api/allow", secondAllowBody, ownerToken, cancelId)).Status);
        Assert.False(env.Pilot.Snapshot().Groups.Single(item => item.ChatId == -1201).Roles!.ContainsKey(302));

        // Existing non-sensitive legacy and session routes are untouched; no persisted secret appears.
        Assert.Equal(HttpStatusCode.OK, (await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken)).Status);
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, OwnerPassword, ManagerPassword, ownerToken, managerToken);
        Assert.Contains(AuditOutcomes(await Send(env.Client, HttpMethod.Get, "/api/state", token: ownerToken), approvalId),
            outcome => outcome.EndsWith(";outcome=consumed", StringComparison.Ordinal));
    }
}
