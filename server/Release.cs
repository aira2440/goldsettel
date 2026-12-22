using System.Security.Cryptography;
using System.Text.Json;

// S26 staged release controls. Flags are append-only proposals per bound group and
// stage; only an explicit manager approval makes one effective and nothing is
// auto-activated at startup. Shadow decisions are recorded observations without
// external accounting writes or customer sends; a human reference is compared by
// outcome and reason. Stop/resume/rollback only append decision-log events and
// never touch posted history.
sealed record ReleaseFlag(Guid Id, string Customer, long ChatId, string Stage, string State,
    long RequestedBy, DateTimeOffset RequestedAt, string Reason,
    string Status = "pending", long? ApprovedBy = null, DateTimeOffset? ApprovedAt = null, string? ApprovalReason = null);

sealed record ReleaseEvent(Guid Id, string Kind, long Actor, DateTimeOffset At, string Reason,
    string? Customer = null, long? ChatId = null, string? Stage = null, string? State = null,
    string? Fingerprint = null, string? Owner = null, string? Details = null);

sealed record ShadowDecision(Guid Id, string Trade, string Path, long ChatId, string Customer,
    string Output, string Reason, DateTimeOffset At,
    string? ReferenceOutcome = null, string? ReferenceReason = null, long? ComparedBy = null, DateTimeOffset? ComparedAt = null,
    string Comparison = "pending", string? DiscrepancyOwner = null, string? Resolution = null,
    long? ResolvedBy = null, DateTimeOffset? ResolvedAt = null);

sealed class ReleaseConflict : Exception;

sealed record ReleaseFlagInput(long ChatId, string Stage, string State, string Reason);
sealed record ReleaseApprovalInput(string Reason);
sealed record ReleaseStopInput(string Reason);
sealed record ReleaseResumeInput(string Fingerprint, Guid ReconciliationId, string Reason);
sealed record ReleaseRollbackInput(string Reason, string Owner, string Decision);
sealed record ShadowReferenceInput(string Outcome, string Reason, string? Owner = null);
sealed record ShadowResolutionInput(string Owner, string Resolution);
sealed record ReleaseDecisionInput(string Decision, string Reason);

sealed partial class Pilot
{
    private static readonly string[] ReleaseStages = ["intake", "matching", "posting", "summary"];
    private static readonly string[] ReleaseStates = ["enabled", "disabled", "shadow"];
    private static readonly string[] ReleaseDecisions = ["go", "hold", "rollback"];

    private ReleaseFlag? EffectiveReleaseFlag(long chatId, string stage) =>
        state.ReleaseFlags.LastOrDefault(flag => flag.ChatId == chatId && flag.Stage == stage && flag.Status == "approved");

    // No approved flag means the existing global configuration keeps its prior behaviour.
    private string ReleaseStageState(long chatId, string stage) => EffectiveReleaseFlag(chatId, stage)?.State ?? "enabled";

    private string ReleaseMode =>
        state.ReleaseEvents.LastOrDefault(item => item.Kind is "stopped" or "resumed" or "rolled_back")?.Kind switch
        {
            "stopped" => "stopped",
            "rolled_back" => "rolled_back",
            _ => "running"
        };

    private bool ReleaseStopActive => ReleaseMode is "stopped" or "rolled_back";

    private bool ReleaseManager(StaffAccount actor) => actor.Role == StaffRole.Manager;

    private bool ReleaseReadable(StaffAccount actor, ShadowDecision decision) =>
        actor.Role == StaffRole.Owner ? IsOwner(actor.TelegramId) :
        actor.Role == StaffRole.Manager ? CanManage(actor, new(decision.Customer, default)) :
        actor.Role is StaffRole.Operator or StaffRole.Accountant && HasRole(actor, decision.ChatId);

    private bool ReleaseFlagReadable(StaffAccount actor, ReleaseFlag flag) =>
        actor.Role == StaffRole.Owner ? IsOwner(actor.TelegramId) :
        actor.Role == StaffRole.Manager ? CanManage(actor, new(flag.Customer, default)) :
        actor.Role is StaffRole.Operator or StaffRole.Accountant && HasRole(actor, flag.ChatId);

