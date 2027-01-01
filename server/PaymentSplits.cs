using System.Globalization;

sealed record SplitBasis(int RequestVersion, long Remaining, int Pending, int Applied);
sealed record SplitProposal(Guid Key, long Version, long Ordinary, long Extra, SplitBasis Basis,
    string Reason, string Actor, DateTimeOffset At);
sealed record SplitAudit(Guid Key, string Reason, string Actor, DateTimeOffset At, string? Evidence = null);
sealed record SurplusCase(Guid Id, long AmountIrr);
sealed record SplitApproval(SplitAudit Audit, Guid OrdinaryId, SurplusCase Surplus);
sealed record PaymentSplit(SplitProposal[] Proposals, SplitApproval? Approval = null, SplitAudit? NonPayment = null);
sealed record SplitCommand(string? Action, Guid Key, long ExpectedVersion, string? Reason,
    string? SlipId = null, long ReviewVersion = 0, string? OrdinaryIrr = null, string? ExtraIrr = null, string? Evidence = null);
sealed record SplitPortion(Guid Id, string AmountIrr, string Status);
sealed record SplitView(Guid PaymentId, long Version, string GrossIrr, string OrdinaryIrr, string ExtraIrr,
    string Status, string Reason, SplitPortion? Ordinary, SplitPortion? Surplus, bool CanApprove, bool CanReport,
    string? TimingCaseId, CreditorBalanceView? CreditorBalance = null);
sealed record OrdinaryPayment(Guid PaymentId, string OperationKey, int OrderId, Guid PlanId, long AmountIrr, Guid? PortionId);

sealed partial class Pilot
{
    private static long PendingOrdinary(PaymentClaim claim, AllocationShare share)
    {
        if (claim.Invalidation?.CapacityReleased == true ||
            share.Verified?.Any(item => item.OperationKey == claim.OperationKey) == true) return 0;
        return claim.Split is null ? claim.Identity.AmountIrr :
            claim.Split.Approval is null ? 0 : claim.Split.Proposals[^1].Ordinary;
    }

    private SplitBasis SplitCapacity(Order order, AllocationReservation reservation, AllocationShare share,
        PaymentClaim? origin, bool postClose)
    {
        var request = state.ReceiveRequests.Single(item => item.Id == reservation.RequestId);
        var revision = request.Revisions[^1];
        var shares = state.Allocations.Where(item => item.RequestId == request.Id)
            .SelectMany(item => item.Shares).ToDictionary(item => item.OrderId);
        var orders = state.Orders.Where(item => shares.ContainsKey(item.Id));
        var requestRoom = revision.TotalIrr;
        var orderRoom = Outstanding(order);
        foreach (var candidate in orders)
        {
            var paid = shares[candidate.Id].Verified is { Length: > 0 } applications
                ? applications.Where(payment => payment.CorrectionKey is null).Sum(payment => payment.AmountIrr) : candidate.StoredPaidIrr;
            requestRoom -= Math.Min(requestRoom, paid);
        }
        var pending = 0;
        foreach (var claim in state.PaymentClaims.Where(item => item != origin && shares.ContainsKey(item.OrderId)))
        {
            var amount = PendingOrdinary(claim, shares[claim.OrderId]);
            if (amount <= 0) continue;
            pending++;
            requestRoom -= Math.Min(requestRoom, amount);
            if (claim.OrderId == order.Id) orderRoom -= Math.Min(orderRoom, amount);
        }
        return new(revision.Version, postClose ? 0 : Math.Min(requestRoom, orderRoom), pending,
            share.Verified?.Length ?? 0);
    }

    private bool SplitWithinPolicy(Incoming row, PaymentMatchCheck check, long ordinary)
    {
        // D05A2 — an obligation-share split has no receive request; the general stop/restriction
        // policies scoped to the direct customer and receipt bank day apply instead.
        if (check.Result.AllocationId is null && check.Result.ObligationShares is not null)
            return ObligationPostingPolicyAllowed(row.Customer, check.Identity?.Day ?? default, ordinary);
        var order = state.Orders.Single(item => item.Id == check.Result.AllocationId);
        var request = state.ReceiveRequests.Single(item => item.Id == order.ReceiveRequestId);
        var revision = request.Revisions[^1];
        var candidate = new PolicyCandidate(PolicyStage.Posting, request.Id, revision.Version,
            row.Customer, row.ChatId, row.Binding, ordinary);
        var (hold, _, _, policies) = CheckCandidate(candidate, clock.GetUtcNow(), validateAmount: ordinary > 0);
        return hold is null && (ordinary == 0 || !policies.Any(item => item.Rule.Action == PolicyAction.Restrictions &&
            (ordinary > PolicyAmount(item.Rule.MaximumIrr, false) || item.Rule.MinimumCreditIrr is not null)));
    }

