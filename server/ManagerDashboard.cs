using System.Globalization;
using System.Numerics;

sealed record DashboardCase(string Metric, string Id, string Status, string? InstructionId = null,
    string? AmountIrr = null, long? AgeSeconds = null, DateTimeOffset? At = null, string? Detail = null);
sealed record DashboardRate(int Completed, int Total, decimal? Percent);
sealed record DashboardDelay(int Samples, int Unknown, decimal? MeanSeconds, decimal? MedianSeconds);

sealed partial class Pilot
{
    private bool DashboardSource(StaffAccount actor, Incoming row) =>
        !row.Quarantined && (actor.Role == StaffRole.Manager
            ? CanManage(actor, new(row.Customer, default)) && row.Mode != "sample" && Bound(row.ChatId, row.Customer, row.Binding)
            : CanRead(actor, row, actor.Role));

    private bool DashboardSide(StaffAccount actor, string code, long? chat) => actor.Role switch
    {
        StaffRole.Owner => IsOwner(actor.TelegramId),
        StaffRole.Manager => chat is not null && CanManage(actor, new(code, default)),
        StaffRole.Operator or StaffRole.Accountant => chat is long channel && HasRole(actor, channel, actor.Role),
        _ => false
    };

    private bool DashboardOrder(StaffAccount actor, Order order, string code) => DossierBindingsCurrent(order) &&
        (order.Payer == code && DashboardSide(actor, code, order.PayerChat) ||
         order.Receiver == code && DashboardSide(actor, code, order.ReceiverChat));

    private static DashboardRate DashboardPercent(int complete, int total) =>
        new(complete, total, total == 0 ? null : 100m * complete / total);

    private static DashboardDelay Delay(decimal[] samples, int total)
    {
        Array.Sort(samples);
        var middle = samples.Length / 2;
        return new(samples.Length, total - samples.Length, samples.Length == 0 ? null : samples.Average(),
            samples.Length == 0 ? null : samples.Length % 2 == 0
                ? (samples[middle - 1] + samples[middle]) / 2 : samples[middle]);
    }

    private static bool CompleteDashboardPair(DossierRow row) => row.Status == "verified" &&
        !string.IsNullOrWhiteSpace(row.RefA) && !string.IsNullOrWhiteSpace(row.RefB) && row.RefA != row.RefB &&
        BigInteger.TryParse(row.AmountIrr, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) && amount > 0;
    private static BigInteger DashboardAmount(DossierRow row) => BigInteger.Parse(row.AmountIrr!, CultureInfo.InvariantCulture);

    internal object Dashboard(StaffAccount actor, string? customer, DateOnly? from, DateOnly? to,
        string? metric, int page, int pageSize)
    {
        lock (gate)
        {
            if (from > to || page < 1 || pageSize is < 1 or > 100 ||
                metric is not (null or "outstanding" or "partial" or "cancelled" or "unknown_time" or "late" or "turnover" or
                    "non_payment" or "exception" or "incomplete_pair" or "delivery" or "operator" or
                    "duplicate_suspected" or "overpayment_surplus" or "overdue"))
                throw new PilotException("فیلتر یا صفحهٔ داشبورد نامعتبر است.");
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant))
                throw new ScopeDenied();
            var codes = state.CustomerProfiles.Where(profile => CanReadPolicy(actor, profile.KimiaCode))
                .Select(profile => profile.KimiaCode).Order(StringComparer.Ordinal).ToArray();
            if (customer is not null && !codes.Contains(customer, StringComparer.Ordinal))
            {
                DossierAudit(actor, "dossier_dashboard_scope_denied", null, "customer");
                throw new ScopeDenied();
            }
            var scoped = customer is null ? codes : [customer];
            var rows = scoped.SelectMany(code => DossierRows(actor, Guid.Empty, code, new(), dashboard: true))
                .DistinctBy(row => (row.Kind, row.Id)).ToLookup(row => row.Kind);
            var orders = state.Orders.Where(order => scoped.Any(code => DashboardOrder(actor, order, code)))
                .ToDictionary(order => StoreUnits.Id(order.Id), StringComparer.Ordinal);
            var claims = state.PaymentClaims.Where(claim => orders.ContainsKey(StoreUnits.Id(claim.OrderId)))
                .ToDictionary(claim => claim.Id.ToString(), StringComparer.Ordinal);
            var sources = state.Messages.Where(row => scoped.Contains(row.Customer, StringComparer.Ordinal) &&
                DashboardSource(actor, row)).ToDictionary(row => row.Id);
            var cases = new List<DashboardCase>();
            var now = clock.GetUtcNow();
            bool Period(DateOnly? day) => (from is null && to is null) || (day is not null &&
                (from is null || day >= from) && (to is null || day <= to));
            bool InPeriod(DateTimeOffset? at) => Period(at is { } time ? TehranClock.Day(time) : null);
            long? Age(DateTimeOffset? at) => at is { } time && time <= now ? (long)(now - time).TotalSeconds : null;

