using System.Text.Json;

sealed record PostingSummary(string InstructionId, string AmountIrr, DateOnly BankDay, TimeOnly BankTime,
    string Status, string Bank, string IdentifierLabel, string Identifier);
sealed record PostingOperation(Guid PaymentId, string Key, int OrderId, Guid PlanId, long AmountIrr, string Payer,
    string Receiver, Guid? PortionId, string State = "ready", string? RefA = null, string? RefB = null,
    long? ExternalVersion = null, long? SnapshotVersion = null, DateTimeOffset? SnapshotAsOf = null,
    long? PolicyVersion = null, int? RequestVersion = null, string? OriginalKey = null,
    string? Reason = null, PostingSummary? Summary = null, SummaryDelivery? Delivery = null);
sealed record NonPaymentReport(Guid PaymentId, SplitAudit Audit);
sealed record NonPaymentInput(Guid Key, string? Reason, long ExpectedVersion, string? Evidence);
sealed record PostingView(Guid PaymentId, string State, string? Reason, string AmountIrr, string? OpenIrr,
    string BankStatus, string CollectionStatus, string? RefA, string? RefB, string? CorrectionState,
    string? CorrectionReason, string? CorrectionRefA, string? CorrectionRefB, bool CanReport, long Version, bool Reconcile, SummaryDelivery? Delivery, int RequestId, int OrderId);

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

    private bool CanReportNonPayment(StaffAccount actor, Incoming row, PaymentClaim claim) =>
        actor.Role == StaffRole.Operator && CanReadSplit(actor, row, claim) && claim.Reportable;

    private void SaveNonPaymentReport(PaymentClaim claim, SplitAudit audit)
    {
        var original = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey && item.State == "verified");
        state.NonPaymentReports.Add(new(claim.Id, audit));
        if (original is not null) { HoldSummary(original); QueueCorrection(original); }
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
            var audit = new SplitAudit(input.Key, Required(input.Reason, "دلیل عدم واریز"), StoreUnits.Id(actor.TelegramId), clock.GetUtcNow(), Required(input.Evidence, "مستند عدم واریز"));
            var existing = state.NonPaymentReports.SingleOrDefault(item => item.PaymentId == claim.Id);
            if (existing is null) SaveSecurity(() => SaveNonPaymentReport(claim, audit));
            else if (existing.Audit != (audit with { At = existing.Audit.At })) throw new ReviewConflict();
            return ReadPosting(actor, row, claim);
        }
    }

    private PostingView[] ReviewPostings(StaffAccount actor, Incoming row, ReviewCase review) =>
        state.PaymentClaims.Where(claim => claim.Evidence.MessageId == row.Id && claim.Evidence.SlipId == review.SlipId &&
            CanReadSplit(actor, row, claim) &&
            (mockPostingEnabled && (claim.Split is null || claim.Split.Approval is not null && claim.Split.Proposals[^1].Ordinary > 0) ||
             state.Postings.Any(operation => operation.Key == claim.OperationKey)))
            .Select(claim => ReadPosting(actor, row, claim)).ToArray();

    private PostingView ReadPosting(StaffAccount actor, Incoming row, PaymentClaim claim)
    {
        var operation = state.Postings.SingleOrDefault(item => item.Key == claim.OperationKey);
        var correction = CorrectionFor(claim.Id);
        var allocation = PostingAllocation(claim);
        var reported = state.NonPaymentReports.Any(item => item.PaymentId == claim.Id);
        var collection = reported ? correction?.State == "verified" ? "corrected" : "reported_unpaid" : CollectionUnknown;
        var amount = operation?.AmountIrr ?? claim.Split?.Proposals[^1].Ordinary ?? claim.Identity.AmountIrr;
        return new(claim.Id, operation?.State ?? (claim.Invalidation is null ? "ready" : "correctiveReview"),
            operation is { State: "verified" } && claim.Invalidation is not null ? "evidence_changed" : operation?.Reason,
            IrrText(amount), allocation is { } current ? IrrText(Outstanding(current.Order)) : null,
            claim.BankStatus, collection, operation?.RefA, operation?.RefB, correction?.State, correction?.Reason,
            correction?.RefA, correction?.RefB, !reported && claim.Split is null &&
                CanReportNonPayment(actor, row, claim), claim.ReviewVersion, reported && claim.BankConflict, operation?.Delivery, claim.Identity.RequestId, claim.OrderId);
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
                if (reportExists) QueueCorrection(completed);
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
