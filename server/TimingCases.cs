using System.Globalization;

sealed record TimingCaseCommand(long ExpectedVersion, string? Action, string? Reason,
    string? Target = null, string? Outcome = null, string? Proof = null, string? FinalReference = null);
sealed record TimingCaseEvent(string Action, string Actor, StaffRole Role, DateTimeOffset At, long Version,
    string Reason, string? Target = null, string? Proof = null, string? FinalReference = null);
sealed record TimingDecisionSource(int CurrentRevision, string? Digest, TimingObservation? Observation);
sealed record TimingCreditProposal(string CaseId, long CaseVersion, int MessageId, int SourceRevision,
    string SlipId, int ReadingVersion, long ReviewVersion, int OrderId, int? ReceiveRequestId, Guid? AllocationPlanId, long AmountIrr);

sealed partial class Pilot
{
    private static bool ManagedTimingReason(string reason) =>
        reason is "BoundaryPending" or "LateSubmission" or "UnknownTime" or "PostCloseExtra";

    private bool TimingCaseScope(StaffAccount actor, Incoming row, TimingCase item)
    {
        if (actor.Role != StaffRole.Manager) return ReviewScope(actor, row);
        if (!reviewStaff.Contains(actor) || row.Mode == "sample" ||
            !Bound(row.ChatId, row.Customer, row.Binding) ||
            !CanManage(actor, new(row.Customer, default))) return false;
        if (item.OrderId is not int orderId) return true;
        return state.Orders.FirstOrDefault(order => order.Id == orderId) is { } linked &&
            linked.Payer == row.Customer && linked.PayerChat == row.ChatId && linked.PayerBinding == row.Binding &&
            linked.ReceiverChat is long receiver && Bound(receiver, linked.Receiver, linked.ReceiverBinding) &&
            CanManage(actor, new(linked.Receiver, default));
    }

    private bool CurrentCaseSource(Incoming row, TimingCase item) =>
        !row.Edited && !row.Quarantined && row.Revision == item.Revision && row.Digest == item.OriginalDigest &&
        ReviewCases(row).Any(candidate => candidate.Case.SlipId == item.SlipId &&
            candidate.Case.ReadingVersion == item.ReadingVersion);

    private bool TimingDecisionsEnabled() => settlementDays.CaseDecisionsEnabled && !EmergencyStopped();

    internal void ChangeTimingCase(StaffAccount actor, string id, TimingCaseCommand command)
    {
        lock (gate)
        {
            var index = state.TimingCases.FindIndex(item => item.Id == id);
            if (index < 0 || state.Messages.FirstOrDefault(row => row.Id == state.TimingCases[index].MessageId) is not { } row)
                throw new ScopeDenied();
            var item = state.TimingCases[index];
            if (!TimingCaseScope(actor, row, item)) throw new ScopeDenied();

            var action = Required(command.Action, "عملیات پرونده", 32);
            var reason = Required(command.Reason, "دلیل عملیات پرونده");
            var manager = actor.Role == StaffRole.Manager;
            if ((action is "decide" or "close" or "return_to_evidence") != manager ||
                manager && !TimingDecisionsEnabled()) throw new ScopeDenied();
            if (item.Version != command.ExpectedVersion || !ManagedTimingReason(item.Timing.Reason))
                throw new ReviewConflict();

            var now = clock.GetUtcNow();
            var version = checked(item.Version + 1);
            var actorId = StoreUnits.Id(actor.TelegramId);
            var decisionSource = new TimingDecisionSource(row.Revision, row.Digest, item.History?.LastOrDefault());
            switch (action)
            {
                case "assign" when item.Status is "pending" or "claimed" or "awaitingEvidence":
                    var target = reviewStaff.SingleOrDefault(account => StoreUnits.Id(account.TelegramId) == command.Target);
                    if (target is null || !ReviewScope(target, row) ||
                        !IsOwner(actor.TelegramId) && target != actor) throw new ScopeDenied();
                    if (!IsOwner(actor.TelegramId) && item.Owner is long owner && owner != actor.TelegramId)
                        throw new ReviewConflict();
                    item = item with { Owner = target.TelegramId, Status = item.Status == "pending" ? "claimed" : item.Status };
                    break;
                case "request_evidence" when item.Status is "claimed" or "awaitingEvidence":
                    if (item.Owner != actor.TelegramId && !IsOwner(actor.TelegramId)) throw new ScopeDenied();
                    item = item with { Status = "awaitingEvidence" };
                    break;
                case "decide" when item.Status is "claimed" or "awaitingEvidence":
                    if (command.Outcome is not ("credit" or "record")) throw new PilotException("نوع تصمیم را انتخاب کنید.");
                    var basis = command.Outcome == "credit" ? BuildTimingCreditProposal(row, item, version) : null;
                    item = item with { Status = "decided", DecisionBasis = basis,
                        DecisionSource = decisionSource,
                        Disposition = new(command.Outcome, item.Evidence, reason, actorId, now, version) };
                    break;
                case "close" when item.Status == "decided" && item.Disposition is not null:
                    if (item.DecisionSource != decisionSource) throw new ReviewConflict();
                    var proof = Required(command.Proof, "مدرک اقدام");
                    var reference = Required(command.FinalReference, "مرجع نهایی اقدام");
                    CheckReference(reference);
                    var proposal = item.Disposition.Value == "credit" ? BuildTimingCreditProposal(row, item, version) : null;
                    if (proposal is not null && item.DecisionBasis != (proposal with { CaseVersion = item.Disposition.Version }))
                        throw new ReviewConflict();
                    item = item with { Status = "closed", FinalReference = reference, CreditProposal = proposal };
                    break;
                case "return_to_evidence" when item.Status == "decided":
                    // Keep the earlier decision in the audit. An obsolete basis must be reviewed again.
                    item = item with { Status = "awaitingEvidence", DecisionBasis = null, Disposition = null, DecisionSource = null };
                    break;
                default:
                    throw new ReviewConflict();
            }

            var audit = new TimingCaseEvent(action, actorId, actor.Role, now, version, reason,
                action switch { "assign" => command.Target, "decide" => command.Outcome, _ => null }, action == "close" ? command.Proof?.Trim() : null, item.FinalReference);
            var saved = item with { Version = version, Actions = [.. item.Actions ?? [], audit] };
            SaveSecurity(() => state.TimingCases[index] = saved);
        }
    }