            var postings = rows["posting"].ToLookup(row => row.PaymentId);
            var corrections = rows["correction"].ToLookup(row => (row.PaymentId, row.ParentId));
            var netByOrder = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
            var customerDelay = new List<decimal>();
            var serverDelay = new List<decimal>();
            var turnover = BigInteger.Zero;
            var creditedPending = BigInteger.Zero;
            var selectedPayments = 0;
            var onTime = 0;
            var knownTiming = 0;
            var unknownTiming = 0;
            var selectedExceptions = 0;
            var selectedIncomplete = 0;
            var selectedNonPayment = 0;
            var reports = rows["non_payment"].ToLookup(row => row.PaymentId);
            var timingCases = state.TimingCases.ToDictionary(row => row.Id, StringComparer.Ordinal);
            foreach (var payment in rows["payment"])
            {
                var claim = claims[payment.Id];
                var order = orders[payment.InstructionId!];
                var original = postings[payment.Id].SingleOrDefault(row => row.Id == claim.OperationKey);
                var verified = original is not null && CompleteDashboardPair(original);
                var correction = original is null ? null : corrections[(payment.Id, original.Id)].SingleOrDefault();
                var gross = verified ? DashboardAmount(original!) : BigInteger.Zero;
                var corrected = verified && correction is not null && CompleteDashboardPair(correction) &&
                    DashboardAmount(correction) == gross;
                var net = corrected ? BigInteger.Zero : gross;
                netByOrder[payment.InstructionId!] = netByOrder.GetValueOrDefault(payment.InstructionId!) + net;
                if (!Period(claim.Identity.Day)) continue;

                if (verified)
                {
                    turnover += net;
                    if (payment.BankStatus == "pending_credited") creditedPending += net;
                    cases.Add(new("turnover", payment.Id, corrected ? "corrected" : payment.BankStatus ?? "verified",
                        payment.InstructionId, net.ToString(CultureInfo.InvariantCulture), At: payment.At));
                }
                if (payment.CollectionStatus == "reported_unpaid" && !corrected)
                {
                    var reportedAt = reports[payment.Id].FirstOrDefault()?.At;
                    selectedNonPayment++;
                    cases.Add(new("non_payment", payment.Id, "reported_unpaid", payment.InstructionId,
                        payment.AmountIrr, Age(reportedAt), reportedAt));
                }
                foreach (var operation in postings[payment.Id].Concat(original is null ? [] : corrections[(payment.Id, original.Id)]))
                {
                    if (CompleteDashboardPair(operation) && (operation.ParentId == payment.Id || corrected) ||
                        operation.Status is "cancelled" or "invalidated") continue;
                    selectedIncomplete++;
                    cases.Add(new("incomplete_pair", payment.Id, operation.Status, payment.InstructionId,
                        operation.AmountIrr, Age(payment.At), payment.At, operation.ParentId == payment.Id ? "posting" : "correction"));
                }

                if (order.Cancellation?.VerifiedAt is not null) continue;
                selectedPayments++;
                var bank = TehranClock.At(claim.Identity.Day, claim.Identity.Time);
                var source = sources.GetValueOrDefault(claim.Evidence.MessageId);
                if (source is not null && (source.Revision != claim.Evidence.Revision || source.Digest != claim.Evidence.Digest))
                    source = null;
                if (source?.ReceivedAt is { } received && received >= source.SentAt && received <= now)
                    serverDelay.Add((decimal)(received - source.SentAt).TotalSeconds);
                if (source is null || source.SentAt < bank || source.SentAt > now)
                {
                    unknownTiming++;
                    cases.Add(new("unknown_time", payment.Id, "unavailable", payment.InstructionId));
                    continue;
                }
                customerDelay.Add((decimal)(source.SentAt - bank).TotalSeconds);
                if (!DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
                {
                    unknownTiming++;
                    cases.Add(new("unknown_time", payment.Id, "unknown_due", payment.InstructionId));
                    continue;
                }
                knownTiming++;
                var cutoff = TehranClock.At(due, TehranClock.Cutoff);
                var closed = state.DayClosures.FirstOrDefault(item => item.Day == due)?.ClosedAt;
                if (claim.Identity.Day == due && bank < cutoff && source.SentAt < cutoff && (closed is null || bank < closed))
                    onTime++;
                else cases.Add(new("late", payment.Id, "review", payment.InstructionId, At: source.SentAt));
            }

            // Duplicate-suspected receipts use only stored records: duplicate_payment reviews,
            // duplicate-digest uploads, and claims repeating an earlier claim's evidence or identity.
            var duplicateSuspected = 0;
            foreach (var row in sources.Values)
            {
                if (row.Status == "duplicate" && Period(TehranClock.Day(row.SentAt)))
                {
                    duplicateSuspected++;
                    cases.Add(new("duplicate_suspected", row.Id.ToString(CultureInfo.InvariantCulture), "duplicate_digest",
                        row.OrderId?.ToString(CultureInfo.InvariantCulture), At: row.SentAt));
                }
                foreach (var review in row.Reviews ?? [])
                {
                    if (review.Status != "duplicate_payment") continue;
                    var at = review.History.LastOrDefault()?.At ?? row.SentAt;
                    if (!InPeriod(at)) continue;
                    duplicateSuspected++;
                    cases.Add(new("duplicate_suspected", FormattableString.Invariant($"{row.Id}:{review.SlipId}"),
                        "duplicate_payment", (review.OrderId ?? row.OrderId)?.ToString(CultureInfo.InvariantCulture), At: at));
                }
            }
            var liveClaims = state.PaymentClaims
                .Where(claim => orders.ContainsKey(StoreUnits.Id(claim.OrderId)) && claim.Invalidation is null)
                .OrderBy(claim => claim.At).ThenBy(claim => claim.Id).ToArray();
            for (var index = 0; index < liveClaims.Length; index++)
            {
                var claim = liveClaims[index];
                if (!Period(claim.Identity.Day)) continue;
                string? duplicate = null;
                string? duplicateOf = null;
                foreach (var earlier in liveClaims.Take(index))
                {
                    var composite = earlier.Identity == claim.Identity;
                    var exact = earlier.Evidence.RegionDigest == claim.Evidence.RegionDigest ||
                        earlier.Evidence.Digest == claim.Evidence.Digest && earlier.Evidence.Page == claim.Evidence.Page &&
                        earlier.Evidence.Region == claim.Evidence.Region;
                    var sameBankTransaction = earlier.Identity with
                        { RequestId = claim.Identity.RequestId, AccountVersion = claim.Identity.AccountVersion,
                            Label = claim.Identity.Label } == claim.Identity;
                    var similar = earlier.Evidence.Similarity.Any(a => a is ulong x &&
                        claim.Evidence.Similarity.Any(b => b is ulong y && BitOperations.PopCount(x ^ y) <= 5));
                    if (composite && earlier.OrderId == claim.OrderId) { duplicate = "duplicate_payment"; duplicateOf = earlier.Id.ToString(); break; }
                    if (exact || sameBankTransaction || similar) { duplicate = "possible_duplicate"; duplicateOf = earlier.Id.ToString(); break; }
                }
                if (duplicate is null) continue;
                duplicateSuspected++;
                cases.Add(new("duplicate_suspected", claim.Id.ToString(), duplicate,
                    StoreUnits.Id(claim.OrderId), claim.Identity.AmountIrr.ToString(CultureInfo.InvariantCulture),
                    Age(claim.At), claim.At, duplicateOf));
            }
            var overpaymentCount = 0;
            var overpaymentAmount = BigInteger.Zero;
            foreach (var claim in state.PaymentClaims)
            {
                if (!orders.ContainsKey(StoreUnits.Id(claim.OrderId)) || claim.Split?.Approval is not { } approval ||
                    approval.Surplus.AmountIrr <= 0 || !InPeriod(approval.Audit.At)) continue;
                overpaymentCount++;
                overpaymentAmount += approval.Surplus.AmountIrr;
                cases.Add(new("overpayment_surplus", approval.Surplus.Id.ToString(), "approved", StoreUnits.Id(claim.OrderId),
                    approval.Surplus.AmountIrr.ToString(CultureInfo.InvariantCulture), Age(approval.Audit.At), approval.Audit.At, "split_surplus"));
            }

            var completeOrders = 0;
            var eligibleOrders = 0;
            var cancelled = 0;
            var partial = 0;
            var unknownDue = 0;
            var overdue = 0;
            var overdueIrr = BigInteger.Zero;
            var today = TehranClock.Day(now);
            var assigned = BigInteger.Zero;
            var applied = BigInteger.Zero;
            var outstanding = BigInteger.Zero;
            var exposure = BigInteger.Zero;
            var shares = state.Allocations.SelectMany(allocation => allocation.Shares).ToDictionary(share => share.OrderId);
            foreach (var (id, order) in orders)
            {
                var due = DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed) ? (DateOnly?)parsed : null;
                if (due is null) { unknownDue++; continue; }
                if (!Period(due)) continue;
                var amount = (BigInteger)order.StoredAmountIrr;
                if (order.Cancellation?.VerifiedAt is not null)
                {
                    cancelled++;
                    cases.Add(new("cancelled", id, "cancelled", id, At: order.Cancellation.VerifiedAt));
                    continue;
                }
                // Legacy records lack verified S18 operation pairs. Keep their outstanding state separate.
                if (order.AllocationPlanId is null || order.StoredAmountIrr <= 0) continue;
                var net = netByOrder.GetValueOrDefault(id);
                eligibleOrders++;
                assigned += amount;
                applied += net;
                if (net >= amount) completeOrders++;
                else
                {
                    var remaining = amount - net;
                    var status = net > 0 ? "partial" : "unpaid";
                    outstanding += remaining;
                    if (net > 0) partial++;
                    var dueAt = TehranClock.At(due.Value, TehranClock.Cutoff);
                    cases.Add(new("outstanding", id, status, id, remaining.ToString(CultureInfo.InvariantCulture),
                        Age(dueAt)));
                    if (net > 0) cases.Add(new("partial", id, status, id, net.ToString(CultureInfo.InvariantCulture)));
                    if (due.Value < today)
                    {
                        overdue++;
                        overdueIrr += remaining;
                        cases.Add(new("overdue", id, status, id, remaining.ToString(CultureInfo.InvariantCulture),
                            Age(dueAt), dueAt));
                    }
                }
                if (shares.TryGetValue(order.Id, out var share)) exposure += OpenHold(share);
            }