    private bool CanApproveSplit(StaffAccount actor) => matching.SplitApprovers?.Contains(actor.TelegramId) == true;
    // D05A2 — obligation split non-payment/correction belongs to D06A1; fail closed until then.
    private static bool CanReportSplit(StaffAccount actor, PaymentClaim claim) =>
        actor.Role == StaffRole.Operator && claim.ObligationCustomer is null && claim.Split?.Approval is not null &&
        claim.Split.NonPayment is null && claim.Reportable;

    private static long? SplitReviewVersion(ReviewCase item) => item.History.LastOrDefault(action => action.Action == "recheck")?.Version;

    private (PaymentMatchCheck? Check, string? TimingCaseId) SplitSource(Incoming row, ReviewCase item, Slip? slip, bool recheckPolicy = false)
    {
        if (!matching.SplitsEnabled || item.Status != "reviewed_pending_validation" ||
            SplitReviewVersion(item) is not long version || MatchReviewer(row, item, version) is not { } reviewer)
            return (null, null);
        var timing = state.TimingCases.FirstOrDefault(candidate => candidate.MessageId == row.Id &&
            candidate.SlipId == item.SlipId && candidate.ReadingVersion == item.ReadingVersion &&
            candidate.Revision == row.Revision && candidate.CreditProposal is not null);
        var credit = timing is null ? null : CurrentTimingCreditProposal(timing.Id);
        if (timing is not null && credit is null) return (null, null);
        var check = CheckPaymentMatch(reviewer, row, item, slip, credit, recheckPolicy: recheckPolicy);
        return (check.Result.Reasons is ["OverShare"] ? check : null, credit?.CaseId);
    }

    private static long SplitAmount(string? input) => long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        ? value : throw new PilotException("مبلغ بخش تقسیم باید عدد صحیح نامنفی به ریال باشد.");

    private static bool ValidSplit(long gross, long ordinary, long extra, SplitBasis basis) =>
        ordinary >= 0 && ordinary <= basis.Remaining && ordinary <= gross && extra > 0 && extra == checked(gross - ordinary);

    private bool CurrentSplit(Incoming row, ReviewCase item, Slip? slip, PaymentClaim claim, bool recheckPolicy = false)
    {
        if (claim.Invalidation is not null || claim.Split is not { NonPayment: null } split ||
            SplitReviewVersion(item) != claim.ReviewVersion) return false;
        var (check, timingId) = SplitSource(row, item, slip, recheckPolicy);
        if (check?.Basis is not { } basis || check.Result.PaymentId != claim.Id || timingId != claim.TimingCaseId) return false;
        var proposal = split.Proposals[^1];
        if (!(proposal.Basis.RequestVersion == basis.RequestVersion &&
            (split.Approval is not null || proposal.Basis == basis) &&
            ValidSplit(claim.Identity.AmountIrr, proposal.Ordinary, proposal.Extra, basis) &&
            SplitWithinPolicy(row, check, proposal.Ordinary))) return false;
        if (claim.ObligationCustomer is null) return true;
        if (proposal.Ordinary == 0) return split.Approval is not null;
        return ObligationSharesCurrent(claim, proposal.Ordinary);
    }

    private SplitView PaymentSplitView(StaffAccount actor, PaymentClaim claim, bool current)
    {
        var split = claim.Split!;
        var proposal = split.Proposals[^1];
        var approved = split.Approval;
        var posted = state.Postings.SingleOrDefault(operation => operation.Key == claim.OperationKey);
        var status = split.NonPayment is not null ? "non_payment_reported" : !current && posted?.State != "verified" ? "split_held" :
            approved is not null ? "split_approved" : "split_proposed";
        return new(claim.Id, proposal.Version, IrrText(claim.Identity.AmountIrr), IrrText(proposal.Ordinary),
            IrrText(proposal.Extra), status, proposal.Reason,
            approved is null ? null : new(approved.OrdinaryId, IrrText(proposal.Ordinary),
                split.NonPayment is null && posted?.State == "verified" ? "verified" :
                split.NonPayment is null && proposal.Ordinary == 0 ? "no_ordinary" : status),
            approved is null ? null : new(approved.Surplus.Id, IrrText(approved.Surplus.AmountIrr), status),
            current && approved is null && CanApproveSplit(actor), CanReportSplit(actor, claim), claim.TimingCaseId,
            CreditorBalanceViewForPayment(claim.Id));
    }

    private bool CanReadSplit(StaffAccount actor, Incoming row, PaymentClaim claim) =>
        ReviewScope(actor, row) && (claim.ObligationCustomer is not null ||
            state.Orders.FirstOrDefault(order => order.Id == claim.OrderId) is { } order && CanRead(actor, order));

