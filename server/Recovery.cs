using System.Security.Cryptography;
using System.Text.Json;

sealed record RecoveryStatus(bool Held, string Fingerprint, int PendingCases, int OpenPostings, int UncertainDeliveries);
sealed record RecoveryResume(string? Fingerprint, Guid ReconciliationId);

sealed partial class Pilot
{
    internal const string RecoveryMarker = "store.recovery";
    private Guid? recoveryId;
    private readonly TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool RecoveryHeld => !resumed.Task.IsCompletedSuccessfully;

    private void InitializeRecovery()
    {
        var path = Path.Combine(DataPath, RecoveryMarker);
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || file.Exists && file.Length > 40)
            throw new InvalidDataException("Invalid recovery marker.");
        if (file.Exists)
        {
            if (!Guid.TryParseExact(File.ReadAllText(path).Trim(), "D", out var id) || id == Guid.Empty)
                throw new InvalidDataException("Invalid recovery marker.");
            recoveryId = id;
        }
    }

    private void RecordRecoveryStart()
    {
        if (state.Activity.LastOrDefault(a => a.Kind is "recovery_started" or "recovery_resumed") is
            { Kind: "recovery_started" } previous && recoveryId is null &&
            Guid.TryParseExact(previous.Outcome, "D", out var previousId))
            recoveryId = previousId;
        if (recoveryId is Guid id && !state.Activity.Any(a => a.Kind == "recovery_started" && a.Outcome == id.ToString("D")))
            Log("recovery_started", null, null, id.ToString("D"));
    }

    private void OpenRecoveryIfAudited()
    {
        if (recoveryId is not Guid id || state.Activity.Any(a => a.Kind == "recovery_resumed" &&
            a.Outcome.StartsWith($"recovery={id:D};", StringComparison.Ordinal)))
            resumed.TrySetResult();
    }

    private bool MediaAccessible(Incoming source) => !RecoveryHeld &&
        (mediaAccessDays is not int days || clock.GetUtcNow() - (source.ReceivedAt ?? source.SentAt) < TimeSpan.FromDays(days));

    internal Task WaitForRecovery(CancellationToken ct) => resumed.Task.WaitAsync(ct);

    internal RecoveryStatus ReadRecovery(StaffAccount actor)
    {
        lock (gate)
        {
            RequireRecoveryOwner(actor);
            return new(RecoveryHeld, RecoveryFingerprint(), state.TimingCases.Count(c => c.Status == "pending"),
                state.Postings.Count(p => p.State != "verified"), UncertainDeliveryCount());
        }
    }

    internal void ResumeRecovery(StaffAccount actor, RecoveryResume input)
    {
        lock (gate)
        {
            RequireRecoveryOwner(actor);
            if (!RecoveryHeld || recoveryId is not Guid id || input.ReconciliationId == Guid.Empty ||
                input.Fingerprint != RecoveryFingerprint()) throw new RecoveryConflict();

            foreach (var original in state.Messages.Where(m => m.File is not null).DistinctBy(m => m.File))
                if (Originals.Read(original) is null) throw new RecoveryConflict();

            // The incident record includes off-system cursor, delivery and journal reconciliation.
            // Validate every locally known key again without submitting or finishing an operation here.
            var reported = state.NonPaymentReports.Select(r => r.PaymentId).ToHashSet();
            foreach (var claim in state.PaymentClaims)
            {
                var original = state.Postings.SingleOrDefault(p => p.Key == claim.OperationKey);
                CheckRecoveryLookup(claim.OperationKey, original);
                if (reported.Contains(claim.Id) || original?.State == "verified")
                    CheckRecoveryLookup(claim.OperationKey + ":non-payment", CorrectionFor(claim.Id));
            }
            if (state.Postings.Any(p => !state.PaymentClaims.Any(c => c.Id == p.PaymentId &&
                (p.OriginalKey is null ? c.OperationKey == p.Key :
                    c.OperationKey == p.OriginalKey && p.Key == c.OperationKey + ":non-payment"))))
                throw new RecoveryConflict();

            SaveSecurity(() =>
            {
                foreach (var operation in state.Postings.ToArray())
                    if (operation.Delivery is { State: "pending" or "retry" } delivery &&
                        AuthorizedSummary(operation, delivery) is null)
                        HoldSummary(operation);
                Log("recovery_resumed", null, null,
                    $"recovery={id:D};actor={actor.TelegramId};case={input.ReconciliationId:D};state={input.Fingerprint}");
            });
            resumed.TrySetResult();
        }
    }

    private void CheckRecoveryLookup(string key, PostingOperation? operation)
    {
        var lookup = posting is null ? new KimiaResult(KimiaOutcome.Unknown) : CallPosting(() => posting.Lookup(key));
        if (lookup == new KimiaResult(KimiaOutcome.NotFound) &&
            (operation is null || operation is { State: not "verified", RefA: null, RefB: null })) return;
        if (posting is null || operation is null || operation.RequestVersion is null || lookup.Pair is not { } pair)
            throw new RecoveryConflict();
        var partial = lookup.Outcome == KimiaOutcome.Partial;
        if ((!partial && lookup.Outcome != KimiaOutcome.VerifiedPair) ||
            !MatchesPosting(operation, pair, partial) ||
            (operation.RefA is not null && operation.RefA != pair.RefA) ||
            (operation.RefB is not null && operation.RefB != pair.RefB) ||
            (operation.State == "verified" && (partial || operation.RefA != pair.RefA || operation.RefB != pair.RefB)) ||
            CallPosting(() => posting.LookupReference(pair.RefA)) != lookup ||
            (!partial && CallPosting(() => posting.LookupReference(pair.RefB!)) != lookup))
            throw new RecoveryConflict();
    }

    private void RequireRecoveryOwner(StaffAccount actor)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
    }

    private string RecoveryFingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new { state.Offset, state.Bot, state.Owner, state.Messages,
              envelopes = state.TelegramEnvelopes.OrderBy(e => e.UpdateId, StringComparer.Ordinal), state.Orders, state.Entries, state.PendingTelegram, state.ReceiveRequests,
              state.DayNotices, state.TimingCases, state.PaymentClaims, state.Postings, state.NonPaymentReports, state.Bindings }, Json)));

    private int UncertainDeliveryCount() =>
        state.Orders.Count(o => o.SendStatus is "unknown" or "sending") +
        state.Orders.Count(o => o.Cancellation?.NoticeStatus is "unknown" or "sending") +
        state.DayNotices.Count(n => n.Status is "unknown" or "sending") +
        state.ReceiveRequests.Sum(r => r.Notifications.Count(n => n.Status is "unknown" or "sending")) +
        state.Entries.Count(e => e.Delivery is "unknown" or "sending") +
        state.Postings.Count(p => p.Delivery?.State is "unknown" or "sending");

    internal IReadOnlyDictionary<string, double> OperationalMetrics()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var inbox = state.PendingTelegram.Select(w => state.Messages[w.MessageId - 1]).ToArray();
            var boundary = state.TimingCases.Where(c => c.Status == "pending").ToArray();
            var postingBacklog = state.Postings.Where(p => p.State is not ("verified" or "ready")).ToArray();
            double Age(IEnumerable<DateTimeOffset> dates) =>
                Math.Max(0, (now - dates.DefaultIfEmpty(now).Min()).TotalSeconds);
            return new Dictionary<string, double>
            {
                ["goldsettle_recovery_held"] = RecoveryHeld ? 1 : 0,
                ["goldsettle_store_ready"] = StoreReady ? 1 : 0,
                ["goldsettle_inbox_pending"] = inbox.Length,
                ["goldsettle_inbox_oldest_seconds"] = Age(inbox.Select(m => m.ReceivedAt ?? m.SentAt)),
                ["goldsettle_dead_letters"] = state.Messages.Count(m => m.MediaState == "failed"),
                ["goldsettle_exception_oldest_seconds"] = Age(boundary.Select(c => c.RecordedAt)
                    .Concat(postingBacklog.Where(p => p.SnapshotAsOf is not null).Select(p => p.SnapshotAsOf!.Value))),
                ["goldsettle_boundary_pending"] = boundary.Length,
                ["goldsettle_unverified_pairs"] = postingBacklog.Length,
                ["goldsettle_correction_backlog"] = state.Postings.Count(p => p.OriginalKey is not null && p.State != "verified"),
                ["goldsettle_delivery_errors"] = UncertainDeliveryCount() +
                    state.Orders.Count(o => o.SendStatus == "failed" || o.Cancellation?.NoticeStatus == "failed") +
                    state.DayNotices.Count(n => n.Status == "failed") +
                    state.ReceiveRequests.Sum(r => r.Notifications.Count(n => n.Status == "failed")) +
                    state.Postings.Count(p => p.Delivery?.State == "retry" ||
                        p.Delivery is { State: "held" } d && d.Attempts.Length > 0),
            };
        }
    }
}

sealed class RecoveryConflict : Exception;
