using System.Globalization;
using System.Security.Cryptography;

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

// D07U — S-11 (Q-11) staff read-only preview of the fixed six-field creditor copy. The payload carries
// only the approved six fields plus the server-side original-untouched indicator; never original media,
// bytes, hashes, payer identity or internal fields.
sealed record CreditorCopyPreviewView(SettlementSummary Summary, bool OriginalUntouched);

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

    // D07U — the server-side original-untouched indicator. It verifies the sealed original receipt
    // still reads and its bytes match both the stored evidence record and the claim evidence digest.
    // Only this boolean is returned; bytes, paths, file names and hashes never leave the server.
    private bool OriginalUntouched(PaymentClaim claim)
    {
        var row = state.Messages.FirstOrDefault(item => item.Id == claim.Evidence.MessageId);
        if (row?.File is null || row.Digest is null || row.StorageDigest is null) return false;
        if (!row.Digest.Equals(claim.Evidence.Digest, StringComparison.OrdinalIgnoreCase)) return false;
        if (Originals.Read(row) is not { } bytes) return false;
        return Convert.ToHexString(SHA256.HashData(bytes)).Equals(claim.Evidence.Digest, StringComparison.OrdinalIgnoreCase);
    }

    // D07U — S-11 read-only staff preview of the fixed six-field creditor copy (Q-11/C-01). It adds
    // no permission or financial effect: it reuses the existing Owner/Manager role gate and the
    // existing customer scope (CanReadPolicy), and the six fields come only from the existing
    // authorized summary (AuthorizedSummary -> SettlementSummary.Render). Postings outside the
    // actor's existing customer scope are never selected; no policy selector/settings exist.
    internal object CreditorCopyPreview(StaffAccount actor, string? customer)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager)) throw new ScopeDenied();
            if (actor.Role == StaffRole.Owner && !IsOwner(actor.TelegramId)) throw new ScopeDenied();
            if (customer is not null &&
                !state.CustomerProfiles.Any(profile => profile.KimiaCode == customer && CanReadPolicy(actor, profile.KimiaCode)))
                throw new ScopeDenied();
            foreach (var op in state.Postings.AsEnumerable().Reverse())
            {
                if (op.State != "verified" || op.OriginalKey is not null || op.Delivery is not { } job) continue;
                var claim = state.PaymentClaims.SingleOrDefault(item => item.Id == op.PaymentId && item.OperationKey == op.Key);
                var order = state.Orders.SingleOrDefault(item => item.Id == op.OrderId);
                if (claim is null || order is null) continue;
                if (customer is not null && order.Receiver != customer) continue;
                if (!CanReadPolicy(actor, order.Receiver)) continue;
                if (AuthorizedSummary(op, job, app: AppAccount.IsChannel(job.Recipient)) is not { } summary) continue;
                return new { preview = new CreditorCopyPreviewView(summary, OriginalUntouched(claim)) };
            }
            return new { preview = (CreditorCopyPreviewView?)null };
        }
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
