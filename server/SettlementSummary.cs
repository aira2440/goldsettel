using System.Globalization;

sealed record SummaryAttempt(DateTimeOffset At, string Outcome);
sealed record SummaryDelivery(long Recipient, int Binding, long Version, string State, SummaryAttempt[] Attempts,
    long? MessageId = null, bool FollowUp = false);

sealed record SettlementSummary(string InstructionId, string Amount, string BankTime, string Status, string Bank, string Tracking)
{
    internal string Text() => string.Join("\n", InstructionId, Amount, BankTime, Status, Bank, Tracking);

    internal static SettlementSummary Render(PostingSummary value) => new(value.InstructionId,
        value.AmountIrr + " ریال", value.BankDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " +
        value.BankTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " تهران",
        value.Status == "credited" ? "ثبت شد" : "ثبت شد، در انتظار وصول بانکی",
        value.Bank, value.IdentifierLabel + " " + value.Identifier);
}

sealed partial class Pilot
{
    private readonly HashSet<long> summaryRecipients;

    private void HoldSummary(PostingOperation operation)
    {
        if (operation.Delivery is not { } job) return;
        var follow = job.State is "sent" or "sending" or "unknown";
        state.Postings[state.Postings.IndexOf(operation)] = operation with
        {
            Delivery = job with { State = follow ? job.State : "held", FollowUp = follow }
        };
        if (follow) Log("summary_follow_up", null, null, $"payment={operation.PaymentId};decision=manual_review");
    }

    private SettlementSummary? AuthorizedSummary(PostingOperation op, SummaryDelivery job, bool app = false)
    {
        var claim = state.PaymentClaims.SingleOrDefault(x => x.Id == op.PaymentId);
        if (claim is null || claim.OperationKey != op.Key || claim.ReviewVersion != job.Version ||
            (app ? !AppSummaryPermitted(job.Recipient) : AppAccount.IsChannel(job.Recipient) || !summaryRecipients.Contains(job.Recipient)) ||
            !Bound(job.Recipient, op.Receiver, job.Binding) ||
            !CustomerActive(op.Payer) || !CustomerActive(op.Receiver) || op.Payer == op.Receiver ||
            string.IsNullOrWhiteSpace(op.RefA) || string.IsNullOrWhiteSpace(op.RefB) || op.RefA == op.RefB ||
            PostingSummaryFor(op.PaymentId, job.Recipient) is not { } summary ||
            summary.Identifier != claim.Identity.Identifier || summary.Bank != claim.Identity.Bank ||
            summary.InstructionId != FormattableString.Invariant($"GS-{op.OrderId}") ||
            summary.BankDay != claim.Identity.Day || summary.BankTime != claim.Identity.Time ||
            summary.Status != (claim.BankStatus == "pending_credited" ? "credited_pending_bank_collection" : "credited") ||
            summary.AmountIrr != IrrText(op.AmountIrr) || summary.IdentifierLabel != claim.IdentifierLabel ||
            !IdentifierComplete(summary.Identifier) || summary.Bank.Any(char.IsControl) ||
            summary.IdentifierLabel.Any(char.IsControl)) return null;
        return SettlementSummary.Render(summary);
    }

    private bool AppSummaryPermitted(long recipient) =>
        appSimulationEnabled && AppChannel(recipient) is { SummaryConsent: true };

    private SettlementSummary? AppSettlementSummary(Guid paymentId, AppAccount account)
    {
        var op = state.Postings.SingleOrDefault(p => p.PaymentId == paymentId && p.OriginalKey is null);
        return !RecoveryHeld && op?.Delivery is { State: "available" } job && job.Recipient == account.ChannelId &&
            job.Binding == account.Version ? AuthorizedSummary(op, job, app: true) : null;
    }

    internal async Task<bool> DispatchSummary(Func<long, string, CancellationToken, Task<long>> send, CancellationToken ct)
    {
        PostingOperation op;
        Task<long> response;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !mockPostingEnabled || summaryRecipients.Count == 0 || EmergencyStopped()) return false;
            var now = clock.GetUtcNow();
            var index = state.Postings.FindIndex(p => p.Delivery is { } d &&
                (d.State == "pending" || d.State == "retry" && d.Attempts[^1].At.AddSeconds(30) <= now));
            if (index < 0) return false;
            op = state.Postings[index];
            var job = op.Delivery!;
            // S26 staged release: a stopped release and disabled summary hold the
            // summary without sending; shadow records the would-send decision and holds.
            var releaseStage = ReleaseStageState(job.Recipient, "summary");
            if (ReleaseStopActive || releaseStage == "disabled")
            {
                SaveSecurity(() => HoldSummary(op));
                return true;
            }
            if (releaseStage == "shadow")
            {
                var wouldSend = AuthorizedSummary(op, job);
                SaveSecurity(() =>
                {
                    HoldSummary(op);
                    RecordShadowDecision("summary", $"payment:{op.PaymentId:N}", job.Recipient, op.Receiver,
                        wouldSend is null ? "hold" : "would_send",
                        wouldSend is null ? "summary_not_authorized" : "summary_authorized");
                });
                return true;
            }
            if (AuthorizedSummary(op, job) is not { } summary)
            {
                SaveSecurity(() => HoldSummary(op));
                return true;
            }
            var sending = job with { State = "sending", Attempts = [..job.Attempts, new(now, "sending")] };
            SaveSecurity(() => state.Postings[index] = op with { Delivery = sending });
            // A crash from here on leaves a durable uncertain send. Never blindly replay it.
            try { response = send(job.Recipient, summary.Text(), ct); }
            catch (Exception ex) { response = Task.FromException<long>(ex); }
        }
        long? message = null;
        string outcome = "unknown";
        try
        {
            var id = await response;
            if (id > 0) { message = id; outcome = "sent"; }
        }
        catch (TelegramFailure ex) when (ex.Definite || ex.Code == System.Net.HttpStatusCode.TooManyRequests)
        { outcome = "retry"; }
        catch (Exception ex) when (ex is TelegramFailure or HttpRequestException or IOException or
            OperationCanceledException or TimeoutException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        { outcome = "unknown"; }

        lock (gate)
        {
            var current = state.Postings.Single(x => x.Key == op.Key);
            var job = current.Delivery!;
            var attempts = job.Attempts.ToArray();
            attempts[^1] = attempts[^1] with { Outcome = outcome };
            if (outcome == "retry" && (attempts.Length >= 3 || job.FollowUp || AuthorizedSummary(current, job) is null))
                outcome = "held";
            var saved = job with { State = outcome, Attempts = attempts, MessageId = message };
            SaveSecurity(() => state.Postings[state.Postings.IndexOf(current)] = current with { Delivery = saved });
        }
        return true;
    }
}
