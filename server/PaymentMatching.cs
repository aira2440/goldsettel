using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed record PaymentMatchingSettings(bool Enabled = false, string? Version = null, TrackingRule[]? Rules = null, bool SplitsEnabled = false, long[]? SplitApprovers = null);
sealed record TrackingRule(string Bank, string Method, string Form, string Version, string Field, string Label, string Pattern);
sealed record PaymentEvidence(int MessageId, string SlipId, int Revision, int Reading, int Page, ReceiptBox Region,
    string Digest, string RegionDigest, ulong?[] Similarity);
sealed record PaymentIdentity(string Bank, string Method, string Label, string Identifier, DateOnly Day, TimeOnly Time,
    long AmountIrr, int RequestId, int AccountVersion);
sealed record PaymentClaimInvalidation(string Reason, string Actor, DateTimeOffset At, long ReviewVersion,
    bool CapacityReleased);
sealed record PaymentClaim(Guid Id, int OrderId, Guid PlanId, long ReviewVersion, long PolicyVersion,
    string RuleVersion, string BankStatus, string IdentifierLabel, PaymentEvidence Evidence, PaymentIdentity Identity,
    DateTimeOffset At, string? TimingCaseId = null, string FinancialState = "unknown",
    PaymentClaimInvalidation? Invalidation = null, PaymentSplit? Split = null, bool LaterSuccess = false,
    string? ObligationCustomer = null)
{
    internal bool BankConflict => LaterSuccess || BankStatus == "successful";
    internal bool Reportable => (BankStatus is "pending_credited" or "successful") &&
        Identity.Method is "PAYA" or "SATNA" or "پایا" or "ساتنا";
    internal string OperationKey => Id.ToString("N");
}
// D05A1 — Q-22 (owner-approved 2026-12-25): one receipt belongs to one direct customer and may settle
// multiple outstanding obligations of that customer through deterministic closest-amount shares.
// Shares stay "pending" here; obligation OpenIrr changes only on posting (D05A2).
// Sequence / RemainingReceiptIrr / OpenBeforeIrr are trailing additive snapshots of the deterministic
// allocation step; the leading (Id, PaymentClaimId, ObligationId, AmountIrr, Status) contract is unchanged.
sealed record ObligationShare(Guid Id, Guid PaymentClaimId, Guid ObligationId, long AmountIrr, string Status,
    int Sequence = 0, long RemainingReceiptIrr = 0, long OpenBeforeIrr = 0);
sealed record ObligationSharePlan(Guid ObligationId, string Customer, string Side, DateOnly Due, long OriginalIrr,
    long OpenIrr, long ShareIrr, long RemainingAfterIrr, int Sequence, string Status = "pending");
// Additive read view of persisted shares (review item / payment-shares route); field names follow S-05.
sealed record ObligationShareView(Guid ObligationId, string? Side, DateOnly? Due, string OriginalIrr, string OpenIrr,
    string ShareIrr, string RemainingAfterIrr, int Order, string Status, string Customer, Guid Id, Guid PaymentClaimId);
sealed class ObligationShareConflict : Exception;
sealed record MatchComparison(int MessageId, string SlipId, long Version, string Reason,
    string? Bank, string? AmountIrr, DateOnly? Day, string? Tracking, bool CropAvailable);
sealed record MatchResult(int? AllocationId, string[] Reasons, string BankStatus, string CollectionStatus,
    string[] Missing, long PolicyVersion, string? RuleVersion, Guid? PaymentId, string? Identifier, string? IdentifierLabel,
    int[] Candidates, MatchComparison? Comparison = null, string? GrossIrr = null, string? RemainingIrr = null,
    ObligationSharePlan[]? ObligationShares = null);
sealed record PaymentMatchCheck(MatchResult Result, PaymentEvidence? Evidence = null, PaymentIdentity? Identity = null, Guid? PlanId = null, SplitBasis? Basis = null);

sealed partial class Pilot
{
    private readonly PaymentMatchingSettings matching;
    private readonly Dictionary<TrackingRule, Regex> trackingPatterns;

