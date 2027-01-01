using System.Globalization;

// D02A — allocation criteria settings + preview reasons (Q-07/Q-24 approved 2026-12-25).
// Fixed catalogue: EarlierDueDate, Urgency, MinimumNumberOfPayments. The Manager chooses the priority
// order as a permutation of exactly these three names; no creditworthiness score and no new numerical
// limits (existing ReceiveLimits remain the only limits). Settings are append-only, versioned and
// audited; when no approved settings exist the allocation preview stops and reports instead of
// inventing a default order.
sealed record AllocationCriteriaSettings(long Version, string[] CriteriaOrder, string UpdatedBy, DateTimeOffset UpdatedAt);
sealed record AllocationCriteriaDraft(string[]? CriteriaOrder, long ExpectedVersion);
sealed record AllocationCriteriaPreview(Guid Preview, string[] CriteriaOrder, long BaseVersion,
    DateTimeOffset ConfirmBefore, AllocationCriteriaSettings? Current);
sealed record AllocationCriteriaConfirmation(Guid Preview);
sealed class AllocationCriteriaConflict : Exception;

static class AllocationCriteria
{
    internal const string EarlierDueDate = "EarlierDueDate";
    internal const string Urgency = "Urgency";
    internal const string MinimumNumberOfPayments = "MinimumNumberOfPayments";
    internal static readonly string[] Catalogue = [EarlierDueDate, Urgency, MinimumNumberOfPayments];

    // CriteriaOrder must be a permutation of exactly the three approved names; empty, duplicates,
    // unknown names (including any creditworthiness-score criterion) and missing names are rejected.
    internal static string[] Validate(string[]? order)
    {
        if (order is null || order.Length == 0)
            throw new PilotException("ترتیب معیارهای تخصیص خالی است؛ هر سه معیار را به ترتیب انتخاب کنید.");
        if (order.Length != Catalogue.Length)
            throw new PilotException("ترتیب معیارها باید جایگشت هر سه معیار EarlierDueDate، Urgency و MinimumNumberOfPayments باشد.");
        var normalized = new string[order.Length];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < order.Length; index++)
        {
            var name = order[index]?.Trim();
            if (string.IsNullOrEmpty(name) || !Catalogue.Contains(name, StringComparer.Ordinal))
                throw new PilotException("معیار تخصیص نامعتبر است؛ فقط EarlierDueDate، Urgency و MinimumNumberOfPayments مجازند و امتیاز اعتباری مجاز نیست.");
            if (!seen.Add(name))
                throw new PilotException("معیار تخصیص تکراری است.");
            normalized[index] = name;
        }
        if (!Catalogue.All(seen.Contains))
            throw new PilotException("ترتیب معیارها باید هر سه معیار را دقیقاً یک بار شامل شود.");
        return normalized;
    }

    // EarlierDueDate: Obligation.Due (DateOnly) ascending.
    internal static int CompareDue(DateOnly a, DateOnly b) => a.CompareTo(b);

    // Urgency: the approved due instant TehranClock.At(Obligation.Due, TehranClock.Cutoff) (18:00
    // Asia/Tehran, C-03) ascending from the operation time. Because every overdue instant is <= now
    // and every upcoming instant is > now, ascending instant order is exactly "overdue first, then
    // nearer upcoming"; no holiday calculator, grace period or after-cutoff policy is added.
    internal static int CompareUrgency(DateOnly a, DateOnly b) =>
        TehranClock.At(a, TehranClock.Cutoff).CompareTo(TehranClock.At(b, TehranClock.Cutoff));

    internal static int ComparePayments(int? a, int? b) =>
        (a ?? int.MaxValue).CompareTo(b ?? int.MaxValue);
}

sealed partial class Pilot
{
    private readonly Dictionary<long, AllocationCriteriaPreview> allocationCriteriaPreviews = [];
    private readonly Dictionary<(long Actor, Guid Preview), AllocationCriteriaSettings> allocationCriteriaConfirmations = [];

    private AllocationCriteriaSettings? CurrentAllocationCriteriaSettings() =>
        state.AllocationCriteriaSettings.LastOrDefault();

    // Q-24/B-05: no invented default order. Without an approved settings record the allocation
    // preview stops and reports instead of computing a plan.
    private AllocationCriteriaSettings RequiredAllocationCriteria() =>
        CurrentAllocationCriteriaSettings() ?? throw new PilotException("معیارهای تخصیص هنوز تأیید نشده‌اند؛ ابتدا ترتیب معیارها را ثبت کنید.");