            foreach (var row in rows["timing"].Where(row => InPeriod(row.At) &&
                row.Status is "pending" or "claimed" or "awaitingEvidence" or "decided"))
            {
                selectedExceptions++;
                cases.Add(new("exception", row.Id, row.Status, row.InstructionId, row.AmountIrr, Age(row.At), row.At));
                if (timingCases[row.Id].Timing.Reason == "UnknownTime" &&
                    (row.InstructionId is null || orders[row.InstructionId].Cancellation?.VerifiedAt is null))
                {
                    unknownTiming++;
                    cases.Add(new("unknown_time", row.Id, row.Status, row.InstructionId, At: row.At));
                }
            }

            // Delivery with no attempts uses the existing payment record date for its cohort.
            var payments = rows["payment"].ToDictionary(row => row.Id, StringComparer.Ordinal);
            var deliveries = rows["summary"].Where(row => InPeriod(row.At ?? payments[row.PaymentId!].At)).ToArray();
            cases.AddRange(deliveries.Select(row => new DashboardCase("delivery", row.Id, row.Status,
                row.InstructionId, AgeSeconds: Age(row.At ?? payments[row.PaymentId!].At), At: row.At,
                Detail: row.FollowUp == true ? "follow_up" : null)));

            // Quality measures review activity from immutable actions, scoped to the source and actor role.
            var operators = reviewStaff.Where(staff => staff.Role == StaffRole.Operator &&
                (actor.Role != StaffRole.Operator || staff.TelegramId == actor.TelegramId))
                .Select(staff => StoreUnits.Id(staff.TelegramId)).ToHashSet(StringComparer.Ordinal);
            var work = actor.Role == StaffRole.Accountant ? [] : sources.Values.SelectMany(row =>
                (row.Reviews ?? []).SelectMany(review => review.History
                    .Where(audit => operators.Contains(audit.Actor) && InPeriod(audit.At))
                    .Select(audit => (row, review, audit)))).ToArray();
            var rechecks = work.Where(item => item.audit.Action == "recheck").ToArray();
            cases.AddRange(work.Select(item => new DashboardCase("operator",
                FormattableString.Invariant($"{item.row.Id}:{item.review.SlipId}:{item.audit.Version}"), item.audit.Action,
                At: item.audit.At, Detail: item.audit.Action == "recheck" ? item.audit.After : null)));

