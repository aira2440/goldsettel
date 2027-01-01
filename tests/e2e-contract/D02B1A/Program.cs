using System.Globalization;
using System.Text.Json;

// D02B1A isolated standalone executable harness (NOT part of the repository, NOT a unit suite).
// It calls the actual compiled server entry point AllocationPlanner.Plan (internals visible to the
// GoldSettle.Tests assembly name, exactly like the existing test project) and asserts the
// deterministic contract end to end through the real code path. It does not start the host, does
// not call HTTP/API, does not touch PostgreSQL and does not modify shared tracked files.
namespace AllocationPlannerHarness;

internal static class Program
{
    private static readonly DateOnly Day24 = new(2026, 12, 24);
    private static readonly DateOnly Day25 = new(2026, 12, 25);
    private static readonly DateOnly Day26 = new(2026, 12, 26);
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-25T10:00:00+03:30");
    private static readonly string[] DefaultOrder = ["EarlierDueDate", "Urgency", "MinimumNumberOfPayments"];
    private const long M = 1_000_000L;
    private static int passed;
    private static int failed;

    private static AllocationPlannerTarget Request(int id, DateOnly due, long free, int slots = 1,
        long floor = 1, bool full = true, DateTimeOffset? createdAt = null) =>
        new(AllocationPlanner.RequestKind, id.ToString(CultureInfo.InvariantCulture), due, createdAt ?? T0,
            free, slots, floor, full);

    private static AllocationPlannerOption Edge(string payer, int target, long capacity) =>
        new(payer, target.ToString(CultureInfo.InvariantCulture), capacity);

    private static AllocationPlannerOption Edge(string payer, Guid target, long capacity) =>
        new(payer, target.ToString("N"), capacity);

    private static AllocationPlannerInput Input(string[] order, AllocationPlannerPayer[] payers,
        AllocationPlannerTarget[] targets, AllocationPlannerOption[] edges) => new(order, payers, targets, edges);