    private ReleaseEvent LogRelease(string kind, StaffAccount actor, string reason, string? customer = null, long? chatId = null,
        string? stage = null, string? targetState = null, string? fingerprint = null, string? owner = null, string? details = null)
    {
        var record = new ReleaseEvent(Guid.NewGuid(), kind, actor.TelegramId, clock.GetUtcNow(), reason,
            customer, chatId, stage, targetState, fingerprint, owner, details);
        state.ReleaseEvents.Add(record);
        Log("release_" + kind, chatId, null, $"{stage ?? "-"};{targetState ?? "-"}");
        return record;
    }

    private object FlagView(ReleaseFlag flag) => new
    {
        flag.Id, flag.Customer, chatId = StoreUnits.Id(flag.ChatId), flag.Stage, flag.State, flag.Status,
        flag.RequestedBy, flag.RequestedAt, flag.Reason, flag.ApprovedBy, flag.ApprovedAt, flag.ApprovalReason
    };

    private object ShadowView(ShadowDecision decision) => new
    {
        decision.Id, decision.Trade, decision.Path, chatId = StoreUnits.Id(decision.ChatId), decision.Customer,
        decision.Output, decision.Reason, decision.At, decision.ReferenceOutcome, decision.ReferenceReason,
        decision.ComparedBy, decision.ComparedAt, decision.Comparison, decision.DiscrepancyOwner,
        decision.Resolution, decision.ResolvedBy, decision.ResolvedAt
    };

    private object EventView(ReleaseEvent item) => new
    {
        item.Id, item.Kind, item.Actor, item.At, item.Reason, item.Customer,
        chatId = item.ChatId is long chat ? StoreUnits.Id(chat) : null,
        item.Stage, item.State, item.Fingerprint, item.Owner, item.Details
    };

    private void RecordShadowDecision(string path, string trade, long chatId, string customer, string output, string reason)
    {
        var now = clock.GetUtcNow();
        var index = state.ShadowDecisions.FindLastIndex(item => item.Path == path && item.Trade == trade);
        if (index >= 0)
        {
            var existing = state.ShadowDecisions[index];
            if (existing.Output == output && existing.Reason == reason) return;
            if (existing.Comparison == "pending")
            {
                state.ShadowDecisions[index] = existing with { Output = output, Reason = reason, At = now, ChatId = chatId, Customer = customer };
                return;
            }
        }
        state.ShadowDecisions.Add(new(Guid.NewGuid(), trade, path, chatId, customer, output, reason, now));
    }

