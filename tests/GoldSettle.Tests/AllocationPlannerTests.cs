using Xunit;

// D02B1A — pure bipartite allocation planner contract tests (pure algorithm tests, NOT E2E).
// These tests exercise the pure AllocationPlanner.Plan entry point directly with in-memory
// synthetic values: no host, no HTTP/API, no PostgreSQL, no I/O. They are NOT unit-suite PASS
// evidence for this card (owner-directed E2E-only session scope: G4 NOT RUN); the frozen code
// was exercised separately by the standalone executable harness recorded in handoffs/D02B1A.md.
// Approved criteria (Q-24), deterministic tie-breaks and Q-07 (no new limits) are asserted here.
public sealed class AllocationPlannerTests
{
    private static readonly DateOnly Day24 = new(2026, 12, 24);
    private static readonly DateOnly Day25 = new(2026, 12, 25);
    private static readonly DateOnly Day26 = new(2026, 12, 26);
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-25T10:00:00+03:30");
    private static readonly string[] DefaultOrder = ["EarlierDueDate", "Urgency", "MinimumNumberOfPayments"];
    private const long M = 1_000_000L;

    private static AllocationPlannerTarget Request(int id, DateOnly due, long free, int slots = 1,
        long floor = 1, bool full = true, DateTimeOffset? createdAt = null) =>
        new(AllocationPlanner.RequestKind, id.ToString(System.Globalization.CultureInfo.InvariantCulture), due,
            createdAt ?? T0, free, slots, floor, full);

    private static AllocationPlannerOption Edge(string payer, int target, long capacity) =>
        new(payer, target.ToString(System.Globalization.CultureInfo.InvariantCulture), capacity);

    private static AllocationPlannerOption Edge(string payer, Guid target, long capacity) =>
        new(payer, target.ToString("N"), capacity);

    private static AllocationPlannerInput Input(string[] order, AllocationPlannerPayer[] payers,
        AllocationPlannerTarget[] targets, AllocationPlannerOption[] edges) => new(order, payers, targets, edges);

    private static string Describe(AllocationPlannerShare share) =>
        $"{share.Payer}->{share.TargetId}:{share.AmountIrr}";

    [Fact]
    public void D02B1A_AB_BipartiteCoverageAssignsBFirstThenASecond()
    {
        // A/B example (D02B1 boundary): two 500M accounts; debtor A eligible for both requests,
        // debtor B only for the first. A greedy largest-first plan would assign A to the first
        // request and leave the second uncovered (500M); the planner must cover 1,000M by
        // assigning B -> first and A -> second.
        var input = Input(DefaultOrder,
            [new("A", 500 * M), new("B", 500 * M)],
            [Request(1, Day25, 500 * M), Request(2, Day26, 500 * M)],
            [Edge("A", 1, 500 * M), Edge("A", 2, 500 * M), Edge("B", 1, 500 * M)]);

        var plan = AllocationPlanner.Plan(input);

        Assert.Equal(1_000 * M, plan.CoveredIrr);
        Assert.Equal(0, plan.UncoveredIrr);
        Assert.Equal(2, plan.Payments);
        Assert.Equal(["B->1:500000000", "A->2:500000000"], plan.Targets.SelectMany(t => t.Shares).Select(Describe).ToArray());
        Assert.Equal([500 * M, 500 * M], plan.Targets.Select(t => t.CoveredIrr).ToArray());
        Assert.Equal(3, plan.CriteriaOrder.Length);
        Assert.Contains("maximum_coverage:1000000000", plan.Reasons);
        Assert.Contains("minimum_number_of_payments:2", plan.Reasons);
    }

    [Fact]
    public void D02B1A_EquivalentResultsSelectOldestRequest()
    {
        // Equal criteria: same due, same minimal payments; the older request (CreatedAt, then id)
        // wins the single available payer capacity.
        var input = Input(DefaultOrder,
            [new("P", 500 * M)],
            [Request(1, Day25, 500 * M, createdAt: T0.AddMinutes(2)),
             Request(2, Day25, 500 * M, createdAt: T0)],
            [Edge("P", 1, 500 * M), Edge("P", 2, 500 * M)]);

        var plan = AllocationPlanner.Plan(input);

        Assert.Equal(500 * M, plan.CoveredIrr);
        Assert.Equal(["2", "1"], plan.Targets.Select(t => t.Target.Id).ToArray());
        Assert.Equal(500 * M, plan.Targets[0].CoveredIrr);
        Assert.Equal(0, plan.Targets[1].CoveredIrr);
        Assert.Equal(["P->2:500000000"], plan.Targets[0].Shares.Select(Describe).ToArray());
    }

