using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    [Fact]
    public async Task S17FixOnTimeReceiptAfterClosureMustRemainEligible()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        clock.Now = AtSettlement("17:55:30");
        var item = await MatchReceipt(pilot, 971, 711, 1, time: "17:55:00", sentAt: AtSettlement("17:55:10"));
        clock.Now = AtSettlement("18:02:00");
        var closure = pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
        clock.Now = AtSettlement("18:03:00");
        item = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == item.MessageId);
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal("OrdinaryEligible", item.TimingEvidence?.Reason);
        Assert.Equal("matched", item.Status);
        Assert.Empty(item.Match!.Reasons);
        Assert.Empty(pilot.Snapshot().TimingCases);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Equal(JsonSerializer.Serialize(closure), JsonSerializer.Serialize(Assert.Single(pilot.Snapshot().DayClosures)));
        Assert.Empty(pilot.Snapshot().ExtraLedger);
    }

    [Theory]
    [InlineData("17:55:00", "18:01:00", "LateSubmission")]
    [InlineData("18:00:00", "18:00:00", "BoundaryPending")]
    [InlineData("18:03:00", "18:03:10", "PostCloseExtra")]
    [InlineData("unknown", "17:55:10", "UnknownTime")]
    public async Task S17FixDelayedMatchRetainsTimingHolds(string bank, string sent, string reason)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        clock.Now = AtSettlement("18:02:00");
        pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
        clock.Now = AtSettlement("18:04:00");
        var item = await MatchReceipt(pilot, 971, 711, 1, time: bank, sentAt: AtSettlement(sent));
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal(reason, item.TimingEvidence?.Reason);
        Assert.NotEqual("matched", item.Status);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Single(pilot.Snapshot().DayClosures);
    }

    [Fact]
    public async Task S17FixDelayedMatchRestartClosureReplayDuplicateCapacityAndStop()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        DayClosure closed;
        int notices;
        using (var seed = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(seed, clock, 920, 711);
            clock.Now = AtSettlement("17:55:30");
            await MatchReceipt(seed, 971, 711, 1, amount: 1200, time: "17:55:00", sentAt: AtSettlement("17:55:10"));
            clock.Now = AtSettlement("18:02:00");
            closed = seed.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
            notices = seed.Snapshot().DayNotices.Count;
        }
        using var pilot = new Pilot(settings, clock, mock);
        clock.Now = AtSettlement("18:03:00");
        Assert.Equal(JsonSerializer.Serialize(closed), JsonSerializer.Serialize(pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Repeated closure"))));
        Assert.Equal(notices, pilot.Snapshot().DayNotices.Count);
        var first = Assert.Single(pilot.Queue(OwnerAccount, AllReviews));
        first = ActMatch(pilot, first, "claim");
        SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
        first = ActMatch(pilot, first, "recheck");
        Assert.Contains("matching_disabled", first.Match!.Reasons);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyResume));
        first = ActMatch(pilot, first, "recheck");
        Assert.Equal("matched", first.Status);
        var duplicate = await MatchReceipt(pilot, 972, 711, 1, amount: 1200, time: "17:55:00", sentAt: AtSettlement("17:55:10"));
        duplicate = ActMatch(pilot, ActMatch(pilot, duplicate, "claim"), "recheck");
        Assert.Equal("duplicate_payment", duplicate.Status);
        Assert.Equal(first.Match!.PaymentId, duplicate.Match!.PaymentId);
        var excess = await MatchReceipt(pilot, 973, 711, 3, amount: 100, tracking: "AB-0009");
        excess = ActMatch(pilot, ActMatch(pilot, excess, "claim"), "recheck");
        Assert.Contains("OverShare", excess.Match!.Reasons);
        Assert.Equal("31", excess.Match.RemainingIrr);
        Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Single(pilot.Snapshot().DayClosures);
        Assert.Equal(closed.ClosedAt, pilot.Snapshot().DayClosures[0].ClosedAt);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Empty(pilot.Snapshot().ExtraLedger);
        Assert.DoesNotContain(mock.GetChanges(0).Items, c => c.Pair is not null);
        pilot.QueueInstruction(OwnerAccount, 1); // Idempotent for the already confirmed instruction.
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new Exception("Unexpected delivery"), default));
        Assert.Single(pilot.Snapshot().Orders);
        Assert.Single(pilot.Snapshot().Allocations);
    }

    [Fact]
    public async Task S17FixInvalidatedClaimMustNotConsumeCapacityForever()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var id = Assert.IsType<Guid>(first.Match!.PaymentId);
        Assert.NotNull(pilot.CurrentPaymentClaim(id));
        first = ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
        Assert.Null(pilot.CurrentPaymentClaim(id));
        var second = await MatchReceipt(pilot, 972, 711, 2, amount: 100, tracking: "AB-0010", time: "17:17:00");
        second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
        Assert.Equal("matched", second.Status);
        Assert.Empty(second.Match!.Reasons);
        Assert.Empty(pilot.Snapshot().Entries);
    }
    [Theory]
    [InlineData("tracking", "AB-0008", "tracking")]
    [InlineData("amount", "900", null)]
    public async Task S17FixCorrectionRevalidatesOncePreservingOriginalEvidence(string field, string value, string? label)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1000);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var original = Assert.Single(pilot.Snapshot().PaymentClaims);
        var originalReading = JsonSerializer.Serialize(pilot.Snapshot().Messages[^1].ReceiptReadings);
        first = ActMatch(pilot, first, "save_field", field, value, label);
        var invalidated = Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(invalidated with { Invalidation = null }));
        Assert.Equal(original.OperationKey, invalidated.OperationKey);
        Assert.True(invalidated.Invalidation!.CapacityReleased);
        Assert.Equal("save_field:" + field, invalidated.Invalidation.Reason);
        Assert.Equal(StoreUnits.Id(Owner), invalidated.Invalidation.Actor);
        Assert.Equal(clock.Now, invalidated.Invalidation.At);
        Assert.Equal(first.Version, invalidated.Invalidation.ReviewVersion);
        var evidenceVersion = first.Version;
        first = ActMatch(pilot, first, "save_field", field, value, label);
        Assert.Equal(evidenceVersion, pilot.Snapshot().PaymentClaims[0].Invalidation!.ReviewVersion);
        first = ActMatch(pilot, first, "recheck");
        Assert.Equal("matched", first.Status);
        var id = Assert.IsType<Guid>(first.Match!.PaymentId);
        Assert.NotEqual(original.Id, id);
        Assert.NotNull(pilot.CurrentPaymentClaim(id));
        first = ActMatch(pilot, first, "recheck");
        Assert.Equal(id, first.Match!.PaymentId);
        Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
        Assert.Null(pilot.CurrentPaymentClaim(original.Id));
        Assert.Equal(originalReading, JsonSerializer.Serialize(pilot.Snapshot().Messages[^1].ReceiptReadings));
        Assert.Equal(2, first.History.Count(h => h.Action == "save_field"));
        AssertMatchInvariants(pilot, mock);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S17FixTemporaryRestrictionsNeverReleaseCapacity(bool emergency)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var id = first.Match!.PaymentId!.Value;
        var until = clock.Now.AddSeconds(3);
        SetPolicy(pilot, emergency ? Emergency(clock, PolicyAction.EmergencyStop) :
            Rule(clock, PolicyAction.StopAllocation) with { ExpiresAt = until });
        Assert.Null(pilot.CurrentPaymentClaim(id));
        Assert.Null(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation);
        var second = await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
        Assert.NotEqual("matched", second.Status);
        if (emergency) SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyResume));
        else clock.Now = until.AddSeconds(1);
        second = ActMatch(pilot, second, "recheck");
        Assert.Equal("OverShare", Assert.Single(second.Match!.Reasons));
        Assert.Equal("0", second.Match.RemainingIrr);
        Assert.Null(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation);
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixDisabledConfigurationAndPermissionsNeverReleaseCapacity()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            id = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck").Match!.PaymentId!.Value;
        }
        using (var held = new Pilot(settings with { PaymentMatching = new() }, clock, mock))
        {
            Assert.Null(held.CurrentPaymentClaim(id));
            Assert.Null(Assert.Single(held.Snapshot().PaymentClaims).Invalidation);
        }
        Assert.Throws<PilotException>(() => new Pilot(settings with {
            Staff = settings.Staff.Where(s => s.TelegramId != Owner).ToArray() }, clock, mock));
        using var restored = new Pilot(settings, clock, mock);
        Assert.Null(Assert.Single(restored.Snapshot().PaymentClaims).Invalidation);
        var second = await MatchReceipt(restored, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(restored, ActMatch(restored, second, "claim"), "recheck");
        Assert.Equal("0", second.Match!.RemainingIrr);
        Assert.Contains("OverShare", second.Match.Reasons);
        AssertMatchInvariants(restored, mock);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("submitted")]
    [InlineData("partially_posted")]
    [InlineData("verified")]
    [InlineData("future_unrecognized_state")]
    public async Task S17FixFinancialStatesAndLegacyClaimsKeepCapacity(string financialState)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            id = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck").Match!.PaymentId!.Value;
        }
        MutateMatchStore(sandbox, state => state.PaymentClaims[0] = state.PaymentClaims[0] with { FinancialState = financialState });
        using var restarted = new Pilot(settings, clock, mock);
        var item = Assert.Single(restarted.Queue(OwnerAccount, AllReviews));
        item = ActMatch(restarted, item, "save_field", "tracking", "AB-0008", "tracking");
        Assert.Null(restarted.CurrentPaymentClaim(id));
        Assert.False(Assert.Single(restarted.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        item = ActMatch(restarted, item, "recheck");
        Assert.Contains("claim_evidence_changed", item.Match!.Reasons);
        var second = await MatchReceipt(restarted, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
        Assert.Contains("OverShare", second.Match!.Reasons);
        Assert.Equal("0", second.Match.RemainingIrr);
        Assert.Single(restarted.Snapshot().PaymentClaims);
        AssertMatchInvariants(restarted, mock);
    }

    [Theory]
    [InlineData("not_found", true)]
    [InlineData("conflict", false)]
    [InlineData("timeout", false)]
    [InlineData("verified", false)]
    public async Task S17FixExternalUncertaintyCannotReleaseCapacity(string outcome, bool release)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var guarded = new ClaimLookupFixture(mock, outcome);
        using var pilot = new Pilot(LoadPolicySettings(), clock, guarded);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var claim = Assert.Single(pilot.Snapshot().PaymentClaims);
        ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
        Assert.Equal(release, Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        Assert.Equal(claim.OperationKey, Assert.Single(guarded.Lookups));
        Assert.DoesNotContain(mock.GetChanges(0).Items, c => c.Pair is not null);
        var second = await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
        Assert.Equal(release ? "matched" : "reviewed_pending_validation", second.Status);
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixVerifiedAmountsAreProtectedAndNeverSubtractedTwice()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 500);
            id = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck").Match!.PaymentId!.Value;
        }
        MutateMatchStore(sandbox, state => {
            var allocation = state.Allocations[0];
            var share = allocation.Shares[0];
            state.Allocations[0] = allocation with { Shares = [share with {
                RemainingIrr = 731, Verified = [new(id.ToString("N"), 500)] }] };
        });
        using var restarted = new Pilot(settings, clock, mock);
        var firstItem = Assert.Single(restarted.Queue(OwnerAccount, AllReviews));
        ActMatch(restarted, firstItem, "save_field", "tracking", "AB-0008", "tracking");
        Assert.False(restarted.Snapshot().PaymentClaims[0].Invalidation!.CapacityReleased);
        var second = await MatchReceipt(restarted, 972, 711, 2, amount: 731, tracking: "AB-0010");
        second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
        Assert.Equal("matched", second.Status);
        var excess = await MatchReceipt(restarted, 973, 711, 3, amount: 1, tracking: "AB-0011");
        excess = ActMatch(restarted, ActMatch(restarted, excess, "claim"), "recheck");
        Assert.Equal("0", excess.Match!.RemainingIrr);
        Assert.Contains("OverShare", excess.Match.Reasons);
        Assert.Equal(500, Assert.Single(restarted.Snapshot().Allocations[0].Shares[0].Verified!).AmountIrr);
        AssertMatchInvariants(restarted, mock);
    }

    private static void MutateMatchStore(Sandbox sandbox, Action<PilotState> mutation)
    {
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), AllocationJson)!;
        mutation(state);
        File.WriteAllText(path, JsonSerializer.Serialize(state, AllocationJson));
    }

    private static void AssertMatchInvariants(Pilot pilot, FakeKimia mock)
    {
        var state = pilot.Snapshot();
        Assert.Empty(state.Entries);
        Assert.DoesNotContain(mock.GetChanges(0).Items, c => c.Pair is not null);
        Assert.Equal(state.DayClosures.Select(d => d.Key).Distinct().Count(), state.DayClosures.Count);
        Assert.Equal(state.DayNotices.Select(d => d.Key).Distinct().Count(), state.DayNotices.Count);
        Assert.All(state.PaymentClaims.Where(c => c.Invalidation is null)
            .GroupBy(c => (c.Evidence.MessageId, c.Evidence.SlipId)), group => Assert.Single(group));
        foreach (var allocation in state.Allocations)
        foreach (var share in allocation.Shares)
        {
            var verified = (share.Verified ?? []).Sum(p => p.AmountIrr);
            var pending = state.PaymentClaims.Where(c => c.OrderId == share.OrderId &&
                c.Invalidation?.CapacityReleased != true && !(share.Verified?.Any(v => v.OperationKey == c.OperationKey) ?? false))
                .Sum(c => c.Identity.AmountIrr);
            // RemainingIrr is the payer's residual balance after this hold,
            // not the instruction amount. Both bounds constrain matching.
            Assert.InRange(share.RemainingIrr, 0, long.MaxValue);
            Assert.True(checked(Math.Min(share.AmountIrr - verified - share.ReleasedIrr, share.RemainingIrr) - pending) >= 0);
            Assert.InRange(checked(pending + verified), 0, share.AmountIrr);
        }
    }

    private sealed class ClaimLookupFixture(FakeKimia inner, string outcome) : IKimiaBalances, IKimiaLookup
    {
        internal List<string> Lookups { get; } = [];
        public KimiaSnapshot? GetSnapshot(string customer, KimiaDue due) => inner.GetSnapshot(customer, due);
        public KimiaResult LookupReference(string reference) => throw new InvalidOperationException("Unused");
        public KimiaResult Lookup(string key)
        {
            Lookups.Add(key);
            return outcome switch {
                "not_found" => new(KimiaOutcome.NotFound),
                "conflict" => new(KimiaOutcome.Conflict),
                "verified" => new(KimiaOutcome.VerifiedPair, new(key, 1231, "21", "12", "synthetic-A", "synthetic-B", 1)),
                _ => throw new TimeoutException("Synthetic uncertain lookup")
            };
        }
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task S17FixPartialPaymentsCorrectionRestartAndGenuineOverpayment(bool afterClosure, bool restart)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid originalId;
        int messageId;
        DayClosure? closure = null;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 800);
            var second = await MatchReceipt(pilot, 972, 711, 2, amount: 300, tracking: "AB-0009");
            if (afterClosure)
            {
                clock.Now = AtSettlement("18:02:00");
                closure = pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
                clock.Now = AtSettlement("18:03:00");
            }
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
            Assert.Equal("matched", first.Status);
            Assert.Equal("matched", second.Status);
            originalId = first.Match!.PaymentId!.Value;
            messageId = first.MessageId;
            first = ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
            Assert.True(pilot.Snapshot().PaymentClaims[0].Invalidation!.CapacityReleased);
            AssertMatchInvariants(pilot, mock);
            if (!restart) Finish(pilot, first);
        }
        if (restart)
        {
            using var pilot = new Pilot(settings, clock, mock);
            var first = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == messageId);
            Assert.Null(pilot.CurrentPaymentClaim(originalId));
            Finish(pilot, first);
        }
        void Finish(Pilot pilot, ReviewItem first)
        {
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
            first = ActMatch(pilot, first, "recheck");
            Assert.NotEqual("matched", first.Status);
            Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyResume));
            first = ActMatch(pilot, first, "recheck");
            Assert.Equal("matched", first.Status);
            Assert.NotNull(pilot.CurrentPaymentClaim(first.Match!.PaymentId!.Value));
            var excess = MatchReceipt(pilot, 973, 711, 3, amount: 132, tracking: "AB-0010").GetAwaiter().GetResult();
            excess = ActMatch(pilot, ActMatch(pilot, excess, "claim"), "recheck");
            Assert.Contains("OverShare", excess.Match!.Reasons);
            Assert.Equal("131", excess.Match.RemainingIrr);
            Assert.Equal(3, pilot.Snapshot().PaymentClaims.Count);
            if (closure is not null)
                Assert.Equal(JsonSerializer.Serialize(closure), JsonSerializer.Serialize(Assert.Single(pilot.Snapshot().DayClosures)));
            else Assert.Empty(pilot.Snapshot().DayClosures);
            Assert.Empty(pilot.Snapshot().ExtraLedger);
            AssertMatchInvariants(pilot, mock);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S17FixConcurrentInvalidationAndMatchingOrDuplicateSubmission(bool duplicate)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var original = Assert.Single(pilot.Snapshot().PaymentClaims);
        var second = duplicate ? await MatchReceipt(pilot, 972, 711, 1, amount: 1231) :
            await MatchReceipt(pilot, 972, 711, 2, amount: 100, tracking: "AB-0010");
        second = ActMatch(pilot, second, "claim");
        var stale = first;
        bool Correct()
        {
            try { ActMatch(pilot, stale, "save_field", "amount", "900"); return true; }
            catch (ReviewConflict) { return false; }
        }
        var attempts = await Task.WhenAll(Task.Run(Correct), Task.Run(Correct));
        Assert.Single(attempts, x => x);
        Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.Equal(original.Identity, pilot.Snapshot().PaymentClaims[0].Identity);
        first = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == first.MessageId);
        var firstVersion = first.Version;
        var actions = await Task.WhenAll(Task.Run(() => ActMatch(pilot, first, "recheck")),
            Task.Run(() => ActMatch(pilot, second, "recheck")));
        first = actions[0]; second = actions[1];
        Assert.Equal("matched", first.Status);
        if (duplicate) Assert.NotEqual("matched", second.Status);
        else Assert.Equal("matched", second.Status);
        var historicalCopy = await MatchReceipt(pilot, 973, 711, 1, amount: 1231);
        historicalCopy = ActMatch(pilot, ActMatch(pilot, historicalCopy, "claim"), "recheck");
        Assert.NotEqual("matched", historicalCopy.Status);
        Assert.NotNull(historicalCopy.Match!.Comparison);
        Assert.Throws<ReviewConflict>(() => pilot.ChangeReview(OwnerAccount, first.MessageId,
            new(first.SlipId, firstVersion, "save_field", "amount", "899", "synthetic", "stale")));
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixConcurrentCorrectionAndNewMatchingCannotOverbook()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var second = await MatchReceipt(pilot, 972, 711, 2, amount: 100, tracking: "AB-0010");
        second = ActMatch(pilot, second, "claim");
        var results = await Task.WhenAll(Task.Run(() => ActMatch(pilot, first, "save_field", "amount", "900")),
            Task.Run(() => ActMatch(pilot, second, "recheck")));
        first = results[0]; second = results[1];
        second = ActMatch(pilot, second, "recheck");
        Assert.Equal("matched", second.Status);
        first = ActMatch(pilot, first, "recheck");
        Assert.Equal("matched", first.Status);
        Assert.Equal(3, pilot.Snapshot().PaymentClaims.Count);
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixFailedCorrectionRollsBackReviewInvalidationAndCapacityAtomically()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var before = JsonSerializer.Serialize(pilot.Snapshot());
        var temp = Path.Combine(sandbox.DataPath, "store.json.tmp");
        Directory.CreateDirectory(temp);
        try
        {
            var error = Record.Exception(() => ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking"));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        finally { Directory.Delete(temp); }
        Assert.Equal(before, JsonSerializer.Serialize(pilot.Snapshot()));
        Assert.NotNull(pilot.CurrentPaymentClaim(first.Match!.PaymentId!.Value));
        var second = await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
        Assert.Equal("0", second.Match!.RemainingIrr);
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixRereadAndSourceEditInvalidateWithActorAndRetainHistoricalDuplicateGuard()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, amount: 500);
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        var id = item.Match!.PaymentId!.Value;
        var row = pilot.Snapshot().Messages.Single(x => x.Id == item.MessageId);
        // Use the live row required by the optimistic reread boundary.
        row = pilot.ReceiptForAnalysis(OwnerAccount, row.Id).Row;
        var reading = row.ReceiptReadings![^1];
        pilot.SaveReceiptAnalysis(OwnerAccount, row, reading);
        var old = pilot.Snapshot().PaymentClaims.Single(c => c.Id == id);
        Assert.True(old.Invalidation!.CapacityReleased);
        Assert.Equal("receipt_reading_changed", old.Invalidation.Reason);
        item = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == item.MessageId);
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal("matched", item.Status);
        var next = item.Match!.PaymentId!.Value;
        Assert.True(pilot.MarkEdited(Group21, 971, CustomerSender, 99001, "synthetic edit"));
        Assert.Null(pilot.CurrentPaymentClaim(next));
        var invalidated = pilot.Snapshot().PaymentClaims.Single(c => c.Id == next);
        Assert.Equal("source_edited", invalidated.Invalidation!.Reason);
        Assert.Equal(StoreUnits.Id(CustomerSender), invalidated.Invalidation.Actor);
        Assert.True(invalidated.Invalidation.CapacityReleased);
        Assert.False(pilot.MarkEdited(Group21, 971, CustomerSender, 99001, "replayed edit"));
        Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixMissingFinancialLookupKeepsCapacityProtected()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        }
        using var held = new Pilot(settings, clock);
        var item = Assert.Single(held.Queue(OwnerAccount, AllReviews));
        ActMatch(held, item, "save_field", "tracking", "AB-0008", "tracking");
        Assert.False(Assert.Single(held.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        AssertMatchInvariants(held, mock);
    }
    [StageFact]
    public async Task S17FixPostgresInvalidationRestartRevalidationAndRecoveryReconcile()
    {
        using var sandbox = MatchSandbox();
        using var store = new StageTests.StageSandbox();
        sandbox.Activate(store.Connection);
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid originalId;
        int messageId;
        string? closureJson;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            clock.Now = AtSettlement("17:55:30");
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1000, time: "17:55:00", sentAt: AtSettlement("17:55:10"));
            clock.Now = AtSettlement("18:02:00");
            pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
            clock.Now = AtSettlement("18:03:00");
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            originalId = first.Match!.PaymentId!.Value;
            messageId = first.MessageId;
            ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
            closureJson = JsonSerializer.Serialize(Assert.Single(pilot.Snapshot().DayClosures));
        }
        var recovery = Path.Combine(store.Root, "s17-fix-recovery");
        Guid newId;
        int inbox;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            var old = Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal(originalId, old.Id);
            Assert.True(old.Invalidation!.CapacityReleased);
            Assert.Null(pilot.CurrentPaymentClaim(originalId));
            var second = await MatchReceipt(pilot, 972, 711, 2, amount: 100, tracking: "AB-0010");
            second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
            Assert.Equal("matched", second.Status);
            var first = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == messageId);
            first = ActMatch(pilot, first, "recheck");
            Assert.Equal("matched", first.Status);
            newId = first.Match!.PaymentId!.Value;
            Assert.NotNull(pilot.CurrentPaymentClaim(newId));
            Assert.Equal(closureJson, JsonSerializer.Serialize(Assert.Single(pilot.Snapshot().DayClosures)));
            inbox = pilot.Snapshot().Messages.Count;
            Assert.Equal(3, pilot.Snapshot().PaymentClaims.Count);
            AssertMatchInvariants(pilot, mock);
            using var db = new StoreDb(store.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(inbox, db.Inbox.Count());
            Assert.Equal(1231, db.Orders.Sum(o => o.AmountIrr));
            Assert.Equal(0, db.Orders.Sum(o => o.PaidIrr));
            Assert.Empty(db.Entries);
            pilot.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery }, clock, mock);
        Assert.Null(recovered.CurrentPaymentClaim(originalId));
        Assert.NotNull(recovered.CurrentPaymentClaim(newId));
        Assert.Equal(3, recovered.Snapshot().PaymentClaims.Count);
        Assert.Equal(inbox, recovered.Snapshot().Messages.Count);
        Assert.Equal(closureJson, JsonSerializer.Serialize(Assert.Single(recovered.Snapshot().DayClosures)));
        AssertMatchInvariants(recovered, mock);
    }

    [StageFact]
    public async Task S17FixV9UpgradeLegacyUnknownNeverInfersAnUnpostedRelease()
    {
        using var sandbox = MatchSandbox();
        using var store = new StageTests.StageSandbox();
        sandbox.Activate(store.Connection);
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            id = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck").Match!.PaymentId!.Value;
        }
        using (var db = new StoreDb(store.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 9,
                  "SecurityProjection" = jsonb_set("SecurityProjection"::jsonb, '{{paymentClaims,0}}',
                    ("SecurityProjection"::jsonb #> '{{paymentClaims,0}}') - 'financialState' - 'invalidation')::text;
                """);
        using var upgraded = new Pilot(settings, clock, mock);
        Assert.Equal("unknown", Assert.Single(upgraded.Snapshot().PaymentClaims).FinancialState);
        Assert.Equal(id, upgraded.CurrentPaymentClaim(id)?.Id);
        var firstItem = Assert.Single(upgraded.Queue(OwnerAccount, AllReviews));
        ActMatch(upgraded, firstItem, "save_field", "tracking", "AB-0008", "tracking");
        Assert.False(Assert.Single(upgraded.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        var second = await MatchReceipt(upgraded, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(upgraded, ActMatch(upgraded, second, "claim"), "recheck");
        Assert.Equal("0", second.Match!.RemainingIrr);
        Assert.Contains("OverShare", second.Match.Reasons);
        using var verify = new StoreDb(store.Connection);
        Assert.Equal(RuntimeStore.CurrentSchemaVersion, verify.Checkpoints.Single().SchemaVersion);
        Assert.Empty(verify.Entries);
        AssertMatchInvariants(upgraded, mock);
    }

    [StageFact]
    public async Task S17FixPostgresFailedCorrectionKeepsReviewClaimAndCapacityTogether()
    {
        using var sandbox = MatchSandbox();
        using var store = new StageTests.StageSandbox();
        sandbox.Activate(store.Connection);
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            id = first.Match!.PaymentId!.Value;
            var before = JsonSerializer.Serialize(pilot.Snapshot());
            using var db = new StoreDb(store.Connection);
            db.Database.ExecuteSqlRaw("""
                CREATE FUNCTION goldsettle.fail_test_claim() RETURNS trigger LANGUAGE plpgsql
                  AS 'BEGIN RAISE EXCEPTION ''synthetic claim persistence failure''; END';
                CREATE CONSTRAINT TRIGGER fail_test_claim AFTER UPDATE ON goldsettle."Checkpoints"
                  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION goldsettle.fail_test_claim();
                """);
            Assert.Throws<IOException>(() => ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking"));
            Assert.Equal(before, JsonSerializer.Serialize(pilot.Snapshot()));
            db.Database.ExecuteSqlRaw("DROP TRIGGER fail_test_claim ON goldsettle.\"Checkpoints\";");
        }
        using var recovered = new Pilot(settings, clock, mock);
        Assert.NotNull(recovered.CurrentPaymentClaim(id));
        Assert.Null(Assert.Single(recovered.Snapshot().PaymentClaims).Invalidation);
        var second = await MatchReceipt(recovered, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(recovered, ActMatch(recovered, second, "claim"), "recheck");
        Assert.Equal("0", second.Match!.RemainingIrr);
        var original = recovered.Queue(OwnerAccount, AllReviews).Single(x => x.Match?.PaymentId == id);
        ActMatch(recovered, original, "save_field", "tracking", "AB-0008", "tracking");
        second = ActMatch(recovered, second, "recheck");
        Assert.Equal("matched", second.Status);
        AssertMatchInvariants(recovered, mock);
    }
    [Fact]
    public async Task S17FixDuplicateUploadConcurrentWithPostCloseCorrectionKeepsOneActivePayment()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 800);
        clock.Now = AtSettlement("18:02:00");
        var closure = pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
        clock.Now = AtSettlement("18:03:00");
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var correction = Task.Run(() => ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking"));
        var upload = Task.Run(() => MatchReceipt(pilot, 972, 711, 1, amount: 800));
        await Task.WhenAll(correction, upload);
        first = await correction;
        var duplicate = await upload;
        duplicate = ActMatch(pilot, ActMatch(pilot, duplicate, "claim"), "recheck");
        Assert.NotEqual("matched", duplicate.Status);
        first = ActMatch(pilot, first, "recheck");
        Assert.Equal("matched", first.Status);
        duplicate = ActMatch(pilot, duplicate, "recheck");
        Assert.NotEqual("matched", duplicate.Status);
        Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
        Assert.Single(pilot.Snapshot().PaymentClaims, c => c.Invalidation is null);
        Assert.Equal(JsonSerializer.Serialize(closure), JsonSerializer.Serialize(Assert.Single(pilot.Snapshot().DayClosures)));
        AssertMatchInvariants(pilot, mock);
    }

    [Fact]
    public async Task S17FixUnauthorizedCorrectionCannotReleaseCapacity()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var before = JsonSerializer.Serialize(pilot.Snapshot());
        Assert.Throws<ScopeDenied>(() => pilot.ChangeReview(PolicyManager, first.MessageId,
            new(first.SlipId, first.Version, "save_field", "tracking", "AB-0008", "synthetic", "synthetic", Label: "tracking")));
        Assert.Equal(before, JsonSerializer.Serialize(pilot.Snapshot()));
        Assert.NotNull(pilot.CurrentPaymentClaim(first.Match!.PaymentId!.Value));
        AssertMatchInvariants(pilot, mock);
    }
}
