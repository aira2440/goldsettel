using System.Text.Json;

sealed record PostingSummary(string InstructionId, string AmountIrr, DateOnly BankDay, TimeOnly BankTime,
    string Status, string Bank, string IdentifierLabel, string Identifier);
sealed record PostingOperation(Guid PaymentId, string Key, int OrderId, Guid PlanId, long AmountIrr, string Payer,
    string Receiver, Guid? PortionId, string State = "ready", string? RefA = null, string? RefB = null,
    long? ExternalVersion = null, long? SnapshotVersion = null, DateTimeOffset? SnapshotAsOf = null,
    long? PolicyVersion = null, int? RequestVersion = null, string? OriginalKey = null,
    string? Reason = null, PostingSummary? Summary = null, SummaryDelivery? Delivery = null);
// D06A1 — Q-09 approved 2026-12-25: the trailing optional fields are additive; existing fields
// (PaymentId, Audit) are untouched and older projections load nulls. ReconciliationStatus is one of
// reported | correction_queued | corrected | late_review; AnchorAmbiguous records EDGE-Q09-2.
sealed record NonPaymentReport(Guid PaymentId, SplitAudit Audit,
    DateTimeOffset? ReportedAt = null, DateTimeOffset? DueAt = null, bool? OnTime = null, bool? LateFlag = null,
    string? ReconciliationStatus = null, string? ReconciliationNote = null, long? ActorRole = null,
    bool? AnchorAmbiguous = null);
sealed record NonPaymentInput(Guid Key, string? Reason, long ExpectedVersion, string? Evidence, string? Note = null);
sealed record PostingView(Guid PaymentId, string State, string? Reason, string AmountIrr, string? OpenIrr,
    string BankStatus, string CollectionStatus, string? RefA, string? RefB, string? CorrectionState,
    string? CorrectionReason, string? CorrectionRefA, string? CorrectionRefB, bool CanReport, long Version, bool Reconcile, SummaryDelivery? Delivery, int RequestId, int OrderId,
    DateTimeOffset? ReportedAt = null, DateTimeOffset? DueAt = null, bool? OnTime = null, bool? LateFlag = null,
    string? ReconciliationStatus = null, string? ReconciliationNote = null, long? ActorRole = null, bool? AnchorAmbiguous = null);
// D06A1 read-only collection view (GET /api/payments/{paymentId}/collection): existing posting/summary
// status plus report/correction audit. Allowlisted fields only — no raw media or personal fields (Q-11).
sealed record CollectionReport(Guid PaymentId, Guid Key, string Actor, long? ActorRole, string Reason, string? Evidence,
    DateTimeOffset At, DateTimeOffset? ReportedAt, DateTimeOffset? DueAt, bool? OnTime, bool? LateFlag,
    string? ReconciliationStatus, string? ReconciliationNote, bool? AnchorAmbiguous);
sealed record CollectionCorrection(Guid PaymentId, string Key, string OriginalKey, string State, string? Reason,
    string? RefA, string? RefB, long? ExternalVersion, int? RequestVersion, bool Verified);
sealed record CollectionAudit(DateTimeOffset At, string Kind, string Outcome);
sealed record CollectionView(Guid PaymentId, string BankStatus, string CollectionStatus, string? PostingState,
    string? PostingReason, string? PostingRefA, string? PostingRefB, string? CorrectionState, string? ReconciliationStatus,
    DateTimeOffset? ReportedAt, DateTimeOffset? DueAt, bool? OnTime, bool? LateFlag, string? ReconciliationNote,
    long? ActorRole, bool? AnchorAmbiguous, bool CanReport, long Version, DateOnly BankDay, TimeOnly BankTime,
    string AmountIrr, string Bank, string IdentifierLabel, string Identifier, CollectionReport? Report,
    CollectionCorrection? Correction, PostingSummary? Summary, CollectionAudit[] Audit);

sealed partial class Pilot
{
    private readonly bool mockPostingEnabled;
    private readonly IKimiaPosting? posting;

    private (AllocationReservation Reservation, AllocationShare Share, Order Order)? PostingAllocation(PaymentClaim claim)
    {
        var order = state.Orders.SingleOrDefault(item => item.Id == claim.OrderId);
        var reservation = state.Allocations.SingleOrDefault(item => item.PlanId == claim.PlanId);
        var share = reservation?.Shares.SingleOrDefault(item => item.OrderId == claim.OrderId);
        if (order is null || reservation is null || share is null || order.Quarantined ||
            order.AllocationPlanId != claim.PlanId || order.ReceiveRequestId != claim.Identity.RequestId ||
            reservation.RequestId != claim.Identity.RequestId || reservation.AccountVersion != claim.Identity.AccountVersion ||
            order.AccountVersion != reservation.AccountVersion || order.StoredAmountIrr != share.AmountIrr ||
            order.Payer != share.Payer || order.PayerChat != share.ChatId || order.PayerBinding != share.Binding)
            return null;
        return (reservation, share, order);
    }

    private PostingOperation? CorrectionFor(Guid id) =>
        state.Postings.SingleOrDefault(operation => operation.PaymentId == id && operation.OriginalKey is not null);

    // D05A2 — obligation-share non-collection/correction has no supported correction path in the
    // existing mechanism (`ObligationPostingGuard` returns `correction_unsupported`); D06A1 extends
    // the existing order/allocation non-payment flow only, so obligation claims stay fail-closed.
    // (Discovery recorded in handoffs/D06A1.md — no new obligation correction policy invented.)
    private bool CanReportNonPayment(StaffAccount actor, Incoming row, PaymentClaim claim) =>
        actor.Role == StaffRole.Operator && claim.ObligationCustomer is null && CanReadSplit(actor, row, claim) && claim.Reportable;

    // D06A1 — Q-09 anchor day (EDGE-Q09-2): use only existing evidence (bank day on the slip plus
    // the Telegram send/receipt timestamps). Conflicting days are ambiguous: flag and route to
    // reconciliation review instead of inventing an anchor rule.
    private static (DateOnly? Day, bool Ambiguous) NonPaymentAnchorDay(PaymentClaim claim, Incoming? row)
    {
        if (row is null) return (null, true);
        var bankDay = claim.Identity.Day;
        var slipDay = TehranClock.Day(row.SentAt);
        DateOnly? receivedDay = row.ReceivedAt is { } received ? TehranClock.Day(received) : null;
        return slipDay == bankDay && (receivedDay is null || receivedDay == bankDay)
            ? (bankDay, false) : (null, true);
    }