    private SplitView[] ReviewSplits(StaffAccount actor, Incoming row, ReviewCase item, Slip? slip) =>
        state.PaymentClaims.Where(claim => claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == item.SlipId &&
            claim.Split is not null && CanReadSplit(actor, row, claim)).Select(claim =>
            PaymentSplitView(actor, claim, CurrentSplit(row, item, slip, claim))).ToArray();

    internal SplitView ProposeSplit(StaffAccount actor, int id, SplitCommand command)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(item => item.Id == id);
            if (row is null || !ReviewScope(actor, row) || !reviewPolicy.Enabled) throw new ScopeDenied();
            var (_, slip, item) = ReviewCases(row).SingleOrDefault(candidate => candidate.Case.SlipId == command.SlipId);
            if (item is null || item.Version != command.ReviewVersion || command.Key == Guid.Empty ||
                !ActiveClaim(item, clock.GetUtcNow()) || item.Owner != actor.TelegramId) throw new ReviewConflict();
            var reason = Required(command.Reason, "دلیل تقسیم");
            var ordinary = SplitAmount(command.OrdinaryIrr);
            var extra = SplitAmount(command.ExtraIrr);
            var previous = state.PaymentClaims.FirstOrDefault(claim => claim.Split?.Proposals.Any(p => p.Key == command.Key) == true);
            if (previous is not null)
            {
                var old = previous.Split!.Proposals.Single(p => p.Key == command.Key);
                if (previous.Evidence.MessageId != id || previous.Evidence.SlipId != command.SlipId ||
                    old.Actor != StoreUnits.Id(actor.TelegramId) || old.Reason != reason || old.Version - 1 != command.ExpectedVersion ||
                    old.Ordinary != ordinary || old.Extra != extra) throw new ReviewConflict();
                return PaymentSplitView(actor, previous, CurrentSplit(row, item, slip, previous));
            }

