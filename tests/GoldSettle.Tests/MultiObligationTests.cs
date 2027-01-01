using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D05A1 — multi-obligation share model and Q-22 closest-amount matching.
// L2 evidence: real application host/API + disposable PostgreSQL + synthetic receipts (fixture
// reader, seeded through a standalone Pilot before the host so the background worker cannot race
// the fixture) and synthetic obligations created through the trade API. No real Kimia/bank/customer
// messages, no posting or financial side effect (one Kimia pair and balance application are D05A2).
public sealed partial class BaselineTests
{
    private const long D05Million = 1_000_000L;

    private static Sandbox ObligationSandbox(bool instructionTools = false) => new(
        additionalStaff: instructionTools
            ? [PolicyManager, TradeOperator, TradeAccountant]
            : [TradeOperator, TradeAccountant],
        receiveApprovals: instructionTools, managerPolicy: instructionTools ? PolicySettings : null,
        allocationEnabled: instructionTools, instructionDispatchEnabled: instructionTools,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }), paymentMatching: MatchPolicy,
        settlementDays: instructionTools ? new(CaseDecisionsEnabled: true) : null);

    private static async Task<Guid> CreateObligationViaApi(HttpClient op, HttpClient accountant, string amountIrr,
        string ganjinehTradeId, string customer = "12")
    {
        var obligated = await TradeObligated(op, accountant, amount: amountIrr, unit: "irr", moznea: "1000000",
            ganjinehTradeId: ganjinehTradeId, customer: customer);
        Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
        return obligated.GetProperty("obligation").GetProperty("id").GetGuid();
    }

    // Seed one synthetic receipt in a standalone Pilot on the same store, then return the stable
    // inbox id used by the review-queue API.
    private static async Task<int> SeedReceipt(TestClock clock, long telegramMessageId, int seed, long amountIrr,
        string tracking, long payerChat = Group12, string? instruction = null, long reply = 0, string time = "17:15:12")
    {
        var settings = LoadPolicySettings();
        using var pilot = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock));
        var item = await MatchReceipt(pilot, telegramMessageId, reply, seed, amount: amountIrr, tracking: tracking,
            payerChat: payerChat, instruction: instruction, time: time);
        return item.MessageId;
    }

    // Claim + recheck through the real review-queue HTTP API (no /api interception).
    private static async Task<ReviewItem> ReviewReceiptViaApi(HttpClient owner, int inboxId)
    {
        var queued = (await Queue(owner)).Single(item => item.MessageId == inboxId);
        return await Change(owner, await Change(owner, queued, "claim"), "recheck");
    }

    // E2E-D05A1-1: 300M/500M/200M obligations + 600M receipt -> 500M share then 100M share on the
    // 200M obligation (exact order/amounts), shares sum to gross, persisted pending with no balance
    // change and no posting/Kimia/order/split side effect.
    [StageFact]
    public async Task D05A1_ClosestAmountSharesFor600MReceipt()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7101, 11, 600 * D05Million, "AB-1001");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D05A1-1-300");
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-1-500");
        var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A1-1-200");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        Assert.Empty(review.Match!.Reasons);
        Assert.Null(review.Match.AllocationId);
        var plan = review.Match.ObligationShares!;
        Assert.Equal(2, plan.Length);
        Assert.Equal(o500, plan[0].ObligationId);
        Assert.Equal(1, plan[0].Sequence);
        Assert.Equal(500 * D05Million, plan[0].OpenIrr);
        Assert.Equal(500 * D05Million, plan[0].ShareIrr);
        Assert.Equal(100 * D05Million, plan[0].RemainingAfterIrr);
        Assert.Equal("pending", plan[0].Status);
        Assert.Equal(o200, plan[1].ObligationId);
        Assert.Equal(2, plan[1].Sequence);
        Assert.Equal(200 * D05Million, plan[1].OpenIrr);
        Assert.Equal(100 * D05Million, plan[1].ShareIrr);
        Assert.Equal(0, plan[1].RemainingAfterIrr);
        Assert.DoesNotContain(plan, share => share.ObligationId == o300);
        Assert.Equal(600 * D05Million, plan.Sum(share => share.ShareIrr));

        Assert.True(review.SharesSumMatchesGross);
        Assert.Equal("600000000", review.SharesTotalIrr);
        Assert.Equal(2, review.Shares!.Length);
        Assert.Equal(o500, review.Shares[0].ObligationId);
        Assert.Equal("500000000", review.Shares[0].ShareIrr);
        Assert.Equal(1, review.Shares[0].Order);
        Assert.Equal("pending", review.Shares[0].Status);
        Assert.Equal(o200, review.Shares[1].ObligationId);
        Assert.Equal("100000000", review.Shares[1].ShareIrr);
        Assert.Equal(2, review.Shares[1].Order);
        var claimId = Assert.IsType<Guid>(review.Match.PaymentId);
        var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payment-shares/{claimId}");
        Assert.Equal("600000000", view.GetProperty("grossIrr").GetString());
        Assert.Equal("600000000", view.GetProperty("sharesTotalIrr").GetString());
        Assert.True(view.GetProperty("sharesSumMatchesGross").GetBoolean());
        Assert.Equal(2, view.GetProperty("shares").GetArrayLength());

        var state = pilot.Snapshot();
        var claim = Assert.Single(state.PaymentClaims);
        Assert.Equal(claimId, claim.Id);
        Assert.Equal(0, claim.OrderId);
        Assert.Equal(Guid.Empty, claim.PlanId);
        Assert.Equal("12", claim.ObligationCustomer);
        Assert.Equal("unposted", claim.FinancialState);
        Assert.Equal(2, state.PaymentShares.Count);
        Assert.All(state.PaymentShares, share => Assert.Equal(claimId, share.PaymentClaimId));
        Assert.All(state.Obligations, obligation => Assert.Equal(obligation.OriginalIrr, obligation.OpenIrr));
        Assert.Equal(300 * D05Million, state.Obligations.Single(o => o.Id == o300).OpenIrr);
        Assert.Equal(500 * D05Million, state.Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(200 * D05Million, state.Obligations.Single(o => o.Id == o200).OpenIrr);
        Assert.Empty(state.Entries);
        Assert.Empty(state.Postings);
        Assert.Empty(state.Orders);
        Assert.Empty(state.Allocations);
        Assert.All(state.PaymentClaims, c => Assert.Null(c.Split));
        using var db = new StoreDb(database.Connection);
        Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
        Assert.Empty(db.Entries);
        Assert.Empty(db.Outbox);
    }

    // E2E-D05A1-2: 300M/500M/200M obligations + 1,000M receipt -> 500M, 300M, 200M shares that
    // sum exactly to the gross; three persisted shares, no over-application.
    [StageFact]
    public async Task D05A1_FullAmountReceiptAllocatesAllThreeObligations()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7102, 12, 1000 * D05Million, "AB-1002");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D05A1-2-300");
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-2-500");
        var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A1-2-200");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        Assert.Empty(review.Match!.Reasons);
        var plan = review.Match.ObligationShares!;
        Assert.Equal(3, plan.Length);
        Assert.Equal(new[] { o500, o300, o200 }, plan.Select(share => share.ObligationId).ToArray());
        Assert.Equal(new long[] { 500, 300, 200 }, plan.Select(share => share.ShareIrr / D05Million).ToArray());
        Assert.Equal(new long[] { 500, 200, 0 }, plan.Select(share => share.RemainingAfterIrr / D05Million).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, plan.Select(share => share.Sequence).ToArray());
        Assert.Equal(1000 * D05Million, plan.Sum(share => share.ShareIrr));
        Assert.True(review.SharesSumMatchesGross);
        Assert.Equal(3, review.Shares!.Length);
        Assert.Equal(3, pilot.Snapshot().PaymentShares.Count);
        Assert.All(pilot.Snapshot().PaymentShares, share => Assert.Equal("pending", share.Status));
        Assert.All(pilot.Snapshot().Obligations, obligation => Assert.Equal(obligation.OriginalIrr, obligation.OpenIrr));
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    // E2E-D05A1-3: equal amount distance |open - receipt| prefers the older obligation
    // (earlier creation timestamp, then obligation ID ascending). Two equal 100M obligations and a
    // 100M receipt -> the earlier-created obligation receives the single 100M share.
    [StageFact]
    public async Task D05A1_EqualDistanceTieSelectsOlderObligation()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7103, 13, 100 * D05Million, "AB-1003");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var older = await CreateObligationViaApi(op, accountant, "100000000", "D05A1-3-OLD");
        clock.Now = Tehran(2026, 1, 15, 9, 5);
        var newer = await CreateObligationViaApi(op, accountant, "100000000", "D05A1-3-NEW");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        var plan = review.Match!.ObligationShares!;
        var share = Assert.Single(plan);
        Assert.Equal(older, share.ObligationId);
        Assert.NotEqual(newer, share.ObligationId);
        Assert.Equal(1, share.Sequence);
        Assert.Equal(100 * D05Million, share.OpenIrr);
        Assert.Equal(100 * D05Million, share.ShareIrr);
        Assert.Equal(0, share.RemainingAfterIrr);
        Assert.Equal("100000000", review.SharesTotalIrr);
        Assert.True(review.SharesSumMatchesGross);
        Assert.All(pilot.Snapshot().Obligations, obligation => Assert.Equal(obligation.OriginalIrr, obligation.OpenIrr));
    }

    // E2E-D05A1-4: a receipt never matches another customer's obligations (cross-customer is
    // rejected/held). Group 12 receipt with only customer-21 obligations -> allocation_required and
    // no claim; with both customers having obligations, each group's receipt only touches its own.
    [StageFact]
    public async Task D05A1_CrossCustomerObligationsNeverMatch()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var heldInbox = await SeedReceipt(clock, 7104, 14, 500 * D05Million, "AB-1004");
        var ownInbox = await SeedReceipt(clock, 7105, 15, 200 * D05Million, "AB-1005", time: "17:16:00");
        var payerInbox = await SeedReceipt(clock, 7106, 16, 100 * D05Million, "AB-1006", payerChat: Group21);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o21 = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-4-21", customer: "21");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        // Only customer 21 owes; the customer-12 receipt must not touch it.
        var held = await ReviewReceiptViaApi(owner, heldInbox);
        Assert.Equal("reviewed_pending_validation", held.Status);
        Assert.Equal("allocation_required", Assert.Single(held.Match!.Reasons));
        Assert.Null(held.Match.ObligationShares);
        Assert.Null(held.Shares);
        Assert.Null(held.Match.PaymentId);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().PaymentShares);

        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o12 = await CreateObligationViaApi(op, accountant, "300000000", "D05A1-4-12", customer: "12");
        clock.Now = Tehran(2026, 1, 15, 17, 55);
        var own = await ReviewReceiptViaApi(owner, ownInbox);
        Assert.Equal("matched", own.Status);
        var ownShare = Assert.Single(own.Match!.ObligationShares!);
        Assert.Equal(o12, ownShare.ObligationId);
        Assert.NotEqual(o21, ownShare.ObligationId);
        Assert.Equal(200 * D05Million, ownShare.ShareIrr);
        Assert.Equal(1, pilot.Snapshot().PaymentShares.Count);

        var payer = await ReviewReceiptViaApi(owner, payerInbox);
        Assert.Equal("matched", payer.Status);
        var payerShare = Assert.Single(payer.Match!.ObligationShares!);
        Assert.Equal(o21, payerShare.ObligationId);
        Assert.Equal(100 * D05Million, payerShare.ShareIrr);
        Assert.Equal("21", Assert.Single(pilot.Snapshot().PaymentClaims, c => c.Id == payer.Match.PaymentId).ObligationCustomer);
        Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
        Assert.Equal(2, pilot.Snapshot().PaymentShares.Count);
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o21).OpenIrr);
        Assert.Equal(300 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o12).OpenIrr);
    }

    // E2E-D05A1-5: single obligation matching works unchanged (one share = full obligation), and a
    // receipt carrying an explicit instruction reference stays on the existing order path (held
    // allocation_required, never silently re-routed to obligations). Existing S17/S17A/S18 order
    // matching regressions run in the full suite.
    [StageFact]
    public async Task D05A1_SingleObligationAndOrderReferencePathUnchanged()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var singleInbox = await SeedReceipt(clock, 7110, 20, 500 * D05Million, "AB-1010");
        var referencedInbox = await SeedReceipt(clock, 7111, 21, 100 * D05Million, "AB-1011",
            instruction: "GS-999", time: "17:16:00");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var obligation = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-5-500");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var single = await ReviewReceiptViaApi(owner, singleInbox);
        Assert.Equal("matched", single.Status);
        var share = Assert.Single(single.Match!.ObligationShares!);
        Assert.Equal(obligation, share.ObligationId);
        Assert.Equal(1, share.Sequence);
        Assert.Equal(500 * D05Million, share.OpenIrr);
        Assert.Equal(500 * D05Million, share.ShareIrr);
        Assert.Equal(0, share.RemainingAfterIrr);
        Assert.Equal("matched", single.Status);
        Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Single(pilot.Snapshot().PaymentShares);

        var referenced = await ReviewReceiptViaApi(owner, referencedInbox);
        Assert.Equal("reviewed_pending_validation", referenced.Status);
        Assert.Equal("allocation_required", Assert.Single(referenced.Match!.Reasons));
        Assert.Null(referenced.Match.ObligationShares);
        Assert.Null(referenced.Shares);
        Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Single(pilot.Snapshot().PaymentShares);
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == obligation).OpenIrr);
    }

    // E2E-D05A1-6: retry/recheck and duplicate upload never create a second claim or duplicate
    // shares (no double consume); claim, shares and obligations survive a real host restart and
    // remain idempotent.
    [StageFact]
    public async Task D05A1_DuplicateAndRetryNoDoubleConsume()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7206, 26, 600 * D05Million, "AB-2006");
        var duplicateInbox = await SeedReceipt(clock, 7207, 26, 600 * D05Million, "AB-2006");
        Guid claimId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D05A1-6-300");
            var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-6-500");
            var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A1-6-200");
            clock.Now = Tehran(2026, 1, 15, 17, 55);

            var first = await ReviewReceiptViaApi(owner, inbox);
            Assert.Equal("matched", first.Status);
            claimId = Assert.IsType<Guid>(first.Match!.PaymentId);
            Assert.Equal(2, pilot.Snapshot().PaymentShares.Count);

            // Retry of the same evidence: same claim id, no new claim/share.
            var retry = await Change(owner, (await Queue(owner)).Single(item => item.MessageId == inbox), "recheck");
            Assert.Equal("matched", retry.Status);
            Assert.Empty(retry.Match!.Reasons);
            Assert.Equal(claimId, retry.Match.PaymentId);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal(2, pilot.Snapshot().PaymentShares.Count);

            // Duplicate upload of the same receipt: held as duplicate_payment, no second claim.
            var duplicate = await ReviewReceiptViaApi(owner, duplicateInbox);
            Assert.Equal("duplicate_payment", duplicate.Status);
            Assert.Equal("duplicate_payment", Assert.Single(duplicate.Match!.Reasons));
            Assert.Equal(claimId, duplicate.Match.PaymentId);
            Assert.Equal(inbox, duplicate.Match.Comparison!.MessageId);
            Assert.Equal("duplicate_payment", duplicate.Match.Comparison.Reason);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal(2, pilot.Snapshot().PaymentShares.Count);
            Assert.Equal(300 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o300).OpenIrr);
            Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal(200 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o200).OpenIrr);
            Assert.Empty(pilot.Snapshot().Entries);
            Assert.Empty(pilot.Snapshot().Postings);
        }

        // Real host restart on the same PostgreSQL: claim/shares survive, retry stays idempotent.
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(host))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            var claim = Assert.Single(state.PaymentClaims);
            Assert.Equal(claimId, claim.Id);
            Assert.Equal("12", claim.ObligationCustomer);
            Assert.Equal(2, state.PaymentShares.Count);
            Assert.All(state.PaymentShares, share => Assert.Equal(claimId, share.PaymentClaimId));
            Assert.Equal(600 * D05Million, state.PaymentShares.Sum(share => share.AmountIrr));
            Assert.Equal(claimId, pilot.CurrentPaymentClaim(claimId)?.Id);
            var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payment-shares/{claimId}");
            Assert.True(view.GetProperty("sharesSumMatchesGross").GetBoolean());
            Assert.Equal(2, view.GetProperty("shares").GetArrayLength());

            var retry = await Change(owner, (await Queue(owner)).Single(item => item.MessageId == inbox), "recheck");
            Assert.Equal("matched", retry.Status);
            Assert.Equal(claimId, retry.Match!.PaymentId);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal(2, pilot.Snapshot().PaymentShares.Count);
        }
    }

    // E2E-D05A1-7: a genuinely ambiguous receipt identity (multiple similar instructions replying
    // to the same message) is held for human review, never auto-matched to obligations.
    [StageFact]
    public async Task D05A1_AmbiguousReceiptIdentityHeldForHumanReview()
    {
        using var sandbox = ObligationSandbox(instructionTools: true);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        int inbox;
        var settings = LoadPolicySettings();
        using (var seed = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock)))
        {
            await MatchInstruction(seed, clock, 920, 711);
            await MatchInstruction(seed, clock, 921, 711);
            var receipt = await MatchReceipt(seed, 7108, 711, 18, amount: 100 * D05Million, tracking: "AB-1008",
                payerChat: Group21);
            inbox = receipt.MessageId;
        }
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var obligation = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-7-500", customer: "21");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("reviewed_pending_validation", review.Status);
        Assert.Equal("ambiguous_allocation", Assert.Single(review.Match!.Reasons));
        Assert.Null(review.Match.ObligationShares);
        Assert.Null(review.Shares);
        Assert.Null(review.Match.PaymentId);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().PaymentShares);
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == obligation).OpenIrr);
    }

    // Q-22 over-total boundary: 500M obligation + 600M receipt -> 500M share plan + 100M remainder
    // held on the over-share review path (never auto-netted, no over-applied share, no claim).
    [StageFact]
    public async Task D05A1_OverTotalReceiptHoldsRemainderWithoutAutoNet()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7301, 31, 600 * D05Million, "AB-3001");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var obligation = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-OT-500");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("reviewed_pending_validation", review.Status);
        Assert.Equal("OverShare", Assert.Single(review.Match!.Reasons));
        Assert.Equal("600000000", review.Match.GrossIrr);
        Assert.Equal("500000000", review.Match.RemainingIrr);
        var share = Assert.Single(review.Match.ObligationShares!);
        Assert.Equal(obligation, share.ObligationId);
        Assert.Equal(500 * D05Million, share.ShareIrr);
        Assert.Equal(100 * D05Million, share.RemainingAfterIrr);
        Assert.Null(review.Match.PaymentId);
        Assert.Null(review.Shares);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().PaymentShares);
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == obligation).OpenIrr);
    }

    // Q-22 formula boundary: 300M/500M/200M + 100M -> the closest open amount is 200M
    // (|200-100| = 100 < |300-100| = 200), so the single 100M share goes to the 200M obligation.
    // (The task-breakdown boundary line mis-computed |200-100| as 200; the approved Q-22 formula and
    // the consolidated plan §3.6 are explicit: minimize |OpenIrr - remaining receipt|.)
    [StageFact]
    public async Task D05A1_ClosestFormulaSelectsNearestOpenAmount()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7302, 32, 100 * D05Million, "AB-3002");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D05A1-CF-300");
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-CF-500");
        var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A1-CF-200");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        var share = Assert.Single(review.Match!.ObligationShares!);
        Assert.Equal(o200, share.ObligationId);
        Assert.DoesNotContain(new[] { o300, o500 }, id => share.ObligationId == id);
        Assert.Equal(100 * D05Million, share.ShareIrr);
        Assert.Equal(200 * D05Million, share.OpenIrr);
        Assert.Equal(0, share.RemainingAfterIrr);
        Assert.Equal("100000000", review.SharesTotalIrr);
        Assert.True(review.SharesSumMatchesGross);
    }

    // Schema 17 -> 18 upgrade: a v17 PostgreSQL projection without paymentShares upgrades forward
    // with empty PaymentShares (existing obligations preserved), the projection keeps the trailing
    // append-only list, and the upgraded state then creates a claim with persisted shares.
    [StageFact]
    public async Task D05A1_Schema17UpgradeLoadsEmptySharesAndThenPersistsShares()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7303, 33, 500 * D05Million, "AB-3003");
        Guid obligationId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            obligationId = await CreateObligationViaApi(op, accountant, "500000000", "D05A1-UP-500");
            using var db = new StoreDb(database.Connection);
            Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 17,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'paymentShares')::text;
                """);
            db.ChangeTracker.Clear();
            Assert.Equal(17, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
        }
        clock.Now = Tehran(2026, 1, 15, 17, 55);
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(host))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            var loaded = pilot.Snapshot();
            Assert.Empty(loaded.PaymentShares);
            Assert.Equal(obligationId, Assert.Single(loaded.Obligations).Id);
            Assert.Empty(loaded.PaymentClaims);
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
                var projection = db.Checkpoints.Single().SecurityProjection!;
                AssertProjectionAppendOnly(projection);
                var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
                Assert.Equal(new[] { "staffDirectory", "archivedGroups", "observedChats", "queueWarningSettings", "queueWarnings", "creditCeilings", "creditReconciliations", "allocationCriteriaSettings", "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^14..]);
            }
            var review = await ReviewReceiptViaApi(owner, inbox);
            Assert.Equal("matched", review.Status);
            var share = Assert.Single(pilot.Snapshot().PaymentShares);
            Assert.Equal(obligationId, share.ObligationId);
            Assert.Equal("pending", share.Status);
        }
    }
}
