using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

// D02A — allocation criteria settings + preview reasons (Q-07/Q-24 approved 2026-12-25).
// Actual E2E (L2 real host/API + disposable PostgreSQL, [StageFact]); synthetic data only.
// Criteria catalogue is fixed to EarlierDueDate, Urgency, MinimumNumberOfPayments; the Manager picks the
// priority order (permutation of exactly these three); equivalent results use the oldest request;
// no creditworthiness score; no new numerical limits (existing ReceiveLimits remain the only limits).
public sealed partial class BaselineTests
{
    private static readonly string D02AManagerToken = new('p', 64);
    private static readonly string D02AManager2Token = new('q', 64);
    private static readonly string D02AManagerNoScopeToken = new('r', 64);
    private static readonly string D02AOperatorToken = new('s', 64);
    private static readonly string D02AAccountantToken = new('t', 64);
    private static readonly string D02ASupportToken = new('u', 64);
    private static readonly StaffAccount D02AManager = Account(141, StaffRole.Manager, D02AManagerToken);
    private static readonly StaffAccount D02AManager2 = Account(142, StaffRole.Manager, D02AManager2Token);
    private static readonly StaffAccount D02AManagerNoScope = Account(143, StaffRole.Manager, D02AManagerNoScopeToken);
    private static readonly StaffAccount D02AOperator = Account(341, StaffRole.Operator, D02AOperatorToken);
    private static readonly StaffAccount D02AAccountant = Account(361, StaffRole.Accountant, D02AAccountantToken);
    private static readonly StaffAccount D02ASupport = Account(381, StaffRole.Support, D02ASupportToken);
    private static readonly ManagerPolicySettings D02APolicySettings = new(300, 60, 2, new()
    {
        [141] = new(["12"]),
        [142] = new(["21"])
    });
    private static readonly JsonSerializerOptions D02AJson = new(JsonSerializerDefaults.Web);
    private const string D02ASettingsPath = "/api/allocation/settings";
    private const string D02APreviewPath = "/api/allocation/settings/preview";
    private const string D02AConfirmPath = "/api/allocation/settings/confirm";
    private const string D02AConfirmLabel = "ثبت معیارهای تخصیص";
    private static readonly string[] D02ADefaultOrder = ["EarlierDueDate", "Urgency", "MinimumNumberOfPayments"];
    private const long D02ABalance300M = 300_000_000L;
    private const long D02ABalance400M = 400_000_000L;
    private const long D02ABalance500M = 500_000_000L;
    private static readonly TimeSpan TehranOffset = TimeSpan.FromHours(3.5);

    private static HttpClient D02AClient(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> D02ASettings(HttpClient client)
    {
        using var response = await client.GetAsync(D02ASettingsPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D02APreview(HttpClient client, string[]? criteriaOrder, long expectedVersion)
    {
        using var response = await client.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder, expectedVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D02AConfirm(HttpClient client, Guid preview)
    {
        using var response = await client.PostAsJsonAsync(D02AConfirmPath, new { preview });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D02ASetOrder(HttpClient manager, string[] order, long baseVersion)
    {
        var preview = await D02APreview(manager, order, baseVersion);
        return await D02AConfirm(manager, preview.GetProperty("preview").GetGuid());
    }

    private static async Task<JsonElement> D02AProposal(HttpClient owner, int id, AllocationProposalInput? input = null)
    {
        using var response = await owner.PostAsJsonAsync($"/api/receive-requests/{id}/allocation-proposal",
            input ?? new AllocationProposalInput());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpResponseMessage> D02AStartAndConfirm(HttpClient owner, FakeTelegram telegram,
        HttpClient actor, long actorId, string body, long update)
    {
        using var start = await CMApprovalRequest(actor, D02AConfirmPath, body);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        var startJson = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(startJson.GetProperty("approvalRequired").GetBoolean());
        var prompt = startJson.GetProperty("approval");
        Assert.Equal(D02AConfirmLabel, prompt.GetProperty("action").GetString());
        var approvalId = prompt.GetProperty("id").GetGuid();
        var command = prompt.GetProperty("command").GetString()!;
        telegram.Enqueue(Update(update, actorId, 30000 + update, command, "private", actorId));
        await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
            activity.GetProperty("kind").GetString() == "sensitive_approval" &&
            activity.GetProperty("outcome").GetString()!.Contains(approvalId.ToString()) &&
            activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
        return await CMApprovalRequest(actor, D02AConfirmPath, body, approvalId);
    }

    private static async Task<JsonElement> D02AConfirmApproved(HttpClient owner, FakeTelegram telegram, HttpClient actor,
        long actorId, string body, long update)
    {
        using var response = await D02AStartAndConfirm(owner, telegram, actor, actorId, body, update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement[] D02AActivity(JsonElement state, string kind) =>
        state.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(activity => activity.GetProperty("kind").GetString() == kind).ToArray();

    private static string[] D02AStrings(JsonElement element, string property) =>
        element.GetProperty(property).EnumerateArray().Select(item => item.GetString()!).ToArray();

    // Seeding runs against the already-activated disposable PostgreSQL store (imported legacy inbox rows
    // are quarantined by the existing activation path, so live synthetic requests are created after activation).
    private static void D02ASeedStore(string connection, TestClock clock, Action<Pilot> seed)
    {
        var settings = LoadPolicySettings() with { AllocationCustomers = ["35", "41"] };
        using var pilot = new Pilot(settings with { StoreConnection = connection, ActivateStagedStore = true }, clock);
        seed(pilot);
    }

    // Synthetic obligations appended to the active disposable store's security projection (fixture data only).
    private static void D02AAppendObligations(string connection, params Obligation[] obligations)
    {
        using var db = new StoreDb(connection);
        var checkpoint = db.Checkpoints.Single();
        var node = System.Text.Json.Nodes.JsonNode.Parse(checkpoint.SecurityProjection!)!;
        var list = node["obligations"]!.AsArray();
        foreach (var obligation in obligations)
            list.Add(System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(obligation, D02AJson)));
        checkpoint.SecurityProjection = node.ToJsonString();
        db.SaveChanges();
    }

    private static void D02ABindPayers(Pilot pilot)
    {
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "35", Group35)));
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "41", Group41)));
    }

    // Synthetic request seeding through the existing domain methods; due defaults to the existing Day
    // fixture and is explicit for the Dec-2026 obligation-boundary scenario.
    private static int D02AAddRequest(Pilot pilot, TestClock clock, long message, long amountIrr, string due = Day,
        Func<ReceiveDraft, ReceiveDraft>? edit = null)
    {
        pilot.Allow(OwnerAccount, Group12, D02AOperator.TelegramId, StaffRole.Operator);
        var source = ReceiveSourceFixture(pilot, message, clock.Now);
        var draft = Draft(source.Id) with
        {
            Amount = amountIrr.ToString(CultureInfo.InvariantCulture), Unit = "irr", Due = due,
            Minimum = null, Maximum = null, Count = null, Method = null
        };
        var created = JsonSerializer.SerializeToElement(pilot.CreateReceiveRequest(D02AOperator, edit?.Invoke(draft) ?? draft), D02AJson);
        var id = created.GetProperty("id").GetInt32();
        pilot.ChangeReceiveRequest(OwnerAccount, id, Approve(1));
        return id;
    }

    private static void D02ASeedCash(string dataPath, TestClock clock, string customer, string due, long amountIrr)
    {
        using var fake = new FakeKimia(dataPath, "S13", clock);
        fake.SetCashBalance(customer, DateOnly.Parse(due, CultureInfo.InvariantCulture), amountIrr);
    }

    private static string[] D02AOrder(Guid first, Guid second, Guid third) =>
        [first.ToString(), second.ToString(), third.ToString()];

    // E2E-D02A-1: settings approved/versioned/audited through the real Telegram panel approval flow;
    // the proposal stops and reports when no approved settings exist; preview/retry/idempotency and
    // history are verified over the real HTTP host and disposable PostgreSQL.
    [StageFact]
    public async Task D02A_1_SettingsApprovedVersionedAndAudited()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, pilot => { D02AAddRequest(pilot, clock, 920, D02ABalance500M); });
        D02ASeedCash(sandbox.DataPath, clock, "21", Day, D02ABalance500M);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var manager = D02AClient(host, D02AManagerToken);
        using var manager2 = D02AClient(host, D02AManager2Token);
        using var managerNoScope = D02AClient(host, D02AManagerNoScopeToken);
        using var op = D02AClient(host, D02AOperatorToken);
        using var accountant = D02AClient(host, D02AAccountantToken);
        using var support = D02AClient(host, D02ASupportToken);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        long update = 0;