    private static string Describe(AllocationPlannerShare share) => $"{share.Payer}->{share.TargetId}:{share.AmountIrr}";

    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition)
        {
            passed++;
            Console.WriteLine($"PASS {name}");
        }
        else
        {
            failed++;
            Console.WriteLine($"FAIL {name} {detail}");
        }
    }

    private static int Main()
    {
        // 1. A/B bipartite coverage: B -> first, A -> second, 1,000M (greedy largest-first fails).
        var ab = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 500 * M), new("B", 500 * M)],
            [Request(1, Day25, 500 * M), Request(2, Day26, 500 * M)],
            [Edge("A", 1, 500 * M), Edge("A", 2, 500 * M), Edge("B", 1, 500 * M)]));
        Check("AB-coverage-1000M", ab.CoveredIrr == 1_000 * M && ab.UncoveredIrr == 0 && ab.Payments == 2,
            JsonSerializer.Serialize(ab));
        Check("AB-assignment-B-first-A-second",
            ab.Targets.SelectMany(t => t.Shares).Select(Describe).SequenceEqual(["B->1:500000000", "A->2:500000000"]),
            JsonSerializer.Serialize(ab));

        // 2. Criteria order changes the plan deterministically (due-first vs payments-first).
        AllocationPlannerPayer[] payers = [new("P", 200 * M), new("Q", 200 * M)];
        AllocationPlannerTarget[] targets =
            [Request(1, Day24, 400 * M, slots: 2, full: false), Request(2, Day26, 200 * M, slots: 1, full: true)];
        AllocationPlannerOption[] edges = [Edge("P", 1, 200 * M), Edge("Q", 1, 200 * M), Edge("P", 2, 200 * M)];
        var dueFirst = AllocationPlanner.Plan(Input(DefaultOrder, payers, targets, edges));
        Check("criteria-due-first",
            dueFirst.CoveredIrr == 400 * M &&
            dueFirst.Targets.Select(t => t.CoveredIrr).SequenceEqual([400 * M, 0]) &&
            dueFirst.Targets[0].Shares.Select(Describe).SequenceEqual(["P->1:200000000", "Q->1:200000000"]),
            JsonSerializer.Serialize(dueFirst));
        var paymentsFirst = AllocationPlanner.Plan(Input(
            ["MinimumNumberOfPayments", "EarlierDueDate", "Urgency"], payers, targets, edges));
        Check("criteria-payments-first",
            paymentsFirst.CoveredIrr == 400 * M &&
            paymentsFirst.Targets.Select(t => t.Target.Id).SequenceEqual(["2", "1"]) &&
            paymentsFirst.Targets.Select(t => t.CoveredIrr).SequenceEqual([200 * M, 200 * M]) &&
            Describe(paymentsFirst.Targets[0].Shares.Single()) == "P->2:200000000" &&
            Describe(paymentsFirst.Targets[1].Shares.Single()) == "Q->1:200000000" &&
            paymentsFirst.Reasons.Contains("criteria:MinimumNumberOfPayments>EarlierDueDate>Urgency"),
            JsonSerializer.Serialize(paymentsFirst));

        // 3. Equivalent results select the oldest request (CreatedAt then request id).
        var oldest = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("P", 500 * M)],
            [Request(1, Day25, 500 * M, createdAt: T0.AddMinutes(2)), Request(2, Day25, 500 * M, createdAt: T0)],
            [Edge("P", 1, 500 * M), Edge("P", 2, 500 * M)]));
        Check("oldest-request",
            oldest.Targets.Select(t => t.Target.Id).SequenceEqual(["2", "1"]) &&
            oldest.Targets[0].CoveredIrr == 500 * M && oldest.Targets[1].CoveredIrr == 0 &&
            oldest.Targets[0].Shares.Select(Describe).SequenceEqual(["P->2:500000000"]),
            JsonSerializer.Serialize(oldest));

        // 4. Minimum payments: 1 payer (300M) beats 3 payers (100M each) for the same coverage.
        var single = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M), new("B", 100 * M), new("C", 100 * M), new("D", 100 * M)],
            [Request(1, Day25, 300 * M, slots: 3, full: false)],
            [Edge("A", 1, 300 * M), Edge("B", 1, 100 * M), Edge("C", 1, 100 * M), Edge("D", 1, 100 * M)]));
        var three = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("B", 100 * M), new("C", 100 * M), new("D", 100 * M)],
            [Request(1, Day25, 300 * M, slots: 3, full: false)],
            [Edge("B", 1, 100 * M), Edge("C", 1, 100 * M), Edge("D", 1, 100 * M)]));
        Check("fewer-payments-wins",
            single.Payments == 1 && single.Targets[0].Shares.Select(Describe).SequenceEqual(["A->1:300000000"]) &&
            three.Payments == 3 &&
            three.Targets[0].Shares.Select(Describe).SequenceEqual(["B->1:100000000", "C->1:100000000", "D->1:100000000"]),
            JsonSerializer.Serialize(new[] { single, three }));

        // 5. Capacity, slots, floor and shared payer capacity are respected.
        var slots = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M), new("B", 300 * M)],
            [Request(1, Day25, 500 * M, slots: 1, full: false)],
            [Edge("A", 1, 300 * M), Edge("B", 1, 300 * M)]));
        var floor = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 70 * M), new("B", 70 * M)],
            [Request(1, Day25, 100 * M, slots: 2, floor: 60 * M, full: false)],
            [Edge("A", 1, 70 * M), Edge("B", 1, 70 * M)]));
        var below = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 50 * M), new("B", 100 * M)],
            [Request(1, Day25, 100 * M, slots: 2, floor: 60 * M, full: true)],
            [Edge("A", 1, 50 * M), Edge("B", 1, 100 * M)]));
        var shared = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 300 * M)],
            [Request(1, Day25, 200 * M, slots: 1, full: true), Request(2, Day26, 200 * M, slots: 1, full: false)],
            [Edge("A", 1, 300 * M), Edge("A", 2, 300 * M)]));
        Check("slots-limit", slots.CoveredIrr == 300 * M && slots.Payments == 1 &&
            slots.Targets[0].Shares.Select(Describe).SequenceEqual(["A->1:300000000"]), JsonSerializer.Serialize(slots));
        Check("floor-boundary", floor.CoveredIrr == 70 * M &&
            floor.Targets[0].Shares.Select(Describe).SequenceEqual(["A->1:70000000"]), JsonSerializer.Serialize(floor));
        Check("below-floor-ineligible", below.CoveredIrr == 100 * M &&
            below.Targets[0].Shares.Select(Describe).SequenceEqual(["B->1:100000000"]), JsonSerializer.Serialize(below));
        Check("shared-capacity", shared.CoveredIrr == 300 * M &&
            shared.Targets.Select(t => t.CoveredIrr).SequenceEqual([200 * M, 100 * M]), JsonSerializer.Serialize(shared));

        // 6. Existing manager_priority payer is included when feasible (2 shares, 20M + 80M).
        var priority = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("A", 100 * M), new("B", 20 * M, Priority: true)],
            [Request(1, Day25, 100 * M, slots: 5, full: false)],
            [Edge("A", 1, 100 * M), Edge("B", 1, 20 * M)]));
        Check("manager-priority",
            priority.CoveredIrr == 100 * M && priority.Payments == 2 &&
            priority.Targets[0].Shares.Select(Describe).SequenceEqual(["B->1:20000000", "A->1:80000000"]) &&
            priority.Targets[0].Shares[0].Reason == AllocationPlanner.ManagerPriorityReason &&
            priority.Targets[0].Shares[1].Reason == AllocationPlanner.FewestInstructionsReason &&
            priority.Targets[0].Reasons.Contains(AllocationPlanner.ManagerPriorityReason),
            JsonSerializer.Serialize(priority));

        // 7. No valid plan stops: require-full, missing option (unknown balance), filled, no slot.
        var full = AllocationPlanner.Plan(Input(DefaultOrder, [new("A", 300 * M)],
            [Request(1, Day25, 500 * M, slots: 1, full: true)], [Edge("A", 1, 300 * M)]));
        var unknown = AllocationPlanner.Plan(Input(DefaultOrder, [new("A", 500 * M)],
            [Request(1, Day25, 500 * M)], []));
        var filled = AllocationPlanner.Plan(Input(DefaultOrder, [new("A", 500 * M)],
            [Request(1, Day25, 0, full: false)], [Edge("A", 1, 500 * M)]));
        var noSlots = AllocationPlanner.Plan(Input(DefaultOrder, [new("A", 500 * M)],
            [Request(1, Day25, 500 * M, slots: 0, full: false)], [Edge("A", 1, 500 * M)]));
        Check("require-full-no-partial",
            full.CoveredIrr == 0 && full.Payments == 0 && full.Targets[0].Shares.Length == 0 &&
            full.Targets[0].RemainingIrr == 500 * M && full.Targets[0].Reasons.Contains("no_eligible_plan:no_cover"),
            JsonSerializer.Serialize(full));
        Check("unknown-balance-no-allocation",
            unknown.CoveredIrr == 0 && unknown.Payments == 0 && unknown.Targets[0].Shares.Length == 0 &&
            unknown.Reasons.Contains("no_eligible_plan:no_cover"), JsonSerializer.Serialize(unknown));
        Check("filled-request", filled.CoveredIrr == 0 &&
            filled.Targets[0].Reasons.Contains("no_eligible_plan:request_filled"), JsonSerializer.Serialize(filled));
        Check("count-limit", noSlots.CoveredIrr == 0 &&
            noSlots.Targets[0].Reasons.Contains("no_eligible_plan:count_limit"), JsonSerializer.Serialize(noSlots));

        // 8. Obligation tie-break: due instant, CreatedAt, obligation GUID ascending.
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        AllocationPlannerTarget Obligation(Guid id, DateOnly due, DateTimeOffset createdAt) =>
            new(AllocationPlanner.ObligationKind, id.ToString("N"), due, createdAt, 500 * M, 1, 1, true);
        var obligation = AllocationPlanner.Plan(Input(DefaultOrder,
            [new("P", 500 * M)],
            [Obligation(second, Day25, T0), Obligation(first, Day25, T0)],
            [Edge("P", first, 500 * M), Edge("P", second, 500 * M)]));
        Check("obligation-tie-break",
            obligation.Targets.Select(t => t.Target.Id).SequenceEqual([first.ToString("N"), second.ToString("N")]) &&
            obligation.Targets[0].CoveredIrr == 500 * M && obligation.Targets[1].CoveredIrr == 0 &&
            obligation.Targets[0].Shares[0].TargetKind == AllocationPlanner.ObligationKind,
            JsonSerializer.Serialize(obligation));

        // 9. Determinism regardless of input array order.
        AllocationPlannerPayer[] detPayers = [new("A", 500 * M), new("B", 500 * M)];
        AllocationPlannerTarget[] detTargets = [Request(1, Day25, 500 * M), Request(2, Day26, 500 * M)];
        AllocationPlannerOption[] detEdges = [Edge("A", 1, 500 * M), Edge("A", 2, 500 * M), Edge("B", 1, 500 * M)];
        var forward = JsonSerializer.Serialize(AllocationPlanner.Plan(Input(DefaultOrder, detPayers, detTargets, detEdges)));
        var reversed = JsonSerializer.Serialize(AllocationPlanner.Plan(Input(DefaultOrder,
            [.. detPayers.Reverse()], [.. detTargets.Reverse()], [.. detEdges.Reverse()])));
        var rotated = JsonSerializer.Serialize(AllocationPlanner.Plan(Input(DefaultOrder,
            [detPayers[1], detPayers[0]], [detTargets[1], detTargets[0]], [detEdges[2], detEdges[0], detEdges[1]])));
        Check("deterministic-input-order", forward == reversed && forward == rotated);

        // 10. Criteria catalogue validation rejects score/duplicate/unknown and malformed contracts.
        Check("criteria-rejects-score",
            Throws<PilotException>(() => AllocationPlanner.Plan(Input(
                ["CreditScore", "EarlierDueDate", "Urgency"], detPayers, detTargets, detEdges))));
        Check("criteria-rejects-duplicate",
            Throws<PilotException>(() => AllocationPlanner.Plan(Input(
                ["EarlierDueDate", "EarlierDueDate", "Urgency"], detPayers, detTargets, detEdges))));
        Check("criteria-rejects-short",
            Throws<PilotException>(() => AllocationPlanner.Plan(Input(
                ["EarlierDueDate", "Urgency"], detPayers, detTargets, detEdges))));
        Check("contract-rejects-duplicate-target",
            Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
                detPayers, [Request(1, Day25, 500 * M), Request(1, Day25, 500 * M)], detEdges))));
        Check("contract-rejects-duplicate-option",
            Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
                detPayers, detTargets, [detEdges[0], detEdges[0]]))));
        Check("contract-rejects-negative-capacity",
            Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
                [new("A", -1)], detTargets, detEdges))));
        Check("contract-rejects-non-numeric-request-id",
            Throws<ArgumentException>(() => AllocationPlanner.Plan(Input(DefaultOrder,
                detPayers, [new("request", "x", Day25, T0, 500 * M, 1, 1)], detEdges))));

        Console.WriteLine($"HARNESS RESULT passed={passed} failed={failed} total={passed + failed}");
        return failed == 0 ? 0 : 1;
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }
}
