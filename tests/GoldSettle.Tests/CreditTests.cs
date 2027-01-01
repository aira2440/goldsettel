using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

// D08A1 — credit ceiling configuration + Kimia-authoritative balance API (Q-03 approved 2026-12-25).
// Actual E2E (L2 real host/API + disposable PostgreSQL, [StageFact]); synthetic data only.
// Kimia is the mock FakeKimia filesystem journal (namespace S13 via the host's PolicyFakeBalances);
// no real Kimia, no real money, no real customer data, no non-loopback traffic.
public sealed partial class BaselineTests
{
    private static readonly string D08A1ManagerToken = new('j', 64);
    private static readonly string D08A1Manager2Token = new('k', 64);
    private static readonly string D08A1OperatorToken = new('l', 64);
    private static readonly string D08A1AccountantToken = new('w', 64);
    private static readonly string D08A1SupportToken = new('y', 64);
    private static readonly StaffAccount D08A1Manager = Account(141, StaffRole.Manager, D08A1ManagerToken);
    private static readonly StaffAccount D08A1Manager2 = Account(142, StaffRole.Manager, D08A1Manager2Token);
    private static readonly StaffAccount D08A1Operator = Account(341, StaffRole.Operator, D08A1OperatorToken);
    private static readonly StaffAccount D08A1Accountant = Account(361, StaffRole.Accountant, D08A1AccountantToken);
    private static readonly StaffAccount D08A1Support = Account(381, StaffRole.Support, D08A1SupportToken);
    private static readonly ManagerPolicySettings D08A1PolicySettings = new(300, 60, 2, new()
    {
        [141] = new(["12"]),
        [142] = new(["21"])
    });
    private static readonly ManagerPolicySettings D08A1SinglePolicySettings = new(300, 60, 2, new()
    {
        [141] = new(["12"])
    });
    private static readonly JsonSerializerOptions D08A1Json = new(JsonSerializerDefaults.Web);
    private const string D08A1CeilingPreviewPath = "/api/customers/{0}/credit-ceiling/preview";
    private const string D08A1CeilingConfirmPath = "/api/customers/{0}/credit-ceiling/confirm";
    private const string D08A1ReconcilePath = "/api/customers/{0}/credit/reconcile";
    private const string D08A1CreditPath = "/api/customers/{0}/credit";
    private const string D08A1CeilingLabel = "تعیین سقف اعتبار مشتری";
    private const long D08A1Cash120M = 120_000_000L;
    private static DateOnly D08A1Day => DateOnly.Parse(Day);