            var limits = state.Policies.Where(policy => policy.Rule.Action == PolicyAction.Restrictions &&
                policy.Rule.Scope is { } scope && scoped.Contains(scope.Customer, StringComparer.Ordinal) && Period(scope.Due))
                .Select(policy => new { policy.Version, policy.RecordedAt, policy.Rule.Scope!.Customer, policy.Rule.Scope.Due,
                    policy.Rule.MaximumIrr, policy.Rule.MinimumCreditIrr, source = "manager_policy",
                    active = EffectivePolicies(policy.Rule.Scope, now).Any(current => current.Version == policy.Version) }).ToArray();
            var selected = metric is null ? [] : cases.Where(item => item.Metric == metric)
                .OrderByDescending(item => item.At).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
            var skip = (long)(page - 1) * pageSize;
            var detail = skip < selected.Length ? selected.Skip((int)skip).Take(pageSize).ToArray() : [];
            DossierAudit(actor, "dossier_dashboard_view", state.CustomerProfiles.FirstOrDefault(profile => profile.KimiaCode == customer)?.Id, $"metric={metric};count={detail.Length}");
            return new
            {
                role = actor.Role.ToString().ToLowerInvariant(), codes, customer, from, to, at = now,
                commandAvailable = CanUseManagerCommands(actor),
                emergencyStopped = EmergencyStopped(), turnoverIrr = turnover.ToString(CultureInfo.InvariantCulture),
                creditedPendingIrr = creditedPending.ToString(CultureInfo.InvariantCulture),
                independentlyCollectedIrr = (string?)null, creditIrr = (string?)null, limits,
                completion = DashboardPercent(completeOrders, eligibleOrders),
                completionValue = new { creditedIrr = applied.ToString(CultureInfo.InvariantCulture),
                    assignedIrr = assigned.ToString(CultureInfo.InvariantCulture),
                    percent = assigned.IsZero ? (decimal?)null : 100m * (decimal)applied / (decimal)assigned },
                outstandingIrr = outstanding.ToString(CultureInfo.InvariantCulture),
                exposureIrr = exposure.ToString(CultureInfo.InvariantCulture),
                cancelled, partial, unknownDue, unknownTiming, selectedExceptions, selectedIncomplete, selectedNonPayment,
                duplicateSuspected, overpaymentSurplus = overpaymentCount,
                overpaymentSurplusIrr = overpaymentAmount.ToString(CultureInfo.InvariantCulture),
                overdue, overdueIrr = overdueIrr.ToString(CultureInfo.InvariantCulture),
                onTime = DashboardPercent(onTime, knownTiming), customerDelay = Delay([.. customerDelay], selectedPayments),
                serverDelay = Delay([.. serverDelay], selectedPayments),
                delivery = deliveries.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count()),
                operatorRechecks = DashboardPercent(rechecks.Count(item => item.audit.After == "matched"), rechecks.Length),
                operatorActions = work.GroupBy(item => item.audit.Action).ToDictionary(group => group.Key, group => group.Count()),
                metric, page, pageSize, totalCases = selected.Length, cases = detail
            };
        }
    }
}
