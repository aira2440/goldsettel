using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    [StageFact]
    public async Task S16AV7UpgradePersistsNextDayWorkflowAndAllowsOneConcurrentDecision()
    {
        using var sandbox = InstructionSandbox();
        using var store = new StageTests.StageSandbox();
        sandbox.Activate(store.Connection);
        var settings = LoadPolicySettings() with { SettlementDays = new(CaseDecisionsEnabled: true) };
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using (var seed = new Pilot(settings, clock, balances))
        {
            await ReserveInstruction(seed, clock);
            Assert.True(await seed.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
            clock.Now = AtSettlement("18:03:00");
            FinishSettlementReceipt(seed, SettlementIntake(seed, 971, "18:00:00", "18:01:00", 716), "18:00:00");
        }
        // Recreate the prior version's case projection, with one active pending case.
        using (var db = new StoreDb(store.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 7, "SecurityProjection" =
                    jsonb_set("SecurityProjection"::jsonb, '{{timingCases,0}}',
                        ("SecurityProjection"::jsonb #> '{{timingCases,0}}') -
                            'owner' - 'actions' - 'creditProposal' - 'decisionBasis' - 'decisionSource')::text;
                """);

        clock.Now = AtSettlement("08:00:00").AddDays(1);
        var recovery = Path.Combine(store.Root, "s16a-recovery");
        using (var pilot = new Pilot(settings, clock, balances))
        {
            var item = Assert.Single(pilot.Snapshot().TimingCases);
            var view = Assert.Single(AllocationView(pilot.SettlementDayView(PolicyManager)).GetProperty("cases").EnumerateArray());
            Assert.Equal(PolicyDay, DateOnly.Parse(view.GetProperty("originalDay").GetString()!));
            Assert.Equal(PolicyDay.AddDays(1), DateOnly.Parse(view.GetProperty("currentDay").GetString()!));
            Assert.Equal(1, view.GetProperty("ageDays").GetInt32());
            Assert.Equal(InstructionAmount.ToString(), view.GetProperty("heldIrr").GetString());
            Assert.False(view.GetProperty("canOpenEvidence").GetBoolean());
            pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version, "assign", "synthetic assignment", Target: StoreUnits.Id(Owner)));
            pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version + 1, "request_evidence", "synthetic evidence request"));
            var decision = new TimingCaseCommand(item.Version + 2, "decide", "synthetic rationale", Outcome: "record");
            Assert.Throws<ScopeDenied>(() => pilot.ChangeTimingCase(OwnerAccount, item.Id, decision));
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                try { pilot.ChangeTimingCase(PolicyManager, item.Id, decision); return true; }
                catch (ReviewConflict) { return false; }
            })));
            Assert.Single(outcomes, won => won);
            var decided = Assert.Single(pilot.Snapshot().TimingCases);
            Assert.Equal("decided", decided.Status);
            Assert.Equal(StaffRole.Manager, decided.Actions![^1].Role);
            Assert.Null(decided.FinalReference);

            var final = new TimingCaseCommand(decided.Version, "close", "synthetic closure", Proof: "synthetic proof", FinalReference: "000012");
            Assert.Throws<PilotException>(() => pilot.ChangeTimingCase(PolicyManager, item.Id, final with { Proof = null }));
            Assert.Throws<PilotException>(() => pilot.ChangeTimingCase(PolicyManager, item.Id, final with { FinalReference = null }));
            pilot.ChangeTimingCase(PolicyManager, item.Id, final);
            Assert.Throws<ReviewConflict>(() => pilot.ChangeTimingCase(PolicyManager, item.Id, final with { ExpectedVersion = decided.Version + 1 }));
            var state = pilot.Snapshot();
            Assert.Equal("closed", Assert.Single(state.TimingCases).Status);
            Assert.Single(state.ReceiveRequests);
            Assert.Equal(0, Assert.Single(state.Orders).Paid);
            Assert.Empty(state.Entries);
            Assert.DoesNotContain(balances.GetChanges(0).Items, change => change.Pair is not null);
            using var db = new StoreDb(store.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(InstructionAmount, db.Orders.Single().AmountIrr);
            Assert.Equal(1, db.Outbox.Count());
        }
        using (var restarted = new Pilot(settings with { SettlementDays = new() }, clock, balances))
        {
            var item = Assert.Single(restarted.Snapshot().TimingCases);
            Assert.Equal("000012", item.FinalReference);
            Assert.Equal(4, item.Actions!.Length);
            Assert.Equal("synthetic proof", item.Actions[^1].Proof);
            Assert.Throws<ScopeDenied>(() => restarted.ChangeTimingCase(PolicyManager, item.Id, new(item.Version, "close", "disabled")));
            restarted.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery, SettlementDays = new() }, clock, balances);
        Assert.Equal("000012", Assert.Single(recovered.Snapshot().TimingCases).FinalReference);
        Assert.Empty(recovered.Snapshot().Entries);
    }

    [Fact]
    public async Task S16ACreditProposalRequiresNameConfirmationAndRemainsNonFinancial()
    {
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, ReceiveOperators()[0]], receiveApprovals: true,
            managerPolicy: PolicySettings, allocationEnabled: true, instructionDispatchEnabled: true,
            reviewPolicy: new(true, 600, new() { [Owner] = 4 }));
        var settings = LoadPolicySettings() with { SettlementDays = new(CaseDecisionsEnabled: true) };
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(settings, clock, balances);
        await ReserveInstruction(pilot, clock);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        clock.Now = AtSettlement("18:04:00");
        var source = SettlementIntake(pilot, 971, "18:00:00", "18:01:00", 716);
        FinishSettlementReceipt(pilot, source, "18:00:00", InstructionAmount + 1, fullFields: true, depositor: null);
        var item = Assert.Single(pilot.Snapshot().TimingCases);
        pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version, "assign", "synthetic assignment", Target: StoreUnits.Id(Owner)));
        var decision = new TimingCaseCommand(item.Version + 1, "decide", "synthetic decision", Outcome: "credit");
        Assert.Throws<PilotException>(() => pilot.ChangeTimingCase(PolicyManager, item.Id, decision));

        var receipt = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
        var claimed = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, receipt.Version, "claim"));
        var manual = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, claimed.Version,
            "save_field", "depositor", "synthetic depositor", "synthetic evidence", "record name"));
        Assert.Null(manual.OriginalDepositor);
        Assert.False(manual.CanSubmit);
        Assert.Throws<PilotException>(() => pilot.ChangeTimingCase(PolicyManager, item.Id, decision));
        var confirmed = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, manual.Version,
            "confirm_depositor", Value: "synthetic depositor", Source: "synthetic evidence", Reason: "human confirmation"));
        var reviewed = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, confirmed.Version, "recheck", Reason: "send to validation"));
        Assert.Equal("cross_day_hold", reviewed.Timing);
        var updated = Assert.Single(pilot.Snapshot().TimingCases);
        pilot.ChangeTimingCase(PolicyManager, item.Id, decision with { ExpectedVersion = updated.Version });
        Assert.Null(pilot.CurrentTimingCreditProposal(item.Id));
        pilot.ChangeTimingCase(PolicyManager, item.Id, new(updated.Version + 1, "close", "synthetic close",
            Proof: "synthetic proof", FinalReference: "000013"));

        var proposal = Assert.IsType<TimingCreditProposal>(pilot.CurrentTimingCreditProposal(item.Id));
        Assert.Equal(InstructionAmount + 1, proposal.AmountIrr);
        Assert.Equal(reviewed.Version, proposal.ReviewVersion);
        Assert.Equal(1, proposal.ReceiveRequestId);
        var state = pilot.Snapshot();
        Assert.Equal(InstructionAmount, Assert.Single(state.Orders).StoredAmountIrr);
        Assert.Equal(0, Assert.Single(state.Orders).Paid);
        Assert.Single(state.ReceiveRequests);
        Assert.Empty(state.Entries);
        Assert.DoesNotContain(balances.GetChanges(0).Items, change => change.Pair is not null);
        Assert.Null(Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null))).OriginalDepositor);
        pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, reviewed.Version,
            "save_field", "depositor", "new synthetic name", "new synthetic evidence", "identity changed"));
        Assert.Null(pilot.CurrentTimingCreditProposal(item.Id));
        var stale = Assert.Single(AllocationView(pilot.SettlementDayView(PolicyManager)).GetProperty("cases").EnumerateArray());
        Assert.False(stale.GetProperty("creditProposal").GetBoolean());
        Assert.True(stale.GetProperty("creditProposalStale").GetBoolean());
        Assert.False(Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null))).CanSubmit);
    }

    [Theory]
    [InlineData(false, "clarified")]
    [InlineData(true, "awaitingEvidence")]
    public void S16AManualTimeEvidenceDoesNotLoseAssignedCasesOrHoldUnassignedOrdinaryReceipts(bool assigned, string expected)
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 600, new() { [Owner] = 4 }));
        var clock = PolicyClock();
        clock.Now = AtSettlement("17:58:00");
        using var pilot = new Pilot(LoadPolicySettings(), clock);
        var source = SettlementIntake(pilot, 971, null, "17:56:00", null);
        FinishSettlementReceipt(pilot, source, null);
        var item = Assert.Single(pilot.Snapshot().TimingCases);
        if (assigned)
        {
            pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version, "assign", "synthetic assignment", Target: StoreUnits.Id(Owner)));
            pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version + 1, "request_evidence", "synthetic request"));
        }
        var receipt = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
        var claimed = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, receipt.Version, "claim"));
        var result = pilot.ChangeReview(OwnerAccount, source.Id, new(receipt.SlipId, claimed.Version,
            "save_field", "time", "17:55:00", "synthetic evidence", "record bank time"));
        Assert.Equal(assigned ? "unknown" : "before_cutoff", result.Timing);
        var saved = Assert.Single(pilot.Snapshot().TimingCases);
        Assert.Equal(expected, saved.Status);
        Assert.Equal(assigned ? "UnknownTime" : "OrdinaryEligible", saved.Timing.Reason);
        Assert.Equal("OrdinaryEligible", saved.History![^1].Timing.Reason);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    [Fact]
    public async Task S16AEndpointsRequireApprovalAndRejectStaleDispositionAfterEvidenceChanges()
    {
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager], managerPolicy: PolicySettings,
            reviewPolicy: new(true, 600, new() { [Owner] = 4 }), settlementDays: new(CaseDecisionsEnabled: true));
        var clock = PolicyClock();
        clock.Now = AtSettlement("18:03:00");
        string path;
        using (var pilot = new Pilot(LoadPolicySettings(), clock))
        {
            var source = SettlementIntake(pilot, 971, "18:00:00", "18:01:00", null);
            FinishSettlementReceipt(pilot, source, "18:00:00", fullFields: true, depositor: null);
            var item = Assert.Single(pilot.Snapshot().TimingCases);
            path = "/api/settlement-day/cases/" + Uri.EscapeDataString(item.Id);
            pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version, "assign", "synthetic assignment", Target: StoreUnits.Id(Owner)));
        }
        var command = new TimingCaseCommand(2, "decide", "synthetic decision", Outcome: "record");
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock))
        using (var manager = Client(host))
        {
            manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
            Assert.Single((await manager.GetFromJsonAsync<JsonElement>("/api/settlement-day")).GetProperty("cases").EnumerateArray());
            using var forbidden = await manager.PostAsJsonAsync(path, command);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), clock: clock))
        using (var manager = Client(host))
        using (var owner = Client(host))
        using (var anonymous = host.CreateClient())
        {
            manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
            using var unauthenticated = await anonymous.PostAsJsonAsync(path, command);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            using var forbidden = await owner.PostAsJsonAsync(path, command);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var allowed = await manager.PostAsJsonAsync(path, command);
            Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
            using var duplicate = await manager.PostAsJsonAsync(path, command);
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }
        using (var pilot = new Pilot(LoadPolicySettings(), clock))
        {
            var item = Assert.Single(pilot.Snapshot().TimingCases);
            var review = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
            var claimed = pilot.ChangeReview(OwnerAccount, item.MessageId, new(review.SlipId, review.Version, "claim"));
            var revised = pilot.ChangeReview(OwnerAccount, item.MessageId, new(review.SlipId, claimed.Version, "save_field",
                "amount", "1232", "synthetic revised proof", "amount corrected"));
            Assert.False(revised.CanSubmit);
            var changed = Assert.Single(pilot.Snapshot().TimingCases);
            var close = new TimingCaseCommand(changed.Version, "close", "synthetic closure", Proof: "synthetic proof", FinalReference: "000015");
            Assert.Throws<ReviewConflict>(() => pilot.ChangeTimingCase(PolicyManager, changed.Id, close));
            pilot.ChangeTimingCase(PolicyManager, changed.Id, new(changed.Version, "return_to_evidence", "recheck new proof"));
            pilot.ChangeTimingCase(PolicyManager, changed.Id, command with { ExpectedVersion = changed.Version + 1 });
            pilot.ChangeTimingCase(PolicyManager, changed.Id, close with { ExpectedVersion = changed.Version + 2 });
            var after = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
            Assert.Equal("cross_day_hold", after.Timing);
            Assert.False(after.CanSubmit);
            Assert.Null(after.OriginalDepositor);
            Assert.Empty(pilot.Snapshot().Entries);
        }
    }

    [Fact]
    public async Task S16ACaseVisibilityUsesOriginalBindingAndBothPartyScopes()
    {
        var limitedManager = Account(106, StaffRole.Manager, new string('f', 64));
        var policy = PolicySettings with { Scopes = new(PolicySettings.Scopes!) { [106] = new(["21"]) } };
        var op = ReceiveOperators()[0];
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, limitedManager, op], receiveApprovals: true,
            managerPolicy: policy, allocationEnabled: true, instructionDispatchEnabled: true);
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        clock.Now = AtSettlement("18:03:00");
        FinishSettlementReceipt(pilot, SettlementIntake(pilot, 971, "18:00:00", "18:01:00", 716), "18:00:00");
        var item = Assert.Single(pilot.Snapshot().TimingCases);
        Assert.Empty(AllocationView(pilot.SettlementDayView(limitedManager)).GetProperty("cases").EnumerateArray());
        Assert.Single(AllocationView(pilot.SettlementDayView(op)).GetProperty("cases").EnumerateArray());
        pilot.Revoke(OwnerAccount, Group21);
        // C11M/Q-36 reconciliation: customer 12 must disconnect its default Group12 before Group21 can bind to it.
        pilot.Revoke(OwnerAccount, Group12);
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "12", Group21)));
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        Assert.Empty(AllocationView(pilot.SettlementDayView(PolicyManager)).GetProperty("cases").EnumerateArray());
        Assert.Empty(AllocationView(pilot.SettlementDayView(op)).GetProperty("cases").EnumerateArray());
        Assert.Throws<ScopeDenied>(() => pilot.ChangeTimingCase(op, item.Id, new(item.Version, "assign", "synthetic", Target: StoreUnits.Id(op.TelegramId))));
        Assert.Equal("pending", Assert.Single(pilot.Snapshot().TimingCases).Status);
    }
}