    // Late reports (EDGE-Q09-1) and an ambiguous anchor day (EDGE-Q09-2) are recorded and routed to
    // reconciliation review; they never auto-apply a correction and never auto-reject. Legacy reports
    // stored before this change (null status) keep the existing on-time correction behaviour.
    private static bool ReportQueuesCorrection(NonPaymentReport report) =>
        report.ReconciliationStatus is not "late_review";

    private static string? OptionalReconciliationNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var text = note.Trim();
        return text.Length <= 500 ? text : throw new PilotException("یادداشت هم‌ترازی حداکثر ۵۰۰ نویسه است.");
    }

    private static string? ReconciliationStatusOf(NonPaymentReport? report, PostingOperation? correction)
    {
        if (report is null) return null;
        if (correction?.State == "verified") return "corrected";
        if (report.ReconciliationStatus == "late_review") return "late_review";
        if (correction is not null && report.ReconciliationStatus is "reported" or null) return "correction_queued";
        return report.ReconciliationStatus ?? "reported";
    }

    private void SaveNonPaymentReport(PaymentClaim claim, SplitAudit audit, long actorRole = (long)StaffRole.Operator, string? note = null)
    {
        var row = state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
        var (anchorDay, anchorAmbiguous) = NonPaymentAnchorDay(claim, row);
        var dueAt = anchorDay is { } day ? TehranClock.At(day, TehranClock.Cutoff) : (DateTimeOffset?)null;
        var reportedAt = audit.At;
        var onTime = dueAt is { } due ? reportedAt <= due : (bool?)null;
        var late = onTime is { } value ? !value : (bool?)null;
        bool? anchorFlag = anchorAmbiguous ? true : null;
        var original = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey && item.State == "verified");
        var status = anchorAmbiguous || late == true ? "late_review"
            : original is not null ? "correction_queued" : "reported";
        state.NonPaymentReports.Add(new(claim.Id, audit, reportedAt, dueAt, onTime, late, status, note, actorRole, anchorFlag));
        Log("non_payment_report", null, null, FormattableString.Invariant(
            $"id={claim.Id:D};key={audit.Key:D};status={status};onTime={(onTime is { } ok ? (ok ? "true" : "false") : "null")};late={(late == true ? "true" : "false")};anchorAmbiguous={(anchorAmbiguous ? "true" : "false")};edge={(anchorAmbiguous ? "EDGE-Q09-2" : late == true ? "EDGE-Q09-1" : "none")};actor={audit.Actor};actorRole={actorRole};dueAt={(dueAt is { } dueText ? dueText.ToString("O") : "null")};reportedAt={reportedAt:O}"));
        // Reporting non-collection always holds the recipient summary (no bank collection is
        // assumed); only an on-time report also queues the existing accounting correction.
        if (original is not null) HoldSummary(original);
        if (!ReportQueuesCorrection(state.NonPaymentReports[^1]) || original is null) return;
        var correctionKey = original.Key + ":non-payment";
        if (state.Postings.All(item => item.Key != correctionKey)) QueueCorrection(original);
    }

    private void QueueCorrection(PostingOperation original) =>
        state.Postings.Add(new(original.PaymentId, original.Key + ":non-payment", original.OrderId, original.PlanId,
            original.AmountIrr, original.Payer, original.Receiver, original.PortionId, OriginalKey: original.Key));

    internal PostingView ReportNonPayment(StaffAccount actor, Guid paymentId, NonPaymentInput input)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == paymentId);
            var row = claim is null ? null : state.Messages.SingleOrDefault(item => item.Id == claim.Evidence.MessageId);
            if (claim is null || row is null || !CanReportNonPayment(actor, row, claim)) throw new ScopeDenied();
            // The split route retains its S17A version and approval checks.
            if (claim.Split is not null || input.Key == Guid.Empty ||
                input.ExpectedVersion != claim.ReviewVersion)
                throw new ReviewConflict();
            var note = OptionalReconciliationNote(input.Note);
            var audit = new SplitAudit(input.Key, Required(input.Reason, "دلیل عدم واریز"), StoreUnits.Id(actor.TelegramId), clock.GetUtcNow(), Required(input.Evidence, "مستند عدم واریز"));
            var existing = state.NonPaymentReports.SingleOrDefault(item => item.PaymentId == claim.Id);
            if (existing is null) SaveSecurity(() => SaveNonPaymentReport(claim, audit, (long)actor.Role, note));
            else if (existing.Audit != (audit with { At = existing.Audit.At }) || existing.ReconciliationNote != note) throw new ReviewConflict();
            return ReadPosting(actor, row, claim);
        }
    }

    private PostingView[] ReviewPostings(StaffAccount actor, Incoming row, ReviewCase review) =>
        state.PaymentClaims.Where(claim => claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == review.SlipId &&
            (claim.ObligationCustomer is not null
                ? ReviewScope(actor, row) &&
                  (state.Postings.Any(operation => operation.Key == claim.OperationKey) ||
                   mockPostingEnabled && (claim.Split is null || claim.Split.Approval is not null && claim.Split.Proposals[^1].Ordinary > 0))
                : CanReadSplit(actor, row, claim) &&
                  (mockPostingEnabled && (claim.Split is null || claim.Split.Approval is not null && claim.Split.Proposals[^1].Ordinary > 0) ||
                   state.Postings.Any(operation => operation.Key == claim.OperationKey))))
            .Select(claim => ReadPosting(actor, row, claim)).ToArray();

    private PostingView ReadPosting(StaffAccount actor, Incoming row, PaymentClaim claim)
    {
        var operation = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey);
        var correction = CorrectionFor(claim.Id);
        var allocation = PostingAllocation(claim);
        var report = state.NonPaymentReports.LastOrDefault(item => item.PaymentId == claim.Id);
        var reported = report is not null;
        var collection = reported ? correction?.State == "verified" ? "corrected" : "reported_unpaid" : CollectionUnknown;
        var amount = operation?.AmountIrr ?? claim.Split?.Proposals[^1].Ordinary ?? claim.Identity.AmountIrr;
        return new(claim.Id, operation?.State ?? (claim.Invalidation is null ? "ready" : "correctiveReview"),
            operation is { State: "verified" } && claim.Invalidation is not null ? "evidence_changed" : operation?.Reason,
            IrrText(amount), allocation is { } current ? IrrText(Outstanding(current.Order)) : null,
            claim.BankStatus, collection, operation?.RefA, operation?.RefB, correction?.State, correction?.Reason,
            correction?.RefA, correction?.RefB, !reported && claim.Split is null &&
                CanReportNonPayment(actor, row, claim), claim.ReviewVersion, reported && claim.BankConflict, operation?.Delivery, claim.Identity.RequestId, claim.OrderId,
            report is null ? null : report.ReportedAt ?? report.Audit.At, report?.DueAt, report?.OnTime, report?.LateFlag,
            ReconciliationStatusOf(report, correction), report?.ReconciliationNote, report?.ActorRole, report?.AnchorAmbiguous);
    }

    // D06A1 — read-only collection/reconciliation view: Owner (configured owner), Operator and
    // Accountant readers per the existing group/order scope; internal payload returns the existing
    // posting/summary status plus report/correction audit without assuming bank collection.
    private bool CollectionReadScope(StaffAccount actor, Incoming row, PaymentClaim claim) =>
        IsOwner(actor.TelegramId) ||
        CanRead(actor, row, null) && (claim.ObligationCustomer is not null ||
            state.Orders.FirstOrDefault(order => order.Id == claim.OrderId) is { } order && CanRead(actor, order));

    internal CollectionView ReadCollection(StaffAccount actor, Guid paymentId)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.FirstOrDefault(item => item.Id == paymentId);
            var row = claim is null ? null : state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
            if (claim is null || row is null || !CollectionReadScope(actor, row, claim)) throw new ScopeDenied();
            var operation = state.Postings.FirstOrDefault(item => item.Key == claim.OperationKey);
            var correction = CorrectionFor(claim.Id);
            var report = state.NonPaymentReports.LastOrDefault(item => item.PaymentId == claim.Id);
            var collection = report is null ? CollectionUnknown : correction?.State == "verified" ? "corrected" : "reported_unpaid";
            var id = claim.Id.ToString("D");
            var audit = state.Activity.Where(item =>
                    item.Kind == "non_payment_report" && item.Outcome.Contains($"id={id};", StringComparison.Ordinal) ||
                    item.Kind == "payment_posting" && item.Outcome.Contains($"id={id};", StringComparison.Ordinal) ||
                    item.Kind == "sensitive_approval" && item.Outcome.Contains($"customer={id};", StringComparison.Ordinal) &&
                        (item.Outcome.Contains("action=NonPayment;", StringComparison.Ordinal) ||
                         item.Outcome.Contains("action=SplitReport;", StringComparison.Ordinal)))
                .Select(item => new CollectionAudit(item.At, item.Kind, item.Outcome)).ToArray();
            var status = ReconciliationStatusOf(report, correction);
            return new(claim.Id, claim.BankStatus, collection, operation?.State, operation?.Reason, operation?.RefA,
                operation?.RefB, correction?.State, status, report is null ? null : report.ReportedAt ?? report.Audit.At,
                report?.DueAt, report?.OnTime, report?.LateFlag, report?.ReconciliationNote, report?.ActorRole,
                report?.AnchorAmbiguous, report is null && claim.Split is null && CanReportNonPayment(actor, row, claim),
                claim.ReviewVersion, claim.Identity.Day, claim.Identity.Time, IrrText(claim.Identity.AmountIrr),
                claim.Identity.Bank, claim.IdentifierLabel, claim.Identity.Identifier,
                report is null ? null : new CollectionReport(claim.Id, report.Audit.Key, report.Audit.Actor, report.ActorRole,
                    report.Audit.Reason, report.Audit.Evidence, report.Audit.At, report.ReportedAt ?? report.Audit.At,
                    report.DueAt, report.OnTime, report.LateFlag, status, report.ReconciliationNote, report.AnchorAmbiguous),
                correction is null ? null : new CollectionCorrection(claim.Id, correction.Key, correction.OriginalKey!,
                    correction.State, correction.Reason, correction.RefA, correction.RefB, correction.ExternalVersion,
                    correction.RequestVersion, correction.State == "verified"),
                operation?.Summary, audit);
        }
    }

    // S19 can read this allowlisted payload only for the originally authorized binding.
    internal PostingSummary? PostingSummaryFor(Guid id, long recipient)
    {
        lock (gate)
        {
            var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == id);
            if (claim is null || claim.Invalidation is not null || EmergencyStopped() ||
                state.NonPaymentReports.Any(item => item.PaymentId == id) || PostingAllocation(claim) is not { } current)
                return null;
            var order = current.Order;
            if (order.EvidenceChanged || order.ReceiverChat != recipient || !Bound(recipient, order.Receiver, order.ReceiverBinding) ||
                order.PayerChat is not long payer || !Bound(payer, order.Payer, order.PayerBinding))
                return null;
            return state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey && item.State == "verified")?.Summary;
        }
    }

    internal async Task ProcessPostingQueue(CancellationToken ct)
    {
        Guid[] ids;
        lock (gate)
        {
            if (RecoveryHeld || !mockPostingEnabled || posting is null) return;
            ids = state.PaymentClaims.Where(claim => claim.Invalidation?.CapacityReleased != true)
                .Select(claim => claim.Id).ToArray();
        }
        foreach (var id in ids)
            await ProcessPosting(id, ct);
    }

    internal async Task ProcessPosting(Guid id, CancellationToken ct)
    {
        bool obligationClaim;
        lock (gate)
            obligationClaim = state.PaymentClaims.Any(item => item.Id == id && item.ObligationCustomer is not null);
        if (obligationClaim)
        {
            await ProcessObligationPosting(id, ct);
            return;
        }
        (string Payer, KimiaDue Due)? due = null;
        Guid? shadow = null;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !mockPostingEnabled || posting is null || capturing ||
                state.PaymentClaims.SingleOrDefault(item => item.Id == id) is not { } claim)
                return;
            var prior = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey);
            if (prior?.State == "verified")
            {
                if (CorrectionFor(id) is { State: not "verified" } correction)
                {
                    if (claim.BankConflict && correction.RequestVersion is null)
                        MarkPosting(claim, correction, "correctiveReview", "bank_confirmation_conflict");
                    else AdvancePosting(claim, correction, null, ct);
                }
                return;
            }
            if (prior is null && (claim.FinancialState != "unposted" || CurrentOrdinaryPayment(id, recheckPolicy: true) is null))
                return;
            // S26 staged release: stop holds new accounting writes (intake continues);
            // a disabled group posting stage blocks this group; shadow records the
            // decision with the same guards and never writes a posting or calls Kimia.
            var order = state.Orders.SingleOrDefault(item => item.Id == claim.OrderId);
            var releaseChat = order?.PayerChat ?? order?.ReceiverChat;
            var postingStage = releaseChat is long releaseChatId ? ReleaseStageState(releaseChatId, "posting") : "enabled";
            if (prior is null && (ReleaseStopActive || postingStage == "disabled")) return;
            if (prior is null && postingStage == "shadow") shadow = claim.Id;
            else if (PostingAllocation(claim) is { } allocation)
                due = (allocation.Order.Payer, new(allocation.Reservation.Due, KimiaAsset.Cash));
        }
        if (shadow is Guid shadowPayment)
        {
            await RecordShadowPosting(shadowPayment, ct);
            return;
        }

        // A recovery lookup can proceed even without a balance. Only new external writes require eligibility.
        var balance = due is { } need ? (await ReadBalance(need.Payer, need.Due, ct)).Snapshot : null;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld) return;
            var claim = state.PaymentClaims.Single(item => item.Id == id);
            var operation = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey);
            if (operation?.State == "verified") return;
            if (operation is null)
            {
                if (claim.FinancialState != "unposted" || CurrentOrdinaryPayment(id, recheckPolicy: true) is not { } ordinary ||
                    PostingAllocation(claim) is not { } allocation) return;
                operation = new(id, ordinary.OperationKey, ordinary.OrderId, ordinary.PlanId, ordinary.AmountIrr,
                    allocation.Order.Payer, allocation.Order.Receiver, ordinary.PortionId);
                SavePosting(claim, operation);
            }
            AdvancePosting(claim, operation, balance, ct);
        }
    }

    // D05A2 — obligation-share posting. One Kimia pair per receipt (operation key = claim id): the
    // approved ordinary amount is submitted once, read back by key and both references, and only then
    // are the pending D05A1 shares applied to their obligations exactly once. Every attempt rechecks
    // the claim timing/evidence, the stop/release guards and each obligation's current open amount
    // (recomputing the Q-22 plan); a stale or changed obligation fails closed and never over-applies.
    private (long Amount, Guid? PortionId)? CurrentObligationPostingAmount(PaymentClaim claim)
    {
        if (claim.Invalidation is not null || claim.ObligationCustomer is null ||
            state.NonPaymentReports.Any(item => item.PaymentId == claim.Id)) return null;
        if (claim.Split is null)
        {
            var amount = claim.Identity.AmountIrr;
            return CurrentPaymentClaim(claim.Id, recheckPolicy: true) is null ? null : (amount, (Guid?)null);
        }
        if (claim.Split.Approval is not { } approval || claim.Split.Proposals[^1].Ordinary <= 0 ||
            state.Messages.FirstOrDefault(row => row.Id == claim.Evidence.MessageId) is not { } source ||
            !CurrentSplitForRow(source, claim, recheckPolicy: true)) return null;
        return (claim.Split.Proposals[^1].Ordinary, approval.OrdinaryId);
    }

    private bool ObligationPostingPolicyAllowed(string customer, DateOnly day, long amount)
    {
        if (EmergencyStopped() || !CustomerActive(customer)) return false;
        var (policies, _) = EffectiveRequestPolicies(new PolicyScope(customer, day), clock.GetUtcNow());
        if (policies.Any(policy => policy.Rule.Action == PolicyAction.StopPosting)) return false;
        return amount <= 0 || !policies.Any(policy => policy.Rule.Action == PolicyAction.Restrictions &&
            (amount > PolicyAmount(policy.Rule.MaximumIrr, false) || policy.Rule.MinimumCreditIrr is not null));
    }

    private string? ObligationPostingGuard(PaymentClaim claim, PostingOperation operation)
    {
        var row = state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
        if (row is null) return "eligibility_changed";
        if (ReleaseStopActive) return "release_stopped";
        var releaseStage = ReleaseStageState(row.ChatId, "posting");
        if (releaseStage == "disabled") return "release_posting_disabled";
        if (releaseStage == "shadow") return "release_posting_shadow";
        var customer = claim.ObligationCustomer ?? "";
        var now = clock.GetUtcNow();
        if (EmergencyStopped()) return "posting_stopped";
        if (!CustomerActive(customer)) return "customer_status";
        var (policies, _) = EffectiveRequestPolicies(new PolicyScope(customer, claim.Identity.Day), now);
        if (policies.Any(policy => policy.Rule.Action == PolicyAction.StopPosting)) return "posting_stopped";
        if (policies.Any(policy => policy.Rule.Action == PolicyAction.Restrictions &&
            (operation.AmountIrr > PolicyAmount(policy.Rule.MaximumIrr, false) || policy.Rule.MinimumCreditIrr is not null)))
            return "explicit_restriction";
        if (operation.OriginalKey is not null) return "correction_unsupported";
        if (operation.Payer != customer || operation.Receiver != MockTradeCompany ||
            CurrentObligationPostingAmount(claim) is not { } current || current.Amount != operation.AmountIrr ||
            current.PortionId != operation.PortionId) return "eligibility_changed";
        if (!ObligationSharesCurrent(claim, operation.AmountIrr)) return "obligation_changed";
        return null;
    }

    private void RecordShadowObligationPosting(Guid id)
    {
        var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == id);
        var row = claim is null ? null : state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
        if (claim is not { ObligationCustomer: { } customer } || row is null) return;
        string? reason;
        if (CurrentObligationPostingAmount(claim) is not { } current) reason = "eligibility_changed";
        else
        {
            var probe = new PostingOperation(claim.Id, claim.OperationKey, 0, Guid.Empty, current.Amount, customer,
                MockTradeCompany, current.PortionId);
            reason = ObligationPostingGuard(claim, probe);
        }
        SaveSecurity(() => RecordShadowDecision("posting", $"payment:{id:N}", row.ChatId, customer,
            reason is null ? "would_post" : "hold", reason ?? "eligible"));
    }

    private Task ProcessObligationPosting(Guid id, CancellationToken ct)
    {
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !mockPostingEnabled || posting is null || capturing ||
                state.PaymentClaims.FirstOrDefault(item => item.Id == id) is not { ObligationCustomer: not null } claim)
                return Task.CompletedTask;
            var prior = state.Postings.FirstOrDefault(item => item.Key == claim.OperationKey);
            if (prior?.State == "verified") return Task.CompletedTask;
            if (prior is null && claim.FinancialState != "unposted") return Task.CompletedTask;
            var row = state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
            var postingStage = row is null ? "enabled" : ReleaseStageState(row.ChatId, "posting");
            if (prior is null && (ReleaseStopActive || postingStage == "disabled")) return Task.CompletedTask;
            if (prior is null && postingStage == "shadow")
            {
                RecordShadowObligationPosting(id);
                return Task.CompletedTask;
            }
            var operation = prior;
            if (operation is null)
            {
                if (CurrentObligationPostingAmount(claim) is not { } current) return Task.CompletedTask;
                operation = new(id, claim.OperationKey, 0, Guid.Empty, current.Amount, claim.ObligationCustomer!,
                    MockTradeCompany, current.PortionId);
                SavePosting(claim, operation);
            }
            AdvanceObligationPosting(claim, operation, ct);
            return Task.CompletedTask;
        }
    }

    private void AdvanceObligationPosting(PaymentClaim claim, PostingOperation operation, CancellationToken ct)
    {
        var result = CallPosting(() => posting!.Lookup(operation.Key));
        if (result is { Outcome: KimiaOutcome.VerifiedPair, Pair: { } complete })
        {
            if (operation.RequestVersion is not null && MatchesPosting(operation, complete, partial: false) &&
                CallPosting(() => posting!.LookupReference(complete.RefA)) == result &&
                CallPosting(() => posting!.LookupReference(complete.RefB)) == result &&
                CanApplyObligationPosting(claim, operation, complete))
                CompleteObligationPosting(claim, operation, complete);
            else MarkPosting(claim, operation, "correctiveReview", "unverified_readback");
            return;
        }
        var partial = result.Outcome == KimiaOutcome.Partial ? result.Pair : null;
        if (partial is not null)
        {
            if (operation.RequestVersion is null || !MatchesPosting(operation, partial, partial: true) ||
                CallPosting(() => posting!.LookupReference(partial.RefA)) != result)
            {
                MarkPosting(claim, operation, "correctiveReview", "unverified_readback");
                return;
            }
            if (operation.State == "correctiveReview") return;
            if (operation.RefA is null)
            {
                operation = operation with { State = "partial", RefA = partial.RefA, ExternalVersion = partial.Version, Reason = null };
                SavePosting(claim, operation);
                claim = state.PaymentClaims.Single(item => item.Id == claim.Id);
            }
        }
        else if (result != new KimiaResult(KimiaOutcome.NotFound) || operation.RefA is not null)
        {
            MarkPosting(claim, operation, operation.State == "correctiveReview" ? operation.State : "unknown", "lookup_unresolved");
            return;
        }
        if (operation.State == "correctiveReview") return;
        if (state.NonPaymentReports.Any(r => r.PaymentId == claim.Id))
        {
            MarkPosting(claim, operation, "correctiveReview", "non_payment_reported");
            return;
        }
        var reason = ObligationPostingGuard(claim, operation);
        if (reason is not null)
        {
            MarkPosting(claim, operation, operation.State, reason);
            return;
        }
        ct.ThrowIfCancellationRequested();
        operation = operation with
        {
            State = partial is null ? "submitted" : "partial", Reason = null,
            PolicyVersion = PolicyVersion, RequestVersion = 1
        };
        SavePosting(claim, operation);
        claim = state.PaymentClaims.Single(item => item.Id == claim.Id);
        if (ObligationPostingGuard(claim, operation) is { } changed)
        {
            MarkPosting(claim, operation, operation.State, changed);
            return;
        }
        var acknowledgement = CallPosting(() => partial is not null ? posting!.Complete(partial) :
            posting!.Submit(operation.Key, operation.AmountIrr, operation.Payer, operation.Receiver));
        // Acknowledgements are never financial evidence. Reconcile from an independent lookup on the next pass.
        if (acknowledgement.Outcome is KimiaOutcome.Unknown or KimiaOutcome.Conflict)
            MarkPosting(claim, operation, operation.RefA is null ? "unknown" : "partial", "acknowledgement_unresolved");
    }

    private bool CanApplyObligationPosting(PaymentClaim claim, PostingOperation operation, KimiaDocumentPair pair)
    {
        if (state.Postings.Any(item => item.Key != operation.Key &&
            (item.RefA == pair.RefA || item.RefB == pair.RefA || item.RefA == pair.RefB || item.RefB == pair.RefB)))
            return false;
        if (claim.Invalidation is not null || claim.ObligationCustomer is null ||
            state.NonPaymentReports.Any(item => item.PaymentId == claim.Id)) return false;
        if (CurrentObligationPostingAmount(claim) is not { } current || current.Amount != operation.AmountIrr ||
            current.PortionId != operation.PortionId) return false;
        return ObligationSharesCurrent(claim, operation.AmountIrr);
    }

    private void CompleteObligationPosting(PaymentClaim claim, PostingOperation operation, KimiaDocumentPair pair)
    {
        SaveSecurity(() =>
        {
            var index = state.Postings.FindIndex(item => item.Key == operation.Key);
            var claimIndex = state.PaymentClaims.FindIndex(item => item.Id == claim.Id);
            if (index < 0 || claimIndex < 0) throw new InvalidOperationException("Obligation posting operation is missing.");
            var current = state.PaymentClaims[claimIndex];
            var shares = state.PaymentShares.Select((share, position) => (share, position))
                .Where(entry => entry.share.PaymentClaimId == current.Id)
                .OrderBy(entry => entry.share.Sequence).ThenBy(entry => entry.share.Id).ToArray();
            if (shares.Length == 0 || shares.Any(entry => entry.share.Status != "pending"))
                throw new InvalidOperationException("Obligation shares are not pending.");
            var total = 0L;
            foreach (var (share, position) in shares)
            {
                var obligationIndex = state.Obligations.FindIndex(item => item.Id == share.ObligationId);
                if (obligationIndex < 0) throw new InvalidOperationException("Obligation is missing.");
                var obligation = state.Obligations[obligationIndex];
                if (obligation.Customer != current.ObligationCustomer || obligation.OpenIrr < share.AmountIrr)
                    throw new InvalidOperationException("Obligation open amount is insufficient.");
                state.Obligations[obligationIndex] = obligation with
                {
                    OpenIrr = obligation.OpenIrr - share.AmountIrr,
                    Version = checked(obligation.Version + 1)
                };
                state.PaymentShares[position] = share with { Status = "applied" };
                total = checked(total + share.AmountIrr);
            }
            if (total != operation.AmountIrr) throw new InvalidOperationException("Obligation shares do not match the posted amount.");
            state.Postings[index] = operation with
            {
                State = "verified", RefA = pair.RefA, RefB = pair.RefB, ExternalVersion = pair.Version, Reason = null
            };
            state.PaymentClaims[claimIndex] = current with { FinancialState = "verified" };
            Log("payment_posting", null, null,
                $"id={current.Id:D};action=obligation_post;status=verified;amount={operation.AmountIrr};shares={shares.Length}");
        });
    }

    private async Task RecordShadowPosting(Guid id, CancellationToken ct)
    {
        (AllocationReservation Reservation, AllocationShare Share, Order Order)? allocation;
        lock (gate) allocation = PostingAllocation(state.PaymentClaims.Single(item => item.Id == id));
        if (allocation is not { } current)
        {
            lock (gate)
            {
                var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == id);
                var order = claim is null ? null : state.Orders.SingleOrDefault(item => item.Id == claim.OrderId);
                if (claim is not null && order is not null)
                    SaveSecurity(() => RecordShadowDecision("posting", $"payment:{id:N}", order.PayerChat ?? 0,
                        order.Payer, "hold", "allocation_unavailable"));
            }
            return;
        }
        var balance = (await ReadBalance(current.Order.Payer, new(current.Reservation.Due, KimiaAsset.Cash), ct)).Snapshot;
        lock (gate)
        {
            var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == id);
            if (claim is null) return;
            var chat = current.Order.PayerChat ?? 0;
            if (CurrentOrdinaryPayment(id, recheckPolicy: true) is not { } ordinary)
            {
                SaveSecurity(() => RecordShadowDecision("posting", $"payment:{id:N}", chat, current.Order.Payer,
                    "hold", "eligibility_changed"));
                return;
            }
            var operation = new PostingOperation(id, ordinary.OperationKey, ordinary.OrderId, ordinary.PlanId,
                ordinary.AmountIrr, current.Order.Payer, current.Order.Receiver, ordinary.PortionId);
            var reason = PostingGuard(claim, operation, current, balance, ignoreRelease: true);
            SaveSecurity(() =>
            {
                RecordShadowDecision("posting", $"payment:{id:N}", chat, current.Order.Payer,
                    reason is null ? "would_post" : "hold", reason ?? "eligible");
                if (reason is null && current.Order.ReceiverChat is long receiverChat &&
                    ReleaseStageState(receiverChat, "summary") == "shadow" &&
                    (summaryRecipients.Contains(receiverChat) || AppSummaryPermitted(receiverChat)) &&
                    Bound(receiverChat, current.Order.Receiver, current.Order.ReceiverBinding))
                    RecordShadowDecision("summary", $"payment:{id:N}", receiverChat, current.Order.Receiver,
                        "would_send", "summary_authorized");
            });
        }
    }

    private void SavePosting(PaymentClaim claim, PostingOperation operation)
    {
        var index = state.Postings.FindIndex(item => item.Key == operation.Key);
        SaveSecurity(() =>
        {
            if (index < 0) state.Postings.Add(operation);
            else state.Postings[index] = operation;
            if (operation.OriginalKey is null && operation.State != "ready")
                state.PaymentClaims[state.PaymentClaims.IndexOf(claim)] = claim with { FinancialState = operation.State };
        });
    }

    private void AdvancePosting(PaymentClaim claim, PostingOperation operation, KimiaSnapshot? balance, CancellationToken ct)
    {
        var result = CallPosting(() => posting!.Lookup(operation.Key));
        var order = PostingAllocation(claim);
        if (result is { Outcome: KimiaOutcome.VerifiedPair, Pair: { } complete })
        {
            if (operation.RequestVersion is not null && MatchesPosting(operation, complete, partial: false) &&
                CallPosting(() => posting!.LookupReference(complete.RefA)) == result &&
                CallPosting(() => posting!.LookupReference(complete.RefB)) == result &&
                order is { } allocation && CanApplyPosting(claim, operation, allocation, complete))
                CompletePosting(claim, operation, complete, allocation);
            else MarkPosting(claim, operation, "correctiveReview", "unverified_readback");
            return;
        }

        var partial = result.Outcome == KimiaOutcome.Partial ? result.Pair : null;
        if (partial is not null)
        {
            if (operation.RequestVersion is null || !MatchesPosting(operation, partial, partial: true) ||
                CallPosting(() => posting!.LookupReference(partial.RefA)) != result)
            {
                MarkPosting(claim, operation, "correctiveReview", "unverified_readback");
                return;
            }
            if (operation.State == "correctiveReview") return;
            if (operation.RefA is null)
            {
                operation = operation with { State = "partial", RefA = partial.RefA, ExternalVersion = partial.Version, Reason = null };
                SavePosting(claim, operation);
                claim = state.PaymentClaims.Single(item => item.Id == claim.Id);
            }
        }
        else if (result != new KimiaResult(KimiaOutcome.NotFound) || operation.RefA is not null)
        {
            MarkPosting(claim, operation, operation.State == "correctiveReview" ? operation.State : "unknown", "lookup_unresolved");
            return;
        }

        if (operation.State == "correctiveReview" || order is not { } current) return;
        if (operation.OriginalKey is null && state.NonPaymentReports.Any(r => r.PaymentId == claim.Id))
        {
            MarkPosting(claim, operation, "correctiveReview", "non_payment_reported");
            return;
        }
        var reason = PostingGuard(claim, operation, current, balance);
        if (reason is not null)
        {
            MarkPosting(claim, operation, operation.State, reason);
            return;
        }
        ct.ThrowIfCancellationRequested();
        var request = state.ReceiveRequests.Single(item => item.Id == current.Reservation.RequestId);
        operation = operation with
        {
            State = partial is null ? "submitted" : "partial", Reason = null,
            SnapshotVersion = balance?.Version, SnapshotAsOf = balance?.AsOf,
            PolicyVersion = PolicyVersion, RequestVersion = request.Revisions[^1].Version
        };
        SavePosting(claim, operation);
        claim = state.PaymentClaims.Single(item => item.Id == claim.Id);
        // Persist intent before calling the adapter. A clock boundary can pass during the commit.
        if (PostingGuard(claim, operation, current, balance) is { } changed)
        {
            MarkPosting(claim, operation, operation.State, changed);
            return;
        }

        var acknowledgement = CallPosting(() => partial is not null ? posting!.Complete(partial) :
            operation.OriginalKey is { } original ? posting!.Correct(operation.Key, original) :
            posting!.Submit(operation.Key, operation.AmountIrr, operation.Payer, operation.Receiver));
        // Acknowledgements are never financial evidence. Reconcile from an independent lookup on the next pass.
        if (acknowledgement.Outcome is KimiaOutcome.Unknown or KimiaOutcome.Conflict)
            MarkPosting(claim, operation, operation.RefA is null ? "unknown" : "partial", "acknowledgement_unresolved");
    }

    private static KimiaResult CallPosting(Func<KimiaResult> action)
    {
        try { return action(); }
        catch (Exception problem) when (problem is TimeoutException or IOException or InvalidDataException or HttpRequestException or
            UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException)
        { return new(KimiaOutcome.Unknown); }
    }

    private void MarkPosting(PaymentClaim claim, PostingOperation operation, string status, string reason)
    {
        if (operation.State != status || operation.Reason != reason)
            SavePosting(claim, operation with { State = status, Reason = reason });
    }

    private static bool MatchesPosting(PostingOperation operation, KimiaDocumentPair pair, bool partial) =>
        pair.OperationKey == operation.Key && pair.OriginalKey == operation.OriginalKey &&
        pair.AmountIrr == operation.AmountIrr && pair.Payer == operation.Payer && pair.Receiver == operation.Receiver &&
        pair.Version > 0 && pair.Version >= (operation.ExternalVersion ?? 0) &&
        !string.IsNullOrWhiteSpace(pair.RefA) && (operation.RefA is null || pair.RefA == operation.RefA) &&
        (partial ? pair.RefB == "" : !string.IsNullOrWhiteSpace(pair.RefB) && pair.RefA != pair.RefB);

    private string? PostingGuard(PaymentClaim claim, PostingOperation operation,
        (AllocationReservation Reservation, AllocationShare Share, Order Order) allocation, KimiaSnapshot? balance,
        bool ignoreRelease = false)
    {
        var (reservation, share, order) = allocation;
        var request = state.ReceiveRequests.Single(item => item.Id == reservation.RequestId);
        var now = clock.GetUtcNow();
        var revision = request.Revisions[^1];
        var (policies, _) = EffectiveRequestPolicies(new(order.Receiver, revision.Due, request.Id), now);
        if (!ignoreRelease)
        {
            if (ReleaseStopActive) return "release_stopped";
            var releaseStage = order.PayerChat is long releaseChat ? ReleaseStageState(releaseChat, "posting") : "enabled";
            if (releaseStage == "disabled") return "release_posting_disabled";
            if (releaseStage == "shadow") return "release_posting_shadow";
        }
        if (EmergencyStopped() || policies.Any(policy => policy.Rule.Action == PolicyAction.StopPosting))
            return "posting_stopped";
        if (operation.OriginalKey is not null) return claim.BankConflict ? "bank_confirmation_conflict" : null;
        if (CurrentOrdinaryPayment(claim.Id, recheckPolicy: true) is not { } ordinary || ordinary.AmountIrr != operation.AmountIrr ||
            ordinary.PortionId != operation.PortionId || order.Payer != operation.Payer || order.Receiver != operation.Receiver ||
            !CanApplyPayment(allocation, operation)) return "eligibility_changed";
        var candidate = new PolicyCandidate(PolicyStage.Posting, request.Id, revision.Version, order.Payer,
            share.ChatId, share.Binding, operation.AmountIrr);
        var (hold, due, _, effective) = CheckCandidate(candidate, now);
        if (hold is not null) return hold.Reason;
        if (effective.Any(policy => policy.Rule.Action == PolicyAction.Restrictions &&
            (operation.AmountIrr > PolicyAmount(policy.Rule.MaximumIrr, false) || policy.Rule.MinimumCreditIrr is not null)))
            return "explicit_restriction";
        if (balance is null || balance.Due != new KimiaDue(due, KimiaAsset.Cash) || balance.Customer != order.Payer ||
            !SnapshotFresh(balance, now) || balance.CashIrr is null) return "fresh_balance_required";
        if (PostingCash(balance, share) is not long available || available < operation.AmountIrr)
            return "balance_insufficient";
        return null;
    }

    private long? PostingCash(KimiaSnapshot snapshot, AllocationShare postingShare)
    {
        // Keep the remaining bilateral holds funded. The posting can use its own open hold.
        var cash = Math.Max(0, snapshot.CashIrr!.Value);
        foreach (var reservation in state.Allocations.Where(item => item.Due == snapshot.Due.TehranDate))
        foreach (var share in reservation.Shares.Where(item => item.Payer == snapshot.Customer))
        {
            if (snapshot.Version < share.SnapshotVersion) return null;
            var applied = (share.Verified ?? []).Where(item => item.CorrectionKey is null).ToArray();
            if (applied.Length > 0 && snapshot.ReflectedOperationKeys is null) return null;
            var debited = applied.Where(item => !snapshot.ReflectedOperationKeys!.Contains(item.OperationKey, StringComparer.Ordinal))
                .Sum(item => item.AmountIrr);
            var open = share.OrderId == postingShare.OrderId ? 0 : OpenHold(share);
            cash = Math.Max(0, cash - checked(open + debited));
        }
        return cash;
    }

    private static long OpenHold(AllocationShare share) =>
        checked(share.AmountIrr - share.ReleasedIrr - (share.Verified ?? []).Where(item => item.CorrectionKey is null).Sum(item => item.AmountIrr));

    private static bool CanApplyPayment((AllocationReservation Reservation, AllocationShare Share, Order Order) allocation,
        PostingOperation operation)
    {
        var (_, share, order) = allocation;
        var open = OpenHold(share);
        return (share.Verified ?? []).All(item => item.OperationKey != operation.Key) &&
            open >= operation.AmountIrr && order.StoredPaidIrr == share.AmountIrr - share.ReleasedIrr - open;
    }

    private bool CanApplyPosting(PaymentClaim claim, PostingOperation operation,
        (AllocationReservation Reservation, AllocationShare Share, Order Order) allocation, KimiaDocumentPair pair)
    {
        var (_, share, order) = allocation;
        if (state.Postings.Any(item => item.Key != operation.Key &&
            (item.RefA == pair.RefA || item.RefB == pair.RefA || item.RefA == pair.RefB || item.RefB == pair.RefB)))
            return false;
        if (operation.OriginalKey is { } original)
            return (share.Verified ?? []).Any(item => item.OperationKey == original &&
                item.CorrectionKey is null && item.AmountIrr == operation.AmountIrr) &&
                order.StoredPaidIrr == share.AmountIrr - share.ReleasedIrr - OpenHold(share);
        return claim.Invalidation is null && !order.EvidenceChanged && order.Cancellation?.VerifiedAt is null &&
            order.PayerChat is long payer && Bound(payer, order.Payer, order.PayerBinding) &&
            order.ReceiverChat is long receiver && Bound(receiver, order.Receiver, order.ReceiverBinding) &&
            ReceiveAllowsDispatch(order) && CanApplyPayment(allocation, operation);
    }

    private void CompletePosting(PaymentClaim claim, PostingOperation operation, KimiaDocumentPair pair,
        (AllocationReservation Reservation, AllocationShare Share, Order Order) allocation)
    {
        var (reservation, share, order) = allocation;
        var verified = share.Verified ?? [];
        var identity = claim.Identity;
        var original = operation.OriginalKey;
        var paid = original is null ? checked(order.StoredPaidIrr + operation.AmountIrr) : checked(order.StoredPaidIrr - operation.AmountIrr);
        var reportExists = state.NonPaymentReports.Any(item => item.PaymentId == claim.Id);
        var summary = original is null ? new PostingSummary(
            FormattableString.Invariant($"GS-{order.Id}"), IrrText(operation.AmountIrr), identity.Day, identity.Time,
            claim.BankStatus == "pending_credited" ? "credited_pending_bank_collection" : "credited",
            identity.Bank, claim.IdentifierLabel, identity.Identifier) : null;
        var completed = operation with
        {
            State = "verified", RefA = pair.RefA, RefB = pair.RefB, ExternalVersion = pair.Version,
            Reason = null, Summary = summary,
            Delivery = original is null && order.ReceiverChat is long recipient
                ? new(recipient, order.ReceiverBinding, claim.ReviewVersion,
                    reportExists ? "held" : AppAccount.IsChannel(recipient) ?
                        AppSummaryPermitted(recipient) ? "available" : "held" :
                        summaryRecipients.Contains(recipient) ? "pending" : "held", []) : null
        };
        SaveSecurity(() =>
        {
            var index = state.Postings.IndexOf(operation);
            state.Postings[index] = completed;
            state.Orders[state.Orders.IndexOf(order)] = order with { Paid = paid / 10, PaidAmountIrr = paid };
            var updated = share with { Verified = original is null ? [..verified, new(operation.Key, operation.AmountIrr)] :
                verified.Select(item => item.OperationKey == original ? item with { CorrectionKey = operation.Key } : item).ToArray() };
            state.Allocations[state.Allocations.IndexOf(reservation)] = reservation with
                { Shares = reservation.Shares.Select(item => item.OrderId == order.Id ? updated : item).ToArray() };
            if (original is null)
            {
                state.PaymentClaims[state.PaymentClaims.IndexOf(claim)] = claim with { FinancialState = "verified" };
                // D06A1: only an on-time non-collection report queues the existing correction; a late
                // or anchor-ambiguous report stays in reconciliation review with no automatic effect.
                var queueCorrection = false;
                for (var reportIndex = 0; reportIndex < state.NonPaymentReports.Count; reportIndex++)
                {
                    var report = state.NonPaymentReports[reportIndex];
                    if (report.PaymentId != claim.Id || !ReportQueuesCorrection(report)) continue;
                    if (report.ReconciliationStatus == "reported")
                        state.NonPaymentReports[reportIndex] = report with { ReconciliationStatus = "correction_queued" };
                    queueCorrection = true;
                }
                if (queueCorrection && state.Postings.All(item => item.Key != completed.Key + ":non-payment"))
                    QueueCorrection(completed);
            }
            else
            {
                for (var reportIndex = 0; reportIndex < state.NonPaymentReports.Count; reportIndex++)
                {
                    var report = state.NonPaymentReports[reportIndex];
                    if (report.PaymentId == claim.Id && report.ReconciliationStatus is "reported" or "correction_queued")
                        state.NonPaymentReports[reportIndex] = report with { ReconciliationStatus = "corrected" };
                }
                Log("payment_posting", null, null,
                    $"id={claim.Id:D};action=non_payment_correction;status=verified;amount={operation.AmountIrr};key={operation.Key};original={original}");
            }
        });
    }
}

// Independent from Telegram so accounting recovery never sends any message.
sealed class PaymentPostingWorker(Pilot pilot) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await pilot.ProcessPostingQueue(ct); }
            catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or System.Security.Cryptography.CryptographicException)
            { Console.WriteLine($"Mock posting requires reconciliation: {failure.GetType().Name}"); }
        }
    }
}