    private static HttpClient D08A1Client(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static async Task<Guid> D08A1CustomerId(HttpClient owner, string code)
    {
        var list = await owner.GetFromJsonAsync<JsonElement>("/api/customers?pageSize=100");
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("kimiaCode").GetString() == code).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> D08A1Credit(HttpClient client, Guid customerId) =>
        await client.GetFromJsonAsync<JsonElement>(string.Format(D08A1CreditPath, customerId));

    private static async Task<JsonElement> D08A1Preview(HttpClient client, Guid customerId, long amountIrr,
        long expectedVersion, string? reason)
    {
        using var response = await client.PostAsJsonAsync(string.Format(D08A1CeilingPreviewPath, customerId),
            new { amountIrr, expectedVersion, reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D08A1Confirm(HttpClient client, Guid customerId, Guid previewId)
    {
        using var response = await client.PostAsJsonAsync(string.Format(D08A1CeilingConfirmPath, customerId),
            new { preview = previewId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D08A1Reconcile(HttpClient client, Guid customerId, string note, long expectedVersion)
    {
        using var response = await client.PostAsJsonAsync(string.Format(D08A1ReconcilePath, customerId),
            new { note, expectedVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement[] D08A1Activity(JsonElement state, string kind) =>
        state.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(activity => activity.GetProperty("kind").GetString() == kind).ToArray();

    private static void D08A1SeedCash(string dataPath, TestClock clock, string customer, long? cashIrr)
    {
        using var fake = new FakeKimia(dataPath, "S13", clock);
        fake.SetCashBalance(customer, D08A1Day, cashIrr);
    }

    private static async Task<HttpResponseMessage> D08A1StartAndConfirm(HttpClient owner, FakeTelegram telegram,
        HttpClient actor, long actorId, Guid customerId, string body, long update, bool expectApprovalPrompt = true)
    {
        var path = string.Format(D08A1CeilingConfirmPath, customerId);
        using var start = await CMApprovalRequest(actor, path, body);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        var startJson = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(startJson.GetProperty("approvalRequired").GetBoolean());
        var prompt = startJson.GetProperty("approval");
        if (expectApprovalPrompt) Assert.Equal(D08A1CeilingLabel, prompt.GetProperty("action").GetString());
        var approvalId = prompt.GetProperty("id").GetGuid();
        telegram.Enqueue(Update(update, actorId, 30000 + update, prompt.GetProperty("command").GetString()!, "private", actorId));
        await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
            activity.GetProperty("kind").GetString() == "sensitive_approval" &&
            activity.GetProperty("outcome").GetString()!.Contains(approvalId.ToString()) &&
            activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
        return await CMApprovalRequest(actor, path, body, approvalId);
    }

    private static async Task<JsonElement> D08A1ConfirmApproved(HttpClient owner, FakeTelegram telegram, HttpClient actor,
        long actorId, Guid customerId, string body, long update)
    {
        using var response = await D08A1StartAndConfirm(owner, telegram, actor, actorId, customerId, body, update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    // E2E-D08A1-1: set ceiling via the real approved flow (preview + Telegram independent approval),
    // read it back, idempotent retry, stale version/preview 409, validation and role/scope guards.
    [StageFact]
    public async Task D08A1_1_SetCeilingViaApprovedFlowAndReadBack()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Manager2, D08A1Operator, D08A1Accountant, D08A1Support],
            managerPolicy: D08A1PolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var manager2 = D08A1Client(host, D08A1Manager2Token);
        using var op = D08A1Client(host, D08A1OperatorToken);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        using var support = D08A1Client(host, D08A1SupportToken);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        var customer12 = await D08A1CustomerId(owner, "12");
        var previewPath = string.Format(D08A1CeilingPreviewPath, customer12);
        var confirmPath = string.Format(D08A1CeilingConfirmPath, customer12);
        var creditPath = string.Format(D08A1CreditPath, customer12);
        long update = 0;

        var initial = await D08A1Credit(manager, customer12);
        Assert.Equal("12", initial.GetProperty("customer").GetString());
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("ceilingIrr").ValueKind);
        Assert.Equal(0, initial.GetProperty("version").GetInt64());
        Assert.Equal(0, initial.GetProperty("history").GetArrayLength());
        Assert.Equal(0, initial.GetProperty("reconciliations").GetArrayLength());
        Assert.Equal("Kimia", initial.GetProperty("source").GetString());
        Assert.Equal("missing", initial.GetProperty("balanceState").GetString());
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("kimiaBalanceIrr").ValueKind);

        // Reader/writer role and scope guards.
        using (var r = await op.GetAsync(creditPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await support.GetAsync(creditPath)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(creditPath)).StatusCode);
        using (var r = await op.PostAsJsonAsync(previewPath, new { amountIrr = 150_000_000L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(previewPath, new { amountIrr = 150_000_000L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await accountant.PostAsJsonAsync(previewPath, new { amountIrr = 150_000_000L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        // Manager 142 is scoped to customer 21 only: customer 12 stays forbidden.
        using (var r = await manager2.PostAsJsonAsync(previewPath, new { amountIrr = 150_000_000L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        // The credit reader follows the existing trade-reader pattern: any Manager role may read.
        using (var r = await manager2.GetAsync(creditPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await op.PostAsJsonAsync(confirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(confirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        // Validation and stale preview version.
        using (var r = await manager.PostAsJsonAsync(previewPath, new { amountIrr = 0L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync(previewPath, new { amountIrr = -5L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync(previewPath, new { amountIrr = 150_000_000L, expectedVersion = 5, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);

        // Preview by the scoped Manager.
        var preview = await D08A1Preview(manager, customer12, 150_000_000L, 0, "سقف آزمایشی اول");
        Assert.Equal(customer12, preview.GetProperty("customerId").GetGuid());
        Assert.Equal("12", preview.GetProperty("customer").GetString());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("currentCeilingIrr").ValueKind);
        Assert.Equal(150_000_000L, preview.GetProperty("amountIrr").GetInt64());
        Assert.Equal("سقف آزمایشی اول", preview.GetProperty("reason").GetString());
        Assert.Equal(0, preview.GetProperty("baseVersion").GetInt64());
        Assert.True(preview.GetProperty("confirmBefore").GetDateTimeOffset() > clock.Now);
        var previewId = preview.GetProperty("preview").GetGuid();
        var confirmBody = JsonSerializer.Serialize(new { preview = previewId }, D08A1Json);

        // Missing independent approval → 403 approvalRequired with the exact operation label; no change.
        using (var missing = await CMApprovalRequest(manager, confirmPath, confirmBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var missingJson = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(missingJson.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal(D08A1CeilingLabel, missingJson.GetProperty("approval").GetProperty("action").GetString());
        }
        Assert.Equal(0, (await D08A1Credit(owner, customer12)).GetProperty("version").GetInt64());
        Assert.Empty(D08A1Activity(await State(owner), "credit_ceiling"));

        // Confirm through the real Telegram /approve flow.
        var confirmed = await D08A1ConfirmApproved(owner, telegram, manager, 141, customer12, confirmBody, ++update);
        Assert.Equal("12", confirmed.GetProperty("customer").GetString());
        Assert.Equal(150_000_000L, confirmed.GetProperty("ceilingIrr").GetInt64());
        Assert.Equal(1, confirmed.GetProperty("version").GetInt64());
        Assert.Equal(141, confirmed.GetProperty("approvedBy").GetInt64());
        Assert.Equal(clock.Now, confirmed.GetProperty("approvedAt").GetDateTimeOffset());
        Assert.Equal("سقف آزمایشی اول", confirmed.GetProperty("reason").GetString());

        var read = await D08A1Credit(manager, customer12);
        Assert.Equal(150_000_000L, read.GetProperty("ceilingIrr").GetInt64());
        Assert.Equal(1, read.GetProperty("version").GetInt64());
        var firstHistory = Assert.Single(read.GetProperty("history").EnumerateArray());
        Assert.Equal(150_000_000L, firstHistory.GetProperty("ceilingIrr").GetInt64());
        Assert.Equal(1, firstHistory.GetProperty("version").GetInt64());
        Assert.Equal(141, firstHistory.GetProperty("approvedBy").GetInt64());
        Assert.Equal("سقف آزمایشی اول", firstHistory.GetProperty("reason").GetString());
        Assert.Equal(clock.Now, firstHistory.GetProperty("approvedAt").GetDateTimeOffset());
        Assert.Single(D08A1Activity(await State(owner), "credit_ceiling"));
        Assert.Contains("actor=141;customer=12;version=1;ceilingIrr=150000000;previousIrr=none;reason=provided",
            D08A1Activity(await State(owner), "credit_ceiling")[0].GetProperty("outcome").GetString());

        // Same preview retry after a fresh approval is idempotent: no new version/history/audit.
        var retried = await D08A1ConfirmApproved(owner, telegram, manager, 141, customer12, confirmBody, ++update);
        Assert.Equal(1, retried.GetProperty("version").GetInt64());
        Assert.Equal(150_000_000L, retried.GetProperty("ceilingIrr").GetInt64());
        Assert.Single((await D08A1Credit(owner, customer12)).GetProperty("history").EnumerateArray());
        Assert.Single(D08A1Activity(await State(owner), "credit_ceiling"));

        // A pending Manager preview based on version 1 becomes stale once the Owner sets version 2.
        var staleManagerPreview = await D08A1Preview(manager, customer12, 175_000_000L, 1, "پیش‌نمایش کهنه");
        var stalePreviewId = staleManagerPreview.GetProperty("preview").GetGuid();
        var staleBody = JsonSerializer.Serialize(new { preview = stalePreviewId }, D08A1Json);

        var ownerPreview = await D08A1Preview(owner, customer12, 200_000_000L, 1, null);
        var ownerPreviewId = ownerPreview.GetProperty("preview").GetGuid();
        var ownerBody = JsonSerializer.Serialize(new { preview = ownerPreviewId }, D08A1Json);
        var ownerConfirmed = await D08A1ConfirmApproved(owner, telegram, owner, Owner, customer12, ownerBody, ++update);
        Assert.Equal(200_000_000L, ownerConfirmed.GetProperty("ceilingIrr").GetInt64());
        Assert.Equal(2, ownerConfirmed.GetProperty("version").GetInt64());
        Assert.Equal(101, ownerConfirmed.GetProperty("approvedBy").GetInt64());
        Assert.Equal(JsonValueKind.Null, ownerConfirmed.GetProperty("reason").ValueKind);

        var read2 = await D08A1Credit(owner, customer12);
        Assert.Equal(200_000_000L, read2.GetProperty("ceilingIrr").GetInt64());
        Assert.Equal(2, read2.GetProperty("version").GetInt64());
        var history = read2.GetProperty("history").EnumerateArray().ToArray();
        Assert.Equal(2, history.Length);
        Assert.Equal(new long[] { 150_000_000L, 200_000_000L }, history.Select(x => x.GetProperty("ceilingIrr").GetInt64()).ToArray());
        Assert.Equal(new long[] { 1, 2 }, history.Select(x => x.GetProperty("version").GetInt64()).ToArray());
        Assert.Equal(2, D08A1Activity(await State(owner), "credit_ceiling").Length);
        Assert.Contains("actor=101;customer=12;version=2;ceilingIrr=200000000;previousIrr=150000000;reason=none",
            D08A1Activity(await State(owner), "credit_ceiling")[1].GetProperty("outcome").GetString());

        // The stale Manager preview confirm is rejected 409 after the approval challenge; no change.
        using (var staleConfirm = await D08A1StartAndConfirm(owner, telegram, manager, 141, customer12, staleBody, ++update))
            Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        using (var stalePreview = await manager.PostAsJsonAsync(previewPath, new { amountIrr = 180_000_000L, expectedVersion = 1, reason = "کهنه" }))
            Assert.Equal(HttpStatusCode.Conflict, stalePreview.StatusCode);
        var unknownPreviewBody = JsonSerializer.Serialize(new { preview = Guid.NewGuid() }, D08A1Json);
        using (var unknownPreview = await D08A1StartAndConfirm(owner, telegram, manager, 141, customer12, unknownPreviewBody, ++update))
            Assert.Equal(HttpStatusCode.Conflict, unknownPreview.StatusCode);
        // Confirm for an unknown customer id fails closed 403 (same customer lookup pattern).
        using (var unknownCustomer = await owner.PostAsJsonAsync(string.Format(D08A1CeilingPreviewPath, Guid.NewGuid()),
            new { amountIrr = 100_000_000L, expectedVersion = 0, reason = "synthetic" }))
            Assert.Equal(HttpStatusCode.Forbidden, unknownCustomer.StatusCode);
        Assert.Equal(2, (await D08A1Credit(owner, customer12)).GetProperty("version").GetInt64());
        Assert.Equal(2, (await D08A1Credit(owner, customer12)).GetProperty("history").GetArrayLength());
        Assert.Equal(2, D08A1Activity(await State(owner), "credit_ceiling").Length);

        // No financial side effect: no order/entry/obligation/activity beyond the two ceiling audits.
        var state = await State(owner);
        Assert.Empty(state.GetProperty("state").GetProperty("orders").EnumerateArray());
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/obligations")).GetProperty("total").GetInt32());
    }

    // E2E-D08A1-2: a fresh Kimia snapshot is returned as the authoritative balance with Source=Kimia
    // and AsOf; reader roles may read, Support 403, anonymous 401; reading has no side effect.
    [StageFact]
    public async Task D08A1_2_FreshKimiaSnapshotIsAuthoritativeWithSourceAndAsOf()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Manager2, D08A1Operator, D08A1Accountant, D08A1Support],
            managerPolicy: D08A1PolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var asOf = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var manager2 = D08A1Client(host, D08A1Manager2Token);
        using var op = D08A1Client(host, D08A1OperatorToken);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        using var support = D08A1Client(host, D08A1SupportToken);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        var customer12 = await D08A1CustomerId(owner, "12");

        var activityBefore = (await State(owner)).GetProperty("state").GetProperty("activity").GetArrayLength();
        foreach (var reader in new[] { owner, manager, manager2, op, accountant })
        {
            var view = await D08A1Credit(reader, customer12);
            Assert.Equal("12", view.GetProperty("customer").GetString());
            Assert.Equal(D08A1Cash120M, view.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal(JsonValueKind.Number, view.GetProperty("kimiaBalanceIrr").ValueKind);
            Assert.Equal("Kimia", view.GetProperty("source").GetString());
            Assert.Equal(asOf, view.GetProperty("asOf").GetDateTimeOffset());
            Assert.Equal("fresh", view.GetProperty("balanceState").GetString());
            Assert.Equal(JsonValueKind.Null, view.GetProperty("unknownReason").ValueKind);
            Assert.Equal(JsonValueKind.Null, view.GetProperty("ceilingIrr").ValueKind);
            Assert.Equal(0, view.GetProperty("version").GetInt64());
            Assert.Equal(0, view.GetProperty("history").GetArrayLength());
            Assert.Equal(0, view.GetProperty("reconciliations").GetArrayLength());
        }
        // Read-only: authorized reads add no audit/activity and no financial rows.
        var state = await State(owner);
        Assert.Equal(activityBefore, state.GetProperty("state").GetProperty("activity").GetArrayLength());
        Assert.Empty(D08A1Activity(state, "credit_ceiling"));
        Assert.Empty(D08A1Activity(state, "credit_reconciliation"));
        Assert.Empty(state.GetProperty("state").GetProperty("orders").EnumerateArray());
        using (var r = await support.GetAsync(string.Format(D08A1CreditPath, customer12)))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await anonymous.GetAsync(string.Format(D08A1CreditPath, customer12)))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    // E2E-D08A1-3: missing/invalid/unknown/unavailable Kimia states return null balance with an explicit
    // state (never 0, never unlimited); an explicit Kimia 0 is a known zero; recovery restores fresh.
    [StageFact]
    public async Task D08A1_3_MissingInvalidUnknownAndUnavailableAreNeverZeroOrUnlimited()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Accountant],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var due = D08A1Day;
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        var customer12 = await D08A1CustomerId(owner, "12");
        var journalPath = Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13", "journal.json");

        var missing = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("missing", missing.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_missing", missing.GetProperty("unknownReason").GetString());
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("asOf").ValueKind);
        Assert.Equal("Kimia", missing.GetProperty("source").GetString());

        // Fresh snapshot with null CashIrr → explicit unknown balance, never zero.
        D08A1SeedCash(sandbox.DataPath, clock, "12", null);
        var unknown = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, unknown.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("unknown", unknown.GetProperty("balanceState").GetString());
        Assert.Equal("balance_unknown", unknown.GetProperty("unknownReason").GetString());
        Assert.Equal(clock.Now, unknown.GetProperty("asOf").GetDateTimeOffset());

        // Explicit Kimia zero is a real known zero (distinct from unknown null).
        D08A1SeedCash(sandbox.DataPath, clock, "12", 0);
        var zero = await D08A1Credit(accountant, customer12);
        Assert.Equal(0L, zero.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", zero.GetProperty("balanceState").GetString());
        Assert.Equal(JsonValueKind.Null, zero.GetProperty("unknownReason").ValueKind);

        // A snapshot timestamped in the future is invalid (never presented as fresh).
        var t = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        clock.Now = t.AddMinutes(-5);
        var invalid = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("invalid", invalid.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_invalid", invalid.GetProperty("unknownReason").GetString());
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("asOf").ValueKind);
        clock.Now = t;
        var recovered = await D08A1Credit(accountant, customer12);
        Assert.Equal(D08A1Cash120M, recovered.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", recovered.GetProperty("balanceState").GetString());

        // Unavailable Kimia (damaged/unreadable journal) → explicit unavailable, null balance.
        var validJournal = File.ReadAllText(journalPath);
        File.WriteAllText(journalPath, "{");
        var unavailable = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("unavailable", unavailable.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_unavailable", unavailable.GetProperty("unknownReason").GetString());
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("asOf").ValueKind);
        Assert.Equal("Kimia", unavailable.GetProperty("source").GetString());
        File.WriteAllText(journalPath, validJournal);
        var restored = await D08A1Credit(accountant, customer12);
        Assert.Equal(D08A1Cash120M, restored.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", restored.GetProperty("balanceState").GetString());

        // The view exposes no alternate "available"/"unlimited"/"score" coercion of an unknown balance.
        var names = missing.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.DoesNotContain("availableIrr", names);
        Assert.DoesNotContain("unlimited", names);
        Assert.DoesNotContain("score", names);
        Assert.DoesNotContain("consumedIrr", names);
        Assert.DoesNotContain("minimumCreditIrr", names);
    }

    // E2E-D08A1-3 (configuration-level): when the existing freshness/timeout configuration is missing,
    // ReadBalance reports unavailable even though the fake Kimia journal holds a numeric snapshot;
    // reconciliation records the observation and never turns the unavailable balance into a number.
    [StageFact]
    public async Task D08A1_3B_UnavailableWithoutFreshnessConfigurationStaysNullAfterReconcile()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Accountant],
            managerPolicy: new ManagerPolicySettings(300, 60, null, new() { [141] = new(["12"]) }));
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        var customer12 = await D08A1CustomerId(owner, "12");

        var view = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("unavailable", view.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_unavailable", view.GetProperty("unknownReason").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("asOf").ValueKind);

        var record = await D08A1Reconcile(accountant, customer12, "مشاهدهٔ نامشخص کیمیا", 0);
        Assert.Equal("unavailable", record.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal(JsonValueKind.Null, record.GetProperty("asOf").ValueKind);
        Assert.Equal(1, record.GetProperty("version").GetInt64());
        var after = await D08A1Credit(accountant, customer12);
        Assert.Equal(JsonValueKind.Null, after.GetProperty("kimiaBalanceIrr").ValueKind);
        Assert.Equal("unavailable", after.GetProperty("balanceState").GetString());
        Assert.Equal(1, after.GetProperty("reconciliations").GetArrayLength());
        Assert.Equal(1, after.GetProperty("reconciliationVersion").GetInt64());
    }

    // E2E-D08A1-4 (EDGE-Q03-1, no active Accountant): Accountant is always allowed; with no active
    // Accountant available a scoped Manager may reconcile; Operator/Support/Owner 403; observation audits.
    [StageFact]
    public async Task D08A1_4_ReconciliationRolesAndEdgeQ03WithoutActiveAccountant()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Manager2, D08A1Operator, D08A1Support],
            managerPolicy: D08A1PolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var asOf = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var manager2 = D08A1Client(host, D08A1Manager2Token);
        using var op = D08A1Client(host, D08A1OperatorToken);
        using var support = D08A1Client(host, D08A1SupportToken);
        var customer12 = await D08A1CustomerId(owner, "12");
        var reconcilePath = string.Format(D08A1ReconcilePath, customer12);

        using (var r = await op.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await owner.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        // Manager 142 has no scope over customer 12.
        using (var r = await manager2.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "   ", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 2 }))
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Empty(D08A1Activity(await State(owner), "credit_reconciliation"));

        // No active Accountant exists → the scoped Manager may record the observation.
        var record = await D08A1Reconcile(manager, customer12, "مغایرت آزمایشی کیمیا؛ مدیر بدون حسابدار", 0);
        Assert.Equal("12", record.GetProperty("customer").GetString());
        Assert.Equal(D08A1Cash120M, record.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", record.GetProperty("state").GetString());
        Assert.Equal(asOf, record.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal("مغایرت آزمایشی کیمیا؛ مدیر بدون حسابدار", record.GetProperty("note").GetString());
        Assert.Equal((int)StaffRole.Manager, record.GetProperty("actorRole").GetInt32());
        Assert.Equal(141, record.GetProperty("actor").GetInt64());
        Assert.Equal(clock.Now, record.GetProperty("at").GetDateTimeOffset());
        Assert.Equal(1, record.GetProperty("version").GetInt64());
        Assert.True(record.GetProperty("id").GetGuid() != Guid.Empty);

        var activity = Assert.Single(D08A1Activity(await State(owner), "credit_reconciliation"));
        var outcome = activity.GetProperty("outcome").GetString()!;
        Assert.Contains("actor=141;role=manager;customer=12;version=1;state=fresh;balanceIrr=120000000;asOf=", outcome);

        var view = await D08A1Credit(manager, customer12);
        var reconciliation = Assert.Single(view.GetProperty("reconciliations").EnumerateArray());
        Assert.Equal(D08A1Cash120M, reconciliation.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", reconciliation.GetProperty("state").GetString());
        Assert.Equal(asOf, reconciliation.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(1, view.GetProperty("reconciliationVersion").GetInt64());
        Assert.Equal(D08A1Cash120M, view.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("ceilingIrr").ValueKind);
        Assert.Equal(0, view.GetProperty("version").GetInt64());
        Assert.True(view.GetProperty("canReconcile").GetBoolean());
        Assert.False((await D08A1Credit(manager2, customer12)).GetProperty("canReconcile").GetBoolean());
        Assert.False((await D08A1Credit(op, customer12)).GetProperty("canReconcile").GetBoolean());
        Assert.False((await D08A1Credit(owner, customer12)).GetProperty("canReconcile").GetBoolean());

        // Second observation increments its own version; stale expectedVersion → 409.
        var second = await D08A1Reconcile(manager, customer12, "مشاهدهٔ دوم مدیر", 1);
        Assert.Equal(2, second.GetProperty("version").GetInt64());
        Assert.NotEqual(record.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        using (var stale = await manager.PostAsJsonAsync(reconcilePath, new { note = "کهنه", expectedVersion = 1 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var after = await D08A1Credit(manager, customer12);
        Assert.Equal(2, after.GetProperty("reconciliations").GetArrayLength());
        Assert.Equal(2, after.GetProperty("reconciliationVersion").GetInt64());
        Assert.Equal(2, D08A1Activity(await State(owner), "credit_reconciliation").Length);
    }

    // E2E-D08A1-4 (EDGE-Q03-1, active Accountant): while an active Accountant account exists the
    // Manager reconcile is forbidden 403; the Accountant is always allowed; observation only.
    [StageFact]
    public async Task D08A1_4B_ManagerBlockedWhileActiveAccountantExistsAccountantAlwaysAllowed()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Operator, D08A1Support, D08A1Accountant],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var asOf = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var op = D08A1Client(host, D08A1OperatorToken);
        using var support = D08A1Client(host, D08A1SupportToken);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        var customer12 = await D08A1CustomerId(owner, "12");
        var reconcilePath = string.Format(D08A1ReconcilePath, customer12);

        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await op.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await owner.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Empty(D08A1Activity(await State(owner), "credit_reconciliation"));

        var record = await D08A1Reconcile(accountant, customer12, "هم‌ترازی حسابدار با حسابدار فعال", 0);
        Assert.Equal(D08A1Cash120M, record.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", record.GetProperty("state").GetString());
        Assert.Equal(asOf, record.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal((int)StaffRole.Accountant, record.GetProperty("actorRole").GetInt32());
        Assert.Equal(361, record.GetProperty("actor").GetInt64());
        Assert.Equal(1, record.GetProperty("version").GetInt64());
        var audit = Assert.Single(D08A1Activity(await State(owner), "credit_reconciliation"));
        Assert.Contains("actor=361;role=accountant;customer=12;version=1;state=fresh;balanceIrr=120000000;asOf=",
            audit.GetProperty("outcome").GetString());

        var managerView = await D08A1Credit(manager, customer12);
        Assert.False(managerView.GetProperty("canReconcile").GetBoolean());
        Assert.Equal(D08A1Cash120M, managerView.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(asOf, managerView.GetProperty("asOf").GetDateTimeOffset());
        Assert.True((await D08A1Credit(accountant, customer12)).GetProperty("canReconcile").GetBoolean());

        var second = await D08A1Reconcile(accountant, customer12, "هم‌ترازی دوم حسابدار", 1);
        Assert.Equal(2, second.GetProperty("version").GetInt64());
        using (var stale = await accountant.PostAsJsonAsync(reconcilePath, new { note = "کهنه", expectedVersion = 1 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        // Reconciliation never rewrites the Kimia snapshot: balance/as-of stay identical.
        var after = await D08A1Credit(accountant, customer12);
        Assert.Equal(D08A1Cash120M, after.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(asOf, after.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal("fresh", after.GetProperty("balanceState").GetString());
        Assert.Equal(2, after.GetProperty("reconciliations").GetArrayLength());
    }

    // E2E-D08A1-4 (EDGE-Q03-1, directory staff live state): an active directory Accountant blocks the
    // Manager; after explicit deactivation the Manager may reconcile and the revoked key fails closed;
    // reactivating the Accountant blocks the Manager again.
    [StageFact]
    public async Task D08A1_4C_DirectoryAccountantActivationAndDeactivationControlsManagerReconcile()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Operator, D08A1Support],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        var customer12 = await D08A1CustomerId(owner, "12");
        var reconcilePath = string.Format(D08A1ReconcilePath, customer12);
        var creditPath = string.Format(D08A1CreditPath, customer12);

        using (var create = await owner.PostAsJsonAsync("/api/staff", new
        {
            telegramUserId = "555", displayName = "حسابدار آزمایشی", role = "accountant"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, create.StatusCode);
            var created = await create.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("555", created.GetProperty("telegramUserId").GetString());
            Assert.Equal("accountant", created.GetProperty("roleKey").GetString());
            Assert.True(created.GetProperty("active").GetBoolean());
            Assert.Equal(1, created.GetProperty("version").GetInt64());
            Assert.False(created.GetProperty("hasAccessKey").GetBoolean());
        }
        // An active directory Accountant blocks the Manager even before a key is issued.
        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        string directoryKey;
        using (var issue = await owner.PostAsJsonAsync("/api/staff/555/access-key/issue", new { expectedVersion = 1 }))
        {
            Assert.Equal(HttpStatusCode.OK, issue.StatusCode);
            var issued = await issue.Content.ReadFromJsonAsync<JsonElement>();
            directoryKey = issued.GetProperty("accessKey").GetString()!;
            Assert.Equal(64, directoryKey.Length);
            Assert.Equal(1, issued.GetProperty("keyVersion").GetInt32());
        }
        using var directoryAccountant = D08A1Client(host, directoryKey);
        var record = await D08A1Reconcile(directoryAccountant, customer12, "هم‌ترازی حسابدار دایرکتوری", 0);
        Assert.Equal((int)StaffRole.Accountant, record.GetProperty("actorRole").GetInt32());
        Assert.Equal(555, record.GetProperty("actor").GetInt64());
        Assert.Equal(1, record.GetProperty("version").GetInt64());
        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 1 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        using (var deactivate = await owner.PostAsJsonAsync("/api/staff/555/deactivate", new { expectedVersion = 2 }))
        {
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
            var deactivated = await deactivate.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(deactivated.GetProperty("active").GetBoolean());
            Assert.Equal(3, deactivated.GetProperty("version").GetInt64());
        }
        // The deactivated Accountant's key fails closed (401), and the Manager is now allowed.
        using (var r = await directoryAccountant.GetAsync(creditPath))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var managerRecord = await D08A1Reconcile(manager, customer12, "هم‌ترازی مدیر پس از غیرفعال‌سازی حسابدار", 1);
        Assert.Equal((int)StaffRole.Manager, managerRecord.GetProperty("actorRole").GetInt32());
        Assert.Equal(141, managerRecord.GetProperty("actor").GetInt64());
        Assert.Equal(2, managerRecord.GetProperty("version").GetInt64());

        using (var reactivate = await owner.PostAsJsonAsync("/api/staff/555/reactivate", new { expectedVersion = 3 }))
        {
            Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
            var reactivated = await reactivate.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(reactivated.GetProperty("active").GetBoolean());
            Assert.Equal(4, reactivated.GetProperty("version").GetInt64());
        }
        // Reactivated directory Accountant (active entry) blocks the Manager again.
        using (var r = await manager.PostAsJsonAsync(reconcilePath, new { note = "synthetic", expectedVersion = 2 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(2, (await D08A1Credit(manager, customer12)).GetProperty("reconciliations").GetArrayLength());
        Assert.Equal(2, D08A1Activity(await State(owner), "credit_reconciliation").Length);
    }

    // E2E-D08A1-5: stale snapshot follows the existing ReadBalance freshness contract (max-age boundary),
    // is never presented as fresh, reconciliation records the stale observation without promoting it,
    // and a newer Kimia snapshot replaces it as the latest authoritative balance.
    [StageFact]
    public async Task D08A1_5_StaleSnapshotFollowsExistingFreshnessContractNeverFresh()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Accountant, D08A1Operator],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var t0 = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        var customer12 = await D08A1CustomerId(owner, "12");

        var fresh = await D08A1Credit(manager, customer12);
        Assert.Equal("fresh", fresh.GetProperty("balanceState").GetString());
        Assert.Equal(D08A1Cash120M, fresh.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(t0, fresh.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("unknownReason").ValueKind);

        // Exactly SnapshotMaxAgeSeconds (60 s) is still fresh; one second past is stale.
        clock.Now = t0.AddSeconds(60);
        var boundary = await D08A1Credit(manager, customer12);
        Assert.Equal("fresh", boundary.GetProperty("balanceState").GetString());
        Assert.Equal(D08A1Cash120M, boundary.GetProperty("kimiaBalanceIrr").GetInt64());
        clock.Now = t0.AddSeconds(61);
        var stale = await D08A1Credit(manager, customer12);
        Assert.Equal("stale", stale.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_stale", stale.GetProperty("unknownReason").GetString());
        Assert.Equal(D08A1Cash120M, stale.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(t0, stale.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal("Kimia", stale.GetProperty("source").GetString());

        // Reconciliation during staleness records the stale observation; it never promotes it to fresh.
        var record = await D08A1Reconcile(accountant, customer12, "مشاهدهٔ ماندهٔ کهنه", 0);
        Assert.Equal("stale", record.GetProperty("state").GetString());
        Assert.Equal(D08A1Cash120M, record.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(t0, record.GetProperty("asOf").GetDateTimeOffset());
        var afterReconcile = await D08A1Credit(manager, customer12);
        Assert.Equal("stale", afterReconcile.GetProperty("balanceState").GetString());
        Assert.Equal("snapshot_stale", afterReconcile.GetProperty("unknownReason").GetString());
        Assert.Equal(D08A1Cash120M, afterReconcile.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(t0, afterReconcile.GetProperty("asOf").GetDateTimeOffset());

        // A newer Kimia snapshot replaces the stale one as the latest authoritative balance (never summed).
        D08A1SeedCash(sandbox.DataPath, clock, "12", 125_000_000L);
        var refreshed = await D08A1Credit(manager, customer12);
        Assert.Equal("fresh", refreshed.GetProperty("balanceState").GetString());
        Assert.Equal(125_000_000L, refreshed.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(clock.Now, refreshed.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, refreshed.GetProperty("unknownReason").ValueKind);
        clock.Now = clock.Now.AddSeconds(61);
        var staleAgain = await D08A1Credit(manager, customer12);
        Assert.Equal("stale", staleAgain.GetProperty("balanceState").GetString());
        Assert.Equal(125_000_000L, staleAgain.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("snapshot_stale", staleAgain.GetProperty("unknownReason").GetString());
    }

    // E2E-D08A1-6: append-only ceiling/reconciliation history and audit survive restart; a pre-D08A1
    // (schema 21) projection without the credit lists loads empty, upgrades to 22 and then persists.
    [StageFact]
    public async Task D08A1_6_HistoryAuditRestartAndSchemaMigration()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Accountant, D08A1Operator, D08A1Support],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var t0 = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);

        Guid customer12;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var manager = D08A1Client(host, D08A1ManagerToken))
        using (var accountant = D08A1Client(host, D08A1AccountantToken))
        {
            customer12 = await D08A1CustomerId(owner, "12");
            var p1 = await D08A1Preview(owner, customer12, 100_000_000L, 0, "سقف اول");
            var c1 = await D08A1Confirm(owner, customer12, p1.GetProperty("preview").GetGuid());
            Assert.Equal(1, c1.GetProperty("version").GetInt64());
            Assert.Equal(101, c1.GetProperty("approvedBy").GetInt64());
            var p2 = await D08A1Preview(manager, customer12, 250_000_000L, 1, "سقف دوم");
            var c2 = await D08A1Confirm(manager, customer12, p2.GetProperty("preview").GetGuid());
            Assert.Equal(2, c2.GetProperty("version").GetInt64());
            Assert.Equal(141, c2.GetProperty("approvedBy").GetInt64());
            var r1 = await D08A1Reconcile(accountant, customer12, "هم‌ترازی اول ۱۲۰", 0);
            Assert.Equal(D08A1Cash120M, r1.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal(t0, r1.GetProperty("asOf").GetDateTimeOffset());
            D08A1SeedCash(sandbox.DataPath, clock, "12", 130_000_000L);
            var r2 = await D08A1Reconcile(accountant, customer12, "هم‌ترازی دوم ۱۳۰", 1);
            Assert.Equal(130_000_000L, r2.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal(2, r2.GetProperty("version").GetInt64());
            var live = await D08A1Credit(manager, customer12);
            Assert.Equal(250_000_000L, live.GetProperty("ceilingIrr").GetInt64());
            Assert.Equal(130_000_000L, live.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal(clock.Now, live.GetProperty("asOf").GetDateTimeOffset());
            Assert.Equal(2, D08A1Activity(await State(owner), "credit_ceiling").Length);
            Assert.Equal(2, D08A1Activity(await State(owner), "credit_reconciliation").Length);
        }

        // Restart on the same disposable PostgreSQL database: history and audit persist.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(restarted))
        using (var manager = D08A1Client(restarted, D08A1ManagerToken))
        {
            var view = await D08A1Credit(manager, customer12);
            Assert.Equal(250_000_000L, view.GetProperty("ceilingIrr").GetInt64());
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            var history = view.GetProperty("history").EnumerateArray().ToArray();
            Assert.Equal(2, history.Length);
            Assert.Equal(new long[] { 100_000_000L, 250_000_000L }, history.Select(x => x.GetProperty("ceilingIrr").GetInt64()).ToArray());
            Assert.Equal(new long[] { 101, 141 }, history.Select(x => x.GetProperty("approvedBy").GetInt64()).ToArray());
            Assert.Equal("سقف اول", history[0].GetProperty("reason").GetString());
            Assert.Equal("سقف دوم", history[1].GetProperty("reason").GetString());
            Assert.Equal(2, view.GetProperty("reconciliations").GetArrayLength());
            Assert.Equal(2, view.GetProperty("reconciliationVersion").GetInt64());
            var reconciliations = view.GetProperty("reconciliations").EnumerateArray().ToArray();
            Assert.Equal(new long[] { D08A1Cash120M, 130_000_000L },
                reconciliations.Select(x => x.GetProperty("kimiaBalanceIrr").GetInt64()).ToArray());
            Assert.Equal(new long[] { 1, 2 }, reconciliations.Select(x => x.GetProperty("version").GetInt64()).ToArray());
            Assert.Equal(130_000_000L, view.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal("fresh", view.GetProperty("balanceState").GetString());
            Assert.Equal(2, D08A1Activity(await State(owner), "credit_ceiling").Length);
            Assert.Equal(2, D08A1Activity(await State(owner), "credit_reconciliation").Length);
        }

        // Simulate a pre-D08A1 schema 21 projection that has no credit lists.
        using (var staged = new StoreDb(db.Connection))
        {
            staged.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 21,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'creditCeilings' - 'creditReconciliations')::text;
                """);
            staged.ChangeTracker.Clear();
            Assert.Equal(21, staged.Checkpoints.AsNoTracking().Single().SchemaVersion);
        }

        using (var migrated = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(migrated))
        using (var manager = D08A1Client(migrated, D08A1ManagerToken))
        using (var accountant = D08A1Client(migrated, D08A1AccountantToken))
        {
            var legacy = JsonSerializer.Deserialize<PilotState>("{\"owner\":null}", D08A1Json)!;
            Assert.NotNull(legacy.CreditCeilings);
            Assert.Empty(legacy.CreditCeilings);
            Assert.Empty(legacy.CreditReconciliations);

            var view = await D08A1Credit(manager, customer12);
            Assert.Equal(JsonValueKind.Null, view.GetProperty("ceilingIrr").ValueKind);
            Assert.Equal(0, view.GetProperty("version").GetInt64());
            Assert.Equal(0, view.GetProperty("history").GetArrayLength());
            Assert.Equal(0, view.GetProperty("reconciliations").GetArrayLength());
            Assert.Equal(0, view.GetProperty("reconciliationVersion").GetInt64());
            // Existing state and authoritative balance remain intact after the additive upgrade.
            Assert.Equal(130_000_000L, view.GetProperty("kimiaBalanceIrr").GetInt64());
            Assert.Equal("fresh", view.GetProperty("balanceState").GetString());
            Assert.Equal(2, D08A1Activity(await State(owner), "credit_ceiling").Length);
            using (var check = new StoreDb(db.Connection))
            {
                Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
                Assert.Equal(23, check.Checkpoints.AsNoTracking().Single().SchemaVersion);
                var projection = check.Checkpoints.AsNoTracking().Single().SecurityProjection!;
                Assert.Contains("\"creditCeilings\"", projection);
                Assert.Contains("\"creditReconciliations\"", projection);
                var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
                Assert.Equal(new[] { "creditCeilings", "creditReconciliations", "allocationCriteriaSettings", "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^9..]);
            }
            var p = await D08A1Preview(owner, customer12, 300_000_000L, 0, "پس از مهاجرت");
            var c = await D08A1Confirm(owner, customer12, p.GetProperty("preview").GetGuid());
            Assert.Equal(1, c.GetProperty("version").GetInt64());
            var r = await D08A1Reconcile(accountant, customer12, "هم‌ترازی پس از مهاجرت", 0);
            Assert.Equal(1, r.GetProperty("version").GetInt64());
            Assert.Equal(3, D08A1Activity(await State(owner), "credit_ceiling").Length);
            Assert.Equal(3, D08A1Activity(await State(owner), "credit_reconciliation").Length);
        }

        using (var final = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var manager = D08A1Client(final, D08A1ManagerToken))
        {
            var view = await D08A1Credit(manager, customer12);
            Assert.Equal(300_000_000L, view.GetProperty("ceilingIrr").GetInt64());
            Assert.Equal(1, view.GetProperty("version").GetInt64());
            Assert.Single(view.GetProperty("history").EnumerateArray());
            Assert.Single(view.GetProperty("reconciliations").EnumerateArray());
            Assert.Equal(1, view.GetProperty("reconciliationVersion").GetInt64());
            Assert.Equal(130_000_000L, view.GetProperty("kimiaBalanceIrr").GetInt64());
        }
    }

    // E2E-D08A1-7: when local internal records disagree with Kimia, Kimia is authoritative; the local
    // obligation is neither summed into nor substituted for the balance, reconciliation only observes,
    // and newer Kimia snapshots replace (never sum) each other.
    [StageFact]
    public async Task D08A1_7_KimiaAuthoritativeOverLocalDisagreementNoSumOrReplace()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D08A1Manager, D08A1Accountant, D08A1Operator],
            managerPolicy: D08A1SinglePolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        var t0 = clock.Now;
        D08A1SeedCash(sandbox.DataPath, clock, "12", D08A1Cash120M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D08A1Client(host, D08A1ManagerToken);
        using var accountant = D08A1Client(host, D08A1AccountantToken);
        using var op = D08A1Client(host, D08A1OperatorToken);
        var customer12 = await D08A1CustomerId(owner, "12");

        // Internal local financial record: a 500,000,000 IRR receivable obligation for customer 12.
        var obligated = await TradeObligated(op, accountant, direction: "CompanySale", amount: "500000000",
            unit: "irr", moznea: "1000000", customer: "12");
        Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
        Assert.Equal("500000000", obligated.GetProperty("obligation").GetProperty("openIrr").GetString());
        var obligations = await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        Assert.Equal(1, obligations.GetProperty("total").GetInt32());

        // Kimia stays authoritative and is never combined with the internal obligation.
        var view = await D08A1Credit(manager, customer12);
        Assert.Equal(D08A1Cash120M, view.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("Kimia", view.GetProperty("source").GetString());
        Assert.Equal(t0, view.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal("fresh", view.GetProperty("balanceState").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("unknownReason").ValueKind);

        // Reconciliation notes the disagreement but only records the Kimia observation.
        var record = await D08A1Reconcile(accountant, customer12, "مغایرت با سوابق داخلی؛ مرجع کیمیا", 0);
        Assert.Equal(D08A1Cash120M, record.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", record.GetProperty("state").GetString());
        Assert.Equal(t0, record.GetProperty("asOf").GetDateTimeOffset());
        var afterReconcile = await D08A1Credit(accountant, customer12);
        Assert.Equal(D08A1Cash120M, afterReconcile.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal(1, afterReconcile.GetProperty("reconciliations").GetArrayLength());
        // Local obligation remains separate and unchanged (no merge, no replacement, no second effect).
        var localAfter = await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        Assert.Equal(1, localAfter.GetProperty("total").GetInt32());
        Assert.Equal("500000000", localAfter.GetProperty("items")[0].GetProperty("openIrr").GetString());

        // Newer Kimia snapshots replace each other as the latest authoritative balance — never summed.
        D08A1SeedCash(sandbox.DataPath, clock, "12", 150_000_000L);
        var second = await D08A1Credit(manager, customer12);
        Assert.Equal(150_000_000L, second.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", second.GetProperty("balanceState").GetString());
        D08A1SeedCash(sandbox.DataPath, clock, "12", 125_000_000L);
        var latest = await D08A1Credit(manager, customer12);
        Assert.Equal(125_000_000L, latest.GetProperty("kimiaBalanceIrr").GetInt64());
        Assert.Equal("fresh", latest.GetProperty("balanceState").GetString());
        Assert.Equal(t0, latest.GetProperty("asOf").GetDateTimeOffset());

        // The credit view exposes only the approved contract fields (no score, ceiling enforcement,
        // consumed amount, minimum credit or "available" coercion).
        var names = latest.EnumerateObject().Select(p => p.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "asOf", "balanceState", "canReconcile", "ceilingIrr", "customer", "history", "kimiaBalanceIrr",
            "reconciliationVersion", "reconciliations", "source", "unknownReason", "version"
        }, names);
        Assert.DoesNotContain("score", names);
        Assert.DoesNotContain("minimumCreditIrr", names);
        Assert.DoesNotContain("consumedIrr", names);
        Assert.DoesNotContain("availableIrr", names);
    }
}