    [Fact]
    public void D02B1A_CriteriaOrderChangesThePlanDeterministically()
    {
        // Early request 400M needs two payers (200+200, 2 payments); late request 200M needs one
        // payer (200, 1 payment). Capacity is contested: either 400M total is reachable, with
        // different distributions. EarlierDueDate-first covers the early request; with
        // MinimumNumberOfPayments first, the late (1-payment) request is prioritized instead.
        AllocationPlannerPayer[] payers = [new("P", 200 * M), new("Q", 200 * M)];
        AllocationPlannerTarget[] targets =
        [
            Request(1, Day24, 400 * M, slots: 2, full: false),
            Request(2, Day26, 200 * M, slots: 1, full: true)
        ];
        AllocationPlannerOption[] edges =
            [Edge("P", 1, 200 * M), Edge("Q", 1, 200 * M), Edge("P", 2, 200 * M)];

        var dueFirst = AllocationPlanner.Plan(Input(
            ["EarlierDueDate", "Urgency", "MinimumNumberOfPayments"], payers, targets, edges));
        Assert.Equal(400 * M, dueFirst.CoveredIrr);
        Assert.Equal([400 * M, 0], dueFirst.Targets.Select(t => t.CoveredIrr).ToArray());
        Assert.Equal(["P->1:200000000", "Q->1:200000000"],
            dueFirst.Targets[0].Shares.Select(Describe).ToArray());

        var paymentsFirst = AllocationPlanner.Plan(Input(
            ["MinimumNumberOfPayments", "EarlierDueDate", "Urgency"], payers, targets, edges));
        Assert.Equal(400 * M, paymentsFirst.CoveredIrr);
        // Priority order under MinimumNumberOfPayments: request 2 (1 payment) before request 1 (2).
        Assert.Equal(["2", "1"], paymentsFirst.Targets.Select(t => t.Target.Id).ToArray());
        Assert.Equal([200 * M, 200 * M], paymentsFirst.Targets.Select(t => t.CoveredIrr).ToArray());
        Assert.Equal("P->2:200000000", Describe(paymentsFirst.Targets[0].Shares.Single()));
        Assert.Equal("Q->1:200000000", Describe(paymentsFirst.Targets[1].Shares.Single()));
        Assert.Equal(["criteria:MinimumNumberOfPayments>EarlierDueDate>Urgency"],
            paymentsFirst.Reasons.Where(reason => reason.StartsWith("criteria:", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public void D02B1A_UrgencyOverdueBeforeFutureDue()
    {
        var input = Input(DefaultOrder,
            [new("P", 500 * M)],
            [Request(1, Day24, 500 * M, slots: 2, full: false), Request(2, Day26, 500 * M, slots: 2, full: false)],
            [Edge("P", 1, 500 * M), Edge("P", 2, 500 * M)]);

        var plan = AllocationPlanner.Plan(input);

        // Overdue 2026-12-24 is prioritized before future 2026-12-26 by EarlierDueDate and Urgency.
        Assert.Equal(["1", "2"], plan.Targets.Select(t => t.Target.Id).ToArray());
        Assert.Equal(500 * M, plan.Targets[0].CoveredIrr);
        Assert.Equal(0, plan.Targets[1].CoveredIrr);
        var urgencyPlan = AllocationPlanner.Plan(Input(
            ["Urgency", "EarlierDueDate", "MinimumNumberOfPayments"],
            [new("P", 500 * M)],
            [Request(1, Day24, 500 * M, slots: 2, full: false), Request(2, Day26, 500 * M, slots: 2, full: false)],
            [Edge("P", 1, 500 * M), Edge("P", 2, 500 * M)]));
        Assert.Equal(["1", "2"], urgencyPlan.Targets.Select(t => t.Target.Id).ToArray());
        Assert.Equal(500 * M, urgencyPlan.Targets[0].CoveredIrr);
    }

    [Fact]
    public void D02B1A_FewerPaymentsWinsForSameCoverage()
    {
        // 3 payers (100M each) vs 1 payer (300M) for the same 300M coverage: the single share wins.
        var single = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M), new("B", 100 * M), new("C", 100 * M), new("D", 100 * M)],
            [Request(1, Day25, 300 * M, slots: 3, full: false)],
            [Edge("A", 1, 300 * M), Edge("B", 1, 100 * M), Edge("C", 1, 100 * M), Edge("D", 1, 100 * M)]));
        Assert.Equal(300 * M, single.CoveredIrr);
        Assert.Equal(1, single.Payments);
        Assert.Equal(["A->1:300000000"], single.Targets[0].Shares.Select(Describe).ToArray());

        var three = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("B", 100 * M), new("C", 100 * M), new("D", 100 * M)],
            [Request(1, Day25, 300 * M, slots: 3, full: false)],
            [Edge("B", 1, 100 * M), Edge("C", 1, 100 * M), Edge("D", 1, 100 * M)]));
        Assert.Equal(300 * M, three.CoveredIrr);
        Assert.Equal(3, three.Payments);
        Assert.Equal(["B->1:100000000", "C->1:100000000", "D->1:100000000"],
            three.Targets[0].Shares.Select(Describe).ToArray());
    }

    [Fact]
    public void D02B1A_CapacitySlotsAndFloorAreRespected()
    {
        // Slot limit 1: only one of the two eligible payers is used.
        var slots = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M), new("B", 300 * M)],
            [Request(1, Day25, 500 * M, slots: 1, full: false)],
            [Edge("A", 1, 300 * M), Edge("B", 1, 300 * M)]));
        Assert.Equal(300 * M, slots.CoveredIrr);
        Assert.Equal(1, slots.Payments);
        Assert.Equal(["A->1:300000000"], slots.Targets[0].Shares.Select(Describe).ToArray());

        // Floor 60M: each share >= 60M; two shares of 70M cannot cover 100M within floor, so the
        // best feasible single-share coverage is 70M (existing greedy boundary).
        var floor = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 70 * M), new("B", 70 * M)],
            [Request(1, Day25, 100 * M, slots: 2, floor: 60 * M, full: false)],
            [Edge("A", 1, 70 * M), Edge("B", 1, 70 * M)]));
        Assert.Equal(70 * M, floor.CoveredIrr);
        Assert.Equal(["A->1:70000000"], floor.Targets[0].Shares.Select(Describe).ToArray());

        // A payer below the per-share floor is not eligible.
        var below = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 50 * M), new("B", 100 * M)],
            [Request(1, Day25, 100 * M, slots: 2, floor: 60 * M, full: true)],
            [Edge("A", 1, 50 * M), Edge("B", 1, 100 * M)]));
        Assert.Equal(100 * M, below.CoveredIrr);
        Assert.Equal(["B->1:100000000"], below.Targets[0].Shares.Select(Describe).ToArray());

        // Payer capacity is shared across requests and never exceeded.
        var shared = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M)],
            [Request(1, Day25, 200 * M, slots: 1, full: true),
             Request(2, Day26, 200 * M, slots: 1, full: false)],
            [Edge("A", 1, 300 * M), Edge("A", 2, 300 * M)]));
        Assert.Equal(300 * M, shared.CoveredIrr);
        Assert.Equal([200 * M, 100 * M], shared.Targets.Select(t => t.CoveredIrr).ToArray());
    }

    [Fact]
    public void D02B1A_NonSplitRequiresFullCoverageAndNoValidPlanStops()
    {
        // Non-split (require-full): 300M capacity cannot cover a 500M request -> no shares at all.
        var full = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M)],
            [Request(1, Day25, 500 * M, slots: 1, full: true)],
            [Edge("A", 1, 300 * M)]));
        Assert.Equal(0, full.CoveredIrr);
        Assert.Equal(0, full.Payments);
        Assert.Empty(full.Targets[0].Shares);
        Assert.Equal(500 * M, full.Targets[0].RemainingIrr);
        Assert.Contains("no_eligible_plan:no_cover", full.Targets[0].Reasons);

        // No option (e.g. unknown Kimia balance is never treated as zero or unlimited).
        var unknown = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 500 * M)],
            [Request(1, Day25, 500 * M)],
            []));
        Assert.Equal(0, unknown.CoveredIrr);
        Assert.Equal(0, unknown.Payments);
        Assert.Empty(unknown.Targets[0].Shares);
        Assert.Contains("no_eligible_plan:no_cover", unknown.Reasons);
        Assert.Contains("no_eligible_plan:no_cover", unknown.Targets[0].Reasons);

        var filled = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 500 * M)],
            [Request(1, Day25, 0, full: false)],
            [Edge("A", 1, 500 * M)]));
        Assert.Equal(0, filled.CoveredIrr);
        Assert.Contains("no_eligible_plan:request_filled", filled.Targets[0].Reasons);

        var noSlots = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 500 * M)],
            [Request(1, Day25, 500 * M, slots: 0, full: false)],
            [Edge("A", 1, 500 * M)]));
        Assert.Equal(0, noSlots.CoveredIrr);
        Assert.Contains("no_eligible_plan:count_limit", noSlots.Targets[0].Reasons);
    }

    [Fact]
    public void D02B1A_ManagerPriorityPayerIsIncludedWhenFeasible()
    {
        // Existing manager_priority policy: the priority payer (B, 20M) is included with as much as
        // possible (20M) while A covers the remainder (80M), even though A alone could cover 100M.
        var plan = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 100 * M), new("B", 20 * M, Priority: true)],
            [Request(1, Day25, 100 * M, slots: 5, full: false)],
            [Edge("A", 1, 100 * M), Edge("B", 1, 20 * M)]));
        Assert.Equal(100 * M, plan.CoveredIrr);
        Assert.Equal(2, plan.Payments);
        Assert.Equal(["B->1:20000000", "A->1:80000000"], plan.Targets[0].Shares.Select(Describe).ToArray());
        Assert.Equal(AllocationPlanner.ManagerPriorityReason, plan.Targets[0].Shares[0].Reason);
        Assert.Equal(AllocationPlanner.FewestInstructionsReason, plan.Targets[0].Shares[1].Reason);
        Assert.Contains(AllocationPlanner.ManagerPriorityReason, plan.Targets[0].Reasons);
    }

    [Fact]
    public void D02B1A_ObligationTieBreakUsesDueInstantCreatedAndGuid()
    {
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        AllocationPlannerTarget Obligation(Guid id, DateOnly due, DateTimeOffset createdAt) =>
            new(AllocationPlanner.ObligationKind, id.ToString("N"), due, createdAt, 500 * M, 1, 1, true);

        var plan = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("P", 500 * M)],
            [Obligation(second, Day25, T0), Obligation(first, Day25, T0)],
            [Edge("P", first, 500 * M), Edge("P", second, 500 * M)]));

        Assert.Equal([first.ToString("N"), second.ToString("N")], plan.Targets.Select(t => t.Target.Id).ToArray());
        Assert.Equal(500 * M, plan.Targets[0].CoveredIrr);
        Assert.Equal(0, plan.Targets[1].CoveredIrr);
        Assert.Equal(AllocationPlanner.ObligationKind, plan.Targets[0].Shares[0].TargetKind);
    }

    [Fact]
    public void D02B1A_ResultIsDeterministicRegardlessOfInputOrder()
    {
        AllocationPlannerPayer[] payers = [new("A", 500 * M), new("B", 500 * M)];
        AllocationPlannerTarget[] targets = [Request(1, Day25, 500 * M), Request(2, Day26, 500 * M)];
        AllocationPlannerOption[] edges =
            [Edge("A", 1, 500 * M), Edge("A", 2, 500 * M), Edge("B", 1, 500 * M)];
        var forward = System.Text.Json.JsonSerializer.Serialize(
            AllocationPlanner.Plan(Input(DefaultOrder, payers, targets, edges)));
        var reversed = System.Text.Json.JsonSerializer.Serialize(
            AllocationPlanner.Plan(Input(DefaultOrder, [.. payers.Reverse()], [.. targets.Reverse()], [.. edges.Reverse()])));
        var rotated = System.Text.Json.JsonSerializer.Serialize(
            AllocationPlanner.Plan(Input(DefaultOrder, [payers[1], payers[0]], [targets[1], targets[0]],
                [edges[2], edges[0], edges[1]])));
        Assert.Equal(forward, reversed);
        Assert.Equal(forward, rotated);
    }

    [Fact]
    public void D02B1A_CriteriaCatalogueAndInvalidInputsAreRejected()
    {
        AllocationPlannerPayer[] payers = [new("A", 500 * M)];
        AllocationPlannerTarget[] targets = [Request(1, Day25, 500 * M)];
        AllocationPlannerOption[] edges = [Edge("A", 1, 500 * M)];

        // No creditworthiness score and no unknown/duplicate/non-permutation criteria (Q-24).
        Assert.Throws<PilotException>(() => AllocationPlanner.Plan(Input(
            ["CreditScore", "EarlierDueDate", "Urgency"], payers, targets, edges)));
        Assert.Throws<PilotException>(() => AllocationPlanner.Plan(Input(
            ["EarlierDueDate", "EarlierDueDate", "Urgency"], payers, targets, edges)));
        Assert.Throws<PilotException>(() => AllocationPlanner.Plan(Input(
            ["EarlierDueDate", "Urgency"], payers, targets, edges)));

        // Contract violations fail loudly; no silent coercion.
        Assert.Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
            payers, [Request(1, Day25, 500 * M), Request(1, Day25, 500 * M)], edges)));
        Assert.Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
            payers, targets, [edges[0], edges[0]])));
        Assert.Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", -1)], targets, edges)));
        Assert.Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
            payers, [new("request", "x", Day25, T0, 500 * M, 1, 1)], edges)));
    }
}
