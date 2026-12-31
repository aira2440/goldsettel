using System.Globalization;

sealed record AllocationProposalInput(string? Method = null, Dictionary<string, long>? SnapshotVersions = null);
sealed record AllocationVersions(int RequestVersion, long PolicyVersion, Dictionary<string, long> Snapshots, long CriteriaVersion = 0);
sealed record AllocationReserveInput(Guid PlanId, AllocationVersions Versions, Guid Key);
sealed class AllocationConflict : Exception;

// Each share is a bilateral hold. S15 can release only a verified unused remainder.
// The verified payment history is supplied by the accounting consumer (S18).
sealed record AllocationApplication(string OperationKey, long AmountIrr, string? CorrectionKey = null);
sealed record AllocationShare(int OrderId, string Payer, long ChatId, int Binding, long AmountIrr,
    long RemainingIrr, long SnapshotVersion, DateTimeOffset SnapshotAsOf, string Reason,
    AllocationApplication[]? Verified = null, long ReleasedIrr = 0, string[]? Reasons = null);
sealed record AllocationReservation(Guid PlanId, Guid Key, long Actor, int RequestId, int AccountVersion,
    DateOnly Due, string? Method, AllocationVersions Versions, AllocationShare[] Shares, DateTimeOffset At);

sealed partial class Pilot
{
    private readonly Dictionary<int, AllocationPlan> allocationPlans = [];
    private readonly bool allocationEnabled;
    private sealed record AllocationBasis(ReceiveRequest Request, Incoming Source, long Policy, DateOnly Due, string? Method,
        BindingVersion[] Payers, long CriteriaVersion, string[] CriteriaOrder);
    private sealed record AllocationQuote(BindingVersion Binding, KimiaSnapshot? Snapshot, long Free, long Capacity, bool Priority, string Reason);
    private sealed record AllocationPlan(Guid Id, AllocationBasis Basis, AllocationVersions Versions, AllocationShare[] Shares);
    // D02A preview decision: every candidate is ordered by the approved CriteriaOrder lexicographically
    // and then by the documented deterministic tie-breaks (oldest request; obligation due instant,
    // creation timestamp, id; payer id). The assignment optimizer itself is D02B1.
    private sealed record AllocationDecisionCandidate(string Kind, DateOnly Due, DateTimeOffset CreatedAt,
        int? RequestId, Guid? ObligationId, string? Customer, string? Side, long? OpenIrr, long? FreeIrr,
        long? CoverageIrr, int? Payments);

