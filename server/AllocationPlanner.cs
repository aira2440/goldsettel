using System.Globalization;

// D02B1A — pure bipartite allocation planner contract (split of D02B1 part 1/2).
//
// Pure deterministic algorithm: no I/O, no clock, no persisted state, no schema and no change to
// the existing greedy allocation callers (D02B1B wires the planner into the proposal path).
// Capacities, slots, per-share floor, require-full requests, manager priority and eligibility
// edges are all supplied by the caller; unknown Kimia capacities are simply absent options and
// are never treated as zero or unlimited (Q-03). No new business limits are introduced (Q-07).
//
// Approved criteria (Q-24, binding for D02A/D02B1/D02B2/D02BU) are reused from D02A:
//   EarlierDueDate          — target due date (DateOnly) ascending;
//   Urgency                 — TehranClock.At(Due, TehranClock.Cutoff) instant ascending;
//   MinimumNumberOfPayments — integer minimal share count ascending (uncoverable ranks last).
// CriteriaOrder is a permutation of exactly those three names, validated by AllocationCriteria.
// Final deterministic tie-breaks (Q-24): requests by oldest request (CreatedAt, then numeric
// request id ascending); obligations by due instant, then CreatedAt, then obligation GUID
// ascending; payers by stable payer id ordinal ascending. Input arrays are canonicalised by
// identity, so the result never depends on dictionary order or parallel execution.
//
// Objective (B-05/Q-24): maximum coverage with minimum number of payments within the approved
// criteria order. Plans are compared lexicographically:
//   1. total covered amount (maximum);
//   2. coverage vector in criteria/tie-break target priority order (lexicographically maximum);
//   3. manager priority inclusion per target in priority order (existing manager_priority policy:
//      an eligible priority payer is included when that keeps the chosen coverage, exactly like
//      the existing single-request greedy path);
//   4. total number of shares/payments (minimum);
//   5. stable assignment tie-break: targets in priority order; per target, shares in choice order
//      (priority first, then payer id ascending): lower choice index first, larger earlier amount
//      first, fewer shares on a higher-priority target first.
//
// The solver is an exact deterministic branch-and-bound over per-target payer supports. For a
// chosen support the coverage is the maximum feasible coverage (min(free, sum of effective
// capacities) constrained by the per-share floor and the slot limit) and the share amounts use
// the existing deterministic greedy fill (each share takes as much as possible while leaving the
// floor for the remaining shares). Instances are the small set of payer accounts and targets of
// one allocation operation; no arbitrary payer/amount/count limit is invented.
sealed record AllocationPlannerPayer(string Payer, long CapacityIrr, bool Priority = false);

// Kind is "request" or "obligation". A request Id is the positive decimal request id; an
// obligation Id is the obligation GUID ("N" format). Slots is the maximum number of shares the
// target accepts (non-split requests: 1), FloorIrr the minimum amount of every share (>= 1) and
// RequireFullCoverage the existing non-split rule: the free amount is covered in full or not at
// all. FreeIrr is the target's free/outstanding amount (never negative).
sealed record AllocationPlannerTarget(string Kind, string Id, DateOnly Due, DateTimeOffset CreatedAt,
    long FreeIrr, int Slots, long FloorIrr, bool RequireFullCoverage = false);

// One eligible payer -> target edge with its per-share capacity cap (already bounded by the
// caller by the payer free balance, the request maximum and policy restrictions). Duplicate
// payer/target options are rejected; a missing option means "not eligible".
sealed record AllocationPlannerOption(string Payer, string TargetId, long CapacityIrr);

sealed record AllocationPlannerInput(string[] CriteriaOrder, AllocationPlannerPayer[] Payers,
    AllocationPlannerTarget[] Targets, AllocationPlannerOption[] Options);

// Reason is the existing D02A share reason token: "manager_priority" or "fewest_instructions".
sealed record AllocationPlannerShare(string Payer, string TargetKind, string TargetId, long AmountIrr,
    string Reason);

sealed record AllocationPlannerTargetPlan(AllocationPlannerTarget Target, long CoveredIrr, long RemainingIrr,
    AllocationPlannerShare[] Shares, string[] Reasons);

