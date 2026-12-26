using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D05A2 — multi-obligation posting, recheck and duplicate guards.
// L2 evidence: real application host/API + disposable PostgreSQL + FakeKimia posting adapter
// + TestClock + FakeTelegram. Synthetic receipts seeded before the host starts; obligations
// created through the trade API. Background workers are disabled so posting is driven
// deterministically on the host Pilot. Mock-only; no real Kimia/bank/customer traffic.
public sealed partial class BaselineTests
{
    private static Sandbox ObligationPostingSandbox(bool splits = false) => new(
        additionalStaff: [PolicyManager, TradeOperator, TradeAccountant],
        receiveApprovals: true, managerPolicy: PolicySettings,
        allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }),
        paymentMatching: splits ? MatchPolicy with { SplitsEnabled = true, SplitApprovers = [Owner] } : MatchPolicy,
        settlementDays: new(CaseDecisionsEnabled: true),
        mockPostingEnabled: true);

    private static FakeKimia PostingJournal(Sandbox sandbox, TestClock clock) => new(sandbox.DataPath, "D05A2", clock);

    private static async Task<PostingView> QueuePosting(HttpClient owner, int inbox)
    {
        var item = (await Queue(owner)).Single(row => row.MessageId == inbox);
        return Assert.Single(item.Postings!);
    }

    // E2E-D05A2-1: 300/500/200M obligations with a 1,000M receipt -> three pending shares; one
    // Kimia pair for the whole receipt keyed by the claim id; all shares applied exactly once;
    // obligations reduced once with version bumps; no second pair/submission on retry or restart.
    [StageFact]
    public async Task D05A2_ThreeSharePostingOnePairAppliesOnce()
    {
        using var sandbox = ObligationPostingSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8101, 41, 1000 * D05Million, "AB-4101");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D05A2-1-300");
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A2-1-500");
        var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A2-1-200");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        Assert.Equal(new[] { o500, o300, o200 }, review.Match!.ObligationShares!.Select(x => x.ObligationId).ToArray());
        var claimId = Assert.IsType<Guid>(review.Match.PaymentId);
        var queued = await QueuePosting(owner, inbox);
        Assert.Equal(claimId, queued.PaymentId);
        Assert.Equal("ready", queued.State);
        Assert.Equal("1000000000", queued.AmountIrr);
        Assert.Empty(probe.SnapshotCalls());

        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPosting(claimId, default);
        var state = pilot.Snapshot();
        var posting = Assert.Single(state.Postings);
        Assert.Equal(claimId.ToString("N"), posting.Key);
        Assert.Equal("verified", posting.State);
        Assert.Equal(1000 * D05Million, posting.AmountIrr);
        Assert.Equal("12", posting.Payer);
        Assert.Equal("company", posting.Receiver);
        Assert.False(string.IsNullOrWhiteSpace(posting.RefA));
        Assert.False(string.IsNullOrWhiteSpace(posting.RefB));
        Assert.NotEqual(posting.RefA, posting.RefB);
        var pair = Assert.Single(PostedPairs(fake));
        Assert.Equal(claimId.ToString("N"), pair.OperationKey);
        Assert.Equal(1000 * D05Million, pair.AmountIrr);
        Assert.Equal("12", pair.Payer);
        Assert.Equal("company", pair.Receiver);
        Assert.Equal(posting.RefA, pair.RefA);
        Assert.Equal(posting.RefB, pair.RefB);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(0, probe.Completions);
        var calls = probe.SnapshotCalls();
        Assert.Equal("lookup:" + claimId.ToString("N"), calls[0]);
        Assert.Contains("submit:" + claimId.ToString("N"), calls);
        Assert.Contains("ref:" + pair.RefA, calls);
        Assert.Contains("ref:" + pair.RefB, calls);

        Assert.Equal("verified", Assert.Single(state.PaymentClaims).FinancialState);
        Assert.Equal(3, state.PaymentShares.Count);
        Assert.All(state.PaymentShares, share => Assert.Equal(claimId, share.PaymentClaimId));
        Assert.All(state.PaymentShares, share => Assert.Equal("applied", share.Status));
        Assert.Equal(new[] { o500, o300, o200 },
            state.PaymentShares.OrderBy(x => x.Sequence).Select(x => x.ObligationId).ToArray());
        Assert.Equal(new long[] { 500, 300, 200 },
            state.PaymentShares.OrderBy(x => x.Sequence).Select(x => x.AmountIrr / D05Million).ToArray());
        Assert.All(state.Obligations, obligation => Assert.Equal(0, obligation.OpenIrr));
        Assert.All(state.Obligations, obligation => Assert.Equal(2, obligation.Version));
        Assert.Equal(300 * D05Million, state.Obligations.Single(o => o.Id == o300).OriginalIrr);
        Assert.Contains(state.Activity, a => a.Kind == "payment_posting" &&
            a.Outcome.Contains($"id={claimId:D}") && a.Outcome.Contains("action=obligation_post") &&
            a.Outcome.Contains("status=verified"));
        Assert.Empty(state.Orders);
        Assert.Empty(state.Allocations);
        Assert.Empty(state.Entries);

        var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payment-shares/{claimId}");
        Assert.Equal("applied", view.GetProperty("status").GetString());
        Assert.Equal("verified", view.GetProperty("posting").GetProperty("state").GetString());
        Assert.Equal(pair.RefA, view.GetProperty("posting").GetProperty("refA").GetString());
        Assert.Equal(3, view.GetProperty("shares").GetArrayLength());
        Assert.All(view.GetProperty("shares").EnumerateArray(),
            share => Assert.Equal("applied", share.GetProperty("status").GetString()));
        var done = await QueuePosting(owner, inbox);
        Assert.Equal("verified", done.State);
        Assert.Equal(pair.RefA, done.RefA);
        Assert.Equal("booked",
            (await Queue(owner)).Single(row => row.MessageId == inbox).Booking);

        // Idempotent retry: no second pair, no second submission, no second application.
        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPostingQueue(default);
        Assert.Equal(1, probe.Submissions);
        Assert.Single(PostedPairs(fake));
        Assert.All(pilot.Snapshot().Obligations, obligation => Assert.Equal(0, obligation.OpenIrr));
        Assert.All(pilot.Snapshot().Obligations, obligation => Assert.Equal(2, obligation.Version));
        Assert.All(pilot.Snapshot().PaymentShares, share => Assert.Equal("applied", share.Status));
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(18, db.Checkpoints.Single().SchemaVersion);
            Assert.Empty(db.Orders);
            Assert.Empty(db.Outbox);
        }
    }

    // E2E-D05A2-2 — over-total split.
    [StageFact]
    public async Task D05A2_OverTotalSplitPostsOrdinaryOnly()
    {
        using var sandbox = ObligationPostingSandbox(splits: true);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8102, 42, 600 * D05Million, "AB-4202");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A2-2-500");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("reviewed_pending_validation", review.Status);
        Assert.Equal("OverShare", Assert.Single(review.Match!.Reasons));
        Assert.Null(review.Match.PaymentId);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().PaymentShares);

        var propose = new SplitCommand("propose", Guid.NewGuid(), 0, "synthetic split proposal", review.SlipId,
            review.Version, "500000000", "100000000");
        using var proposeResponse = await owner.PostAsJsonAsync($"/api/review/queue/{inbox}/split", propose);
        Assert.True(proposeResponse.IsSuccessStatusCode, await proposeResponse.Content.ReadAsStringAsync());
        var proposed = (await proposeResponse.Content.ReadFromJsonAsync<SplitView>())!;
        Assert.Equal("split_proposed", proposed.Status);
        Assert.Equal("500000000", proposed.OrdinaryIrr);
        Assert.Equal("100000000", proposed.ExtraIrr);
        var claimId = proposed.PaymentId;
        var claim = Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Equal(claimId, claim.Id);
        Assert.Equal("12", claim.ObligationCustomer);
        var pending = Assert.Single(pilot.Snapshot().PaymentShares);
        Assert.Equal(o500, pending.ObligationId);
        Assert.Equal(500 * D05Million, pending.AmountIrr);
        Assert.Equal("pending", pending.Status);
        var approve = new SplitCommand("approve", Guid.NewGuid(), proposed.Version, "synthetic approve",
            Evidence: "bank case");
        using var approveResponse = await owner.PostAsJsonAsync($"/api/payment-splits/{claimId}", approve);
        Assert.True(approveResponse.IsSuccessStatusCode, await approveResponse.Content.ReadAsStringAsync());
        var approved = (await approveResponse.Content.ReadFromJsonAsync<SplitView>())!;
        Assert.Equal("split_approved", approved.Status);
        Assert.Equal("split_approved", approved.Ordinary!.Status);
        Assert.Equal("split_approved", approved.Surplus!.Status);
        Assert.False(approved.CanReport);
        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPosting(claimId, default);
        var state = pilot.Snapshot();
        var posting = Assert.Single(state.Postings);
        Assert.Equal("verified", posting.State);
        Assert.Equal(500 * D05Million, posting.AmountIrr);
        Assert.Equal(approved.Ordinary.Id, posting.PortionId);
        var pair = Assert.Single(PostedPairs(fake));
        Assert.Equal(claimId.ToString("N"), pair.OperationKey);
        Assert.Equal(500 * D05Million, pair.AmountIrr);
        Assert.Equal("12", pair.Payer);
        Assert.Equal("company", pair.Receiver);
        Assert.Equal("12", posting.Payer);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(2, state.Obligations.Single(o => o.Id == o500).Version);
        Assert.Equal("applied", Assert.Single(state.PaymentShares).Status);
        var view = await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}");
        Assert.Equal("split_approved", view!.Status);
        Assert.Equal("verified", view.Ordinary!.Status);
        Assert.Equal("split_approved", view.Surplus!.Status);
        Assert.False(view.CanReport);
        Assert.Empty(state.Orders);
        Assert.Empty(state.Allocations);
    }

    // E2E-D05A2-3a — stale obligation: two receipts match before either posts; after the first
    // posting reduces an obligation's open amount, the second receipt's plan no longer matches ->
    // fail closed (ready/obligation_changed), no second Kimia pair, shares stay pending.
    [StageFact]
    public async Task D05A2_ChangedObligationFailsClosed()
    {
        using var sandbox = ObligationPostingSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inboxA = await SeedReceipt(clock, 8103, 43, 600 * D05Million, "AB-4303");
        var inboxB = await SeedReceipt(clock, 8104, 44, 150 * D05Million, "AB-4304");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A2-3-500");
        var o200 = await CreateObligationViaApi(op, accountant, "200000000", "D05A2-3-200");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var reviewA = await ReviewReceiptViaApi(owner, inboxA);
        Assert.Equal("matched", reviewA.Status);
        var claimA = Assert.IsType<Guid>(reviewA.Match!.PaymentId);
        Assert.Equal(new long[] { 500, 100 },
            reviewA.Match.ObligationShares!.Select(s => s.ShareIrr / D05Million).ToArray());
        var reviewB = await ReviewReceiptViaApi(owner, inboxB);
        Assert.Equal("matched", reviewB.Status);
        var claimB = Assert.IsType<Guid>(reviewB.Match!.PaymentId);
        var shareB = Assert.Single(reviewB.Match.ObligationShares!);
        Assert.Equal(o200, shareB.ObligationId);
        Assert.Equal(150 * D05Million, shareB.ShareIrr);

        await pilot.ProcessPosting(claimA, default);
        await pilot.ProcessPosting(claimA, default);
        Assert.Equal("verified", Assert.Single(pilot.Snapshot().Postings).State);
        Assert.Equal(100 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o200).OpenIrr);
        Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);

        await pilot.ProcessPosting(claimB, default);
        await pilot.ProcessPosting(claimB, default);
        var state = pilot.Snapshot();
        var blocked = Assert.Single(state.Postings, p => p.PaymentId == claimB);
        Assert.Equal("ready", blocked.State);
        Assert.Equal("obligation_changed", blocked.Reason);
        Assert.Null(blocked.RefA);
        Assert.Equal(claimA.ToString("N"), Assert.Single(PostedPairs(fake)).OperationKey);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(0, probe.Completions);
        Assert.Equal(100 * D05Million, state.Obligations.Single(o => o.Id == o200).OpenIrr);
        Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(2, state.Obligations.Single(o => o.Id == o200).Version);
        Assert.Equal("pending", Assert.Single(state.PaymentShares, s => s.PaymentClaimId == claimB).Status);
        Assert.Equal("verified", state.PaymentClaims.Single(c => c.Id == claimA).FinancialState);
        Assert.Equal("unposted", state.PaymentClaims.Single(c => c.Id == claimB).FinancialState);
        var view = await QueuePosting(owner, inboxB);
        Assert.Equal("ready", view.State);
        Assert.Equal("obligation_changed", view.Reason);
        Assert.Null(view.RefA);
    }

    // E2E-D05A2-3b — stop-posting policy holds before any Kimia write (posting_stopped) and resumes
    // after expiry; an edited receipt invalidates the claim and pending shares and never submits.
    [StageFact]
    public async Task D05A2_StopPolicyAndEvidenceEditFailClosed()
    {
        using var sandbox = ObligationPostingSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var stopInbox = await SeedReceipt(clock, 8105, 45, 500 * D05Million, "AB-4505");
        var editInbox = await SeedReceipt(clock, 8106, 46, 500 * D05Million, "AB-4606");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o1000 = await CreateObligationViaApi(op, accountant, "1000000000", "D05A2-3-1000");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var stopReview = await ReviewReceiptViaApi(owner, stopInbox);
        Assert.Equal("matched", stopReview.Status);
        var stopClaim = Assert.IsType<Guid>(stopReview.Match!.PaymentId);
        var stop = Rule(clock, PolicyAction.StopPosting) with { ExpiresAt = clock.Now.AddSeconds(1) };
        SetPolicy(pilot, stop);
        await pilot.ProcessPosting(stopClaim, default);
        var stopped = Assert.Single(pilot.Snapshot().Postings, p => p.PaymentId == stopClaim);
        Assert.Equal("ready", stopped.State);
        Assert.Equal("posting_stopped", stopped.Reason);
        Assert.Empty(PostedPairs(fake));
        Assert.Equal(0, probe.Submissions);
        Assert.Equal(1000 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o1000).OpenIrr);
        Assert.Equal("pending", Assert.Single(pilot.Snapshot().PaymentShares, s => s.PaymentClaimId == stopClaim).Status);
        clock.Now = stop.ExpiresAt!.Value.AddSeconds(1);
        await pilot.ProcessPosting(stopClaim, default);
        await pilot.ProcessPosting(stopClaim, default);
        Assert.Equal("verified", Assert.Single(pilot.Snapshot().Postings, p => p.PaymentId == stopClaim).State);
        Assert.Equal(500 * D05Million, Assert.Single(PostedPairs(fake)).AmountIrr);
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o1000).OpenIrr);

        var editReview = await ReviewReceiptViaApi(owner, editInbox);
        Assert.Equal("matched", editReview.Status);
        var editClaim = Assert.IsType<Guid>(editReview.Match!.PaymentId);
        Assert.Equal("pending", Assert.Single(pilot.Snapshot().PaymentShares, s => s.PaymentClaimId == editClaim).Status);
        Assert.True(pilot.MarkEdited(Group12, 8106, CustomerSender, evidence: "synthetic"));
        Assert.Equal("invalidated",
            Assert.Single(pilot.Snapshot().PaymentShares, s => s.PaymentClaimId == editClaim).Status);
        await pilot.ProcessPosting(editClaim, default);
        await pilot.ProcessPosting(editClaim, default);
        Assert.DoesNotContain(pilot.Snapshot().Postings, p => p.PaymentId == editClaim);
        Assert.Equal(1, probe.Submissions);
        Assert.Single(PostedPairs(fake));
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o1000).OpenIrr);
        Assert.Equal(2, pilot.Snapshot().Obligations.Single(o => o.Id == o1000).Version);
    }

    // E2E-D05A2-3c — partial acknowledgement: after a first-reference timeout the recovery lookup
    // records RefA (partial), completes the pair once, and applies the accepted amount once.
    [StageFact]
    public async Task D05A2_PartialRecoveryAppliesAcceptedAmountOnce()
    {
        using var sandbox = ObligationPostingSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8107, 47, 500 * D05Million, "AB-4707");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A2-3-500P");
        clock.Now = Tehran(2026, 1, 15, 17, 55);

        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        var claimId = Assert.IsType<Guid>(review.Match!.PaymentId);
        fake.InjectTimeout(FakeKimiaTimeout.AfterFirstReference);

        await pilot.ProcessPosting(claimId, default);
        var first = Assert.Single(pilot.Snapshot().Postings);
        Assert.Equal("unknown", first.State);
        Assert.Equal("acknowledgement_unresolved", first.Reason);
        Assert.Null(first.RefA);
        Assert.All(pilot.Snapshot().PaymentShares, share => Assert.Equal("pending", share.Status));
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);

        await pilot.ProcessPosting(claimId, default);
        var second = Assert.Single(pilot.Snapshot().Postings);
        Assert.Equal("partial", second.State);
        Assert.False(string.IsNullOrWhiteSpace(second.RefA));
        Assert.Null(second.RefB);
        Assert.Equal(second.RefA, fake.Lookup(claimId.ToString("N")).Pair?.RefA);
        Assert.All(pilot.Snapshot().PaymentShares, share => Assert.Equal("pending", share.Status));
        Assert.Equal(500 * D05Million, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(1, probe.Completions);

        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPosting(claimId, default);
        var state = pilot.Snapshot();
        var posting = Assert.Single(state.Postings);
        Assert.Equal("verified", posting.State);
        Assert.Equal(second.RefA, posting.RefA);
        var pair = Assert.Single(PostedPairs(fake));
        Assert.Equal(posting.RefA, pair.RefA);
        Assert.Equal(posting.RefB, pair.RefB);
        Assert.Equal(500 * D05Million, pair.AmountIrr);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(1, probe.Completions);
        Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(2, state.Obligations.Single(o => o.Id == o500).Version);
        Assert.Equal("applied", Assert.Single(state.PaymentShares).Status);
    }

    // E2E-D05A2-4 — duplicate upload and concurrent posting consume once: the duplicate receipt is
    // held duplicate_payment on the same claim, eight concurrent posting passes produce one Kimia
    // pair and one share application, and a restart on the same PostgreSQL keeps the result.
    [StageFact]
    public async Task D05A2_DuplicateAndConcurrentPostingConsumeOnce()
    {
        using var sandbox = ObligationPostingSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8206, 56, 500 * D05Million, "AB-5606");
        var duplicateInbox = await SeedReceipt(clock, 8207, 56, 500 * D05Million, "AB-5606");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        Guid claimId;
        Guid o500;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            o500 = await CreateObligationViaApi(op, accountant, "500000000", "D05A2-4-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);

            var first = await ReviewReceiptViaApi(owner, inbox);
            Assert.Equal("matched", first.Status);
            claimId = Assert.IsType<Guid>(first.Match!.PaymentId);
            var duplicate = await ReviewReceiptViaApi(owner, duplicateInbox);
            Assert.Equal("duplicate_payment", duplicate.Status);
            Assert.Equal("duplicate_payment", Assert.Single(duplicate.Match!.Reasons));
            Assert.Equal(claimId, duplicate.Match.PaymentId);
            Assert.Equal(inbox, duplicate.Match.Comparison!.MessageId);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Single(pilot.Snapshot().PaymentShares);

            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => pilot.ProcessPosting(claimId, default))));
            var state = pilot.Snapshot();
            Assert.Equal("verified", Assert.Single(state.Postings).State);
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(claimId.ToString("N"), Assert.Single(PostedPairs(fake)).OperationKey);
            Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal(2, state.Obligations.Single(o => o.Id == o500).Version);
            Assert.Equal("applied", Assert.Single(state.PaymentShares).Status);
        }

        // Real host restart on the same PostgreSQL: posting and applied shares survive; retry is inert.
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            await pilot.ProcessPosting(claimId, default);
            await pilot.ProcessPostingQueue(default);
            var state = pilot.Snapshot();
            var posting = Assert.Single(state.Postings);
            Assert.Equal("verified", posting.State);
            Assert.Equal(claimId, posting.PaymentId);
            Assert.Equal(1, probe.Submissions);
            Assert.Single(PostedPairs(fake));
            Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal(2, state.Obligations.Single(o => o.Id == o500).Version);
            Assert.Equal("applied", Assert.Single(state.PaymentShares).Status);
            var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payment-shares/{claimId}");
            Assert.Equal("applied", view.GetProperty("status").GetString());
            Assert.Equal("verified", view.GetProperty("posting").GetProperty("state").GetString());
            var retry = await Change(owner, (await Queue(owner)).Single(item => item.MessageId == inbox), "recheck");
            Assert.Equal("matched", retry.Status);
            Assert.Equal(claimId, retry.Match!.PaymentId);
            var duplicate = await Change(owner, (await Queue(owner)).Single(item => item.MessageId == duplicateInbox), "recheck");
            Assert.Equal("duplicate_payment", duplicate.Status);
            Assert.Equal("duplicate_payment", Assert.Single(duplicate.Match!.Reasons));
            Assert.Equal(claimId, duplicate.Match.PaymentId);
            Assert.Equal(inbox, duplicate.Match.Comparison!.MessageId);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Single(pilot.Snapshot().PaymentShares);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
        }
    }
}