        var initial = await D02ASettings(manager);
        Assert.False(initial.GetProperty("configured").GetBoolean());
        Assert.Equal(0, initial.GetProperty("version").GetInt64());
        Assert.Empty(initial.GetProperty("criteriaOrder").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("updatedAt").ValueKind);
        Assert.Equal(0, initial.GetProperty("history").GetArrayLength());
        Assert.Equal(D02ADefaultOrder, D02AStrings(initial, "criteria"));

        // No approved settings exist: the allocation preview stops and reports; no default order is invented.
        using (var stopped = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-proposal", new AllocationProposalInput()))
        {
            Assert.Equal(HttpStatusCode.BadRequest, stopped.StatusCode);
            var error = (await stopped.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
            Assert.Contains("معیارهای تخصیص", error);
        }
        Assert.Empty((await State(owner)).GetProperty("state").GetProperty("orders").EnumerateArray());

        // Roles: reader roles may GET; Manager/Owner manage; Support/Operator/Accountant are blocked from writes.
        using (var r = await owner.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await op.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await accountant.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await managerNoScope.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await support.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(D02ASettingsPath)).StatusCode);
        using (var r = await op.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await accountant.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await managerNoScope.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await op.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        // Validation: empty, duplicate, unknown/score and non-permutation orders are rejected (400).
        var invalidOrders = new[]
        {
            Array.Empty<string>(),
            new[] { "EarlierDueDate", "EarlierDueDate", "Urgency" },
            new[] { "CreditScore", "EarlierDueDate", "Urgency" },
            new[] { "EarlierDueDate", "Urgency" },
            new[] { "EarlierDueDate", "Urgency", "UnknownCriterion" }
        };
        foreach (var invalid in invalidOrders)
        {
            using var response = await manager.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = invalid, expectedVersion = 0 });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var nullOrder = await manager.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = (string[]?)null, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.BadRequest, nullOrder.StatusCode);
        // Stale expected version is a 409 conflict.
        using (var stale = await manager.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 3 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var firstOrder = new[] { "Urgency", "EarlierDueDate", "MinimumNumberOfPayments" };
        var preview = await D02APreview(manager, firstOrder, 0);
        var previewId = preview.GetProperty("preview").GetGuid();
        Assert.Equal(firstOrder, D02AStrings(preview, "criteriaOrder"));
        Assert.Equal(0, preview.GetProperty("baseVersion").GetInt64());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("current").ValueKind);
        Assert.True(preview.GetProperty("confirmBefore").GetDateTimeOffset() > clock.Now);
        Assert.Equal(0, (await D02ASettings(manager)).GetProperty("version").GetInt64());
        var confirmBody = JsonSerializer.Serialize(new { preview = previewId }, D02AJson);