sealed record AllocationPlannerPlan(string[] CriteriaOrder, long CoveredIrr, long UncoveredIrr, int Payments,
    AllocationPlannerTargetPlan[] Targets, string[] Reasons);

internal static class AllocationPlanner
{
    internal const string RequestKind = "request";
    internal const string ObligationKind = "obligation";
    internal const string ManagerPriorityReason = "manager_priority";
    internal const string FewestInstructionsReason = "fewest_instructions";

    private const int Uncoverable = int.MaxValue;

    private sealed record Choice(int PayerIndex, string Payer, bool Priority, long Capacity);

    private sealed record Prepared(AllocationPlannerTarget Target, Choice[] Choices, long BestIndependent, int MinPayments);

    private sealed record ShareDraft(int ChoiceIndex, int PayerIndex, long Amount);

    private sealed record Pattern(long Coverage, ShareDraft[] Shares, bool PriorityIncluded);

    // CriteriaOrder is validated with the D02A catalogue (empty/duplicate/unknown/non-permutation
    // and any creditworthiness-score name throw PilotException); malformed planner inputs
    // (duplicate ids, negative/zero floor amounts, duplicate options) throw ArgumentException.
    internal static AllocationPlannerPlan Plan(AllocationPlannerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var criteriaOrder = AllocationCriteria.Validate(input.CriteriaOrder);
        if (input.Payers is null || input.Targets is null || input.Options is null)
            throw new ArgumentException("Allocation planner input arrays are required.");

        var payers = new Dictionary<string, AllocationPlannerPayer>(StringComparer.Ordinal);
        foreach (var payer in input.Payers)
        {
            if (payer is null || string.IsNullOrWhiteSpace(payer.Payer) || payer.CapacityIrr < 0)
                throw new ArgumentException("Invalid allocation planner payer.");
            if (!payers.TryAdd(payer.Payer, payer))
                throw new ArgumentException("Duplicate allocation planner payer.");
        }
        var orderedPayers = payers.Values.OrderBy(payer => payer.Payer, StringComparer.Ordinal).ToArray();
        var payerIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < orderedPayers.Length; index++) payerIndex.Add(orderedPayers[index].Payer, index);

