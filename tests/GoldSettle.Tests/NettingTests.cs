using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D08B1 — manual free-portion netting backend (Q-12 approved 2026-12-25; B-10/OI-16 approved 2026-12-23).
// Actual E2E only (L2 real host/API + disposable PostgreSQL via the V01 task database, [StageFact]);
// synthetic data only — FakeKimia filesystem journal, FakeTelegram + the real Telegram sensitive
// approval adapter, TestClock, synthetic staff/customers/obligations/receipts. No unit tests, no
// focused/full suite (owner-directed E2E-only scope; G4 NOT RUN). No real Kimia/Telegram/customer traffic.
public sealed partial class BaselineTests
{
    private const string D08B1CreatePath = "/api/netting-proposals";
    private static string D08B1ProposalPath(Guid id) => $"/api/netting-proposals/{id}";
    private static string D08B1ApprovePath(Guid id) => $"/api/netting-proposals/{id}/approve";
    private static string D08B1ApplyPath(Guid id) => $"/api/netting-proposals/{id}/apply";

    private static Sandbox D08B1Sandbox(bool mockPosting = false, long[]? splitApprovers = null) => new(
        additionalStaff: [D02AManager, D02AManager2, D02AOperator, D02AAccountant, D02ASupport, TradeOperator, TradeAccountant],
        receiveApprovals: true, managerPolicy: D02APolicySettings, allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }),
        paymentMatching: MatchPolicy with { SplitsEnabled = true, SplitApprovers = splitApprovers ?? [D02AOperator.TelegramId, TradeOperator.TelegramId] },
        settlementDays: new(CaseDecisionsEnabled: true), mockPostingEnabled: mockPosting);

    private static Pilot D08B1Pilot(WebApplicationFactory<Program> host) => host.Services.GetRequiredService<Pilot>();

    // Seed obligations and receive-request allocation reservations on the active disposable store
    // through the existing domain methods (same settings as the sandbox; no HTTP host yet).
    private static async Task D08B1Seed(string connection, TestClock clock, Func<Pilot, Task> seed)
    {
        var settings = LoadPolicySettings();
        using var pilot = new Pilot(settings with { StoreConnection = connection, ActivateStagedStore = true }, clock,
            new PolicyFakeBalances(settings, clock));
        await seed(pilot);
    }

    private static Guid D08B1Obligation(Pilot pilot, string customer, string direction, long amountIrr, string ganjinehTradeId)
    {
        pilot.CreateTrade(TradeOperator, new TradeDraft(customer, direction, "InsideGanjineh",
            amountIrr.ToString(CultureInfo.InvariantCulture), "irr", "1000000", ganjinehTradeId, "اعلام آزمایشی", null));
        var trade = pilot.Snapshot().Trades.Single(item => item.GanjinehTradeId == ganjinehTradeId);
        pilot.SubmitTrade(TradeOperator, trade.Id, new TradeAction(trade.Version));
        trade = pilot.Snapshot().Trades.Single(item => item.Id == trade.Id);
        pilot.ApproveTrade(TradeAccountant, trade.Id, new TradeAction(trade.Version));
        trade = pilot.Snapshot().Trades.Single(item => item.Id == trade.Id);
        pilot.ValueTrade(TradeOperator, trade.Id, new TradeValuationInput(null, null, trade.Version));
        trade = pilot.Snapshot().Trades.Single(item => item.Id == trade.Id);
        pilot.CreateObligation(TradeOperator, trade.Id, new TradeAction(trade.Version));
        return pilot.Snapshot().Obligations.Single(item => item.SourceTradeId == trade.Id).Id;
    }

    // Real existing panel approval flow: first request returns the approval challenge, the actor confirms
    // the exact-intent Telegram /approve command in the private chat, then the identical body is replayed
    // with the X-GoldSettle-Approval header (consumed once by the existing middleware).
    private static async Task<HttpResponseMessage> D08B1Sensitive(HttpClient owner, FakeTelegram telegram, HttpClient actor,
        long actorId, string path, string body, long update)
    {
        using var start = await CMApprovalRequest(actor, path, body);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        var prompt = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approval");
        var approvalId = prompt.GetProperty("id").GetGuid();
        var command = prompt.GetProperty("command").GetString()!;
        Assert.StartsWith("/approve ", command);
        telegram.Enqueue(Update(update, actorId, 30000 + update, command, "private", actorId));
        await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
            activity.GetProperty("kind").GetString() == "sensitive_approval" &&
            (activity.GetProperty("outcome").GetString() ?? "").Contains(approvalId.ToString()) &&
            (activity.GetProperty("outcome").GetString() ?? "").EndsWith("outcome=confirmed")));
        return await CMApprovalRequest(actor, path, body, approvalId);
    }

    // E2E-D08B1-1: obligation 800M with an introduced account amount of 400M and an active instruction
    // (allocation reservation) of 250M -> only 150M free; 150,000,001 is rejected and 150,000,000 is the
    // accepted free-portion boundary. Proposal creation has no financial effect.
    [StageFact]
    public async Task D08B1_1_IntroducedAndActiveInstructionLeaveOnlyFreePortion()
    {
        using var database = new StageTests.StageSandbox();
        using var sandbox = D08B1Sandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        D02ASeedCash(sandbox.DataPath, clock, "21", Day, 250_000_000L);
        Guid obligation = Guid.Empty;
        await D08B1Seed(database.Connection, clock, async pilot =>
        {
            obligation = D08B1Obligation(pilot, "12", "CompanySale", 800_000_000L, "D08B1-1-800");
            var requestId = D02AAddRequest(pilot, clock, 920, 400_000_000L);
            EnsureAllocationCriteria(pilot);
            var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, requestId, new(), default));
            var reservation = AllocationView(await pilot.ReserveAllocations(OwnerAccount, requestId, ReservationInput(proposal), default));
            var share = Assert.Single(reservation.GetProperty("shares").EnumerateArray());
            Assert.Equal("21", share.GetProperty("payer").GetString());
            Assert.Equal("250000000", share.GetProperty("amountIrr").GetString());
        });
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = D02AClient(host, D02AOperatorToken);
        long update = 0;

        var listing = await owner.GetFromJsonAsync<JsonElement>("/api/netting-proposals?customer=12");
        Assert.Empty(listing.GetProperty("items").EnumerateArray());
        var eligible = listing.GetProperty("eligible").EnumerateArray().Single(row => row.GetProperty("obligationId").GetGuid() == obligation);
        Assert.Equal("12", eligible.GetProperty("customer").GetString());
        Assert.Equal("receivable", eligible.GetProperty("side").GetString());
        Assert.Equal("800000000", eligible.GetProperty("originalIrr").GetString());
        Assert.Equal("800000000", eligible.GetProperty("openIrr").GetString());
        Assert.Equal("400000000", eligible.GetProperty("introducedIrr").GetString());
        Assert.Equal("250000000", eligible.GetProperty("activeIrr").GetString());
        Assert.Equal("150000000", eligible.GetProperty("freeIrr").GetString());

        // One rial above the free portion is rejected (400) after the existing approval gate.
        using (var over = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 150_000_001L } }, agreementEvidence = "GS-1" }), ++update))
            Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Empty(D08B1Pilot(host).Snapshot().NettingProposals);

        // Exactly the free portion (800M - 400M introduced - 250M active instruction = 150M) is accepted.
        Guid id;
        using (var created = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 150_000_000L } }, agreementEvidence = "GS-1" }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var view = await created.Content.ReadFromJsonAsync<JsonElement>();
            id = view.GetProperty("id").GetGuid();
            Assert.Equal("12", view.GetProperty("customer").GetString());
            Assert.Equal("proposed", view.GetProperty("status").GetString());
            Assert.Equal(1, view.GetProperty("version").GetInt64());
            Assert.Equal(D02AOperator.TelegramId, view.GetProperty("createdBy").GetInt64());
            var item = Assert.Single(view.GetProperty("items").EnumerateArray());
            Assert.Equal(obligation, item.GetProperty("obligationId").GetGuid());
            Assert.Equal(150_000_000L, item.GetProperty("freeIrr").GetInt64());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("counterObligationId").ValueKind);
            Assert.Equal("GS-1", view.GetProperty("agreementEvidence").GetString());
            Assert.Equal($"netting:{id:D}:apply", view.GetProperty("operationKey").GetString());
            var row = Assert.Single(view.GetProperty("obligations").EnumerateArray());
            Assert.Equal("800000000", row.GetProperty("openIrr").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("nettingRef").ValueKind);
        }
        var state = D08B1Pilot(host).Snapshot();
        Assert.Equal(800_000_000L, state.Obligations.Single(item => item.Id == obligation).OpenIrr);
        Assert.Equal(1, state.Obligations.Single(item => item.Id == obligation).Version);
        Assert.Single(state.NettingProposals);
        var readBack = await owner.GetFromJsonAsync<JsonElement>(D08B1ProposalPath(id));
        Assert.Equal("proposed", readBack.GetProperty("status").GetString());
        Assert.DoesNotContain(readBack.EnumerateObject().Select(item => item.Name),
            name => name is "document" or "documentType" or "upload" or "attachment");
    }

    // E2E-D08B1-2: a valid existing payment-slip reference of the same customer is sufficient agreement
    // evidence (Q-12, no separate document/upload field); missing, unknown and foreign-customer slips are
    // rejected (400) and create nothing.
    [StageFact]
    public async Task D08B1_2_ValidPaymentSlipReferenceIsSufficientAgreementEvidence()
    {
        using var database = new StageTests.StageSandbox();
        using var sandbox = D08B1Sandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox12 = await SeedReceipt(clock, 4101, 11, 600 * D05Million, "AB-4101");
        _ = await SeedReceipt(clock, 4102, 12, 300 * D05Million, "AB-4201", payerChat: Group21);
        Guid obligation = Guid.Empty;
        await D08B1Seed(database.Connection, clock, pilot =>
        {
            obligation = D08B1Obligation(pilot, "12", "CompanySale", 500_000_000L, "D08B1-2-500");
            return Task.CompletedTask;
        });
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = D02AClient(host, D02AOperatorToken);
        long update = 0;
        Assert.True(inbox12 > 0);
        var seedState = D08B1Pilot(host).Snapshot();
        Assert.Contains(seedState.Messages, row => row.Id == inbox12 && row.Customer == "12");

        foreach (var evidence in new[] { "", "   ", "ZZ-0000", "AB-4201" })
        {
            using var rejected = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
                Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 100_000_000L } }, agreementEvidence = evidence }), ++update);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        Assert.Empty(D08B1Pilot(host).Snapshot().NettingProposals);
        Assert.DoesNotContain(D08B1Pilot(host).Snapshot().Activity, item => item.Kind == "netting");

        using (var accepted = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 100_000_000L } }, agreementEvidence = "AB-4101" }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var view = await accepted.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("AB-4101", view.GetProperty("agreementEvidence").GetString());
            var names = view.EnumerateObject().Select(item => item.Name).ToArray();
            Assert.DoesNotContain(names, name => name is "document" or "documentType" or "documentFile" or "upload" or "attachment");
            Assert.DoesNotContain(view.GetProperty("items")[0].EnumerateObject().Select(item => item.Name),
                name => name is "document" or "documentType" or "documentFile" or "upload" or "attachment");
            var audit = Assert.Single(D08B1Pilot(host).Snapshot().Activity, item => item.Kind == "netting");
            Assert.Contains("action=proposed", audit.Outcome);
            Assert.Contains("evidence=slip:" + inbox12 + ":", audit.Outcome);
            Assert.Contains("reason=none", audit.Outcome);
        }
    }

    // E2E-D08B1-3: applying a netting proposal preserves the obligation rows (same id/source trade/
    // original amount/due/status) and records the applied proposal id as their netting reference; the
    // primary receivable and the counter payable obligation are each reduced by the netted free portion.
    [StageFact]
    public async Task D08B1_3_ObligationRowsPreservedWithNettingReference()
    {
        using var database = new StageTests.StageSandbox();
        using var sandbox = D08B1Sandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        _ = await SeedReceipt(clock, 4301, 13, 100 * D05Million, "AB-4301");
        Guid primary = Guid.Empty, counter = Guid.Empty, untouched = Guid.Empty;
        var originals = new Dictionary<Guid, Obligation>();
        await D08B1Seed(database.Connection, clock, pilot =>
        {
            primary = D08B1Obligation(pilot, "12", "CompanySale", 500_000_000L, "D08B1-3-500");
            counter = D08B1Obligation(pilot, "21", "CompanyPurchase", 300_000_000L, "D08B1-3-300");
            untouched = D08B1Obligation(pilot, "12", "CompanySale", 250_000_000L, "D08B1-3-250");
            foreach (var obligation in pilot.Snapshot().Obligations) originals[obligation.Id] = obligation;
            return Task.CompletedTask;
        });
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = D02AClient(host, D02AOperatorToken);
        using var approver = TradeClient(host, new string('b', 64));
        long update = 0;

        Guid id;
        using (var created = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = primary, freeIrr = 200_000_000L, counterObligationId = counter } }, agreementEvidence = "AB-4301" }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var view = await created.Content.ReadFromJsonAsync<JsonElement>();
            id = view.GetProperty("id").GetGuid();
            Assert.Equal("21", view.GetProperty("counterpart").GetString());
            Assert.Equal(2, view.GetProperty("obligations").GetArrayLength());
        }
        using (var approved = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(id),
            Body(new { action = "approve", expectedVersion = 1L }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            Assert.Equal("approved", (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }
        using (var applied = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(id),
            Body(new { expectedVersion = 2L }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
            var view = await applied.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("applied", view.GetProperty("status").GetString());
            Assert.Equal(3, view.GetProperty("version").GetInt64());
            foreach (var row in view.GetProperty("obligations").EnumerateArray())
            {
                var obligationId = row.GetProperty("obligationId").GetGuid();
                Assert.Equal($"{id:D}", row.GetProperty("nettingRef").GetString());
                Assert.Equal("200000000", row.GetProperty("nettedIrr").GetString());
                Assert.Equal(obligationId == primary ? "300000000" : "100000000", row.GetProperty("openIrr").GetString());
                Assert.Equal(2, row.GetProperty("version").GetInt64());
            }
        }

        var state = D08B1Pilot(host).Snapshot();
        foreach (var obligationId in new[] { primary, counter, untouched })
        {
            var current = state.Obligations.Single(item => item.Id == obligationId);
            var original = originals[obligationId];
            Assert.Equal(original.Id, current.Id);
            Assert.Equal(original.SourceTradeId, current.SourceTradeId);
            Assert.Equal(original.Customer, current.Customer);
            Assert.Equal(original.Side, current.Side);
            Assert.Equal(original.OriginalIrr, current.OriginalIrr);
            Assert.Equal(original.Due, current.Due);
            Assert.Equal(original.Status, current.Status);
            Assert.Equal(original.CreatedAt, current.CreatedAt);
        }
        Assert.Equal(300_000_000L, state.Obligations.Single(item => item.Id == primary).OpenIrr);
        Assert.Equal(100_000_000L, state.Obligations.Single(item => item.Id == counter).OpenIrr);
        Assert.Equal(250_000_000L, state.Obligations.Single(item => item.Id == untouched).OpenIrr);
        Assert.Equal(2, state.Obligations.Single(item => item.Id == primary).Version);
        Assert.Equal(2, state.Obligations.Single(item => item.Id == counter).Version);
        Assert.Equal(1, state.Obligations.Single(item => item.Id == untouched).Version);
        Assert.Empty(state.Orders);
        Assert.Empty(state.Entries);
        Assert.Empty(state.CreditorBalances);
        Assert.Empty(state.Postings);
        var netting = state.Activity.Where(item => item.Kind == "netting").ToArray();
        Assert.Equal(3, netting.Length);
        Assert.Contains(netting, item => item.Outcome.Contains("action=applied") && item.Outcome.Contains($"operationKey=netting:{id:D}:apply"));
        Assert.Contains(netting, item => item.Outcome.Contains("reason=none"));

        var obligations = await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        var listed = obligations.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == primary);
        Assert.Equal("300000000", listed.GetProperty("openIrr").GetString());
        Assert.Equal("500000000", listed.GetProperty("originalIrr").GetString());
    }

    // E2E-D08B1-4: an overpayment surplus (500M obligation, 550M receipt -> split ordinary 500M / extra
    // 50M -> pending D06B1 creditor balance) is never auto-netted against another obligation; the other
    // obligation keeps only its own free portion and any larger netting request is rejected.
    [StageFact]
    public async Task D08B1_4_OverpaymentNotAutoNettedStaysCreditorBalancePath()
    {
        using var database = new StageTests.StageSandbox();
        using var sandbox = D08B1Sandbox(mockPosting: true, splitApprovers: [Owner]);
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 4401, 14, 550 * D05Million, "AB-4401");
        using var fake = new FakeKimia(sandbox.DataPath, "D08B1", clock);
        var probe = new TradePostingProbe(fake);
        Guid o500 = Guid.Empty;
        await D08B1Seed(database.Connection, clock, pilot =>
        {
            o500 = D08B1Obligation(pilot, "12", "CompanySale", 500_000_000L, "D08B1-4-500");
            return Task.CompletedTask;
        });
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock,
            posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = D08B1Pilot(host);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("reviewed_pending_validation", review.Status);
        Assert.Equal("OverShare", Assert.Single(review.Match!.Reasons));
        Assert.Null(review.Match.PaymentId);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().NettingProposals);

        var propose = new SplitCommand("propose", Guid.NewGuid(), 0, "synthetic netting split proposal", review.SlipId,
            review.Version, "500000000", "50000000");
        using var proposeResponse = await owner.PostAsJsonAsync($"/api/review/queue/{inbox}/split", propose);
        Assert.True(proposeResponse.IsSuccessStatusCode, await proposeResponse.Content.ReadAsStringAsync());
        var proposed = (await proposeResponse.Content.ReadFromJsonAsync<SplitView>())!;
        Assert.Equal("split_proposed", proposed.Status);
        Assert.Equal("50000000", proposed.ExtraIrr);
        var claimId = proposed.PaymentId;
        var approve = new SplitCommand("approve", Guid.NewGuid(), proposed.Version, "synthetic approve", Evidence: "bank case");
        using var approveResponse = await owner.PostAsJsonAsync($"/api/payment-splits/{claimId}", approve);
        Assert.True(approveResponse.IsSuccessStatusCode, await approveResponse.Content.ReadAsStringAsync());
        var approved = (await approveResponse.Content.ReadFromJsonAsync<SplitView>())!;
        Assert.Equal("split_approved", approved.Status);
        Assert.Equal("50000000", approved.Surplus!.AmountIrr);
        var pendingBalance = Assert.Single(pilot.Snapshot().CreditorBalances);
        Assert.Equal("pending", pendingBalance.Status);
        Assert.Equal(50_000_000L, pendingBalance.AmountIrr);
        Assert.Equal(claimId, pendingBalance.PaymentId);
        Assert.Empty(pilot.Snapshot().NettingProposals);

        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPosting(claimId, default);
        var posted = pilot.Snapshot();
        var posting = Assert.Single(posted.Postings);
        Assert.Equal("verified", posting.State);
        Assert.Equal(500_000_000L, posting.AmountIrr);
        Assert.Equal(0L, posted.Obligations.Single(item => item.Id == o500).OpenIrr);
        Assert.Equal(2, posted.Obligations.Single(item => item.Id == o500).Version);
        Assert.Single(PostedPairs(fake));
        Assert.Empty(posted.NettingProposals);
        Assert.DoesNotContain(posted.Activity, item => item.Kind == "netting");
        Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
        Assert.Equal(50_000_000L, pilot.Snapshot().CreditorBalances[0].AmountIrr);

        // A second open obligation exists afterwards; the pending overpayment of the first payment is
        // never offered for netting against it — only this obligation's own free portion (300M) is.
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D08B1-4-300");
        Assert.Equal(300_000_000L, pilot.Snapshot().Obligations.Single(item => item.Id == o300).OpenIrr);
        Assert.Equal(1, pilot.Snapshot().Obligations.Single(item => item.Id == o300).Version);
        var listing = await owner.GetFromJsonAsync<JsonElement>("/api/netting-proposals?customer=12");
        Assert.Empty(listing.GetProperty("items").EnumerateArray());
        var row = Assert.Single(listing.GetProperty("eligible").EnumerateArray());
        Assert.Equal(o300, row.GetProperty("obligationId").GetGuid());
        Assert.Equal("300000000", row.GetProperty("freeIrr").GetString());
        Assert.Equal("0", row.GetProperty("introducedIrr").GetString());
        Assert.Equal("0", row.GetProperty("activeIrr").GetString());

        // Asking for the 300M free portion plus the 50M surplus is rejected (400); nothing is netted.
        using (var over = await owner.PostAsJsonAsync(D08B1CreatePath, new { customer = "12",
            items = new[] { new { obligationId = o300, freeIrr = 350_000_000L } }, agreementEvidence = "AB-4401" }))
            Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Empty(pilot.Snapshot().NettingProposals);
        // The existing matched-claim identifier is a valid payment-slip reference; netting stays manual.
        using (var manual = await owner.PostAsJsonAsync(D08B1CreatePath, new { customer = "12",
            items = new[] { new { obligationId = o300, freeIrr = 300_000_000L } }, agreementEvidence = "AB-4401" }))
        {
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
            var view = await manual.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("proposed", view.GetProperty("status").GetString());
            Assert.Contains("evidence=claim:", pilot.Snapshot().Activity.Single(item => item.Kind == "netting").Outcome);
        }
        var final = pilot.Snapshot();
        Assert.Equal("pending", Assert.Single(final.CreditorBalances).Status);
        Assert.Equal(50_000_000L, final.CreditorBalances[0].AmountIrr);
        Assert.Equal(300_000_000L, final.Obligations.Single(item => item.Id == o300).OpenIrr);
        Assert.Equal(1, final.Obligations.Single(item => item.Id == o300).Version);
        Assert.DoesNotContain(final.CreditorBalances, item => item.Status != "pending");
    }

    // E2E-D08B1-5: approval independence (creator cannot self-approve even when configured; non-approver
    // 403), unauthorized/anonymous 403/401, stale 409, and idempotent apply under netting:{id}:apply
    // across a real host restart on the same disposable PostgreSQL.
    [StageFact]
    public async Task D08B1_5_ApprovalIndependenceUnauthorizedAndIdempotentRestart()
    {
        using var database = new StageTests.StageSandbox();
        using var sandbox = D08B1Sandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        _ = await SeedReceipt(clock, 4501, 15, 100 * D05Million, "AB-5001");
        Guid obligation = Guid.Empty;
        await D08B1Seed(database.Connection, clock, pilot =>
        {
            obligation = D08B1Obligation(pilot, "12", "CompanySale", 100_000_000L, "D08B1-5-100");
            return Task.CompletedTask;
        });
        var telegram = new FakeTelegram();
        Guid id, rejectedId;
        using (var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock))
        {
        using var owner = Client(host);
        using var op = D02AClient(host, D02AOperatorToken);
        using var accountant = D02AClient(host, D02AAccountantToken);
        using var approver = TradeClient(host, new string('b', 64));
        using var manager = D02AClient(host, D02AManagerToken);
        using var manager2 = D02AClient(host, D02AManager2Token);
        using var support = D02AClient(host, D02ASupportToken);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        long update = 0;

        // Anonymous 401 and unauthorized roles 403 (no challenge, no state change).
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(D08B1CreatePath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(D08B1CreatePath, new { customer = "12" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(D08B1CreatePath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(D08B1CreatePath, new { customer = "12" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(D08B1CreatePath, new { customer = "12" })).StatusCode);
        using (var r = await manager.GetAsync(D08B1CreatePath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await accountant.GetAsync(D08B1CreatePath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(D08B1Pilot(host).Snapshot().NettingProposals);

        using (var created = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 60_000_000L } }, agreementEvidence = "AB-5001" }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var view = await created.Content.ReadFromJsonAsync<JsonElement>();
            id = view.GetProperty("id").GetGuid();
            Assert.Equal("proposed", view.GetProperty("status").GetString());
            Assert.Equal(1, view.GetProperty("version").GetInt64());
            Assert.Equal(D02AOperator.TelegramId, view.GetProperty("createdBy").GetInt64());
        }
        using (var r = await manager2.GetAsync(D08B1ProposalPath(id))) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await support.GetAsync(D08B1ProposalPath(id))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(D08B1ProposalPath(id))).StatusCode);

        // Creator (configured split approver 341) cannot approve its own proposal -> 403.
        var approveBody = Body(new { action = "approve", expectedVersion = 1L });
        using (var self = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApprovePath(id), approveBody, ++update))
            Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        // A non-approver (Owner 101) cannot decide -> 403.
        using (var outsider = await D08B1Sensitive(owner, telegram, owner, Owner, D08B1ApprovePath(id), approveBody, ++update))
            Assert.Equal(HttpStatusCode.Forbidden, outsider.StatusCode);
        // Unauthorized roles on approve/apply are rejected before any challenge.
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(D08B1ApprovePath(id), new { action = "approve", expectedVersion = 1L })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(D08B1ApprovePath(id), new { action = "approve", expectedVersion = 1L })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(D08B1ApplyPath(id), new { expectedVersion = 1L })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(D08B1ApplyPath(id), new { expectedVersion = 1L })).StatusCode);
        // Apply before approval is refused (409) with no financial effect.
        using (var early = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(id), Body(new { expectedVersion = 1L }), ++update))
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        // A writer-role actor that is not a configured split approver (Accountant 361) -> 403.
        using (var notApprover = await D08B1Sensitive(owner, telegram, accountant, D02AAccountant.TelegramId, D08B1ApprovePath(id), approveBody, ++update))
            Assert.Equal(HttpStatusCode.Forbidden, notApprover.StatusCode);
        // Configured split approver 102 with a stale version -> 409.
        using (var stale = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(id),
            Body(new { action = "approve", expectedVersion = 5L }), ++update))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var stillProposed = D08B1Pilot(host).Snapshot();
        Assert.Equal("proposed", stillProposed.NettingProposals.Single().Status);
        Assert.Equal(1, stillProposed.NettingProposals.Single().Version);
        Assert.Equal(100_000_000L, stillProposed.Obligations.Single(item => item.Id == obligation).OpenIrr);
        Assert.Equal(1, stillProposed.Obligations.Single(item => item.Id == obligation).Version);

        // Independent approver 102 (configured split approver, not the creator) approves -> approved v2.
        var approveDecision = Body(new { action = "approve", expectedVersion = 1L, reason = "تأیید مستقل آزمایشی" });
        using (var approved = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(id), approveDecision, ++update))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var view = await approved.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("approved", view.GetProperty("status").GetString());
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            Assert.Equal(TradeOperator.TelegramId, view.GetProperty("approvedBy").GetInt64());
            Assert.Equal(clock.Now, view.GetProperty("approvedAt").GetDateTimeOffset());
            Assert.Equal("تأیید مستقل آزمایشی", view.GetProperty("reason").GetString());
        }
        // Replaying the exact approval by the recorded approver is idempotent (same version, one audit).
        using (var replay = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(id), approveDecision, ++update))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var view = await replay.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("approved", view.GetProperty("status").GetString());
            Assert.Equal(2, view.GetProperty("version").GetInt64());
        }
        Assert.Equal(1, D08B1Pilot(host).Snapshot().Activity.Count(item => item.Kind == "netting" && item.Outcome.Contains("action=approved")));
        Assert.Equal(100_000_000L, D08B1Pilot(host).Snapshot().Obligations.Single(item => item.Id == obligation).OpenIrr);

        // Apply once -> applied v3; obligation open 40M (100M - 60M), version 2.
        using (var applied = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(id), Body(new { expectedVersion = 2L }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
            var view = await applied.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("applied", view.GetProperty("status").GetString());
            Assert.Equal(3, view.GetProperty("version").GetInt64());
            Assert.Equal(D02AOperator.TelegramId, view.GetProperty("appliedBy").GetInt64());
            Assert.Equal(clock.Now, view.GetProperty("appliedAt").GetDateTimeOffset());
        }
        // Applying again (same or previous version) is idempotent: same result, no second effect/audit.
        foreach (var expected in new[] { 2L, 3L })
        {
            using var again = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(id), Body(new { expectedVersion = expected }), ++update);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var view = await again.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("applied", view.GetProperty("status").GetString());
            Assert.Equal(3, view.GetProperty("version").GetInt64());
        }
        using (var staleApply = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(id), Body(new { expectedVersion = 1L }), ++update))
            Assert.Equal(HttpStatusCode.Conflict, staleApply.StatusCode);
        var state = D08B1Pilot(host).Snapshot();
        Assert.Equal(40_000_000L, state.Obligations.Single(item => item.Id == obligation).OpenIrr);
        Assert.Equal(2, state.Obligations.Single(item => item.Id == obligation).Version);
        var appliedAudit = Assert.Single(state.Activity, item => item.Kind == "netting" && item.Outcome.Contains("action=applied"));
        Assert.Contains($"operationKey=netting:{id:D}:apply", appliedAudit.Outcome);
        Assert.Equal(3, state.Activity.Count(item => item.Kind == "netting"));

        // A second proposal is rejected by the independent approver (reason required): proposed -> rejected;
        // a rejected proposal can never be applied and rejection replay is idempotent.
        using (var second = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1CreatePath,
            Body(new { customer = "12", items = new[] { new { obligationId = obligation, freeIrr = 10_000_000L } }, agreementEvidence = "AB-5001" }), ++update))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            rejectedId = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        using (var noReason = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(rejectedId),
            Body(new { action = "reject", expectedVersion = 1L }), ++update))
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var rejectDecision = Body(new { action = "reject", expectedVersion = 1L, reason = "رد آزمایشی" });
        using (var rejected = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(rejectedId), rejectDecision, ++update))
        {
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            var view = await rejected.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("rejected", view.GetProperty("status").GetString());
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            Assert.Equal("رد آزمایشی", view.GetProperty("reason").GetString());
        }
        using (var rejectReplay = await D08B1Sensitive(owner, telegram, approver, TradeOperator.TelegramId, D08B1ApprovePath(rejectedId), rejectDecision, ++update))
        {
            Assert.Equal(HttpStatusCode.OK, rejectReplay.StatusCode);
            Assert.Equal("rejected", (await rejectReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }
        using (var rejectedApply = await D08B1Sensitive(owner, telegram, op, D02AOperator.TelegramId, D08B1ApplyPath(rejectedId), Body(new { expectedVersion = 2L }), ++update))
            Assert.Equal(HttpStatusCode.Conflict, rejectedApply.StatusCode);
        var filtered = await owner.GetFromJsonAsync<JsonElement>("/api/netting-proposals?customer=12&status=rejected");
        var rejectedItem = Assert.Single(filtered.GetProperty("items").EnumerateArray());
        Assert.Equal(rejectedId, rejectedItem.GetProperty("id").GetGuid());
        Assert.Equal("10000000", rejectedItem.GetProperty("freeIrr").GetString());
        var appliedList = await owner.GetFromJsonAsync<JsonElement>("/api/netting-proposals?customer=12&status=applied");
        Assert.Equal(id, Assert.Single(appliedList.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(2, D08B1Pilot(host).Snapshot().Obligations.Single(item => item.Id == obligation).Version);
        Assert.Equal(40_000_000L, D08B1Pilot(host).Snapshot().Obligations.Single(item => item.Id == obligation).OpenIrr);
        }

        // Real host restart on the same disposable PostgreSQL: the applied proposal and preserved
        // obligation row survive; apply stays idempotent under the same operation key.
        var telegram2 = new FakeTelegram();
        using (var restarted = sandbox.Host(telegram2, new FakeModel(), approve: false, clock: clock))
        {
            using var owner2 = Client(restarted);
            using var op2 = D02AClient(restarted, D02AOperatorToken);
            var view = await owner2.GetFromJsonAsync<JsonElement>(D08B1ProposalPath(id));
            Assert.Equal("applied", view.GetProperty("status").GetString());
            Assert.Equal(3, view.GetProperty("version").GetInt64());
            Assert.Equal(TradeOperator.TelegramId, view.GetProperty("approvedBy").GetInt64());
            Assert.Equal(D02AOperator.TelegramId, view.GetProperty("appliedBy").GetInt64());
            var row = Assert.Single(view.GetProperty("obligations").EnumerateArray());
            Assert.Equal("40000000", row.GetProperty("openIrr").GetString());
            Assert.Equal("100000000", row.GetProperty("originalIrr").GetString());
            Assert.Equal("60000000", row.GetProperty("nettedIrr").GetString());
            Assert.Equal($"{id:D}", row.GetProperty("nettingRef").GetString());
            var obligations = await owner2.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
            var listed = obligations.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == obligation);
            Assert.Equal("40000000", listed.GetProperty("openIrr").GetString());
            Assert.Equal("100000000", listed.GetProperty("originalIrr").GetString());

            using (var again = await D08B1Sensitive(owner2, telegram2, op2, D02AOperator.TelegramId, D08B1ApplyPath(id), Body(new { expectedVersion = 3L }), 9001))
            {
                Assert.Equal(HttpStatusCode.OK, again.StatusCode);
                var replay = await again.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("applied", replay.GetProperty("status").GetString());
                Assert.Equal(3, replay.GetProperty("version").GetInt64());
            }
            var after = D08B1Pilot(restarted).Snapshot();
            Assert.Equal(40_000_000L, after.Obligations.Single(item => item.Id == obligation).OpenIrr);
            Assert.Equal(2, after.Obligations.Single(item => item.Id == obligation).Version);
            Assert.Equal(1, after.Activity.Count(item => item.Kind == "netting" && item.Outcome.Contains("action=applied")));
            Assert.Equal(3, after.NettingProposals.Single(item => item.Id == id).Version);
            Assert.Equal("rejected", after.NettingProposals.Single(item => item.Id == rejectedId).Status);
            Assert.Equal(2, after.NettingProposals.Count);
            Assert.Empty(after.CreditorBalances);
            Assert.Empty(after.Orders);
            Assert.Empty(after.Entries);
            var projection = new StoreDb(database.Connection).Checkpoints.AsNoTracking().Single().SecurityProjection!;
            Assert.Contains("\"nettingProposals\"", projection);
            var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal("nettingProposals", names[^1]);
        }
    }
}