        // Missing independent approval -> 403 approvalRequired with the exact operation label; no change.
        using (var missing = await CMApprovalRequest(manager, D02AConfirmPath, confirmBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var missingJson = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(missingJson.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal(D02AConfirmLabel, missingJson.GetProperty("approval").GetProperty("action").GetString());
        }
        Assert.Equal(0, (await D02ASettings(manager)).GetProperty("version").GetInt64());
        Assert.Empty(D02AActivity(await State(owner), "allocation_settings"));

        var confirmed = await D02AConfirmApproved(owner, telegram, manager, 141, confirmBody, ++update);
        Assert.Equal(1, confirmed.GetProperty("version").GetInt64());
        Assert.Equal(firstOrder, D02AStrings(confirmed, "criteriaOrder"));
        Assert.Equal("141", confirmed.GetProperty("updatedBy").GetString());
        Assert.Equal(clock.Now, confirmed.GetProperty("updatedAt").GetDateTimeOffset());
        var saved = await D02ASettings(manager);
        Assert.True(saved.GetProperty("configured").GetBoolean());
        Assert.Equal(1, saved.GetProperty("version").GetInt64());
        Assert.Equal(firstOrder, D02AStrings(saved, "criteriaOrder"));
        Assert.Equal(1, saved.GetProperty("history").GetArrayLength());
        Assert.Single(D02AActivity(await State(owner), "allocation_settings"));
        Assert.Contains("actor=141;version=1;criteriaOrder=Urgency>EarlierDueDate>MinimumNumberOfPayments",
            D02AActivity(await State(owner), "allocation_settings")[0].GetProperty("outcome").GetString());

        // Same preview retry after a fresh approval is idempotent: no new version/history/audit.
        var retried = await D02AConfirmApproved(owner, telegram, manager, 141, confirmBody, ++update);
        Assert.Equal(1, retried.GetProperty("version").GetInt64());
        Assert.Equal(1, (await D02ASettings(manager)).GetProperty("history").GetArrayLength());
        Assert.Single(D02AActivity(await State(owner), "allocation_settings"));

        // A second Manager with a granted scope confirms the next version; the older pending preview is stale.
        var stalePreview = await D02APreview(manager, D02ADefaultOrder, 1);
        var staleBody = JsonSerializer.Serialize(new { preview = stalePreview.GetProperty("preview").GetGuid() }, D02AJson);
        var secondOrder = new[] { "MinimumNumberOfPayments", "EarlierDueDate", "Urgency" };
        var secondPreview = await D02APreview(manager2, secondOrder, 1);
        var secondConfirmed = await D02AConfirmApproved(owner, telegram, manager2, 142,
            JsonSerializer.Serialize(new { preview = secondPreview.GetProperty("preview").GetGuid() }, D02AJson), ++update);
        Assert.Equal(2, secondConfirmed.GetProperty("version").GetInt64());
        Assert.Equal(secondOrder, D02AStrings(secondConfirmed, "criteriaOrder"));
        Assert.Equal("142", secondConfirmed.GetProperty("updatedBy").GetString());
        var history = (await D02ASettings(owner)).GetProperty("history").EnumerateArray().ToArray();
        Assert.Equal(2, history.Length);
        Assert.Equal(firstOrder, D02AStrings(history[0], "criteriaOrder"));
        Assert.Equal(secondOrder, D02AStrings(history[1], "criteriaOrder"));
        Assert.Equal(2, D02AActivity(await State(owner), "allocation_settings").Length);
        Assert.Contains("actor=142;version=2;criteriaOrder=MinimumNumberOfPayments>EarlierDueDate>Urgency",
            D02AActivity(await State(owner), "allocation_settings")[1].GetProperty("outcome").GetString());
        using (var stale = await manager.PostAsJsonAsync(D02APreviewPath, new { criteriaOrder = D02ADefaultOrder, expectedVersion = 1 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var staleConfirm = await D02AStartAndConfirm(owner, telegram, manager, 141, staleBody, ++update))
            Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        Assert.Equal(2, (await D02ASettings(owner)).GetProperty("version").GetInt64());
        Assert.Equal(2, D02AActivity(await State(owner), "allocation_settings").Length);

        // Owner can confirm the next version; an expired preview is rejected 409.
        var ownerPreview = await D02APreview(owner, D02ADefaultOrder, 2);
        var ownerConfirmed = await D02AConfirmApproved(owner, telegram, owner, Owner,
            JsonSerializer.Serialize(new { preview = ownerPreview.GetProperty("preview").GetGuid() }, D02AJson), ++update);
        Assert.Equal(3, ownerConfirmed.GetProperty("version").GetInt64());
        Assert.Equal("101", ownerConfirmed.GetProperty("updatedBy").GetString());
        Assert.Equal(3, D02AActivity(await State(owner), "allocation_settings").Length);

        var expiringPreview = await D02APreview(manager, secondOrder, 3);
        var expiringBody = JsonSerializer.Serialize(new { preview = expiringPreview.GetProperty("preview").GetGuid() }, D02AJson);
        clock.Now = expiringPreview.GetProperty("confirmBefore").GetDateTimeOffset();
        using (var expiredConfirm = await D02AStartAndConfirm(owner, telegram, manager, 141, expiringBody, ++update))
            Assert.Equal(HttpStatusCode.Conflict, expiredConfirm.StatusCode);
        Assert.Equal(3, (await D02ASettings(owner)).GetProperty("version").GetInt64());
        Assert.Equal(3, D02AActivity(await State(owner), "allocation_settings").Length);

        // No financial side effects: settings approval creates no orders, allocations, entries or obligations.
        var finalState = await State(owner);
        Assert.Empty(finalState.GetProperty("state").GetProperty("orders").EnumerateArray());
        Assert.Empty(finalState.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/obligations")).GetProperty("total").GetInt32());
    }

    // E2E-D02A-2: preview reasons/remaining reflect the approved criteria order and settings version;
    // shares keep maximum coverage/minimum payments; a stale criteria version makes a reserve 409;
    // reservation keeps per-share reasons, replays idempotently and rejects duplicate instructions.
    [StageFact]
    public async Task D02A_2_PreviewReasonsRemainingReflectCriteriaOrderAndVersion()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, pilot =>
        {
            D02ABindPayers(pilot);
            D02AAddRequest(pilot, clock, 920, 1_000_000_000L); // request 1: full coverage
            D02AAddRequest(pilot, clock, 921, 1_500_000_000L); // request 2: partial coverage -> remaining
        });
        D02ASeedCash(sandbox.DataPath, clock, "21", Day, D02ABalance400M);
        D02ASeedCash(sandbox.DataPath, clock, "35", Day, D02ABalance400M);
        D02ASeedCash(sandbox.DataPath, clock, "41", Day, D02ABalance400M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D02AClient(host, D02AManagerToken);

        var v1 = await D02ASetOrder(manager, D02ADefaultOrder, 0);
        Assert.Equal(1, v1.GetProperty("version").GetInt64());
        const string order1 = "EarlierDueDate>Urgency>MinimumNumberOfPayments";
        var proposal = await D02AProposal(owner, 1);
        Assert.Equal(1, proposal.GetProperty("criteriaVersion").GetInt64());
        Assert.Equal(D02ADefaultOrder, D02AStrings(proposal, "criteriaOrder"));
        Assert.Equal(1, proposal.GetProperty("versions").GetProperty("criteriaVersion").GetInt64());
        Assert.Equal(new[] { "criteria:" + order1, "maximum_coverage:1000000000", "minimum_number_of_payments:3", "payer_order" },
            D02AStrings(proposal, "reasons"));
        var shares = proposal.GetProperty("shares").EnumerateArray().ToArray();
        Assert.Equal(3, shares.Length);
        Assert.Equal(new[] { "21", "35", "41" }, shares.Select(share => share.GetProperty("payer").GetString()).ToArray());
        Assert.Equal(new[] { "400000000", "400000000", "200000000" },
            shares.Select(share => share.GetProperty("amountIrr").GetString()).ToArray());
        Assert.All(shares, share => Assert.Equal("fewest_instructions", share.GetProperty("reason").GetString()));
        Assert.All(shares, share => Assert.Equal(
            new[] { "criteria:" + order1, "minimum_number_of_payments:3", "maximum_coverage:1000000000", "payer_order" },
            D02AStrings(share, "reasons")));
        Assert.Equal("0", proposal.GetProperty("remainingToman").GetString());
        Assert.Equal("1000000000", proposal.GetProperty("freeIrr").GetString());
        Assert.All(proposal.GetProperty("candidates").EnumerateArray(),
            candidate => Assert.Equal(new[] { "eligible" }, D02AStrings(candidate, "reasons")));
        var requests = proposal.GetProperty("decisions").GetProperty("requests").EnumerateArray().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal(1, requests[0].GetProperty("requestId").GetInt32());
        Assert.True(requests[0].GetProperty("prioritized").GetBoolean());
        Assert.Equal("1000000000", requests[0].GetProperty("coverageIrr").GetString());
        Assert.Equal(3, requests[0].GetProperty("payments").GetInt32());
        Assert.Equal(2, requests[1].GetProperty("requestId").GetInt32());
        Assert.False(requests[1].GetProperty("prioritized").GetBoolean());
        Assert.Equal("1200000000", requests[1].GetProperty("coverageIrr").GetString());
        Assert.Equal(3, requests[1].GetProperty("payments").GetInt32());
        Assert.Equal("tie_break:oldest_request_id", requests[0].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "EarlierDueDate:tied", "Urgency:tied", "MinimumNumberOfPayments:tied", "tie_break:oldest_request_id" },
            D02AStrings(requests[0], "reasons"));
        Assert.Empty(proposal.GetProperty("decisions").GetProperty("obligations").EnumerateArray());

        // Request 2 is not fully covered by the payer capacities: remaining reflects the uncovered amount.
        var partial = await D02AProposal(owner, 2);
        Assert.Equal(new[] { "400000000", "400000000", "400000000" },
            partial.GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("amountIrr").GetString()).ToArray());
        Assert.Equal("30000000", partial.GetProperty("remainingToman").GetString());
        Assert.Equal("1500000000", partial.GetProperty("freeIrr").GetString());

        // Reordering criteria produces a new version whose order is reflected in the preview reasons.
        var secondOrder = new[] { "Urgency", "EarlierDueDate", "MinimumNumberOfPayments" };
        Assert.Equal(2, (await D02ASetOrder(manager, secondOrder, 1)).GetProperty("version").GetInt64());
        const string order2 = "Urgency>EarlierDueDate>MinimumNumberOfPayments";
        var reordered = await D02AProposal(owner, 1);
        Assert.Equal(2, reordered.GetProperty("criteriaVersion").GetInt64());
        Assert.Equal(secondOrder, D02AStrings(reordered, "criteriaOrder"));
        Assert.Equal(new[] { "criteria:" + order2, "maximum_coverage:1000000000", "minimum_number_of_payments:3", "payer_order" },
            D02AStrings(reordered, "reasons"));
        Assert.All(reordered.GetProperty("shares").EnumerateArray(), share => Assert.Equal(
            new[] { "criteria:" + order2, "minimum_number_of_payments:3", "maximum_coverage:1000000000", "payer_order" },
            D02AStrings(share, "reasons")));
        Assert.Equal(new[] { "400000000", "400000000", "200000000" },
            reordered.GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("amountIrr").GetString()).ToArray());

        var thirdOrder = new[] { "MinimumNumberOfPayments", "EarlierDueDate", "Urgency" };
        Assert.Equal(3, (await D02ASetOrder(manager, thirdOrder, 2)).GetProperty("version").GetInt64());
        const string order3 = "MinimumNumberOfPayments>EarlierDueDate>Urgency";
        var third = await D02AProposal(owner, 1);
        Assert.Equal(3, third.GetProperty("criteriaVersion").GetInt64());
        Assert.Equal(thirdOrder, D02AStrings(third, "criteriaOrder"));
        Assert.Equal(new[] { "criteria:" + order3, "maximum_coverage:1000000000", "minimum_number_of_payments:3", "payer_order" },
            D02AStrings(third, "reasons"));

        // A plan previewed under version 3 is stale once version 4 is approved: reserve is 409, no orders.
        var stalePlan = await D02AProposal(owner, 1);
        Assert.Equal(4, (await D02ASetOrder(manager, D02ADefaultOrder, 3)).GetProperty("version").GetInt64());
        using (var staleReserve = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation",
            new { planId = stalePlan.GetProperty("planId").GetGuid(), versions = stalePlan.GetProperty("versions"), key = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, staleReserve.StatusCode);
        Assert.Empty((await State(owner)).GetProperty("state").GetProperty("orders").EnumerateArray());

        // Fresh plan under version 4 reserves, replays idempotently with the same key and keeps per-share reasons.
        var fresh = await D02AProposal(owner, 1);
        Assert.Equal(4, fresh.GetProperty("criteriaVersion").GetInt64());
        var key = Guid.NewGuid();
        var reserveBody = new
        {
            planId = fresh.GetProperty("planId").GetGuid(),
            versions = fresh.GetProperty("versions").Deserialize<AllocationVersions>(D02AJson)!,
            key
        };
        using (var reserved = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation", reserveBody))
        {
            Assert.Equal(HttpStatusCode.OK, reserved.StatusCode);
            var receipt = await reserved.Content.ReadFromJsonAsync<JsonElement>();
            var receiptShares = receipt.GetProperty("shares").EnumerateArray().ToArray();
            Assert.Equal(3, receiptShares.Length);
            Assert.All(receiptShares, share => Assert.Contains("criteria:" + order1, D02AStrings(share, "reasons")));
            using var replay = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation", reserveBody);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(receipt.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        }
        using (var duplicate = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation",
            new { planId = fresh.GetProperty("planId").GetGuid(), versions = fresh.GetProperty("versions"), key = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var state = await State(owner);
        Assert.Equal(3, state.GetProperty("state").GetProperty("orders").GetArrayLength());
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
    }

    // E2E-D02A-3: unauthorized roles are 403 (anonymous 401) and stale/expired/superseded/unknown
    // settings versions and previews are 409 with no state change.
    [StageFact]
    public async Task D02A_3_UnauthorizedAndStaleVersionConflicts()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, _ => { });
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D02AClient(host, D02AManagerToken);
        using var manager2 = D02AClient(host, D02AManager2Token);
        using var managerNoScope = D02AClient(host, D02AManagerNoScopeToken);
        using var op = D02AClient(host, D02AOperatorToken);
        using var accountant = D02AClient(host, D02AAccountantToken);
        using var support = D02AClient(host, D02ASupportToken);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });

        // Unauthorized: anonymous 401; Support denied everywhere; Operator/Accountant read-only;
        // Manager without a granted scope cannot preview or confirm.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(D02ASettingsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(D02ASettingsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() })).StatusCode);
        using (var r = await op.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await accountant.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() })).StatusCode);
        using (var r = await managerNoScope.GetAsync(D02ASettingsPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await managerNoScope.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await managerNoScope.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() })).StatusCode);
        Assert.Equal(0, (await D02ASettings(manager)).GetProperty("version").GetInt64());

        // Unknown preview is 409; another actor cannot confirm someone else's pending preview.
        using (var unknown = await manager.PostAsJsonAsync(D02AConfirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        var first = await D02APreview(manager, D02ADefaultOrder, 0);
        var firstId = first.GetProperty("preview").GetGuid();
        using (var wrongActor = await manager2.PostAsJsonAsync(D02AConfirmPath, new { preview = firstId }))
            Assert.Equal(HttpStatusCode.Conflict, wrongActor.StatusCode);
        Assert.Equal(0, (await D02ASettings(owner)).GetProperty("version").GetInt64());
        var confirmed = await D02AConfirm(manager, firstId);
        Assert.Equal(1, confirmed.GetProperty("version").GetInt64());
        // Stale ExpectedVersion is 409.
        using (var stale = await manager.PostAsJsonAsync(D02APreviewPath,
            new { criteriaOrder = D02ADefaultOrder, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Expired preview is 409.
        var expiring = await D02APreview(manager, new[] { "Urgency", "EarlierDueDate", "MinimumNumberOfPayments" }, 1);
        clock.Now = expiring.GetProperty("confirmBefore").GetDateTimeOffset();
        using (var expired = await manager.PostAsJsonAsync(D02AConfirmPath, new { preview = expiring.GetProperty("preview").GetGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal(1, (await D02ASettings(owner)).GetProperty("version").GetInt64());

        // A preview superseded by another actor's newer version is 409.
        var superseded = await D02APreview(manager, D02ADefaultOrder, 1);
        var newer = await D02APreview(manager2, new[] { "MinimumNumberOfPayments", "EarlierDueDate", "Urgency" }, 1);
        Assert.Equal(2, (await D02AConfirm(manager2, newer.GetProperty("preview").GetGuid())).GetProperty("version").GetInt64());
        using (var staleConfirm = await manager.PostAsJsonAsync(D02AConfirmPath, new { preview = superseded.GetProperty("preview").GetGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        Assert.Equal(2, (await D02ASettings(owner)).GetProperty("version").GetInt64());
        Assert.Equal(2, (await D02ASettings(owner)).GetProperty("history").GetArrayLength());
        Assert.Equal(2, D02AActivity(await State(owner), "allocation_settings").Length);
        Assert.Empty((await State(owner)).GetProperty("state").GetProperty("orders").EnumerateArray());
    }

    // E2E-D02A-4 (boundaries): EarlierDueDate picks the earlier due date; Urgency picks the overdue
    // obligation over a future one; MinimumNumberOfPayments picks the 1-share plan over the 2-share plan;
    // reordering criteria deterministically changes the prioritized order; two equivalent requests
    // select the oldest request (creation time, then request id).
    [StageFact]
    public async Task D02A_4_EquivalentResultsSelectOldestRequestAndCriteriaBoundaries()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 10, 0) };
        const string due = "2026-12-28";
        var t0 = clock.Now;
        var overdue24 = Guid.Parse("00000000-0000-0000-0000-0000000000a4");
        var due25 = Guid.Parse("00000000-0000-0000-0000-0000000000a5");
        var due26 = Guid.Parse("00000000-0000-0000-0000-0000000000a6");
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, pilot =>
        {
            D02ABindPayers(pilot);
            D02AAddRequest(pilot, clock, 920, 500_000_000L, due); // request 1 @ T0
            clock.Now = t0.AddMinutes(1);
            D02AAddRequest(pilot, clock, 921, 500_000_000L, due); // request 2 @ T0+1m
            clock.Now = t0.AddMinutes(2);
            D02AAddRequest(pilot, clock, 922, 500_000_000L, due); // request 3 @ T0+2m
            D02AAddRequest(pilot, clock, 923, 500_000_000L, due); // request 4 @ T0+2m (same time as 3)
        });
        D02AAppendObligations(db.Connection,
            new(overdue24, Guid.NewGuid(), "12", "receivable", 100_000_000L, 100_000_000L,
                DateOnly.Parse("2026-12-24", CultureInfo.InvariantCulture), "open", 1, Tehran(2026, 12, 20, 9, 0)),
            new(due25, Guid.NewGuid(), "12", "receivable", 500_000_000L, 500_000_000L,
                DateOnly.Parse("2026-12-25", CultureInfo.InvariantCulture), "open", 1, Tehran(2026, 12, 20, 9, 1)),
            new(due26, Guid.NewGuid(), "12", "receivable", 200_000_000L, 200_000_000L,
                DateOnly.Parse("2026-12-26", CultureInfo.InvariantCulture), "open", 1, Tehran(2026, 12, 20, 9, 2)));
        D02ASeedCash(sandbox.DataPath, clock, "21", due, D02ABalance300M);
        D02ASeedCash(sandbox.DataPath, clock, "35", due, D02ABalance300M);
        D02ASeedCash(sandbox.DataPath, clock, "41", due, D02ABalance300M);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D02AClient(host, D02AManagerToken);

        // Boundary: operation time (2026-12-25 10:00 Tehran) makes 2026-12-24 overdue, 2026-12-25/26 future.
        Assert.True(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TehranOffset) <= clock.Now);
        Assert.True(new DateTimeOffset(2026, 12, 25, 18, 0, 0, TehranOffset) > clock.Now);
        Assert.True(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TehranOffset) > clock.Now);

        // Order 1: EarlierDueDate first -> the 25th obligation is picked before the 26th (and 24th first).
        Assert.Equal(1, (await D02ASetOrder(manager, D02ADefaultOrder, 0)).GetProperty("version").GetInt64());
        var first = await D02AProposal(owner, 1);
        var obligations = first.GetProperty("decisions").GetProperty("obligations").EnumerateArray().ToArray();
        Assert.Equal(D02AOrder(overdue24, due25, due26), obligations.Select(item => item.GetProperty("obligationId").GetString()).ToArray());
        Assert.True(obligations[0].GetProperty("prioritized").GetBoolean());
        Assert.Equal("EarlierDueDate", obligations[0].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "EarlierDueDate:decided" }, D02AStrings(obligations[0], "reasons"));
        Assert.Equal("EarlierDueDate", obligations[1].GetProperty("decidingCriterion").GetString());
        Assert.Equal(1, obligations[0].GetProperty("payments").GetInt32());
        Assert.Equal(2, obligations[1].GetProperty("payments").GetInt32());
        Assert.Equal(1, obligations[2].GetProperty("payments").GetInt32());
        var shares = first.GetProperty("shares").EnumerateArray().ToArray();
        Assert.Equal(new[] { "21", "35" }, shares.Select(share => share.GetProperty("payer").GetString()).ToArray());
        Assert.Equal(new[] { "300000000", "200000000" }, shares.Select(share => share.GetProperty("amountIrr").GetString()).ToArray());
        Assert.Equal("0", first.GetProperty("remainingToman").GetString());

        // Equal-coverage requests: the oldest request wins (creation timestamp, then request id ascending).
        var requests = first.GetProperty("decisions").GetProperty("requests").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4 }, requests.Select(item => item.GetProperty("requestId").GetInt32()).ToArray());
        Assert.True(requests[0].GetProperty("prioritized").GetBoolean());
        Assert.Equal("tie_break:oldest_request", requests[0].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "EarlierDueDate:tied", "Urgency:tied", "MinimumNumberOfPayments:tied", "tie_break:oldest_request" },
            D02AStrings(requests[0], "reasons"));
        Assert.Equal("tie_break:oldest_request", requests[1].GetProperty("decidingCriterion").GetString());
        Assert.Equal("tie_break:oldest_request_id", requests[2].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "EarlierDueDate:tied", "Urgency:tied", "MinimumNumberOfPayments:tied", "tie_break:oldest_request_id" },
            D02AStrings(requests[2], "reasons"));
        Assert.Equal("tie_break:oldest_request_id", requests[3].GetProperty("decidingCriterion").GetString());
        var secondRequest = await D02AProposal(owner, 2);
        var secondRequests = secondRequest.GetProperty("decisions").GetProperty("requests").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4 }, secondRequests.Select(item => item.GetProperty("requestId").GetInt32()).ToArray());
        Assert.True(secondRequests[0].GetProperty("prioritized").GetBoolean());
        Assert.Equal("tie_break:oldest_request", secondRequests[0].GetProperty("decidingCriterion").GetString());

        // Order 2: Urgency first -> the overdue 2026-12-24 obligation is prioritized over the future 2026-12-26.
        var urgencyOrder = new[] { "Urgency", "EarlierDueDate", "MinimumNumberOfPayments" };
        Assert.Equal(2, (await D02ASetOrder(manager, urgencyOrder, 1)).GetProperty("version").GetInt64());
        var urgency = await D02AProposal(owner, 1);
        var urgencyObligations = urgency.GetProperty("decisions").GetProperty("obligations").EnumerateArray().ToArray();
        Assert.Equal(overdue24.ToString(), urgencyObligations[0].GetProperty("obligationId").GetString());
        Assert.True(urgencyObligations[0].GetProperty("prioritized").GetBoolean());
        Assert.Equal("Urgency", urgencyObligations[0].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "Urgency:decided" }, D02AStrings(urgencyObligations[0], "reasons"));
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TehranOffset),
            urgencyObligations[0].GetProperty("dueInstant").GetDateTimeOffset());

        // Order 3: MinimumNumberOfPayments first -> the 1-share plan (2026-12-26, 200M) is picked before
        // the 2-share plan (2026-12-25, 500M); reordering criteria deterministically changes the result.
        var paymentOrder = new[] { "MinimumNumberOfPayments", "EarlierDueDate", "Urgency" };
        Assert.Equal(3, (await D02ASetOrder(manager, paymentOrder, 2)).GetProperty("version").GetInt64());
        var payments = await D02AProposal(owner, 1);
        var paymentObligations = payments.GetProperty("decisions").GetProperty("obligations").EnumerateArray().ToArray();
        Assert.Equal(D02AOrder(overdue24, due26, due25),
            paymentObligations.Select(item => item.GetProperty("obligationId").GetString()).ToArray());
        Assert.Equal("EarlierDueDate", paymentObligations[0].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "MinimumNumberOfPayments:tied", "EarlierDueDate:decided" }, D02AStrings(paymentObligations[0], "reasons"));
        Assert.Equal("MinimumNumberOfPayments", paymentObligations[1].GetProperty("decidingCriterion").GetString());
        Assert.Equal(new[] { "MinimumNumberOfPayments:decided" }, D02AStrings(paymentObligations[1], "reasons"));
        Assert.Equal(1, paymentObligations[1].GetProperty("payments").GetInt32());
        Assert.Equal(2, paymentObligations[2].GetProperty("payments").GetInt32());
        Assert.Equal("MinimumNumberOfPayments", paymentObligations[2].GetProperty("decidingCriterion").GetString());
        Assert.Equal(paymentOrder, D02AStrings(payments, "criteriaOrder"));
        Assert.Equal(3, payments.GetProperty("criteriaVersion").GetInt64());

        // No financial side effect from preview decisions.
        var state = await State(owner);
        Assert.Empty(state.GetProperty("state").GetProperty("orders").EnumerateArray());
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
    }

    // E2E-D02A-5: no creditworthiness-score criterion is accepted; the fixed three-criterion catalogue
    // is exposed; existing per-request limits, free-balance capacity checks, missing-snapshot safety
    // and duplicate prevention are preserved (Q-07: no new numerical limits).
    [StageFact]
    public async Task D02A_5_NoCreditworthinessScoreCriterionAndExistingSafeguardsPreserved()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, pilot =>
        {
            D02ABindPayers(pilot);
            // Request 1 keeps the existing per-request limits (Maximum + Count); no new limit is added.
            D02AAddRequest(pilot, clock, 920, 1_000_000_000L,
                edit: draft => draft with { Maximum = "400000000", Count = 2 });
        });
        D02ASeedCash(sandbox.DataPath, clock, "21", Day, D02ABalance500M);
        D02ASeedCash(sandbox.DataPath, clock, "35", Day, D02ABalance500M);
        // Customer 41 has no Kimia snapshot: unknown capacity is never treated as zero or unlimited.
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D02AClient(host, D02AManagerToken);

        var settings = await D02ASettings(manager);
        Assert.Equal(D02ADefaultOrder, D02AStrings(settings, "criteria"));
        Assert.DoesNotContain(settings.GetProperty("criteria").EnumerateArray(),
            item => item.GetString()!.Contains("Score", StringComparison.OrdinalIgnoreCase) ||
                item.GetString()!.Contains("Credit", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(1, (await D02ASetOrder(manager, D02ADefaultOrder, 0)).GetProperty("version").GetInt64());
        const string orderText = "EarlierDueDate>Urgency>MinimumNumberOfPayments";
        var scoreOrders = new[]
        {
            new[] { "CreditScore", "EarlierDueDate", "Urgency" },
            new[] { "CreditworthinessScore", "Urgency", "MinimumNumberOfPayments" },
            new[] { "EarlierDueDate", "Urgency", "CreditworthinessScore" },
            new[] { "Score", "Urgency", "MinimumNumberOfPayments" },
            new[] { "CreditScore", "EarlierDueDate", "Urgency", "MinimumNumberOfPayments" },
            new[] { "CreditworthinessScore" }
        };
        foreach (var invalid in scoreOrders)
        {
            using var response = await manager.PostAsJsonAsync(D02APreviewPath,
                new { criteriaOrder = invalid, expectedVersion = 1 });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(1, (await D02ASettings(owner)).GetProperty("version").GetInt64());
        Assert.Equal(1, (await D02ASettings(owner)).GetProperty("history").GetArrayLength());
        Assert.Single(D02AActivity(await State(owner), "allocation_settings"));

        // Existing limits/safeguards: per-request Maximum 400M and Count 2 cap the shares; payer 41
        // (missing snapshot) is never eligible; the uncovered remainder is reported.
        var proposal = await D02AProposal(owner, 1);
        var shares = proposal.GetProperty("shares").EnumerateArray().ToArray();
        Assert.Equal(2, shares.Length);
        Assert.Equal(new[] { "21", "35" }, shares.Select(share => share.GetProperty("payer").GetString()).ToArray());
        Assert.Equal(new[] { "400000000", "400000000" }, shares.Select(share => share.GetProperty("amountIrr").GetString()).ToArray());
        Assert.All(shares, share => Assert.True(long.Parse(share.GetProperty("amountIrr").GetString()!, CultureInfo.InvariantCulture) > 0));
        Assert.Equal(new[] { "criteria:" + orderText, "maximum_coverage:800000000", "minimum_number_of_payments:2", "payer_order" },
            D02AStrings(proposal, "reasons"));
        Assert.Equal("20000000", proposal.GetProperty("remainingToman").GetString());
        Assert.Equal("1000000000", proposal.GetProperty("freeIrr").GetString());
        var candidates = proposal.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(new[] { "eligible", "eligible", "snapshot_missing" },
            candidates.Select(candidate => candidate.GetProperty("reason").GetString()).ToArray());
        Assert.Equal("41", candidates[2].GetProperty("payer").GetString());

        // Duplicate prevention: reserve once, replay the same key idempotently, reject a second key for
        // the consumed plan; exactly one instruction per share and no entries.
        var key = Guid.NewGuid();
        var reserveBody = new
        {
            planId = proposal.GetProperty("planId").GetGuid(),
            versions = proposal.GetProperty("versions").Deserialize<AllocationVersions>(D02AJson)!,
            key
        };
        using (var reserved = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation", reserveBody))
        {
            Assert.Equal(HttpStatusCode.OK, reserved.StatusCode);
            var receipt = await reserved.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, receipt.GetProperty("shares").GetArrayLength());
            using var replay = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation", reserveBody);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(receipt.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        }
        using (var duplicate = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-reservation",
            new { planId = proposal.GetProperty("planId").GetGuid(), versions = proposal.GetProperty("versions"), key = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var state = await State(owner);
        Assert.Equal(2, state.GetProperty("state").GetProperty("orders").GetArrayLength());
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
    }
    // E2E-D02A-6 (schema additive + persistence): a pre-D02A schema 22 projection without the new list
    // upgrades forward to schema 23 with an empty settings list, existing state intact, the proposal
    // still stopping until settings are approved again, and an approved order persists across restart.
    [StageFact]
    public async Task D02A_6_SchemaUpgradeAndRestartPersistence()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D02AManager, D02AManager2, D02AManagerNoScope, D02AOperator, D02AAccountant, D02ASupport],
            receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true);
        var clock = new TestClock { Now = Tehran(2026, 1, 15, 10, 0) };
        sandbox.Activate(db.Connection);
        D02ASeedStore(db.Connection, clock, pilot =>
        {
            D02ABindPayers(pilot);
            D02AAddRequest(pilot, clock, 920, D02ABalance500M);
        });
        D02ASeedCash(sandbox.DataPath, clock, "21", Day, D02ABalance500M);

        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var manager = D02AClient(host, D02AManagerToken))
            Assert.Equal(1, (await D02ASetOrder(manager, D02ADefaultOrder, 0)).GetProperty("version").GetInt64());

        // Simulate a pre-D02A schema 22 projection without the new trailing settings list.
        using (var staged = new StoreDb(db.Connection))
        {
            staged.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 22,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'allocationCriteriaSettings')::text;
                """);
            staged.ChangeTracker.Clear();
            Assert.Equal(22, staged.Checkpoints.AsNoTracking().Single().SchemaVersion);
        }
        var legacy = JsonSerializer.Deserialize<PilotState>("{\"owner\":null}", D02AJson)!;
        Assert.NotNull(legacy.AllocationCriteriaSettings);
        Assert.Empty(legacy.AllocationCriteriaSettings);

        using (var migrated = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(migrated))
        using (var manager = D02AClient(migrated, D02AManagerToken))
        {
            var cleared = await D02ASettings(manager);
            Assert.False(cleared.GetProperty("configured").GetBoolean());
            Assert.Equal(0, cleared.GetProperty("version").GetInt64());
            Assert.Equal(0, cleared.GetProperty("history").GetArrayLength());
            Assert.Equal(0, cleared.GetProperty("criteriaOrder").GetArrayLength());
            // Existing state survives the additive upgrade; the preview still stops without approved settings.
            Assert.Equal(1, (await owner.GetFromJsonAsync<JsonElement>("/api/receive-requests")).GetProperty("requests").GetArrayLength());
            using (var stopped = await owner.PostAsJsonAsync("/api/receive-requests/1/allocation-proposal", new AllocationProposalInput()))
                Assert.Equal(HttpStatusCode.BadRequest, stopped.StatusCode);
            Assert.Equal(1, (await D02ASetOrder(manager, D02ADefaultOrder, 0)).GetProperty("version").GetInt64());
            using var check = new StoreDb(db.Connection);
            Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(23, check.Checkpoints.AsNoTracking().Single().SchemaVersion);
            var projection = check.Checkpoints.AsNoTracking().Single().SecurityProjection!;
            Assert.Contains("\"allocationCriteriaSettings\"", projection);
            var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "creditCeilings", "creditReconciliations", "allocationCriteriaSettings", "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^9..]);
        }

        // Approved settings and existing state persist across another restart.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(restarted))
        using (var manager = D02AClient(restarted, D02AManagerToken))
        {
            var persisted = await D02ASettings(manager);
            Assert.True(persisted.GetProperty("configured").GetBoolean());
            Assert.Equal(1, persisted.GetProperty("version").GetInt64());
            Assert.Equal(D02ADefaultOrder, D02AStrings(persisted, "criteriaOrder"));
            Assert.Equal(1, (await owner.GetFromJsonAsync<JsonElement>("/api/receive-requests")).GetProperty("requests").GetArrayLength());
            var proposal = await D02AProposal(owner, 1);
            Assert.Equal(1, proposal.GetProperty("criteriaVersion").GetInt64());
        }
    }
}