        var targets = new Dictionary<string, AllocationPlannerTarget>(StringComparer.Ordinal);
        var requestIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var obligationIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var target in input.Targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Id) || target.FreeIrr < 0 || target.FloorIrr < 1 || target.Slots < 0)
                throw new ArgumentException("Invalid allocation planner target.");
            if (target.Kind == RequestKind)
            {
                if (!int.TryParse(target.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var requestId) || requestId <= 0)
                    throw new ArgumentException("A request allocation planner target id must be the positive decimal request id.");
                requestIds[target.Id] = requestId;
            }
            else if (target.Kind == ObligationKind)
            {
                if (!Guid.TryParse(target.Id, out var obligationId))
                    throw new ArgumentException("An obligation allocation planner target id must be a GUID.");
                obligationIds[target.Id] = obligationId;
            }
            else
            {
                throw new ArgumentException("Unknown allocation planner target kind.");
            }
            if (!targets.TryAdd(target.Id, target))
                throw new ArgumentException("Duplicate allocation planner target id.");
        }

        var optionCaps = new Dictionary<(int Payer, string Target), long>();
        foreach (var option in input.Options)
        {
            if (option is null || !payerIndex.TryGetValue(option.Payer, out var index) ||
                !targets.ContainsKey(option.TargetId) || option.CapacityIrr < 0)
                throw new ArgumentException("Invalid allocation planner option.");
            if (!optionCaps.TryAdd((index, option.TargetId), option.CapacityIrr))
                throw new ArgumentException("Duplicate allocation planner option.");
        }

        var prepared = new List<Prepared>();
        foreach (var target in targets.Values)
        {
            var choices = new List<Choice>();
            for (var index = 0; index < orderedPayers.Length; index++)
            {
                if (!optionCaps.TryGetValue((index, target.Id), out var cap)) continue;
                var capacity = Math.Min(cap, orderedPayers[index].CapacityIrr);
                // A share must be at least the per-share floor; smaller capacities are not eligible.
                if (capacity < target.FloorIrr) continue;
                choices.Add(new(index, orderedPayers[index].Payer, orderedPayers[index].Priority, capacity));
            }
            // Choice order: manager priority payer first, then stable payer id ascending (canonical
            // payer index is the ordinal payer id order). ChoiceIndex refers to this order.
            choices.Sort((a, b) => a.Priority != b.Priority
                ? (a.Priority ? -1 : 1)
                : a.PayerIndex.CompareTo(b.PayerIndex));
            var choiceArray = choices.ToArray();
            var (best, minPayments) = Independent(target, choiceArray);
            prepared.Add(new(target, choiceArray, best, minPayments));
        }

        prepared.Sort((a, b) => CompareTargets(criteriaOrder, a, b, requestIds, obligationIds));
        if (prepared.Count == 0) return Empty(criteriaOrder, "no_targets");

        var search = new Search(prepared.ToArray(), orderedPayers);
        search.Run();
        var best2 = search.Best;
        if (best2 is null) return Empty(criteriaOrder, NoPlanReason(prepared));

        var results = new AllocationPlannerTargetPlan[prepared.Count];
        var coveredTotal = 0L;
        var uncoveredTotal = 0L;
        var payments = 0;
        var orderText = string.Join(">", criteriaOrder);
        for (var index = 0; index < prepared.Count; index++)
        {
            var target = prepared[index].Target;
            var coverage = best2.Coverage[index];
            var drafts = best2.Shares[index];
            var shares = drafts.Select(draft => new AllocationPlannerShare(
                orderedPayers[draft.PayerIndex].Payer, target.Kind, target.Id, draft.Amount,
                orderedPayers[draft.PayerIndex].Priority ? ManagerPriorityReason : FewestInstructionsReason)).ToArray();
            string[] reasons;
            if (shares.Length > 0)
            {
                reasons =
                [
                    .. shares.Any(share => share.Reason == ManagerPriorityReason) ? new[] { ManagerPriorityReason } : [],
                    "criteria:" + orderText,
                    "minimum_number_of_payments:" + shares.Length.ToString(CultureInfo.InvariantCulture),
                    "maximum_coverage:" + coverage.ToString(CultureInfo.InvariantCulture),
                    "payer_order"
                ];
            }
            else
            {
                reasons = ["criteria:" + orderText, "no_eligible_plan:" + NoPlanReason(target)];
            }
            results[index] = new(target, coverage, target.FreeIrr - coverage, shares, reasons);
            coveredTotal = AddCapped(coveredTotal, coverage);
            uncoveredTotal = AddCapped(uncoveredTotal, target.FreeIrr - coverage);
            payments += shares.Length;
        }
        string[] planReasons = payments > 0
            ?
            [
                "criteria:" + orderText,
                "maximum_coverage:" + coveredTotal.ToString(CultureInfo.InvariantCulture),
                "minimum_number_of_payments:" + payments.ToString(CultureInfo.InvariantCulture),
                "payer_order"
            ]
            : ["criteria:" + orderText, "no_eligible_plan:" + NoPlanReason(prepared)];
        return new(criteriaOrder, coveredTotal, uncoveredTotal, payments, results, planReasons);
    }

    private static AllocationPlannerPlan Empty(string[] criteriaOrder, string reason) =>
        new(criteriaOrder, 0, 0, 0, [], ["criteria:" + string.Join(">", criteriaOrder), "no_eligible_plan:" + reason]);

    // Same "no plan" vocabulary as D02A: request_filled (free == 0), count_limit (no slot), then
    // no_cover for every other reason (no eligible option, floor/below-minimum, full coverage not
    // reachable, capacity insufficient).
    private static string NoPlanReason(AllocationPlannerTarget target) =>
        target.FreeIrr == 0 ? "request_filled" : target.Slots == 0 ? "count_limit" : "no_cover";

    private static string NoPlanReason(IReadOnlyList<Prepared> prepared)
    {
        if (prepared.All(item => item.Target.FreeIrr == 0)) return "request_filled";
        if (prepared.All(item => item.Target.Slots == 0)) return "count_limit";
        return "no_cover";
    }

    // Maximum independent coverage of one target and the minimal integer share count needed to
    // cover it (D02A MinimumNumberOfPayments definition; Uncoverable ranks last via ComparePayments).
    private static (long Coverage, int MinPayments) Independent(AllocationPlannerTarget target, Choice[] choices)
    {
        if (target.FreeIrr == 0) return (0, 0);
        if (target.Slots == 0 || choices.Length == 0) return (0, Uncoverable);
        var capacities = choices.Select(choice => choice.Capacity).OrderByDescending(capacity => capacity).ToArray();
        var limit = Math.Min(target.Slots, capacities.Length);
        var prefix = 0L;
        var coverage = 0L;
        var payments = Uncoverable;
        for (var count = 1; count <= limit; count++)
        {
            prefix = AddCapped(prefix, capacities[count - 1]);
            if (prefix < SaturatingMultiply(target.FloorIrr, count)) continue;
            var candidate = Math.Min(target.FreeIrr, prefix);
            if (target.RequireFullCoverage && candidate < target.FreeIrr) continue;
            if (candidate > coverage)
            {
                coverage = candidate;
                payments = count;
            }
        }
        return coverage < target.FloorIrr ? (0, Uncoverable) : (coverage, payments);
    }

    // Maximum coverage of one target against the currently remaining payer capacities: an upper
    // bound for branch-and-bound and the "alone" best coverage.
    private static long IndependentWithRemaining(Prepared item, long[] remaining)
    {
        var target = item.Target;
        if (target.FreeIrr == 0 || target.Slots == 0 || item.Choices.Length == 0) return 0;
        var capacities = new List<long>(item.Choices.Length);
        foreach (var choice in item.Choices)
        {
            var capacity = Math.Min(choice.Capacity, remaining[choice.PayerIndex]);
            if (capacity >= target.FloorIrr) capacities.Add(capacity);
        }
        if (capacities.Count == 0) return 0;
        capacities.Sort((a, b) => b.CompareTo(a));
        var limit = Math.Min(target.Slots, capacities.Count);
        var prefix = 0L;
        var coverage = 0L;
        for (var count = 1; count <= limit; count++)
        {
            prefix = AddCapped(prefix, capacities[count - 1]);
            if (prefix < SaturatingMultiply(target.FloorIrr, count)) continue;
            var candidate = Math.Min(target.FreeIrr, prefix);
            if (target.RequireFullCoverage && candidate < target.FreeIrr) continue;
            if (candidate > coverage) coverage = candidate;
        }
        return coverage < target.FloorIrr ? 0 : coverage;
    }

    private static int CompareCriterion(string criterion, Prepared a, Prepared b) => criterion switch
    {
        AllocationCriteria.EarlierDueDate => AllocationCriteria.CompareDue(a.Target.Due, b.Target.Due),
        AllocationCriteria.Urgency => AllocationCriteria.CompareUrgency(a.Target.Due, b.Target.Due),
        AllocationCriteria.MinimumNumberOfPayments => AllocationCriteria.ComparePayments(
            a.MinPayments == Uncoverable ? null : a.MinPayments,
            b.MinPayments == Uncoverable ? null : b.MinPayments),
        _ => throw new InvalidOperationException("Unknown allocation criterion.")
    };

    private static int CompareTargets(string[] criteriaOrder, Prepared a, Prepared b,
        Dictionary<string, int> requestIds, Dictionary<string, Guid> obligationIds)
    {
        foreach (var criterion in criteriaOrder)
        {
            var compare = CompareCriterion(criterion, a, b);
            if (compare != 0) return compare;
        }
        if (a.Target.Kind != b.Target.Kind)
            return a.Target.Kind == RequestKind ? -1 : 1;
        if (a.Target.Kind == RequestKind)
        {
            var created = a.Target.CreatedAt.CompareTo(b.Target.CreatedAt);
            if (created != 0) return created;
            var requestId = requestIds[a.Target.Id].CompareTo(requestIds[b.Target.Id]);
            if (requestId != 0) return requestId;
            return string.CompareOrdinal(a.Target.Id, b.Target.Id);
        }
        var urgency = AllocationCriteria.CompareUrgency(a.Target.Due, b.Target.Due);
        if (urgency != 0) return urgency;
        var createdObligation = a.Target.CreatedAt.CompareTo(b.Target.CreatedAt);
        if (createdObligation != 0) return createdObligation;
        var obligationId = obligationIds[a.Target.Id].CompareTo(obligationIds[b.Target.Id]);
        if (obligationId != 0) return obligationId;
        return string.CompareOrdinal(a.Target.Id, b.Target.Id);
    }

    private static long SaturatingMultiply(long value, long factor) =>
        factor != 0 && value > long.MaxValue / factor ? long.MaxValue : value * factor;

    private static long AddCapped(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    private sealed class Search
    {
        private readonly Prepared[] targets;
        private readonly AllocationPlannerPayer[] payers;
        private readonly long[] remaining;
        private readonly long[] coverage;
        private readonly bool[] prioritySatisfied;
        private readonly ShareDraft[][] shares;
        private long total;
        private int payments;

        internal sealed record BestPlan(long Total, long[] Coverage, bool[] PrioritySatisfied, int Payments,
            ShareDraft[][] Shares);

        internal BestPlan? Best { get; private set; }

        internal Search(Prepared[] targets, AllocationPlannerPayer[] payers)
        {
            this.targets = targets;
            this.payers = payers;
            remaining = payers.Select(payer => payer.CapacityIrr).ToArray();
            coverage = new long[targets.Length];
            prioritySatisfied = new bool[targets.Length];
            shares = new ShareDraft[targets.Length][];
            for (var index = 0; index < targets.Length; index++) shares[index] = [];
        }

        internal void Run() => Visit(0);

        private void Visit(int index)
        {
            if (index == targets.Length)
            {
                Consider();
                return;
            }
            if (Best is not null)
            {
                var bound = total;
                for (var next = index; next < targets.Length; next++)
                    bound = AddCapped(bound, IndependentWithRemaining(targets[next], remaining));
                if (bound < Best.Total) return;
                if (bound == Best.Total && !PrefixAtLeastBest(index)) return;
            }
            var item = targets[index];
            var patterns = Patterns(item);
            foreach (var pattern in patterns)
            {
                foreach (var share in pattern.Shares) remaining[share.PayerIndex] -= share.Amount;
                coverage[index] = pattern.Coverage;
                prioritySatisfied[index] = !HasPriorityChoice(item) || pattern.Coverage == 0 || pattern.PriorityIncluded;
                shares[index] = pattern.Shares;
                total += pattern.Coverage;
                payments += pattern.Shares.Length;
                Visit(index + 1);
                total -= pattern.Coverage;
                payments -= pattern.Shares.Length;
                shares[index] = [];
                coverage[index] = 0;
                foreach (var share in pattern.Shares) remaining[share.PayerIndex] += share.Amount;
            }
        }

        private static bool HasPriorityChoice(Prepared item) => item.Choices.Any(choice => choice.Priority);

        // Enumerates the deterministic patterns of one target against the current remaining payer
        // capacities: every payer support within the slot limit (plus the uncovered pattern). For a
        // support, each share is at least the floor and the canonical greedy fill gives earlier
        // choice-order payers as much as possible while leaving the floor for the rest, exactly
        // like the existing single-request share construction.
        private List<Pattern> Patterns(Prepared item)
        {
            var target = item.Target;
            var choices = item.Choices;
            var floor = target.FloorIrr;
            var patterns = new List<Pattern> { new(0, [], false) };
            if (target.FreeIrr == 0 || target.Slots == 0 || choices.Length == 0) return patterns;
            var usable = new List<int>();
            for (var choiceIndex = 0; choiceIndex < choices.Length; choiceIndex++)
            {
                var capacity = Math.Min(choices[choiceIndex].Capacity, remaining[choices[choiceIndex].PayerIndex]);
                if (capacity >= floor) usable.Add(choiceIndex);
            }
            var limit = Math.Min(target.Slots, usable.Count);
            if (limit <= 0) return patterns;
            EvaluateChosen([], 0);
            patterns.Sort((a, b) => ComparePatterns(a, b));
            return patterns;

            // Enumerates every payer support (chosen choice indices in ascending choice order) up
            // to the slot limit; no bitmask/parallel order and no arbitrary payer-count limit.
            void EvaluateChosen(List<int> chosen, int start)
            {
                if (chosen.Count > 0) Evaluate(chosen);
                if (chosen.Count == limit) return;
                for (var index = start; index < usable.Count; index++)
                {
                    chosen.Add(usable[index]);
                    EvaluateChosen(chosen, index + 1);
                    chosen.RemoveAt(chosen.Count - 1);
                }
            }

            void Evaluate(List<int> chosen)
            {
                var count = chosen.Count;
                var effective = new long[count];
                var sum = 0L;
                for (var member = 0; member < count; member++)
                {
                    effective[member] = Math.Min(choices[chosen[member]].Capacity, remaining[choices[chosen[member]].PayerIndex]);
                    sum = AddCapped(sum, effective[member]);
                }
                if (sum < SaturatingMultiply(floor, count)) return;
                var candidateCoverage = Math.Min(target.FreeIrr, sum);
                if (candidateCoverage < SaturatingMultiply(floor, count)) return;
                if (target.RequireFullCoverage && candidateCoverage < target.FreeIrr) return;
                var drafts = new ShareDraft[count];
                var left = candidateCoverage;
                for (var member = 0; member < count; member++)
                {
                    var rest = count - 1 - member;
                    var reserve = SaturatingMultiply(floor, rest);
                    var room = left > reserve ? left - reserve : 0;
                    var amount = Math.Min(effective[member], room);
                    if (amount < floor || amount <= 0) return;
                    drafts[member] = new(chosen[member], choices[chosen[member]].PayerIndex, amount);
                    left -= amount;
                }
                if (left != 0) return;
                var priorityIncluded = drafts.Any(draft => choices[draft.ChoiceIndex].Priority);
                patterns.Add(new(candidateCoverage, drafts, priorityIncluded));
            }
        }

        private static int ComparePatterns(Pattern a, Pattern b)
        {
            if (a.Coverage != b.Coverage) return b.Coverage.CompareTo(a.Coverage);
            if (a.Shares.Length != b.Shares.Length) return a.Shares.Length.CompareTo(b.Shares.Length);
            for (var index = 0; index < a.Shares.Length; index++)
            {
                if (a.Shares[index].ChoiceIndex != b.Shares[index].ChoiceIndex)
                    return a.Shares[index].ChoiceIndex.CompareTo(b.Shares[index].ChoiceIndex);
                if (a.Shares[index].Amount != b.Shares[index].Amount)
                    return b.Shares[index].Amount.CompareTo(a.Shares[index].Amount);
            }
            return 0;
        }

        private bool PrefixAtLeastBest(int index)
        {
            for (var position = 0; position < index; position++)
            {
                if (coverage[position] != Best!.Coverage[position]) return coverage[position] > Best.Coverage[position];
            }
            return true;
        }

        private void Consider()
        {
            if (Best is not null && CompareWithBest() <= 0) return;
            var copyShares = new ShareDraft[shares.Length][];
            for (var index = 0; index < shares.Length; index++) copyShares[index] = shares[index].ToArray();
            Best = new(total, coverage.ToArray(), prioritySatisfied.ToArray(), payments, copyShares);
        }

        private int CompareWithBest()
        {
            if (Best is null) return 1;
            if (total != Best.Total) return total.CompareTo(Best.Total);
            for (var index = 0; index < targets.Length; index++)
            {
                if (coverage[index] != Best.Coverage[index]) return coverage[index].CompareTo(Best.Coverage[index]);
            }
            for (var index = 0; index < targets.Length; index++)
            {
                if (prioritySatisfied[index] != Best.PrioritySatisfied[index])
                    return prioritySatisfied[index] ? 1 : -1;
            }
            if (payments != Best.Payments) return Best.Payments.CompareTo(payments);
            for (var index = 0; index < targets.Length; index++)
            {
                var current = shares[index];
                var other = Best.Shares[index];
                var shared = Math.Min(current.Length, other.Length);
                for (var position = 0; position < shared; position++)
                {
                    if (current[position].ChoiceIndex != other[position].ChoiceIndex)
                        return other[position].ChoiceIndex.CompareTo(current[position].ChoiceIndex);
                    if (current[position].Amount != other[position].Amount)
                        return current[position].Amount.CompareTo(other[position].Amount);
                }
                if (current.Length != other.Length) return other.Length.CompareTo(current.Length);
            }
            return 0;
        }
    }
}