            var (check, timingId) = SplitSource(row, item, slip);
            if (check?.Basis is not { } basis || check.Identity is not { } identity) throw new ReviewConflict();
            var obligation = check.Result.AllocationId is null;
            if (obligation && check.Result.ObligationShares is null) throw new ReviewConflict();
            var existing = state.PaymentClaims.FirstOrDefault(claim => claim.Id == check.Result.PaymentId);
            if (existing is { Split.Approval: not null } || existing is not null && (existing.Split is null ||
                existing.TimingCaseId != timingId || existing.ReviewVersion != SplitReviewVersion(item)) ||
                (existing?.Split?.Proposals[^1].Version ?? 0) != command.ExpectedVersion) throw new ReviewConflict();
            if (existing is not null && (existing.ObligationCustomer is not null) != obligation) throw new ReviewConflict();
            if (!ValidSplit(identity.AmountIrr, ordinary, extra, basis) || !SplitWithinPolicy(row, check, ordinary))
                throw new PilotException("جمع تقسیم و سهم عادی باید با مبلغ کل و حدود جاری سازگار باشد.");
            ObligationSharePlan[]? obligationShares = null;
            if (obligation)
            {
                // D05A2 — over-total obligation receipt: the ordinary portion must be fully allocatable
                // by the deterministic Q-22 plan over the current open obligations.
                if (ordinary > 0)
                {
                    var (planned, remainder, _) = CurrentObligationShares(row.Customer, ordinary);
                    if (planned.Length == 0 || remainder != 0)
                        throw new PilotException("سهم عادی با ماندهٔ تعهدات جاری سازگار نیست.");
                    obligationShares = planned;
                }
                else obligationShares = [];
            }
            var proposal = new SplitProposal(command.Key, checked(command.ExpectedVersion + 1), ordinary, extra, basis,
                reason, StoreUnits.Id(actor.TelegramId), clock.GetUtcNow());
            var split = new PaymentSplit([..existing?.Split?.Proposals ?? [], proposal]);
            var saved = existing is null
                ? new PaymentClaim(Guid.NewGuid(), obligation ? 0 : check.Result.AllocationId!.Value,
                    obligation ? Guid.Empty : check.PlanId!.Value,
                    SplitReviewVersion(item)!.Value, check.Result.PolicyVersion, check.Result.RuleVersion!,
                    check.Result.BankStatus, check.Result.IdentifierLabel!, check.Evidence!, identity,
                    proposal.At, timingId, FinancialState: "unposted", Split: split,
                    ObligationCustomer: obligation ? row.Customer : null)
                : existing with { Split = split };
            SaveSecurity(() =>
            {
                if (existing is null) state.PaymentClaims.Add(saved);
                else state.PaymentClaims[state.PaymentClaims.IndexOf(existing)] = saved;
                if (obligation)
                {
                    state.PaymentShares.RemoveAll(share => share.PaymentClaimId == saved.Id);
                    foreach (var share in obligationShares!)
                        state.PaymentShares.Add(new ObligationShare(Guid.NewGuid(), saved.Id, share.ObligationId,
                            share.ShareIrr, "pending", share.Sequence, share.RemainingAfterIrr, share.OpenIrr));
                }
            });
            return PaymentSplitView(actor, saved, true);
        }
    }

    private (PaymentClaim Claim, Incoming Row) ReadSplitSource(StaffAccount actor, Guid paymentId)
    {
        var claim = state.PaymentClaims.FirstOrDefault(item => item.Id == paymentId && item.Split != null);
        if (claim is null || state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId) is not { } row ||
            !CanReadSplit(actor, row, claim)) throw new ScopeDenied();
        return (claim, row);
    }

    private bool CurrentSplitForRow(Incoming row, PaymentClaim claim, bool recheckPolicy = false)
    {
        var (_, slip, item) = ReviewCases(row).FirstOrDefault(candidate => candidate.Case.SlipId == claim.Evidence.SlipId);
        return item is not null && CurrentSplit(row, item, slip, claim, recheckPolicy);
    }

    internal SplitView ReadSplit(StaffAccount actor, Guid paymentId)
    {
        lock (gate)
        {
            var (claim, row) = ReadSplitSource(actor, paymentId);
            return PaymentSplitView(actor, claim, CurrentSplitForRow(row, claim));
        }
    }

    internal SplitView ChangeSplit(StaffAccount actor, Guid paymentId, SplitCommand command)
    {
        lock (gate)
        {
            var (claim, row) = ReadSplitSource(actor, paymentId);
            var split = claim.Split!;
            var approve = command.Action == "approve";
            if (approve ? !CanApproveSplit(actor) : command.Action != "report_non_payment" || actor.Role != StaffRole.Operator)
                throw new ScopeDenied();
            var proposal = split.Proposals[^1];
            if (command.Key == Guid.Empty || command.ExpectedVersion != proposal.Version) throw new ReviewConflict();
            var audit = new SplitAudit(command.Key, Required(command.Reason, "دلیل"), StoreUnits.Id(actor.TelegramId), clock.GetUtcNow());
            if (!approve) audit = audit with { Evidence = Required(command.Evidence, "مستند عدم واریز") };
            var current = CurrentSplitForRow(row, claim);
            var prior = approve ? split.Approval?.Audit : split.NonPayment;
            if (prior is not null)
            {
                if (prior != (audit with { At = prior.At })) throw new ReviewConflict();
                return PaymentSplitView(actor, claim, current);
            }
            if (approve)
            {
                if (!current) throw new ReviewConflict();
                split = split with { Approval = new(audit, Guid.NewGuid(), new(Guid.NewGuid(), proposal.Extra)) };
            }
            else
            {
                if (!CanReportSplit(actor, claim)) throw new ReviewConflict();
                split = split with { NonPayment = audit };
            }
            var saved = claim with { Split = split };
            SaveSecurity(() =>
            {
                state.PaymentClaims[state.PaymentClaims.IndexOf(claim)] = saved;
                if (approve)
                    // D06B1 — the approved split's surplus becomes a pending customer creditor balance
                    // (Q-10) awaiting the Accountant; the original SurplusCase stays record-only.
                    AddPendingCreditorBalance(claim, claim.ObligationCustomer ?? row.Customer, proposal.Extra, actor, audit.At);
                else SaveNonPaymentReport(claim, audit);
            });
            return PaymentSplitView(actor, saved, current);
        }
    }

    // S18 must begin its durable operation under the same writer gate and apply
    // fresh balance/policy checks before using this amount and the root key.
    internal OrdinaryPayment? CurrentOrdinaryPayment(Guid id, bool recheckPolicy = false)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.FirstOrDefault(item => item.Id == id);
            if (claim is null || claim.Invalidation is not null || state.NonPaymentReports.Any(x => x.PaymentId == id)) return null;
            var share = state.Allocations.FirstOrDefault(item => item.PlanId == claim.PlanId)?
                .Shares.SingleOrDefault(item => item.OrderId == claim.OrderId);
            if (share is null || share.Verified?.Any(item => item.OperationKey == claim.OperationKey) == true) return null;
            if (claim.Split is null)
                return CurrentPaymentClaim(id, recheckPolicy) is null ? null : new(id, claim.OperationKey, claim.OrderId, claim.PlanId, claim.Identity.AmountIrr, null);
            if (claim.Split.Approval is not { } approval || claim.Split.Proposals[^1].Ordinary <= 0 ||
                state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId) is not { } source ||
                !CurrentSplitForRow(source, claim, recheckPolicy)) return null;
            return new(id, claim.OperationKey, claim.OrderId, claim.PlanId, claim.Split.Proposals[^1].Ordinary, approval.OrdinaryId);
        }
    }
}