    private AllocationBasis AllocationContext(StaffAccount actor, int id, string? method)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
        var request = state.ReceiveRequests.FirstOrDefault(row => row.Id == id) ?? throw new ScopeDenied();
        var source = ReceiveSource(actor, request.MessageId);
        if (!allocationEnabled) throw new PilotException("تخصیص متوقف است.");
        RequireActive(request.IntroducingCustomer);
        var revision = request.Revisions[^1];
        var account = request.Accounts[^1];
        if (request.Status != "approved" || revision.SourceRevision != source.Revision ||
            account.Version != revision.AccountVersion || !account.Complete || source.Quarantined ||
            !request.Approvals.Any(approval => approval.AccountVersion == account.Version && approval.SourceRevision == source.Revision) ||
            !Bound(source.ChatId, source.Customer, source.Binding))
            throw new PilotException("درخواست یا نسخهٔ حساب برای رزرو معتبر نیست.");
        if (method?.Length > 512 || revision.Limits.Method is { Length: > 0 } required && required != method)
            throw new PilotException("روش پرداخت با محدودیت درخواست سازگار نیست.");
        var (_, due) = EffectiveRequestPolicies(new(request.IntroducingCustomer, revision.Due, id), clock.GetUtcNow());
        var telegram = state.Bindings
            .Where(binding => binding.Customer != request.IntroducingCustomer && CustomerActive(binding.Customer) && Bound(binding.ChatId, binding.Customer, binding.Version))
            .ToArray();
        // Keep the existing Telegram selection for linked customers. Offer the app channel
        // only for a customer without a current Telegram route, once per Kimia code.
        var app = appSimulationEnabled ? appAccounts.Where(a => a.KimiaCode != request.IntroducingCustomer &&
            AppAccountCurrent(a) && !telegram.Any(b => b.Customer == a.KimiaCode)).Select(AppBinding) : [];
        var payers = telegram.Concat(app).OrderBy(binding => binding.Customer, StringComparer.Ordinal).ToArray();
        // Q-24: without approved criteria settings the preview stops and reports; no default order is invented.
        var criteria = RequiredAllocationCriteria();
        return new(request, source, PolicyVersion, due, method, payers, criteria.Version, criteria.CriteriaOrder);
    }

    private static bool SameAllocationBasis(AllocationBasis old, AllocationBasis current) =>
        old.Request.Id == current.Request.Id && old.Request.Revisions[^1].Version == current.Request.Revisions[^1].Version &&
        old.Source.Binding == current.Source.Binding && old.Policy == current.Policy && old.Due == current.Due &&
        old.CriteriaVersion == current.CriteriaVersion &&
        old.CriteriaOrder.SequenceEqual(current.CriteriaOrder, StringComparer.Ordinal) &&
        old.Payers.SequenceEqual(current.Payers);

    private (long Free, int Slots) RequestCapacity(ReceiveRequest request)
    {
        var revision = request.Revisions[^1];
        var shares = state.Allocations.Where(item => item.RequestId == request.Id).SelectMany(item => item.Shares).ToArray();
        // Verified + open equals the original held amount minus verified release.
        var used = shares.Sum(share => share.AmountIrr - share.ReleasedIrr);
        var usedSlots = shares.Count(share => share.AmountIrr != share.ReleasedIrr);
        var slots = revision.Limits.Split ? revision.Limits.Count ?? int.MaxValue : 1;
        return (Math.Max(0, revision.TotalIrr - used), Math.Max(0, slots - usedSlots));
    }

    private long? PayerCapacity(KimiaSnapshot snapshot)
    {
        if (snapshot.CashIrr is not long cash) return null;
        var remaining = Math.Max(0, cash);
        foreach (var reservation in state.Allocations.Where(item => item.Due == snapshot.Due.TehranDate))
        foreach (var share in reservation.Shares.Where(item => item.Payer == snapshot.Customer && item.ReleasedIrr != item.AmountIrr))
        {
            if (share.SnapshotVersion > snapshot.Version) return null;
            var verified = share.Verified ?? [];
            if (verified.Length > 0 && snapshot.ReflectedOperationKeys is null) return null;
            var reflected = verified.Where(item => item.CorrectionKey is null && snapshot.ReflectedOperationKeys!.Contains(item.OperationKey, StringComparer.Ordinal))
                .Sum(item => item.AmountIrr);
            remaining = Math.Max(0, remaining - (share.AmountIrr - share.ReleasedIrr - reflected));
        }
        return remaining;
    }

    private AllocationQuote Quote(AllocationBasis basis, BindingVersion payer,
        (KimiaSnapshot? Snapshot, string Status) reading, DateTimeOffset now)
    {
        var revision = basis.Request.Revisions[^1];
        var floor = revision.Limits.MinimumIrr ?? 1;
        var candidate = new PolicyCandidate(PolicyStage.Allocation, basis.Request.Id, revision.Version,
            payer.Customer, payer.ChatId, payer.Version, floor);
        var (hold, due, priority, policies) = CheckCandidate(candidate, now);
        var snapshot = reading.Snapshot;
        AllocationQuote Unavailable(string reason) => new(payer, snapshot, 0, 0, false, reason);
        if (hold is not null) return Unavailable(hold.Reason);
        if (basis.Payers.Count(binding => binding.Customer == payer.Customer) != 1)
            return Unavailable("ambiguous_destination");
        if (Closed(due) || now >= TehranClock.At(due, TehranClock.Cutoff)) return Unavailable("deadline");
        if (snapshot is null || snapshot.Due.TehranDate != due) return Unavailable("snapshot_" + reading.Status);
        if (!SnapshotFresh(snapshot, now)) return Unavailable("snapshot_stale");
        if (snapshot.CashIrr is null) return Unavailable("balance_unknown");
        if (PayerCapacity(snapshot) is not long free) return Unavailable("reflection_unknown");
        var maximum = Math.Min(free, revision.Limits.MaximumIrr ?? long.MaxValue);
        foreach (var policy in policies.Where(item => item.Rule.Action == PolicyAction.Restrictions))
        {
            // S03 exposes no independent credit. An active credit constraint needs review.
            if (policy.Rule.MinimumCreditIrr is not null) return Unavailable("explicit_restriction");
            maximum = Math.Min(maximum, PolicyAmount(policy.Rule.MaximumIrr, false) ?? long.MaxValue);
        }
        return new(payer, snapshot, free, maximum, priority, maximum >= floor ? "eligible" : "balance_insufficient");
    }

    private static long Covered(IEnumerable<AllocationQuote> eligible, int slots, long target)
    {
        var remaining = target;
        foreach (var quote in eligible.OrderByDescending(row => row.Capacity).Take(slots))
            remaining -= Math.Min(remaining, quote.Capacity);
        return target - remaining;
    }

    private static bool CanCover(AllocationQuote[] choices, int count, long target, long floor, bool priority)
    {
        if (!priority) return Covered(choices, count, target) == target;
        var available = Math.Min(choices[0].Capacity, target - floor * (count - 1));
        return available >= floor && Covered(choices.Skip(1), count - 1, target - available) == target - available;
    }

    private static AllocationShare[] PlanShares(AllocationBasis basis, AllocationQuote[] quotes, long free, int slots)
    {
        var limits = basis.Request.Revisions[^1].Limits;
        var floor = limits.MinimumIrr ?? 1;
        var choices = quotes.Where(quote => quote.Reason == "eligible").OrderByDescending(quote => quote.Priority).ToArray();
        var maximumCount = (int)Math.Min(Math.Min(slots, choices.Length), free / floor);
        var target = Covered(choices, maximumCount, free);
        if (target < floor || !limits.Split && target != free) return [];
        var priority = choices.FirstOrDefault(quote => quote.Priority);
        var mustIncludePriority = priority is not null && choices.Length > 0 &&
            Covered(choices.Skip(1), maximumCount - 1, target - Math.Min(priority.Capacity, target)) ==
                target - Math.Min(priority.Capacity, target);
        var count = 1;
        while (!CanCover(choices, count, target, floor, mustIncludePriority)) count++;
        List<AllocationShare> shares = [];
        for (var index = 0; index < choices.Length && count > 0; index++)
        {
            var quote = choices[index];
            var rest = choices.Skip(index + 1).ToArray();
            if (rest.Length < count - 1) break;
            var amount = Math.Min(quote.Capacity, target - floor * (count - 1));
            if (Covered(rest, count - 1, target - amount) != target - amount) continue;
            shares.Add(new(0, quote.Binding.Customer, quote.Binding.ChatId, quote.Binding.Version, amount, quote.Free - amount,
                quote.Snapshot!.Version, quote.Snapshot.AsOf, quote.Priority ? "manager_priority" : "fewest_instructions"));
            target -= amount;
            count--;
        }
        if (target != 0) throw new InvalidOperationException("Allocation plan did not cover its computed target.");
        // B-05/Q-24 objective: maximum coverage with the minimum number of payer shares; the approved
        // criteria order and the stable payer/account id tie-break are recorded on every share reason.
        var orderText = string.Join(">", basis.CriteriaOrder);
        var coverage = shares.Sum(share => share.AmountIrr);
        var shareCount = shares.Count.ToString(CultureInfo.InvariantCulture);
        var coverageText = coverage.ToString(CultureInfo.InvariantCulture);
        return shares.Select(share => share with
        {
            Reasons = [.. share.Reason == "manager_priority" ? new[] { "manager_priority" } : [],
                "criteria:" + orderText,
                "minimum_number_of_payments:" + shareCount,
                "maximum_coverage:" + coverageText,
                "payer_order"]
        }).ToArray();
    }

    // Minimal integer share count needed to cover target from the eligible payer capacities within
    // the request slot limit and the per-share minimum floor. null means not coverable.
    private static int? MinimalPayments(AllocationQuote[] choices, int slots, long floor, long target)
    {
        if (target <= 0) return 0;
        var capacities = choices.Select(quote => quote.Capacity).OrderByDescending(capacity => capacity).ToArray();
        long sum = 0;
        for (var count = 1; count <= Math.Min(slots, capacities.Length); count++)
        {
            if (floor <= 0 || target / count < floor) return null;
            sum += capacities[count - 1];
            if (sum >= target) return count;
        }
        return null;
    }

    private static int CompareAllocationCriterion(string criterion, AllocationDecisionCandidate a, AllocationDecisionCandidate b) =>
        criterion switch
        {
            AllocationCriteria.EarlierDueDate => AllocationCriteria.CompareDue(a.Due, b.Due),
            AllocationCriteria.Urgency => AllocationCriteria.CompareUrgency(a.Due, b.Due),
            AllocationCriteria.MinimumNumberOfPayments => AllocationCriteria.ComparePayments(a.Payments, b.Payments),
            _ => throw new InvalidOperationException("Unknown allocation criterion.")
        };

    // Deterministic tie-breaks after the approved criteria order (Q-24): within a request obligations
    // by earlier due instant, then obligation creation timestamp, then obligation id ascending; between
    // equivalent requests the oldest request (earlier request creation timestamp, then request id
    // ascending). Payers use the stable payer/account id ascending order in the quote/plan path.
    private static (int Compare, string Deciding) TieBreakAllocationDecision(AllocationDecisionCandidate a, AllocationDecisionCandidate b)
    {
        if (a.Kind == "obligation")
        {
            var dueInstant = AllocationCriteria.CompareUrgency(a.Due, b.Due);
            if (dueInstant != 0) return (dueInstant, "tie_break:obligation_due_instant");
            var created = a.CreatedAt.CompareTo(b.CreatedAt);
            if (created != 0) return (created, "tie_break:obligation_created");
            return ((a.ObligationId ?? Guid.Empty).CompareTo(b.ObligationId ?? Guid.Empty), "tie_break:obligation_id");
        }
        var requestCreated = a.CreatedAt.CompareTo(b.CreatedAt);
        if (requestCreated != 0) return (requestCreated, "tie_break:oldest_request");
        return ((a.RequestId ?? 0).CompareTo(b.RequestId ?? 0), "tie_break:oldest_request_id");
    }

    private static (int Compare, string Deciding) CompareAllocationDecision(string[] criteriaOrder,
        AllocationDecisionCandidate a, AllocationDecisionCandidate b)
    {
        foreach (var criterion in criteriaOrder)
        {
            var compare = CompareAllocationCriterion(criterion, a, b);
            if (compare != 0) return (compare, criterion);
        }
        return TieBreakAllocationDecision(a, b);
    }

    private static string[] ExplainAllocationDecision(string[] criteriaOrder, AllocationDecisionCandidate a, AllocationDecisionCandidate b)
    {
        var reasons = new List<string>();
        foreach (var criterion in criteriaOrder)
        {
            if (CompareAllocationCriterion(criterion, a, b) != 0)
            {
                reasons.Add(criterion + ":decided");
                return [.. reasons];
            }
            reasons.Add(criterion + ":tied");
        }
        reasons.Add(TieBreakAllocationDecision(a, b).Deciding);
        return [.. reasons];
    }

    private static (List<AllocationDecisionCandidate> Ordered, List<(string Deciding, string[] Reasons)> Explained) OrderAllocationDecisions(
        string[] criteriaOrder, IEnumerable<AllocationDecisionCandidate> candidates)
    {
        var ordered = candidates.ToList();
        ordered.Sort((a, b) =>
        {
            var compare = CompareAllocationDecision(criteriaOrder, a, b).Compare;
            return compare != 0 ? compare : string.CompareOrdinal(a.Kind, b.Kind);
        });
        var explained = new List<(string Deciding, string[] Reasons)>();
        for (var index = 0; index < ordered.Count; index++)
        {
            if (ordered.Count == 1)
            {
                explained.Add(("sole_candidate", [.. criteriaOrder.Select(criterion => criterion + ":sole_candidate")]));
                continue;
            }
            var next = index < ordered.Count - 1 ? ordered[index + 1] : ordered[index - 1];
            var deciding = CompareAllocationDecision(criteriaOrder, ordered[index], next).Deciding;
            explained.Add((deciding, ExplainAllocationDecision(criteriaOrder, ordered[index], next)));
        }
        return (ordered, explained);
    }

    // Deterministic preview decisions: the introducing customer's approved requests and open
    // obligations ordered by the approved CriteriaOrder and the documented tie-breaks. Sibling
    // requests are measured against the current request's eligible payer quote set (same payer pool;
    // no extra balance read outside the operation's due). The assignment optimizer is D02B1.
    private object AllocationDecisions(AllocationBasis basis, AllocationQuote[] quotes, long free, int slots, DateTimeOffset now)
    {
        var choices = quotes.Where(quote => quote.Reason == "eligible").OrderByDescending(quote => quote.Priority)
            .ThenBy(quote => quote.Binding.Customer, StringComparer.Ordinal).ToArray();
        var request = basis.Request;
        var limits = request.Revisions[^1].Limits;
        var floor = limits.MinimumIrr ?? 1;
        var requestCandidates = new List<AllocationDecisionCandidate>();
        foreach (var row in state.ReceiveRequests.Where(row => row.IntroducingCustomer == request.IntroducingCustomer && row.Status == "approved"))
        {
            var (rowFree, rowSlots) = RequestCapacity(row);
            var rowRevision = row.Revisions[^1];
            var (_, rowDue) = EffectiveRequestPolicies(new(row.IntroducingCustomer, rowRevision.Due, row.Id), now);
            var rowFloor = rowRevision.Limits.MinimumIrr ?? 1;
            var rowCount = (int)Math.Min(Math.Min(rowSlots, choices.Length), rowFloor <= 0 ? 0 : rowFree / rowFloor);
            var coverage = Covered(choices, rowCount, rowFree);
            requestCandidates.Add(new("request", rowDue, row.Revisions[0].At, row.Id, null, row.IntroducingCustomer,
                null, null, rowFree, coverage, MinimalPayments(choices, rowSlots, rowFloor, coverage)));
        }
        var obligationCandidates = new List<AllocationDecisionCandidate>();
        foreach (var obligation in state.Obligations.Where(item => item.Customer == request.IntroducingCustomer && item.OpenIrr > 0))
        {
            var target = Math.Min(obligation.OpenIrr, free);
            obligationCandidates.Add(new("obligation", obligation.Due, obligation.CreatedAt ?? DateTimeOffset.MinValue,
                null, obligation.Id, obligation.Customer, obligation.Side, obligation.OpenIrr, null, null,
                MinimalPayments(choices, slots, floor, target)));
        }
        var (requests, requestReasons) = OrderAllocationDecisions(basis.CriteriaOrder, requestCandidates);
        var (obligations, obligationReasons) = OrderAllocationDecisions(basis.CriteriaOrder, obligationCandidates);
        return new
        {
            requests = requests.Select((item, index) => new
            {
                requestId = item.RequestId, item.Due, freeIrr = IrrText(item.FreeIrr ?? 0),
                coverageIrr = IrrText(item.CoverageIrr ?? 0), item.Payments, prioritized = index == 0,
                decidingCriterion = requestReasons[index].Deciding, reasons = requestReasons[index].Reasons
            }).ToArray(),
            obligations = obligations.Select((item, index) => new
            {
                obligationId = item.ObligationId, item.Customer, item.Side, item.Due,
                dueInstant = TehranClock.At(item.Due, TehranClock.Cutoff), openIrr = IrrText(item.OpenIrr ?? 0),
                item.Payments, prioritized = index == 0, decidingCriterion = obligationReasons[index].Deciding,
                reasons = obligationReasons[index].Reasons
            }).ToArray()
        };
    }

    private async Task<(KimiaSnapshot? Snapshot, string Status)[]> ReadAllocationBalances(
        AllocationBasis basis, BindingVersion[] payers, CancellationToken ct) =>
        await Task.WhenAll(payers.Select(payer => ReadBalance(payer.Customer, new(basis.Due, KimiaAsset.Cash), ct)));

    internal async Task<object> ProposeAllocations(StaffAccount actor, int id, AllocationProposalInput input, CancellationToken ct)
    {
        AllocationBasis basis;
        lock (gate) basis = AllocationContext(actor, id, input.Method?.Trim());
        var balances = await ReadAllocationBalances(basis, basis.Payers, ct);
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            var current = AllocationContext(actor, id, basis.Method);
            if (!SameAllocationBasis(basis, current)) throw new AllocationConflict();
            var now = clock.GetUtcNow();
            var candidates = basis.Payers.Select((payer, index) => Quote(current, payer, balances[index], now)).ToArray();
            if (input.SnapshotVersions is { } expected &&
                expected.Any(pair => !candidates.Any(quote => quote.Binding.Customer == pair.Key && quote.Snapshot?.Version == pair.Value)))
                throw new AllocationConflict();
            var (free, slots) = RequestCapacity(current.Request);
            var shares = PlanShares(current, candidates, free, slots);
            var versions = new AllocationVersions(current.Request.Revisions[^1].Version, current.Policy,
                shares.ToDictionary(share => share.Payer, share => share.SnapshotVersion, StringComparer.Ordinal),
                current.CriteriaVersion);
            var plan = new AllocationPlan(Guid.NewGuid(), current, versions, shares);
            allocationPlans.Remove(id);
            if (shares.Length > 0) allocationPlans[id] = plan;
            var decisions = AllocationDecisions(current, candidates, free, slots, now);
            var orderText = string.Join(">", current.CriteriaOrder);
            var covered = shares.Sum(share => share.AmountIrr);
            string[] planReasons = shares.Length > 0
                ? ["criteria:" + orderText, "maximum_coverage:" + covered.ToString(CultureInfo.InvariantCulture),
                    "minimum_number_of_payments:" + shares.Length.ToString(CultureInfo.InvariantCulture), "payer_order"]
                : ["criteria:" + orderText, "no_eligible_plan:" + (free == 0 ? "request_filled" : slots == 0 ? "count_limit" : "no_cover")];
            return new
            {
                planId = shares.Length == 0 ? (Guid?)null : plan.Id, versions,
                criteriaVersion = current.CriteriaVersion, criteriaOrder = current.CriteriaOrder,
                reasons = planReasons, current.Due,
                reason = free == 0 ? "request_filled" : slots == 0 ? "count_limit" : null,
                freeIrr = IrrText(free), freeToman = TomanText(free), remainingToman = TomanText(free - covered),
                shares = shares.Select(AllocationShareView),
                candidates = candidates.DistinctBy(quote => quote.Binding.Customer).Select(quote => new { payer = quote.Binding.Customer, reason = quote.Reason,
                    remainingToman = quote.Reason is "eligible" or "balance_insufficient" ? TomanText(quote.Free) : null,
                    reasons = new[] { quote.Reason } }),
                decisions
            };
        }
    }

    private static string IrrText(long amount) => amount.ToString(CultureInfo.InvariantCulture);
    private static string TomanText(long amount) => (amount / 10m).ToString(CultureInfo.InvariantCulture);
    private static object AllocationShareView(AllocationShare share) => new
    {
        share.OrderId, share.Payer, amountIrr = IrrText(share.AmountIrr), amountToman = TomanText(share.AmountIrr),
        remainingToman = TomanText(share.RemainingIrr), share.Reason, share.SnapshotVersion, share.SnapshotAsOf,
        reasons = share.Reasons ?? [share.Reason]
    };

    private static bool VersionMatch(AllocationVersions expected, AllocationVersions actual) =>
        expected.RequestVersion == actual.RequestVersion && expected.PolicyVersion == actual.PolicyVersion &&
        expected.CriteriaVersion == actual.CriteriaVersion &&
        expected.Snapshots is not null && expected.Snapshots.Count == actual.Snapshots.Count &&
        actual.Snapshots.All(pair => expected.Snapshots.TryGetValue(pair.Key, out var version) && version == pair.Value);

    private AllocationReservation? ReplayAllocation(StaffAccount actor, int id, AllocationReserveInput input)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
        if (input.Key == Guid.Empty || input.PlanId == Guid.Empty || input.Versions is null)
            throw new PilotException("شناسهٔ برنامه، کلید رزرو و نسخه‌ها لازم‌اند.");
        var previous = state.Allocations.FirstOrDefault(item => item.Key == input.Key);
        if (previous is not null && (previous.Actor != actor.TelegramId || previous.RequestId != id ||
            previous.PlanId != input.PlanId || !VersionMatch(input.Versions, previous.Versions)))
            throw new AllocationConflict();
        return previous;
    }

    internal async Task<object> ReserveAllocations(StaffAccount actor, int id, AllocationReserveInput input, CancellationToken ct)
    {
        AllocationPlan plan;
        BindingVersion[] payers;
        lock (gate)
        {
            if (ReplayAllocation(actor, id, input) is { } replay) return ReservationView(replay);
            if (!allocationPlans.TryGetValue(id, out plan!) || plan.Id != input.PlanId ||
                !VersionMatch(input.Versions, plan.Versions) || !SameAllocationBasis(plan.Basis, AllocationContext(actor, id, plan.Basis.Method)))
                throw new AllocationConflict();
            payers = plan.Shares.Select(share => plan.Basis.Payers.Single(payer => payer.Customer == share.Payer)).ToArray();
        }
        var balances = await ReadAllocationBalances(plan.Basis, payers, ct);
        // The Pilot gate serializes both sides and RuntimeStore's PG lease prevents another writer.
        lock (gate)
        {
            if (ReplayAllocation(actor, id, input) is { } replay) return ReservationView(replay);
            ct.ThrowIfCancellationRequested();
            var basis = AllocationContext(actor, id, plan.Basis.Method);
            var (free, slots) = RequestCapacity(basis.Request);
            var total = plan.Shares.Sum(share => share.AmountIrr);
            if (!allocationPlans.TryGetValue(id, out var current) || current.Id != plan.Id ||
                !SameAllocationBasis(plan.Basis, basis) || total > free || plan.Shares.Length > slots ||
                !basis.Request.Revisions[^1].Limits.Split && total != free)
                throw new AllocationConflict();
            var now = clock.GetUtcNow();
            var shares = new List<AllocationShare>(plan.Shares.Length);
            for (var index = 0; index < plan.Shares.Length; index++)
            {
                var old = plan.Shares[index];
                var quote = Quote(basis, payers[index], balances[index], now);
                if (quote.Reason != "eligible" || quote.Snapshot!.Version != old.SnapshotVersion ||
                    quote.Snapshot.AsOf != old.SnapshotAsOf || old.AmountIrr > quote.Capacity || quote.Priority != (old.Reason == "manager_priority"))
                    throw new AllocationConflict();
                shares.Add(old with { OrderId = state.Orders.Count + index + 1, RemainingIrr = quote.Free - old.AmountIrr });
            }
            var account = basis.Request.Accounts[^1];
            var reservation = new AllocationReservation(plan.Id, input.Key, actor.TelegramId, id, account.Version,
                basis.Due, basis.Method, plan.Versions, shares.ToArray(), now);
            SaveSecurity(() =>
            {
                state.Allocations.Add(reservation);
                foreach (var share in shares)
                    state.Orders.Add(new(share.OrderId, basis.Request.IntroducingCustomer, share.Payer,
                        basis.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), share.AmountIrr / 10, 0, account.Mask,
                        basis.Source.Id, basis.Source.ChatId, share.ChatId, SendStatus: "queued", QueuedBy: actor.TelegramId, ReceiverBinding: basis.Source.Binding,
                        PayerBinding: share.Binding, ReceiveRequestId: id, AccountVersion: account.Version,
                        AllocationAmountIrr: share.AmountIrr, AllocationPlanId: plan.Id));
                Log("allocation_reserved", basis.Source.ChatId, null, plan.Id.ToString(), basis.Source.Id);
            });
            allocationPlans.Remove(id);
            return ReservationView(reservation);
        }
    }

    private static object ReservationView(AllocationReservation reservation) => new
    {
        reservation.PlanId, reservation.RequestId, reservation.AccountVersion, reservation.Due,
        shares = reservation.Shares.Select(AllocationShareView)
    };
}