    private string ReleaseFingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        mode = ReleaseMode,
        orders = state.Orders.Select(order => new { order.Id, order.StoredAmountIrr, order.StoredPaidIrr, order.SendStatus, order.Quarantined, order.Cancellation }),
        holds = state.Allocations.Select(allocation => new { allocation.PlanId, allocation.RequestId, allocation.Due,
            shares = allocation.Shares.Select(share => new { share.OrderId, share.Payer, share.ChatId, share.AmountIrr, share.ReleasedIrr, share.Verified }) }),
        postings = state.Postings.Select(item => new { item.Key, item.State, item.RefA, item.RefB, item.AmountIrr, item.Delivery }),
        claims = state.PaymentClaims.Select(item => new { item.Id, item.FinancialState, item.BankStatus, item.Invalidation }),
        timing = state.TimingCases.Select(item => new { item.Id, item.Status, item.HeldIrr }),
        nonPayment = state.NonPaymentReports.Select(item => item.PaymentId),
        entries = state.Entries.Count, closures = state.DayClosures.Select(item => item.Day)
    }, Json)));

    private object ReleaseCounts() => new
    {
        orders = state.Orders.Count,
        heldIrr = state.Orders.Sum(order => order.StoredAmountIrr - order.StoredPaidIrr),
        paidIrr = state.Orders.Sum(order => order.StoredPaidIrr),
        verifiedPostings = state.Postings.Count(item => item.State == "verified" && item.OriginalKey is null),
        corrections = state.Postings.Count(item => item.OriginalKey is not null),
        openPostings = state.Postings.Count(item => item.State != "verified"),
        pendingDeliveries = state.Postings.Count(item => item.Delivery?.State is "pending" or "retry"),
        heldDeliveries = state.Postings.Count(item => item.Delivery?.State == "held"),
        unknownDeliveries = state.Postings.Count(item => item.Delivery?.State is "unknown" or "sending"),
        pendingBoundary = state.TimingCases.Count(item => item.Status == "pending"),
        nonPaymentReports = state.NonPaymentReports.Count,
        legacyEntries = state.Entries.Count
    };

    private string ReleaseReconciliationDetails() =>
        JsonSerializer.Serialize(ReleaseCounts(), Json);

    internal object RequestReleaseFlag(StaffAccount actor, ReleaseFlagInput input)
    {
        lock (gate)
        {
            var stage = (input.Stage ?? "").Trim().ToLowerInvariant();
            var target = (input.State ?? "").Trim().ToLowerInvariant();
            if (!ReleaseStages.Contains(stage) || !ReleaseStates.Contains(target) || stage == "intake" && target == "shadow")
                throw new PilotException("مرحله یا وضعیت پرچم انتشار معتبر نیست.");
            var binding = ActiveBinding(input.ChatId) ?? throw new PilotException("گروه متصل به مشتری یافت نشد.");
            var allowed = actor.Role == StaffRole.Owner ? IsOwner(actor.TelegramId) :
                actor.Role == StaffRole.Manager ? CanManage(actor, new(binding.Customer, default)) :
                actor.Role is StaffRole.Operator && HasRole(actor, input.ChatId);
            if (!allowed) throw new ScopeDenied();
            var reason = Required(input.Reason, "دلیل درخواست پرچم انتشار");
            if (state.ReleaseFlags.Any(flag => flag.ChatId == input.ChatId && flag.Stage == stage && flag.Status == "pending"))
                throw new ReleaseConflict();
            var flag = new ReleaseFlag(Guid.NewGuid(), binding.Customer, input.ChatId, stage, target,
                actor.TelegramId, clock.GetUtcNow(), reason);
            SaveSecurity(() =>
            {
                state.ReleaseFlags.Add(flag);
                LogRelease("flag_requested", actor, reason, binding.Customer, input.ChatId, stage, target);
            });
            return FlagView(flag);
        }
    }

    internal object ApproveReleaseFlag(StaffAccount manager, Guid id, ReleaseApprovalInput input)
    {
        lock (gate)
        {
            var flag = state.ReleaseFlags.SingleOrDefault(item => item.Id == id) ?? throw new PilotException("درخواست پرچم انتشار یافت نشد.");
            if (flag.Status != "pending") throw new ReleaseConflict();
            if (!ReleaseManager(manager) || !CanManage(manager, new(flag.Customer, default))) throw new ScopeDenied();
            var reason = Required(input.Reason, "دلیل تأیید مدیر");
            if (flag.State == "enabled" && !ReleaseActivationReady(flag))
                throw new ReleaseConflict();
            var approved = flag with { Status = "approved", ApprovedBy = manager.TelegramId,
                ApprovedAt = clock.GetUtcNow(), ApprovalReason = reason };
            SaveSecurity(() =>
            {
                state.ReleaseFlags[state.ReleaseFlags.IndexOf(flag)] = approved;
                LogRelease("flag_approved", manager, reason, flag.Customer, flag.ChatId, flag.Stage, flag.State);
            });
            return FlagView(approved);
        }
    }

    internal object RejectReleaseFlag(StaffAccount manager, Guid id, ReleaseApprovalInput input)
    {
        lock (gate)
        {
            var flag = state.ReleaseFlags.SingleOrDefault(item => item.Id == id) ?? throw new PilotException("درخواست پرچم انتشار یافت نشد.");
            if (flag.Status != "pending") throw new ReleaseConflict();
            if (!ReleaseManager(manager) || !CanManage(manager, new(flag.Customer, default))) throw new ScopeDenied();
            var reason = Required(input.Reason, "دلیل رد درخواست");
            var rejected = flag with { Status = "rejected", ApprovedBy = manager.TelegramId,
                ApprovedAt = clock.GetUtcNow(), ApprovalReason = reason };
            SaveSecurity(() =>
            {
                state.ReleaseFlags[state.ReleaseFlags.IndexOf(flag)] = rejected;
                LogRelease("flag_rejected", manager, reason, flag.Customer, flag.ChatId, flag.Stage, flag.State);
            });
            return FlagView(rejected);
        }
    }

    private bool ReleaseActivationReady(ReleaseFlag flag)
    {
        if (ReleaseStopActive) return false;
        if (state.ReleaseEvents.LastOrDefault(item => item.Kind == "decision")?.State != "go") return false;
        return !state.ShadowDecisions.Any(item => item.Path == flag.Stage && item.Comparison == "discrepancy");
    }

    internal object StopRelease(StaffAccount actor, ReleaseStopInput input)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager)) throw new ScopeDenied();
            var reason = Required(input.Reason, "دلیل توقف انتشار");
            var fingerprint = ReleaseFingerprint();
            SaveSecurity(() => LogRelease("stopped", actor, reason, fingerprint: fingerprint,
                details: ReleaseReconciliationDetails()));
            return new { mode = ReleaseMode, fingerprint, stopped = ReleaseStopActive };
        }
    }

    internal object ResumeRelease(StaffAccount manager, ReleaseResumeInput input)
    {
        lock (gate)
        {
            if (!ReleaseManager(manager)) throw new ScopeDenied();
            if (ReleaseMode != "stopped") throw new ReleaseConflict();
            var reason = Required(input.Reason, "دلیل ادامهٔ کنترل‌شده");
            if (input.ReconciliationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Fingerprint) ||
                !string.Equals(input.Fingerprint, ReleaseFingerprint(), StringComparison.Ordinal)) throw new ReleaseConflict();
            SaveSecurity(() => LogRelease("resumed", manager, reason, fingerprint: input.Fingerprint,
                details: $"case={input.ReconciliationId:D};" + ReleaseReconciliationDetails()));
            return new { mode = ReleaseMode, resumed = !ReleaseStopActive };
        }
    }

    internal object RollbackRelease(StaffAccount manager, ReleaseRollbackInput input)
    {
        lock (gate)
        {
            if (!ReleaseManager(manager)) throw new ScopeDenied();
            var reason = Required(input.Reason, "دلیل بازگشت انتشار");
            var owner = Required(input.Owner, "مالک بازگشت", 100);
            var decision = Required(input.Decision, "تصمیم پس از بازگشت");
            var fingerprint = ReleaseFingerprint();
            SaveSecurity(() => LogRelease("rolled_back", manager, reason, fingerprint: fingerprint, owner: owner,
                details: decision + ";" + ReleaseReconciliationDetails()));
            return new { mode = ReleaseMode, fingerprint, stopped = ReleaseStopActive };
        }
    }

    internal object RecordReleaseDecision(StaffAccount manager, ReleaseDecisionInput input)
    {
        lock (gate)
        {
            if (!ReleaseManager(manager)) throw new ScopeDenied();
            var decision = (input.Decision ?? "").Trim().ToLowerInvariant();
            if (!ReleaseDecisions.Contains(decision)) throw new PilotException("تصمیم انتشار معتبر نیست.");
            var reason = Required(input.Reason, "دلیل تصمیم انتشار");
            if (decision == "go" && (ReleaseStopActive || state.ShadowDecisions.Any(item => item.Comparison == "discrepancy")))
                throw new ReleaseConflict();
            SaveSecurity(() => LogRelease("decision", manager, reason, targetState: decision, fingerprint: ReleaseFingerprint()));
            return new { decision, reason };
        }
    }

    internal object CompareShadowDecision(StaffAccount actor, Guid id, ShadowReferenceInput input)
    {
        lock (gate)
        {
            var decision = state.ShadowDecisions.SingleOrDefault(item => item.Id == id) ?? throw new PilotException("تصمیم سایه یافت نشد.");
            if (!ReleaseReadable(actor, decision)) throw new ScopeDenied();
            if (decision.ComparedAt is not null) throw new ReleaseConflict();
            var outcome = Required(input.Outcome, "نتیجهٔ مرجع انسانی", 64).ToLowerInvariant();
            var reason = Required(input.Reason, "دلیل مرجع انسانی", 200).ToLowerInvariant();
            var matched = string.Equals(decision.Output.Trim(), outcome, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(decision.Reason.Trim(), reason, StringComparison.OrdinalIgnoreCase);
            var updated = decision with
            {
                ReferenceOutcome = outcome, ReferenceReason = reason, ComparedBy = actor.TelegramId,
                ComparedAt = clock.GetUtcNow(), Comparison = matched ? "match" : "discrepancy",
                DiscrepancyOwner = matched || string.IsNullOrWhiteSpace(input.Owner) ? null : input.Owner.Trim()
            };
            SaveSecurity(() =>
            {
                state.ShadowDecisions[state.ShadowDecisions.IndexOf(decision)] = updated;
                LogRelease(matched ? "shadow_matched" : "shadow_discrepancy", actor,
                    matched ? "match" : "discrepancy", decision.Customer, decision.ChatId, decision.Path,
                    updated.Comparison, owner: updated.DiscrepancyOwner, details: $"decision={id:D}");
            });
            return ShadowView(updated);
        }
    }

    internal object ResolveShadowDiscrepancy(StaffAccount actor, Guid id, ShadowResolutionInput input)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager)) throw new ScopeDenied();
            var decision = state.ShadowDecisions.SingleOrDefault(item => item.Id == id) ?? throw new PilotException("تصمیم سایه یافت نشد.");
            if (actor.Role == StaffRole.Manager && !CanManage(actor, new(decision.Customer, default))) throw new ScopeDenied();
            if (decision.Comparison != "discrepancy" || decision.ResolvedAt is not null) throw new ReleaseConflict();
            var owner = Required(input.Owner, "مالک مغایرت", 100);
            var resolution = Required(input.Resolution, "توضیح مغایرت", 500);
            var updated = decision with
            {
                Comparison = "explained", DiscrepancyOwner = owner, Resolution = resolution,
                ResolvedBy = actor.TelegramId, ResolvedAt = clock.GetUtcNow()
            };
            SaveSecurity(() =>
            {
                state.ShadowDecisions[state.ShadowDecisions.IndexOf(decision)] = updated;
                LogRelease("discrepancy_resolved", actor, resolution, decision.Customer, decision.ChatId,
                    decision.Path, updated.Comparison, owner: owner, details: $"decision={id:D}");
            });
            return ShadowView(updated);
        }
    }

    internal object ReleaseStatus(StaffAccount actor)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant))
                throw new ScopeDenied();
            var flags = state.ReleaseFlags.Where(flag => ReleaseFlagReadable(actor, flag)).ToArray();
            var shadow = state.ShadowDecisions.Where(item => ReleaseReadable(actor, item)).ToArray();
            var events = state.ReleaseEvents.Where(item => item.Customer is null || IsOwner(actor.TelegramId) ||
                actor.Role == StaffRole.Manager && CanManage(actor, new(item.Customer, default))).ToArray();
            var unexplained = shadow.Count(item => item.Comparison == "discrepancy");
            var decision = state.ReleaseEvents.LastOrDefault(item => item.Kind == "decision")?.State;
            return new
            {
                mode = ReleaseMode,
                stopActive = ReleaseStopActive,
                ready = !ReleaseStopActive && decision == "go" && unexplained == 0,
                releaseDecision = decision,
                fingerprint = ReleaseFingerprint(),
                counts = ReleaseCounts(),
                flags = flags.Select(FlagView).ToArray(),
                pendingApprovals = flags.Count(flag => flag.Status == "pending"),
                shadow = new
                {
                    total = shadow.Length,
                    matched = shadow.Count(item => item.Comparison == "match"),
                    discrepancies = shadow.Count(item => item.Comparison is "discrepancy" or "explained"),
                    unexplained,
                    byPath = ReleaseStages.ToDictionary(stage => stage, stage =>
                    {
                        var items = shadow.Where(item => item.Path == stage).ToArray();
                        return new
                        {
                            total = items.Length,
                            matched = items.Count(item => item.Comparison == "match"),
                            unexplained = items.Count(item => item.Comparison == "discrepancy")
                        };
                    }),
                    decisions = shadow.Select(ShadowView).ToArray()
                },
                decisionLog = events.Select(EventView).ToArray()
            };
        }
    }
}