    private TimingCreditProposal BuildTimingCreditProposal(Incoming row, TimingCase item, long version)
    {
        if (!CurrentCaseSource(row, item)) throw new ReviewConflict();
        var (_, slip, review) = ReviewCases(row).Single(candidate => candidate.Case.SlipId == item.SlipId);
        if (!DepositorConfirmed(review, slip))
            throw new PilotException("نام واریزکننده باید با مدرک و تأیید صریح بررسی شود.");
        if (review.Status != "reviewed_pending_validation" || !SubmittedFieldsPresent(review, slip) ||
            (matching.Enabled ? slip is null || EffectiveIdentifier(review, slip) is null : Tracking(review, slip) is null) || BankDay(review, slip) is null || BankTime(review, slip) is null ||
            item.HeldIrr is not long amount || ReceiptAmount(review, slip) != amount ||
            (review.OrderId ?? row.OrderId) != item.OrderId)
            throw new PilotException("بازبینی کامل فیش و دستور مرتبط برای پیشنهاد اعتبار الزامی است.");
        if (item.OrderId is not int orderId ||
            state.Orders.FirstOrDefault(order => order.Id == orderId) is not { } linked ||
            linked.Quarantined || linked.EvidenceChanged || linked.Cancellation?.VerifiedAt is not null ||
            linked.Payer != row.Customer || linked.PayerChat != row.ChatId || linked.PayerBinding != row.Binding ||
            !Bound(row.ChatId, row.Customer, row.Binding) || linked.ReceiverChat is not long receiver ||
            !Bound(receiver, linked.Receiver, linked.ReceiverBinding)) throw new ReviewConflict();
        return new(item.Id, version, row.Id, row.Revision, item.SlipId, item.ReadingVersion, review.Version,
            linked.Id, linked.ReceiveRequestId, linked.AllocationPlanId, amount);
    }

    private bool CreditProposalIsCurrent(Incoming row, TimingCase item, TimingCreditProposal proposal)
    {
        try { return BuildTimingCreditProposal(row, item, item.Version) == proposal; }
        catch (Exception problem) when (problem is PilotException or ReviewConflict) { return false; }
    }

    // S17 must check this immediately before consuming a proposal, then apply its own validation.
    internal TimingCreditProposal? CurrentTimingCreditProposal(string id)
    {
        lock (gate)
        {
            if (!TimingDecisionsEnabled()) return null;
            var item = state.TimingCases.FirstOrDefault(item => item.Id == id);
            if (item is not { Status: "closed", CreditProposal: { } proposal } ||
                state.Messages.FirstOrDefault(row => row.Id == item.MessageId) is not { } row) return null;
            return CreditProposalIsCurrent(row, item, proposal) ? proposal : null;
        }
    }
}