    private static Regex TrackingPattern(string pattern) => new($@"\A(?:{pattern})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

    internal static Dictionary<TrackingRule, Regex> CompileTrackingRules(PaymentMatchingSettings settings)
    {
        if (settings is null || settings.Enabled && string.IsNullOrWhiteSpace(settings.Version))
            throw new PilotException("نسخهٔ سیاست تطبیق الزامی است.");
        var patterns = new Dictionary<TrackingRule, Regex>();
        var keys = new HashSet<(string, string, string, string)>();
        foreach (var rule in settings.Rules ?? [])
        {
            if (rule is null || new[] { rule.Bank, rule.Method, rule.Form, rule.Version, rule.Label, rule.Pattern }
                .Any(value => string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Length > 512) ||
                rule.Field is not ("tracking" or "reference" or "transaction") ||
                !keys.Add((RuleKey(rule.Bank), RuleKey(rule.Method), RuleKey(rule.Form), RuleKey(rule.Version))))
                throw new PilotException("نگاشت یکتای بانک، روش و نسخهٔ فرم با برچسب پیگیری الزامی است.");
            try { patterns.Add(rule, TrackingPattern(rule.Pattern)); }
            catch (Exception problem) when (problem is ArgumentException or NotSupportedException)
            { throw new PilotException("الگوی نگاشت شناسهٔ بانک معتبر نیست."); }
        }
        return patterns;
    }

    private static string RuleKey(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private const string CollectionUnknown = "unknown";
    private static bool IdentifierComplete(string value) =>
        value.Length is > 0 and <= 500 && !value.Any(char.IsControl) &&
        value.IndexOfAny(['?', '؟', '�', '*', '_', '…']) < 0 && !value.Contains("...", StringComparison.Ordinal);

    private TrackingRule? TrackingMapping(ReviewCase item, Slip? slip)
    {
        var bank = RuleKey(Field(item, slip, "bank"));
        var method = RuleKey(Field(item, slip, "method"));
        var form = RuleKey(Field(item, slip, "formKind"));
        var version = RuleKey(Field(item, slip, "template"));
        return trackingPatterns.Keys.SingleOrDefault(rule => RuleKey(rule.Bank) == bank &&
            RuleKey(rule.Method) == method && RuleKey(rule.Form) == form && RuleKey(rule.Version) == version);
    }

    private (string Value, string Label, string Field)? EffectiveIdentifier(ReviewCase item, Slip slip)
    {
        if (TrackingMapping(item, slip) is { } rule)
        {
            var raw = Field(item, slip, rule.Field);
            if (raw is null || !IdentifierComplete(raw)) return null;
            var label = item.Fields.TryGetValue(rule.Field, out var manual) ? manual.Label :
                slip.Evidence.FirstOrDefault(e => e.Label == rule.Field && e.Source == "printed" && e.Normalized == raw &&
                    RuleKey(e.RawLabel) == RuleKey(rule.Label))?.RawLabel;
            var value = AccountFormat.Digits(raw);
            try
            {
                return RuleKey(label) == RuleKey(rule.Label) && trackingPatterns[rule].IsMatch(value)
                    ? (value, label!, rule.Field) : null;
            }
            catch (RegexMatchTimeoutException) { return null; }
        }
        if (item.Substitute is not { Field: { } alternative, RawLabel: { } rawLabel } approval ||
            !IdentifierComplete(approval.Evidence.Value) ||
            approval.Evidence.Version <= item.History.Where(h => h.Action is "save_field").Select(h => h.Version).DefaultIfEmpty().Max())
            return null;
        return (AccountFormat.Digits(approval.Evidence.Value), rawLabel, alternative);
    }

    private void ValidateSubstitute(ReviewCase item, Slip? slip, ReviewCommand command, string value,
        out string evidenceField, out string rawLabel)
    {
        evidenceField = command.Label == "bank_reference" ? "reference" : "transaction";
        if (slip is null || TrackingMapping(item, slip) is not null || !IdentifierComplete(value))
            throw new PilotException("استثنا فقط برای شناسهٔ کامل همان فیش با فرم بدون نگاشت مجاز است.");
        var field = evidenceField;
        if (command.Field is not null && command.Field != field)
            throw new PilotException("برچسب با فیلد مدرک هم‌خوان نیست.");
        if (item.Fields.TryGetValue(field, out var manual) && manual.Value == value && manual.Label is { } manualLabel &&
            ReceiptFields.CanonicalLabel(manualLabel) == field)
        {
            rawLabel = manual.Label;
            return;
        }
        var observed = slip.Evidence.FirstOrDefault(e => e.Label == field && e.Source == "printed" &&
            e.Normalized == AccountFormat.Digits(value) && e.Normalized == slip.Fields.GetValueOrDefault(field));
        rawLabel = observed?.RawLabel ?? throw new PilotException("ابتدا فیلد مرجع یا شناسهٔ تراکنش و برچسب اصل را با مدرک ثبت کنید.");
    }

    private static (string Status, bool Eligible) ReceiptBankStatus(ReviewCase item, Slip slip)
    {
        var status = RuleKey(Field(item, slip, "status"));
        var method = RuleKey(Field(item, slip, "method"));
        return status switch
        {
            "SUCCESS" or "SUCCEEDED" or "موفق" => ("successful", true),
            "FAILED" or "ناموفق" => ("failed", false),
            "PENDING" or "در انتظار" when method is "PAYA" or "SATNA" or "پایا" or "ساتنا" => ("pending_credited", true),
            "PENDING" or "در انتظار" => ("pending", false),
            _ => ("unknown", false)
        };
    }

    private Order[] InstructionReplies(Incoming row) => row.ReplyTo is long reply ?
        state.Orders.Where(o => o.PayerChat == row.ChatId && o.PayerBinding == row.Binding &&
            o.TelegramMessage == reply).ToArray() : [];

    private IEnumerable<Order> MatchingOrderReferences(Incoming row, ReviewCase item, Slip slip, PaymentEvidence pixels)
    {
        var instruction = Field(item, slip, "instruction");
        var explicitId = instruction?.StartsWith("GS-", StringComparison.OrdinalIgnoreCase) == true &&
            int.TryParse(instruction.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (int?)null;
        if (instruction is not null && explicitId is null || slip.Uncertain.Contains("instruction") && !item.Fields.ContainsKey("instruction"))
            return [];
        var replies = InstructionReplies(row);
        if (replies.Length > 0)
            return replies.Length == 1 && (explicitId is null || explicitId == replies[0].Id) &&
                (item.OrderId is null || item.OrderId == replies[0].Id) ? replies : [];
        if (row.Mode == "app")
            return row.OrderId is int appOrder && (explicitId is null || explicitId == appOrder) &&
                (item.OrderId is null || item.OrderId == appOrder) ? state.Orders.Where(o => o.Id == appOrder) : [];
        var linked = explicitId ?? item.OrderId;
        if (row.OrderId is not null || explicitId is not null && item.OrderId is not null && explicitId != item.OrderId)
            return [];
        if (linked is int known) return state.Orders.Where(o => o.Id == known);
        // An exact copy can inherit the original authorized instruction; a similarity
        // fingerprint or a bare bank identifier never establishes that relationship.
        var copied = state.PaymentClaims.Where(c => ExactEvidence(c.Evidence, pixels)).Select(c => c.OrderId).ToHashSet();
        return state.Orders.Where(o => copied.Contains(o.Id));
    }

    private (AllocationReservation Reservation, AllocationShare Share, BankAccountVersion Account)? EligibleAllocation(
        Incoming row, ReviewCase item, Slip slip, Order order)
    {
        if (order.Quarantined || order.EvidenceChanged || order.Cancellation is not null || order.InstructionStatus != "confirmed" ||
            !PayerEvidenceChannel(row, order) ||
            order.ReceiverChat is not long receiver || !Bound(receiver, order.Receiver, order.ReceiverBinding) ||
            order.AllocationPlanId is not Guid planId || order.ReceiveRequestId is not int requestId ||
            OrderPolicyStopped(order) || !ReceiveAllowsDispatch(order)) return null;
        var request = state.ReceiveRequests.Single(r => r.Id == requestId);
        var account = request.Accounts[^1];
        var revision = request.Revisions[^1];
        var reservation = state.Allocations.SingleOrDefault(r => r.PlanId == planId);
        var share = reservation?.Shares.SingleOrDefault(s => s.OrderId == order.Id);
        if (reservation is null || reservation.RequestId != requestId || reservation.AccountVersion != account.Version ||
            share is null || share.Payer != row.Customer || share.ChatId != order.PayerChat || share.Binding != order.PayerBinding ||
            share.AmountIrr != order.StoredAmountIrr || !account.Complete || string.IsNullOrWhiteSpace(account.ActualOwner) ||
            !DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) ||
            reservation.Due != due || BankDay(item, slip) != due ||
            due != EffectiveRequestPolicies(new(order.Receiver, revision.Due, requestId), clock.GetUtcNow()).Due ||
            reservation.Method is { } method && RuleKey(method) != RuleKey(Field(item, slip, "method")) ||
            revision.Limits.Method is { } requiredMethod && RuleKey(requiredMethod) != RuleKey(Field(item, slip, "method")))
            return null;

        var destination = AccountFormat.Parse(account.Kind, Field(item, slip, "destination") ?? "");
        if (!destination.Complete || JsonSerializer.Deserialize<AccountIdentifierEvidence>(
            Originals.Open(Convert.FromBase64String(account.IdentifierEvidence)))?.Normalized != destination.Text)
            return null;
        var reportedOwner = Field(item, slip, "accountOwner");
        if (reportedOwner is not null && RuleKey(reportedOwner) != RuleKey(account.ActualOwner) ||
            slip.Uncertain.Contains("accountOwner") && !item.Fields.ContainsKey("accountOwner")) return null;
        return (reservation, share, account);
    }

    private static PaymentEvidence? MatchEvidence(Incoming row, ReviewCase item, Slip slip) =>
        row.Digest is { } digest && slip.RegionDigest is { } regionDigest && slip.Similarity is { } similarity
            ? new(row.Id, item.SlipId, row.Revision, item.ReadingVersion, slip.Page, slip.Region, digest, regionDigest, similarity)
            : null;

    private static bool ExactEvidence(PaymentEvidence left, PaymentEvidence right) =>
        left.RegionDigest == right.RegionDigest || left.Digest == right.Digest && left.Page == right.Page && left.Region == right.Region;

    private static bool VisuallySimilar(PaymentEvidence left, PaymentEvidence right) =>
        left.Similarity.Any(a => a is ulong x && right.Similarity.Any(b => b is ulong y && BitOperations.PopCount(x ^ y) <= 5));

    private MatchComparison? Comparison(StaffAccount actor, int id, string slipId, string reason)
    {
        var row = state.Messages.FirstOrDefault(x => x.Id == id);
        if (row is null || !ReviewScope(actor, row)) return null;
        var selected = ReviewCases(row).FirstOrDefault(x => x.Case.SlipId == slipId);
        return new(id, slipId, selected.Case?.Version ?? 0, reason, selected.Slip?.Bank,
            selected.Slip?.AmountIrr?.ToString(CultureInfo.InvariantCulture),
            selected.Case is { } item ? BankDay(item, selected.Slip) : null,
            selected.Slip?.Fields.GetValueOrDefault("tracking"), selected.Slip is not null);
    }

    private PaymentMatchCheck CheckPaymentMatch(StaffAccount actor, Incoming row, ReviewCase item, Slip? slip,
        TimingCreditProposal? timingCredit = null, bool revalidating = false, bool recheckPolicy = false)
    {
        var bankStatus = slip is null ? ("unknown", false) : ReceiptBankStatus(item, slip);
        var effective = slip is null ? null : EffectiveIdentifier(item, slip);
        int[] candidates = [];
        PaymentMatchCheck Stop(string reason, string[]? missing = null, int? order = null, Guid? payment = null,
            MatchComparison? comparison = null) =>
            new(new(order, [reason], bankStatus.Item1, CollectionUnknown, missing ?? [], PolicyVersion, matching.Version,
                payment, effective?.Value, effective?.Label, candidates, comparison));
        if (ReleaseStageState(row.ChatId, "matching") == "disabled") return Stop("release_matching_disabled");
        if (!matching.Enabled || EmergencyStopped()) return Stop("matching_disabled");
        if (row.Edited || row.Quarantined || !JobPermitted(row) || slip is null || MatchEvidence(row, item, slip) is not { } pixels)
            return Stop("evidence_required", ["slip"]);
        var missing = ReviewFields.Where(field => field is not ("tracking" or "depositor") &&
            string.IsNullOrWhiteSpace(Field(item, slip, field))).ToList();
        if (!DepositorConfirmed(item, slip)) missing.Add("depositor");
        if (effective is null) missing.Add("identifier");
        if (missing.Count > 0) return Stop("incomplete", missing.ToArray());
        if (!bankStatus.Item2) return Stop("bank_status");
        if (BankDay(item, slip) is not { } day || BankTime(item, slip) is not { } time ||
            ReceiptAmount(item, slip) is not long amount || effective is not { } identifier)
            return Stop("invalid_payment_fields");

        if (InstructionReplies(row).Length > 1) return Stop("ambiguous_allocation");
        var orders = MatchingOrderReferences(row, item, slip, pixels).Select(order => (Order: order, Match: EligibleAllocation(row, item, slip, order)))
            .Where(pair => pair.Match is not null).ToArray();
        candidates = orders.Where(pair => CanRead(actor, pair.Order)).Select(pair => pair.Order.Id).ToArray();
        if (orders.Length != 1)
        {
            // D05A1 — receipts with no instruction/order reference at all may settle the direct
            // customer's open obligations (Q-22); a referenced but ineligible order stays on the
            // existing order path. Returns null when the customer has no open obligation.
            if (orders.Length == 0 && timingCredit is null && !HasOrderReference(row, item, slip, pixels) &&
                ObligationPaymentMatch(actor, row, item, slip, pixels, bankStatus.Item1, effective.Value, day, time, amount,
                    candidates, revalidating, recheckPolicy) is { } obligationMatch)
                return obligationMatch;
            return Stop(orders.Length == 0 ? "allocation_required" : "ambiguous_allocation");
        }
        if (candidates.Length != 1) return Stop("allocation_required");
        var (order, match) = orders[0];
        var (reservation, share, account) = match!.Value;
        var timing = ReviewTiming(row, item with { OrderId = order.Id }, slip);
        var timeAuthorizes = timing.Reason is "OrdinaryEligible" or "OverShare" ||
            timingCredit is not null && timingCredit.OrderId == order.Id && timingCredit.AmountIrr == amount &&
                timingCredit.ReceiveRequestId == reservation.RequestId && timingCredit.AllocationPlanId == reservation.PlanId;

        var identity = new PaymentIdentity(RuleKey(Field(item, slip, "bank")), RuleKey(Field(item, slip, "method")),
            identifier.Field, identifier.Value, day, time, amount, reservation.RequestId, account.Version);
        var priorOrigin = state.PaymentClaims.LastOrDefault(c => c.Invalidation is null && c.Evidence.MessageId == row.Id &&
            c.Evidence.SlipId == item.SlipId && c.Evidence.Revision == row.Revision && c.Evidence.Reading == item.ReadingVersion);
        if (priorOrigin is not null && (priorOrigin.Identity != identity || priorOrigin.OrderId != order.Id ||
            priorOrigin.RuleVersion != matching.Version || !recheckPolicy && priorOrigin.PolicyVersion != PolicyVersion ||
            item.History.Any(h => h.Version > priorOrigin.ReviewVersion && h.Action is "save_field" or "confirm_depositor" or "approve_substitute" or "reject")))
            return Stop("claim_evidence_changed", order: order.Id, payment: priorOrigin.Id);

        foreach (var claim in state.PaymentClaims)
        {
            if (claim == priorOrigin) continue;
            // Corrected evidence can be authorized again only after an explicit,
            // durable release of its unposted predecessor. Other uploads still
            // compare against every historical identity and image below.
            if (claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == item.SlipId && claim.Invalidation is { } invalidation)
            {
                if (invalidation.CapacityReleased && (revalidating || priorOrigin is not null)) continue;
                return Stop("claim_evidence_changed", order: order.Id, payment: claim.Id);
            }
            var exact = ExactEvidence(claim.Evidence, pixels);
            var composite = claim.Identity == identity;
            var sameBankTransaction = claim.Identity with { RequestId = identity.RequestId, AccountVersion = identity.AccountVersion,
                Label = identity.Label } == identity;
            if (composite && claim.OrderId == order.Id)
                return Stop("duplicate_payment", order: order.Id, payment: claim.Id,
                    comparison: Comparison(actor, claim.Evidence.MessageId, claim.Evidence.SlipId, "duplicate_payment"));
            if (exact || sameBankTransaction || VisuallySimilar(claim.Evidence, pixels))
                return Stop(timeAuthorizes ? "possible_duplicate" : timing.Reason, order: order.Id,
                    comparison: Comparison(actor, claim.Evidence.MessageId, claim.Evidence.SlipId, "possible_duplicate"));
        }

        if (!timeAuthorizes) return Stop(timing.Reason, order: order.Id);

        // Preserve earlier unclaimed readings as review evidence. Compare previous
        // submissions only so the first copy can establish the canonical payment.
        foreach (var other in state.Messages.Where(candidate => candidate.Id < row.Id))
        {
            foreach (var reading in (other.ReceiptReadings ?? []).Reverse())
            {
                foreach (var previous in reading.Pages.SelectMany(p => p.Slips))
                {
                    if (previous is not { RegionDigest: { } digest, Similarity: { } similarity }) continue;
                    var evidence = new PaymentEvidence(other.Id, previous.Id, reading.SourceRevision, reading.Version,
                        previous.Page, previous.Region, reading.OriginalDigest, digest, similarity);
                    if (!ExactEvidence(evidence, pixels) && !VisuallySimilar(evidence, pixels)) continue;
                    return Stop("possible_duplicate", order: order.Id,
                        comparison: Comparison(actor, other.Id, previous.Id, "possible_duplicate"));
                }
            }
        }

        if (state.Entries.Any(entry => entry.MessageId == row.Id || (
            state.Messages.Any(other => other.Id == entry.MessageId && other.Digest == pixels.Digest) ||
            RuleKey(entry.Bank) == identity.Bank && RuleKey(entry.Method) == identity.Method &&
            entry.Reference == identity.Identifier && entry.Day == day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
            StoreUnits.ToIrr(entry.Amount) == amount)))
            return Stop("legacy_duplicate_review", order: order.Id);

        // ReviewTiming already checks bank time, customer submission and the
        // immutable actual closure. Internal processing delay is not a new payment.
        // Allocation creation/dispatch retain their independent closure guards.
        var basis = SplitCapacity(order, reservation, share, priorOrigin, timing.Reason == "PostCloseExtra");
        var remaining = basis.Remaining;
        if (priorOrigin?.Split is not null || amount > remaining)
        {
            var held = Stop("OverShare", order: order.Id, payment: priorOrigin?.Id);
            return new(held.Result with { GrossIrr = amount.ToString(CultureInfo.InvariantCulture),
                RemainingIrr = remaining.ToString(CultureInfo.InvariantCulture) }, pixels, identity, reservation.PlanId, basis);
        }

        return new(new(order.Id, [], bankStatus.Item1, CollectionUnknown, [], PolicyVersion, matching.Version, priorOrigin?.Id,
            identifier.Value, identifier.Label, candidates), pixels, identity, reservation.PlanId);
    }

    // D05A1 — a receipt enters the obligation-share path only when it carries no instruction/order
    // reference at all. An explicit or inferred reference that is ineligible stays on the order path.
    private bool HasOrderReference(Incoming row, ReviewCase item, Slip slip, PaymentEvidence pixels)
    {
        if (Field(item, slip, "instruction") is not null || slip.Uncertain.Contains("instruction")) return true;
        if (InstructionReplies(row).Length > 0) return true;
        if (row.Mode == "app") return true;
        if (row.OrderId is not null || item.OrderId is not null) return true;
        // Only a prior order-based claim can let an exact copy inherit an instruction reference;
        // an obligation-share claim has no order to inherit.
        return state.PaymentClaims.Any(claim => claim.OrderId > 0 && ExactEvidence(claim.Evidence, pixels));
    }

    // D05A1 — Q-22 closest-amount allocation (owner-approved 2026-12-25), pure and deterministic:
    // at each step allocate to the open obligation minimizing |open - remaining receipt|; equal
    // distance prefers the older obligation (earlier CreatedAt, then ObligationId ascending); never
    // more than the outstanding balance. Stops at zero receipt; any remainder is over-total (never
    // over-applied). No other order and no creditworthiness score.
    internal static (ObligationSharePlan[] Shares, long Remainder, long TotalOpen) PlanObligationShares(
        IEnumerable<Obligation> obligations, long receiptAmount)
    {
        var open = obligations.Where(o => o.OpenIrr > 0).Select(o => (Obligation: o, Remaining: o.OpenIrr)).ToList();
        var totalOpen = open.Aggregate(0L, (sum, item) => checked(sum + item.Remaining));
        var shares = new List<ObligationSharePlan>();
        var remaining = receiptAmount;
        while (remaining > 0 && open.Count > 0)
        {
            var best = 0;
            for (var index = 1; index < open.Count; index++)
                if (CloserObligation(open[index], remaining, open[best])) best = index;
            var chosen = open[best];
            var amount = Math.Min(remaining, chosen.Remaining);
            remaining -= amount;
            shares.Add(new ObligationSharePlan(chosen.Obligation.Id, chosen.Obligation.Customer, chosen.Obligation.Side,
                chosen.Obligation.Due, chosen.Obligation.OriginalIrr, chosen.Remaining, amount, remaining, shares.Count + 1));
            if (amount == chosen.Remaining) open.RemoveAt(best);
            else open[best] = (chosen.Obligation, chosen.Remaining - amount);
        }
        return ([.. shares], remaining, totalOpen);
    }

    private static bool CloserObligation((Obligation Obligation, long Remaining) candidate, long receipt,
        (Obligation Obligation, long Remaining) current)
    {
        var candidateDistance = Math.Abs(candidate.Remaining - receipt);
        var currentDistance = Math.Abs(current.Remaining - receipt);
        if (candidateDistance != currentDistance) return candidateDistance < currentDistance;
        var candidateCreated = candidate.Obligation.CreatedAt ?? DateTimeOffset.MinValue;
        var currentCreated = current.Obligation.CreatedAt ?? DateTimeOffset.MinValue;
        if (candidateCreated != currentCreated) return candidateCreated < currentCreated;
        return candidate.Obligation.Id.CompareTo(current.Obligation.Id) < 0;
    }

    private ObligationSharePlan[]? StoredObligationPlans(Guid claimId, string customer)
    {
        var records = state.PaymentShares.Where(share => share.PaymentClaimId == claimId)
            .OrderBy(share => share.Sequence).ThenBy(share => share.Id).ToArray();
        if (records.Length == 0) return null;
        var plans = new List<ObligationSharePlan>();
        foreach (var record in records)
        {
            if (record.Status is not ("pending" or "applied") || record.AmountIrr <= 0 || record.Sequence != plans.Count + 1) return null;
            var obligation = state.Obligations.FirstOrDefault(o => o.Id == record.ObligationId && o.Customer == customer);
            if (obligation is null) return null;
            plans.Add(new ObligationSharePlan(obligation.Id, obligation.Customer, obligation.Side, obligation.Due,
                obligation.OriginalIrr, record.OpenBeforeIrr, record.AmountIrr, record.RemainingReceiptIrr, record.Sequence,
                record.Status));
        }
        return [.. plans];
    }

    internal ObligationShareView[] ShareViews(IEnumerable<ObligationShare> records, PaymentClaim claim) =>
        records.OrderBy(share => share.Sequence).ThenBy(share => share.Id).Select(share =>
        {
            var obligation = state.Obligations.FirstOrDefault(o => o.Id == share.ObligationId);
            return new ObligationShareView(share.ObligationId, obligation?.Side, obligation?.Due,
                IrrText(obligation?.OriginalIrr ?? 0), IrrText(share.OpenBeforeIrr), IrrText(share.AmountIrr),
                IrrText(share.RemainingReceiptIrr), share.Sequence, share.Status,
                obligation?.Customer ?? claim.ObligationCustomer ?? "", share.Id, share.PaymentClaimId);
        }).ToArray();

    // D05A2 — posting-time recheck helpers for obligation shares. The Q-22 plan is recomputed from the
    // current open obligations and must match the persisted pending shares exactly; any stale or changed
    // obligation fails closed so posting never over-applies.
    internal (ObligationSharePlan[] Planned, long Remainder, long TotalOpen) CurrentObligationShares(string customer, long amount) =>
        PlanObligationShares(state.Obligations.Where(o => o.Customer == customer && o.OpenIrr > 0), amount);

    internal bool ObligationSharesCurrent(PaymentClaim claim, long amount)
    {
        if (claim.ObligationCustomer is not { } customer || amount <= 0) return false;
        var records = state.PaymentShares.Where(share => share.PaymentClaimId == claim.Id)
            .OrderBy(share => share.Sequence).ThenBy(share => share.Id).ToArray();
        if (records.Length == 0 || records.Any(share => share.Status != "pending" || share.AmountIrr <= 0)) return false;
        var (planned, remainder, _) = CurrentObligationShares(customer, amount);
        if (remainder != 0 || planned.Length != records.Length) return false;
        var total = 0L;
        for (var index = 0; index < records.Length; index++)
        {
            if (planned[index].Customer != customer || planned[index].ObligationId != records[index].ObligationId ||
                planned[index].ShareIrr != records[index].AmountIrr) return false;
            total = checked(total + records[index].AmountIrr);
        }
        return total == amount;
    }

    // D05A1 — Q-22 obligation-share matching for receipts with no order reference. Preserves every
    // existing guard (identifier/depositor completeness, bank status, timing, duplicate, previous
    // readings, legacy entries). Obligation balances are never changed here; shares stay pending
    // until the D05A2 posting recheck. Over-total receipts are held (never auto-netted) with the
    // deterministic plan. Returns null when the direct customer has no open obligation (the caller
    // keeps the existing allocation_required hold).
    private PaymentMatchCheck? ObligationPaymentMatch(StaffAccount actor, Incoming row, ReviewCase item, Slip slip,
        PaymentEvidence pixels, string bankStatus, (string Value, string Label, string Field) identifier, DateOnly day,
        TimeOnly time, long amount, int[] candidates, bool revalidating, bool recheckPolicy)
    {
        var customer = row.Customer;
        var priorOrigin = state.PaymentClaims.LastOrDefault(c => c.Invalidation is null && c.Evidence.MessageId == row.Id &&
            c.Evidence.SlipId == item.SlipId && c.Evidence.Revision == row.Revision && c.Evidence.Reading == item.ReadingVersion);
        var obligations = state.Obligations.Where(o => o.Customer == customer && o.OpenIrr > 0).ToArray();
        PaymentMatchCheck Stop(string reason, Guid? payment = null, MatchComparison? comparison = null,
            ObligationSharePlan[]? shares = null, string? gross = null, string? remaining = null) =>
            new(new(null, [reason], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version, payment,
                identifier.Value, identifier.Label, candidates, comparison, gross, remaining, shares));
        var identity = new PaymentIdentity(RuleKey(Field(item, slip, "bank")), RuleKey(Field(item, slip, "method")),
            identifier.Label, identifier.Value, day, time, amount, 0, 0);
        var timing = ReviewTiming(row, item, slip);
        var timeAuthorizes = timing.Reason is "OrdinaryEligible" or "OverShare";
        if (priorOrigin is not null && (priorOrigin.Identity != identity || priorOrigin.ObligationCustomer != customer ||
            priorOrigin.RuleVersion != matching.Version || !recheckPolicy && priorOrigin.PolicyVersion != PolicyVersion ||
            item.History.Any(h => h.Version > priorOrigin.ReviewVersion && h.Action is "save_field" or "confirm_depositor" or "approve_substitute" or "reject")))
            return Stop("claim_evidence_changed", payment: priorOrigin.Id);
        var stored = priorOrigin is null ? null : StoredObligationPlans(priorOrigin.Id, customer);
        // D05A2 — a split obligation claim's pending shares sum to the proposed/approved ordinary portion.
        var shareAmount = priorOrigin?.Split is null ? amount : priorOrigin.Split.Proposals[^1].Ordinary;
        if (priorOrigin is not null && (shareAmount > 0 ? stored is null || stored.Sum(share => share.ShareIrr) != shareAmount
            : stored is not null))
            return Stop("claim_evidence_changed", payment: priorOrigin.Id);
        if (priorOrigin is not null && shareAmount == 0)
        {
            var splitOpen = obligations.Aggregate(0L, (sum, item) => checked(sum + item.OpenIrr));
            return new(new(null, ["OverShare"], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version,
                priorOrigin.Id, identifier.Value, identifier.Label, candidates,
                GrossIrr: amount.ToString(CultureInfo.InvariantCulture), RemainingIrr: amount.ToString(CultureInfo.InvariantCulture),
                ObligationShares: []), pixels, identity, Basis: new SplitBasis(0, splitOpen, 0, 0));
        }

        foreach (var claim in state.PaymentClaims)
        {
            if (claim == priorOrigin) continue;
            if (claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == item.SlipId && claim.Invalidation is { } invalidation)
            {
                if (invalidation.CapacityReleased && (revalidating || priorOrigin is not null)) continue;
                return Stop("claim_evidence_changed", payment: claim.Id);
            }
            var exact = ExactEvidence(claim.Evidence, pixels);
            var composite = claim.Identity == identity;
            var sameBankTransaction = claim.Identity with { RequestId = identity.RequestId, AccountVersion = identity.AccountVersion,
                Label = identity.Label } == identity;
            if (composite && claim.ObligationCustomer == customer)
                return Stop("duplicate_payment", payment: claim.Id,
                    comparison: Comparison(actor, claim.Evidence.MessageId, claim.Evidence.SlipId, "duplicate_payment"));
            if (exact || sameBankTransaction || VisuallySimilar(claim.Evidence, pixels))
                return Stop(timeAuthorizes ? "possible_duplicate" : timing.Reason, payment: claim.Id,
                    comparison: Comparison(actor, claim.Evidence.MessageId, claim.Evidence.SlipId, "possible_duplicate"));
        }

        // D05A2 — no open obligation and no existing claim for this evidence: keep the existing hold;
        // a claim (including applied shares after a verified posting) still resolves below.
        if (obligations.Length == 0 && priorOrigin is null) return null;
        if (!timeAuthorizes) return Stop(timing.Reason);

        foreach (var other in state.Messages.Where(candidate => candidate.Id < row.Id))
        {
            foreach (var reading in (other.ReceiptReadings ?? []).Reverse())
            {
                foreach (var previous in reading.Pages.SelectMany(p => p.Slips))
                {
                    if (previous is not { RegionDigest: { } digest, Similarity: { } similarity }) continue;
                    var evidence = new PaymentEvidence(other.Id, previous.Id, reading.SourceRevision, reading.Version,
                        previous.Page, previous.Region, reading.OriginalDigest, digest, similarity);
                    if (!ExactEvidence(evidence, pixels) && !VisuallySimilar(evidence, pixels)) continue;
                    return Stop("possible_duplicate",
                        comparison: Comparison(actor, other.Id, previous.Id, "possible_duplicate"));
                }
            }
        }

        if (state.Entries.Any(entry => entry.MessageId == row.Id || (
            state.Messages.Any(other => other.Id == entry.MessageId && other.Digest == pixels.Digest) ||
            RuleKey(entry.Bank) == identity.Bank && RuleKey(entry.Method) == identity.Method &&
            entry.Reference == identity.Identifier && entry.Day == day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
            StoreUnits.ToIrr(entry.Amount) == amount)))
            return Stop("legacy_duplicate_review");

        if (stored is not null)
        {
            // D05A2 — an approved/proposed split obligation claim stays on the existing OverShare/split
            // path; the split source rechecks its basis and the pending shares at approval/posting time.
            if (priorOrigin!.Split is not null)
            {
                var splitOpen = PlanObligationShares(obligations, shareAmount).TotalOpen;
                return new(new(null, ["OverShare"], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version,
                    priorOrigin.Id, identifier.Value, identifier.Label, candidates,
                    GrossIrr: amount.ToString(CultureInfo.InvariantCulture),
                    RemainingIrr: splitOpen.ToString(CultureInfo.InvariantCulture),
                    ObligationShares: stored), pixels, identity, Basis: new SplitBasis(0, splitOpen, 0, 0));
            }
            return new(new(null, [], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version, priorOrigin.Id,
                identifier.Value, identifier.Label, candidates, ObligationShares: stored), pixels, identity);
        }

        var (shares, remainder, totalOpen) = PlanObligationShares(obligations, amount);
        if (shares.Length == 0) return null;
        if (remainder > 0)
            return new(new(null, ["OverShare"], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version, null,
                identifier.Value, identifier.Label, candidates, GrossIrr: amount.ToString(CultureInfo.InvariantCulture),
                RemainingIrr: totalOpen.ToString(CultureInfo.InvariantCulture), ObligationShares: shares),
                pixels, identity, Basis: new SplitBasis(0, totalOpen, 0, 0));
        return new(new(null, [], bankStatus, CollectionUnknown, [], PolicyVersion, matching.Version, null,
            identifier.Value, identifier.Label, candidates, ObligationShares: shares), pixels, identity);
    }

    // D05A1/D05A2 — read-only view of persisted obligation shares for one payment claim.
    internal object ReadObligationShares(StaffAccount actor, Guid paymentId)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.FirstOrDefault(item => item.Id == paymentId && item.ObligationCustomer is not null);
            if (claim is null || state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId) is not { } row ||
                !ReviewScope(actor, row)) throw new ScopeDenied();
            var records = state.PaymentShares.Where(share => share.PaymentClaimId == claim.Id).ToArray();
            var total = records.Sum(share => share.AmountIrr);
            var operation = state.Postings.FirstOrDefault(item => item.Key == claim.OperationKey);
            return new
            {
                paymentId = claim.Id, customer = claim.ObligationCustomer,
                status = operation?.State == "verified" ? "applied" : "pending",
                grossIrr = IrrText(claim.Identity.AmountIrr), sharesTotalIrr = IrrText(total),
                sharesSumMatchesGross = total == claim.Identity.AmountIrr,
                posting = operation is null ? null : new { state = operation.State, reason = operation.Reason, refA = operation.RefA, refB = operation.RefB },
                shares = ShareViews(records, claim)
            };
        }
    }

    // Called only inside the writer lock and the same SaveSecurity transaction as
    // the evidence correction. Null from CurrentPaymentClaim is never a release.
    private void InvalidatePaymentClaims(int messageId, string? slipId, string reason, string actor,
        DateTimeOffset now, long reviewVersion)
    {
        for (var index = 0; index < state.PaymentClaims.Count; index++)
        {
            var claim = state.PaymentClaims[index];
            if (claim.Evidence.MessageId != messageId || slipId is not null && claim.Evidence.SlipId != slipId ||
                claim.Invalidation is not null) continue;
            var share = state.Allocations.FirstOrDefault(a => a.PlanId == claim.PlanId)?
                .Shares.SingleOrDefault(a => a.OrderId == claim.OrderId);
            // Missing/old lifecycle evidence and any possible financial effect fail closed.
            var lookup = mockPostingEnabled ? posting : balances as IKimiaLookup;
            var unposted = claim.Split is null && claim.FinancialState == "unposted" && lookup is not null && share is not null &&
                !state.Postings.Any(operation => operation.Key == claim.OperationKey && operation.RequestVersion is not null) &&
                !(share.Verified?.Any(a => a.OperationKey == claim.OperationKey) ?? false) &&
                !state.Entries.Any(e => e.MessageId == messageId || e.OrderId == claim.OrderId) &&
                state.Orders.Any(o => o.Id == claim.OrderId && o.StoredPaidIrr == 0);
            if (unposted && lookup is not null)
            {
                try
                {
                    var found = lookup.Lookup(claim.OperationKey);
                    unposted = found is { Outcome: KimiaOutcome.NotFound, Pair: null };
                }
                catch (Exception problem) when (problem is TimeoutException or IOException or HttpRequestException or
                    OperationCanceledException or InvalidOperationException)
                { unposted = false; }
            }
            state.PaymentClaims[index] = claim with { Invalidation = new(reason, actor, now, reviewVersion, unposted) };
            for (var shareIndex = 0; shareIndex < state.PaymentShares.Count; shareIndex++)
                if (state.PaymentShares[shareIndex] is { Status: "pending" } pending && pending.PaymentClaimId == claim.Id)
                    state.PaymentShares[shareIndex] = pending with { Status = "invalidated" };
        }
    }

    private PaymentClaim? ClaimMatch(ReviewCase saved, PaymentMatchCheck check, DateTimeOffset now, string? caseId = null)
    {
        if (check.Result.PaymentId is Guid linked && check.Result.BankStatus == "successful" &&
            (check.Result.Reasons.Length == 0 || check.Result.Reasons is ["duplicate_payment"]) &&
            state.PaymentClaims.FindIndex(c => c.Id == linked && c.BankStatus == "pending_credited") is var i && i >= 0)
            state.PaymentClaims[i] = state.PaymentClaims[i] with { LaterSuccess = true };
        if (check.Result.Reasons.Length != 0 || check.Result.PaymentId is not null) return null;
        if (check.Result.AllocationId is not int orderId || check.PlanId is not Guid planId)
        {
            // D05A1 — obligation-share claim (no order/allocation). Fail-closed validation before
            // anything is persisted: one direct customer, ordered pending shares summing to gross,
            // each share within the obligation's outstanding balance, no over-total remainder.
            if (check.Result.ObligationShares is not { Length: > 0 } plan || check.Evidence is null ||
                check.Identity is null || check.Result.RuleVersion is null || check.Result.IdentifierLabel is null)
                throw new ObligationShareConflict();
            var customer = plan[0].Customer;
            var ordered = plan.OrderBy(share => share.Sequence).ToArray();
            if (ordered.Where((share, index) => share.Sequence != index + 1).Any() ||
                ordered.Select(share => share.ObligationId).Distinct().Count() != ordered.Length ||
                ordered.Any(share => share.Customer != customer || share.Status != "pending"))
                throw new ObligationShareConflict();
            var remainingBefore = check.Identity.AmountIrr;
            foreach (var share in ordered)
            {
                var obligation = state.Obligations.FirstOrDefault(o => o.Id == share.ObligationId);
                if (obligation is null || obligation.Customer != customer || obligation.Side != share.Side ||
                    obligation.Due != share.Due || obligation.OriginalIrr != share.OriginalIrr ||
                    obligation.OpenIrr != share.OpenIrr || share.OpenIrr <= 0 || share.ShareIrr <= 0 ||
                    share.ShareIrr > share.OpenIrr || share.ShareIrr > remainingBefore ||
                    share.RemainingAfterIrr != remainingBefore - share.ShareIrr)
                    throw new ObligationShareConflict();
                remainingBefore = share.RemainingAfterIrr;
            }
            if (remainingBefore != 0) throw new ObligationShareConflict();
            var obligationClaim = new PaymentClaim(Guid.NewGuid(), 0, Guid.Empty, saved.Version,
                check.Result.PolicyVersion, check.Result.RuleVersion, check.Result.BankStatus, check.Result.IdentifierLabel,
                check.Evidence, check.Identity, now, caseId, FinancialState: "unposted", ObligationCustomer: customer);
            var records = ordered.Select(share => new ObligationShare(Guid.NewGuid(), obligationClaim.Id, share.ObligationId,
                share.ShareIrr, "pending", share.Sequence, share.RemainingAfterIrr, share.OpenIrr)).ToArray();
            state.PaymentClaims.Add(obligationClaim);
            state.PaymentShares.AddRange(records);
            return obligationClaim;
        }
        var claim = new PaymentClaim(Guid.NewGuid(), orderId, planId, saved.Version,
            check.Result.PolicyVersion, check.Result.RuleVersion!, check.Result.BankStatus, check.Result.IdentifierLabel!,
            check.Evidence!, check.Identity!, now, caseId, FinancialState: "unposted");
        state.PaymentClaims.Add(claim);
        return claim;
    }

    // A determined timing case supplies only the time authorization. It cannot
    // approve an identifier, override duplicate detection, or approve a split.
    internal MatchResult? ClaimTimingPayment(string caseId)
    {
        lock (gate)
        {
            var proposal = CurrentTimingCreditProposal(caseId);
            if (proposal is null) return null;
            var row = state.Messages[proposal.MessageId - 1];
            var (_, slip, item) = ReviewCases(row).Single(x => x.Case.SlipId == proposal.SlipId);
            var reviewer = MatchReviewer(row, item, proposal.ReviewVersion);
            if (reviewer is null) return null;
            var check = CheckPaymentMatch(reviewer, row, item, slip, proposal, revalidating: true);
            if (ReleaseStageState(row.ChatId, "matching") == "shadow")
            {
                SaveSecurity(() => RecordShadowDecision("matching", $"message:{row.Id}", row.ChatId, row.Customer,
                    check.Result.Reasons.Length == 0 ? "would_match" : "hold",
                    check.Result.Reasons.FirstOrDefault() ?? "eligible"));
                return check.Result.PaymentId is not null ? check.Result :
                    check.Result.Reasons.Length == 0 ? check.Result with { Reasons = ["release_shadow_recorded"] } : check.Result;
            }
            if (check.Result.Reasons.Length != 0 || check.Result.PaymentId is not null) return check.Result;
            PaymentClaim? claim = null;
            SaveSecurity(() => claim = ClaimMatch(item, check, clock.GetUtcNow(), caseId));
            return check.Result with { PaymentId = claim!.Id };
        }
    }

    private StaffAccount? MatchReviewer(Incoming row, ReviewCase item, long version)
    {
        var action = item.History.SingleOrDefault(h => h.Action == "recheck" && h.Version == version);
        return action is null ? null : reviewStaff.SingleOrDefault(actor =>
            StoreUnits.Id(actor.TelegramId) == action.Actor && ReviewScope(actor, row));
    }

    // Downstream must call immediately before consuming; stale evidence, timing or policy cannot use a cached match.
    internal PaymentClaim? CurrentPaymentClaim(Guid id, bool recheckPolicy = false)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.FirstOrDefault(candidate => candidate.Id == id);
            if (claim is null || claim.Split is not null || claim.Invalidation is not null || state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId) is not { } row) return null;
            var selected = ReviewCases(row).FirstOrDefault(x => x.Case.SlipId == claim.Evidence.SlipId);
            if (selected.Case is null) return null;
            var timingCredit = claim.TimingCaseId is { } caseId ? CurrentTimingCreditProposal(caseId) : null;
            if (claim.TimingCaseId is not null && timingCredit is null || claim.TimingCaseId is null &&
                (selected.Case.Status != "matched" || selected.Case.PaymentId != id)) return null;
            var reviewer = MatchReviewer(row, selected.Case, claim.ReviewVersion);
            if (reviewer is null) return null;
            var check = CheckPaymentMatch(reviewer, row, selected.Case, selected.Slip, timingCredit, recheckPolicy: recheckPolicy);
            return check.Result.Reasons.Length == 0 && check.Result.PaymentId == id ? claim : null;
        }
    }
}
