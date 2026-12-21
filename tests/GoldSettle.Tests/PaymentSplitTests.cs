using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    private const long SplitOrdinary = 5_000_000_000;
    private const long SplitGross = 5_500_000_000;
    private static PilotSettings SplitSettings(params long[] approvers) => LoadPolicySettings() with
    {
        PaymentMatching = MatchPolicy with { SplitsEnabled = true, SplitApprovers = approvers }
    };

    private static async Task SplitInstruction(Pilot pilot, TestClock clock)
    {
        AddAllocationRequest(pilot, clock, 920, SplitOrdinary);
        var plan = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
        await pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(plan), default);
        pilot.QueueInstruction(OwnerAccount, 1);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(711L), default));
    }

    private static async Task<ReviewItem> SplitReceipt(Pilot pilot, string time = "17:15:12", DateTimeOffset? sent = null)
    {
        var item = await MatchReceipt(pilot, 971, 711, 1, amount: SplitGross, time: time, sentAt: sent);
        return ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
    }

    private static SplitCommand SuggestSplit(ReviewItem review, string ordinary = "5000000000",
        string extra = "500000000", long version = 0) =>
        new("propose", Guid.NewGuid(), version, "synthetic proposal", review.SlipId, review.Version, ordinary, extra);

    private static SplitCommand DecideSplit(SplitView view, string action = "approve") =>
        new(action, Guid.NewGuid(), view.Version, "synthetic decision", Evidence: "bank case");

    [Fact]
    public async Task SplitOnlyApprovedOrdinarySupportsOneMockPairAndExactReplay()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        using var pilot = new Pilot(SplitSettings(Owner), clock, mock);
        await SplitInstruction(pilot, clock);
        var review = await SplitReceipt(pilot);
        Assert.Equal("5000000000", review.SplitRemainingIrr);
        var command = SuggestSplit(review);
        var proposed = pilot.ProposeSplit(OwnerAccount, review.MessageId, command);
        Assert.Equal(proposed, pilot.ProposeSplit(OwnerAccount, review.MessageId, command));
        Assert.Null(proposed.Ordinary);
        Assert.Null(proposed.Surplus);
        Assert.Null(pilot.CurrentPaymentClaim(proposed.PaymentId));
        Assert.Null(pilot.CurrentOrdinaryPayment(proposed.PaymentId));
        Assert.DoesNotContain(mock.GetChanges(0).Items, change => change.Pair is not null);
        var duplicate = await MatchReceipt(pilot, 972, 711, 1, app: true, instruction: "GS-1", amount: SplitGross);
        duplicate = ActMatch(pilot, ActMatch(pilot, duplicate, "claim"), "recheck");
        Assert.Equal(proposed.PaymentId, duplicate.Match?.PaymentId);
        Assert.Throws<ReviewConflict>(() => pilot.ProposeSplit(OwnerAccount, duplicate.MessageId, SuggestSplit(duplicate)));

        var approval = DecideSplit(proposed);
        var saved = pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, approval);
        Assert.Equal(saved, pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, approval));
        Assert.Equal("5000000000", saved.Ordinary!.AmountIrr);
        Assert.Equal("500000000", saved.Surplus!.AmountIrr);
        Assert.NotEqual(saved.Ordinary.Id, saved.Surplus.Id);
        Assert.Null(pilot.CurrentPaymentClaim(proposed.PaymentId));
        Assert.Null(pilot.CurrentOrdinaryPayment(saved.Surplus.Id));
        var input = Assert.IsType<OrdinaryPayment>(pilot.CurrentOrdinaryPayment(saved.PaymentId));
        Assert.Equal(saved.PaymentId.ToString("N"), input.OperationKey);
        Assert.Equal(SplitOrdinary, input.AmountIrr);
        var pair = mock.Submit(input.OperationKey, input.AmountIrr, "21", "12");
        Assert.Equal(KimiaOutcome.VerifiedPair, pair.Outcome);
        Assert.Equal(pair, mock.Submit(input.OperationKey, input.AmountIrr, "21", "12"));
        Assert.Equal(SplitOrdinary, Assert.Single(mock.GetChanges(0).Items, change => change.Pair is not null).Pair!.AmountIrr);
        Assert.Equal(SplitGross, Assert.Single(pilot.Snapshot().PaymentClaims).Identity.AmountIrr);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).Paid);
    }

    [Fact]
    public async Task SplitInvalidAndStaleAmountsLeaveStateUnchanged()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        using var pilot = new Pilot(SplitSettings(Owner), clock, mock);
        await SplitInstruction(pilot, clock);
        var review = await SplitReceipt(pilot);
        foreach (var command in new[]
        {
            SuggestSplit(review, "-1"), SuggestSplit(review, extra: "500000001"),
            SuggestSplit(review, "5000000001", "499999999"),
            SuggestSplit(review, long.MaxValue.ToString(), long.MaxValue.ToString())
        })
            Assert.Throws<PilotException>(() => pilot.ProposeSplit(OwnerAccount, review.MessageId, command));
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        var proposed = pilot.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review));
        var hundred = await MatchReceipt(pilot, 972, 711, 9, tracking: "AB-0042", amount: 1_000_000_000);
        Assert.Equal("matched", ActMatch(pilot, ActMatch(pilot, hundred, "claim"), "recheck").Status);
        Assert.Throws<ReviewConflict>(() => pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, DecideSplit(proposed)));
        Assert.Null(pilot.CurrentOrdinaryPayment(proposed.PaymentId));
        Assert.Single(pilot.Snapshot().PaymentClaims.Single(item => item.Id == proposed.PaymentId).Split!.Proposals);
        var revised = pilot.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review, "4000000000", "1500000000", 1));
        Assert.Equal(proposed.PaymentId, revised.PaymentId);
        pilot.ChangeSplit(OwnerAccount, revised.PaymentId, DecideSplit(revised));
        Assert.Equal(4_000_000_000, pilot.CurrentOrdinaryPayment(revised.PaymentId)?.AmountIrr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitTimingPrecedesApprovalAndBothPortionsAreFlagged(bool postClose)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        var op = ReceiveOperators()[0];
        using var pilot = new Pilot(SplitSettings(Owner, op.TelegramId) with { MockPostingEnabled = true }, clock, mock, mock);
        await SplitInstruction(pilot, clock);
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        if (postClose)
        {
            clock.Now = AtSettlement("18:03:00");
            pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "synthetic"));
        }
        var review = await SplitReceipt(pilot, postClose ? "18:04:00" : "18:00:00", AtSettlement("18:05:00"));
        var timing = Assert.Single(pilot.Snapshot().TimingCases, c => c.MessageId == review.MessageId);
        var command = postClose ? SuggestSplit(review, "0", "5500000000") : SuggestSplit(review);
        Assert.Throws<ReviewConflict>(() => pilot.ProposeSplit(OwnerAccount, review.MessageId, command));
        await pilot.ProcessPostingQueue(default);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Empty(RuntimeStore.PostingOutbox(pilot.Snapshot()));
        Assert.Empty(PostedPairs(mock));
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
        S25Evidence("before_timing_disposition", pilot, mock);
        pilot.ChangeTimingCase(OwnerAccount, timing.Id, new(timing.Version, "assign", "synthetic", Target: StoreUnits.Id(Owner)));
        pilot.ChangeTimingCase(PolicyManager, timing.Id, new(timing.Version + 1, "decide", "synthetic", Outcome: "credit"));
        Assert.Throws<ReviewConflict>(() => pilot.ProposeSplit(OwnerAccount, review.MessageId, command));
        pilot.ChangeTimingCase(PolicyManager, timing.Id, new(timing.Version + 2, "close", "synthetic",
            Proof: "synthetic proof", FinalReference: "000777"));
        Assert.Equal("OverShare", Assert.Single(pilot.ClaimTimingPayment(timing.Id)!.Reasons));
        if (postClose) Assert.Throws<PilotException>(() => pilot.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review)));
        var proposed = pilot.ProposeSplit(OwnerAccount, review.MessageId, command);
        Assert.Equal(timing.Id, proposed.TimingCaseId);
        Assert.True(pilot.ReadSplit(OwnerAccount, proposed.PaymentId).CanApprove);
        Assert.True(pilot.ReadSplit(op, proposed.PaymentId).CanApprove);
        var results = await Task.WhenAll(new[] {OwnerAccount, op}.Select(actor => Task.Run(() =>
        {
            try { return pilot.ChangeSplit(actor, proposed.PaymentId, DecideSplit(proposed)); }
            catch (ReviewConflict) { return null; }
        })));
        var approved = Assert.Single(results.OfType<SplitView>());
        if (postClose) Assert.Null(pilot.CurrentOrdinaryPayment(approved.PaymentId));
        else Assert.Equal(SplitOrdinary, pilot.CurrentOrdinaryPayment(approved.PaymentId)?.AmountIrr);
        var report = DecideSplit(approved, "report_non_payment");
        var flagged = pilot.ChangeSplit(op, approved.PaymentId, report);
        Assert.Equal(flagged, pilot.ChangeSplit(op, approved.PaymentId, report));
        Assert.Equal("non_payment_reported", flagged.Ordinary?.Status);
        Assert.Equal("non_payment_reported", flagged.Surplus?.Status);
        Assert.Equal(approved.Ordinary?.Id, flagged.Ordinary?.Id);
        Assert.Equal(approved.Surplus?.Id, flagged.Surplus?.Id);
        Assert.Equal("pending_credited", Assert.Single(pilot.Snapshot().PaymentClaims).BankStatus);
        await pilot.ProcessPostingQueue(default);
        Assert.Empty(PostedPairs(mock));
        Assert.Empty(RuntimeStore.PostingOutbox(pilot.Snapshot()));
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
        S25Evidence("after_timing_split_and_non_payment", pilot, mock);
        Assert.Null(pilot.CurrentOrdinaryPayment(approved.PaymentId));
        Assert.Empty(pilot.Snapshot().Entries);
    }

    [Fact]
    public async Task SplitExplicitPermissionAndChangedPolicyAreRequired()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        var op = ReceiveOperators()[0];
        using var pilot = new Pilot(SplitSettings(op.TelegramId), clock, mock);
        await SplitInstruction(pilot, clock);
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        var begins = clock.Now.AddMinutes(2);
        SetPolicy(pilot, Rule(clock, PolicyAction.StopPosting) with { EffectiveFrom = begins, ExpiresAt = begins.AddMinutes(5) });
        var review = await SplitReceipt(pilot);
        var proposed = pilot.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review));
        Assert.False(proposed.CanApprove);
        Assert.Throws<ScopeDenied>(() => pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, DecideSplit(proposed)));
        clock.Now = begins;
        Assert.Throws<ReviewConflict>(() => pilot.ChangeSplit(op, proposed.PaymentId, DecideSplit(proposed)));
        Assert.Null(pilot.CurrentOrdinaryPayment(proposed.PaymentId));
    }

    [Fact]
    public async Task S17SplitApprovalThroughTelegramProviderAppliesExactlyOnce()
    {
        var op = ReceiveOperators()[0];
        var sandbox = new Sandbox(additionalStaff: [PolicyManager, op], receiveApprovals: true, managerPolicy: PolicySettings,
            allocationEnabled: true, instructionDispatchEnabled: true, reviewPolicy: new(true, 600, new() { [Owner] = 8 }),
            paymentMatching: MatchPolicy with { SplitsEnabled = true, SplitApprovers = [op.TelegramId] },
            settlementDays: new(CaseDecisionsEnabled: true));
        using var cleanup = sandbox;
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        Guid paymentId;
        long version;
        using (var seed = new Pilot(SplitSettings(op.TelegramId), clock, mock))
        {
            await SplitInstruction(seed, clock);
            seed.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            var review = await SplitReceipt(seed);
            var proposed = seed.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review));
            paymentId = proposed.PaymentId;
            version = proposed.Version;
        }
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var client = Client(host);
        client.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        var path = $"/api/payment-splits/{paymentId}";
        // The split route no longer falls back to a generic panel challenge: the bound
        // expectedVersion is mandatory for both approve and report actions.
        using (var missing = await client.PostAsync(path, new StringContent("""{"action":"approve"}""", System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var body = JsonSerializer.Serialize(new { action = "approve", key = Guid.NewGuid(), expectedVersion = version, reason = "synthetic split approval" });
        var challenge = await CMApprovalStart(client, path, body);
        Assert.StartsWith("/approve ", challenge.Command);
        telegram.Enqueue(Update(1, op.TelegramId, 10001, challenge.Command, "private", op.TelegramId));
        await CMWaitOffset(owner, telegram, 1);
        // A changed body stays rejected; the exact approved body applies once.
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(client, path, body + " ", challenge.Id)).StatusCode);
        using (var applied = await CMApprovalRequest(client, path, body, challenge.Id))
        {
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
            Assert.Equal("split_approved", (await applied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(client, path, body, challenge.Id)).StatusCode);
        // Only an operator may report non-payment for the split; the owner is denied.
        var report = JsonSerializer.Serialize(new { action = "report_non_payment", key = Guid.NewGuid(), expectedVersion = version + 1, reason = "synthetic", evidence = "case-1" });
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(owner, path, report)).StatusCode);
    }

    [StageFact]
    public async Task SplitSchema10UpgradeAndJsonRecoveryKeepBothReferences()
    {
        using var sandbox = MatchSandbox();
        using var db = new StageTests.StageSandbox();
        sandbox.Activate(db.Connection);
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        mock.SetCashBalance("21", PolicyDay, SplitOrdinary);
        var settings = SplitSettings(Owner);
        using (var seed = new Pilot(settings, clock, mock)) await SplitInstruction(seed, clock);
        using (var copy = new StoreDb(db.Connection))
            copy.Database.ExecuteSqlRaw("""UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 10;""");
        SplitView approved;
        var recovery = Path.Combine(db.Root, "split-recovery");
        using (var upgraded = new Pilot(settings, clock, mock))
        {
            var review = await SplitReceipt(upgraded);
            var proposed = upgraded.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review));
            approved = upgraded.ChangeSplit(OwnerAccount, proposed.PaymentId, DecideSplit(proposed));
        }
        using (var restarted = new Pilot(settings, clock, mock))
        {
            Assert.Equal(approved, restarted.ReadSplit(OwnerAccount, approved.PaymentId));
            using var copy = new StoreDb(db.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, copy.Checkpoints.Single().SchemaVersion);
            Assert.Equal(2, copy.Inbox.Count());
            Assert.Equal(SplitOrdinary, Assert.Single(copy.Orders).AmountIrr);
            Assert.Equal(0, Assert.Single(copy.Orders).PaidIrr);
            Assert.Empty(copy.Entries);
            restarted.RollbackTo(recovery);
        }
        using var restored = new Pilot(settings with { StoreConnection = null, DataPath = recovery, PaymentMatching = MatchPolicy }, clock, mock);
        var frozen = restored.ReadSplit(OwnerAccount, approved.PaymentId);
        Assert.Equal("split_held", frozen.Status);
        Assert.Equal(approved.Ordinary?.Id, frozen.Ordinary?.Id);
        Assert.Equal(approved.Surplus?.Id, frozen.Surplus?.Id);
        Assert.Null(restored.CurrentOrdinaryPayment(approved.PaymentId));
    }
}