    // Owner (configured) or a Manager with an existing granted scope (same rule as the existing
    // global manager settings pattern). A Manager without a scope is denied.
    private bool CanManageAllocationCriteria(StaffAccount actor) =>
        actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId) ||
        actor.Role == StaffRole.Manager && ManagerScopeFor(actor.TelegramId) is { } scope &&
        (scope.Customers.Length != 0 || scope.GlobalEmergency);

    private void RequireAllocationCriteriaManager(StaffAccount actor)
    {
        if (!CanManageAllocationCriteria(actor)) throw new ScopeDenied();
    }

    private void RequireAllocationCriteriaReader(StaffAccount actor)
    {
        if (actor.Role == StaffRole.Owner)
        {
            if (!IsOwner(actor.TelegramId)) throw new ScopeDenied();
            return;
        }
        if (actor.Role is not (StaffRole.Manager or StaffRole.Operator or StaffRole.Accountant))
            throw new ScopeDenied();
    }

    internal object AllocationCriteriaSettingsView(StaffAccount actor)
    {
        lock (gate)
        {
            RequireAllocationCriteriaReader(actor);
            var current = CurrentAllocationCriteriaSettings();
            return new
            {
                configured = current is not null,
                version = current?.Version ?? 0,
                criteriaOrder = current?.CriteriaOrder ?? [],
                updatedBy = current?.UpdatedBy,
                updatedAt = current?.UpdatedAt,
                criteria = AllocationCriteria.Catalogue,
                history = state.AllocationCriteriaSettings.ToArray()
            };
        }
    }

    internal AllocationCriteriaPreview PreviewAllocationCriteriaSettings(StaffAccount actor, AllocationCriteriaDraft input)
    {
        lock (gate)
        {
            RequireAllocationCriteriaManager(actor);
            var order = AllocationCriteria.Validate(input.CriteriaOrder);
            var now = clock.GetUtcNow();
            var current = CurrentAllocationCriteriaSettings();
            if (input.ExpectedVersion != (current?.Version ?? 0)) throw new AllocationCriteriaConflict();
            var lifetime = managerSettings.PreviewSeconds ?? 300;
            var preview = new AllocationCriteriaPreview(Guid.NewGuid(), order, current?.Version ?? 0,
                now.AddSeconds(lifetime), current);
            allocationCriteriaPreviews[actor.TelegramId] = preview;
            return preview;
        }
    }

    internal AllocationCriteriaSettings ConfirmAllocationCriteriaSettings(StaffAccount actor, Guid previewId)
    {
        lock (gate)
        {
            // APR-02B rev4.21: the legacy current actor or the existing authorized Owner-role panel
            // session may execute the approved Owner/admin mutation; other panel roles stay legacy-only.
            if (!IsCurrentOwnerAdminActor(actor)) throw new ScopeDenied();
            RequireAllocationCriteriaManager(actor);
            var now = clock.GetUtcNow();
            var current = CurrentAllocationCriteriaSettings();
            if (allocationCriteriaPreviews.TryGetValue(actor.TelegramId, out var pending) && pending.Preview == previewId)
            {
                if (pending.ConfirmBefore <= now || pending.BaseVersion != (current?.Version ?? 0))
                {
                    allocationCriteriaPreviews.Remove(actor.TelegramId);
                    throw new AllocationCriteriaConflict();
                }
                var order = AllocationCriteria.Validate(pending.CriteriaOrder);
                var saved = new AllocationCriteriaSettings(checked((current?.Version ?? 0) + 1), order,
                    StoreUnits.Id(actor.TelegramId), now);
                SaveSecurity(() =>
                {
                    state.AllocationCriteriaSettings.Add(saved);
                    Log("allocation_settings", null, null,
                        FormattableString.Invariant($"actor={actor.TelegramId};version={saved.Version};criteriaOrder={string.Join(">", saved.CriteriaOrder)}"));
                });
                allocationCriteriaPreviews.Remove(actor.TelegramId);
                allocationCriteriaConfirmations[(actor.TelegramId, previewId)] = saved;
                return saved;
            }
            // Repeating the same confirmed preview while it is still the current version is idempotent:
            // the same record is returned without a new version, history entry or audit row.
            if (allocationCriteriaConfirmations.TryGetValue((actor.TelegramId, previewId), out var completed) &&
                completed.Version == (current?.Version ?? 0))
                return completed;
            throw new AllocationCriteriaConflict();
        }
    }
}