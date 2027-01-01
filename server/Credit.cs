using System.Globalization;

// D08A1 — credit ceiling configuration + Kimia-authoritative balance API (Q-03 approved 2026-12-25).
// Kimia is the only authoritative balance source: every balance observation goes through the existing
// ManagerPolicies.ReadBalance (fresh|stale|unavailable|missing|invalid) at operation time. No internal
// obligation/payment ledger is read, summed or used as a fallback; reservations and account
// introductions never reduce the balance; no creditworthiness score; MinimumCreditIrr untouched;
// no enforcement here (enforcement is D08A2).
sealed record CreditCeiling(string Customer, long CeilingIrr, long Version, long ApprovedBy,
    DateTimeOffset ApprovedAt, string? Reason = null);
sealed record CreditReconciliation(Guid Id, string Customer, long? KimiaBalanceIrr, string State,
    DateTimeOffset? AsOf, string Note, StaffRole ActorRole, long Actor, DateTimeOffset At, long Version);
sealed record CreditView(string Customer, long? CeilingIrr, long? KimiaBalanceIrr, string Source,
    DateTimeOffset? AsOf, string BalanceState, string? UnknownReason, CreditCeiling[] History,
    CreditReconciliation[] Reconciliations, long Version = 0, long ReconciliationVersion = 0,
    bool CanReconcile = false);
sealed record CreditCeilingInput(long AmountIrr, long ExpectedVersion, string? Reason = null);
sealed record CreditCeilingPreview(Guid Preview, Guid CustomerId, string Customer, long? CurrentCeilingIrr,
    long AmountIrr, string? Reason, long BaseVersion, DateTimeOffset ConfirmBefore);
sealed record CreditCeilingConfirmation(Guid Preview);
sealed record CreditReconcileInput(string? Note, long ExpectedVersion);
sealed class CreditConflict : Exception;

sealed partial class Pilot
{
    private readonly Dictionary<long, CreditCeilingPreview> creditCeilingPreviews = [];
    private readonly Dictionary<(long Actor, Guid Preview), CreditCeiling> creditCeilingConfirmations = [];

    // EDGE-Q03-1 operational definition from existing staff state only: an Accountant is available when an
    // active staff account holds the Accountant role — an active directory entry with Role=Accountant
    // (with or without an issued key), or a legacy configured Accountant not superseded by any directory
    // entry (an inactive directory entry supersedes the legacy account, same rule as C11J). Shift,
    // absence or delegation data does not exist and is never inferred; any active Accountant blocks the
    // Manager path (never widen the Manager bypass).
    private bool ActiveAccountantAvailable()
    {
        lock (gate)
        {
            var directory = state.StaffDirectory ?? [];
            if (directory.Any(entry => entry.Role == StaffRole.Accountant && entry.Active)) return true;
            var superseded = directory.Select(entry => entry.TelegramUserId).ToHashSet();
            return settings.Staff.Any(account => account.Role == StaffRole.Accountant &&
                !superseded.Contains(account.TelegramId));
        }
    }

    private void RequireCreditCeilingManager(StaffAccount actor, string customer)
    {
        if (actor.Role == StaffRole.Owner)
        {
            if (!IsOwner(actor.TelegramId)) throw new ScopeDenied();
            return;
        }
        if (actor.Role == StaffRole.Manager)
        {
            if (!CanManage(actor, new PolicyScope(customer, default))) throw new ScopeDenied();
            return;
        }
        throw new ScopeDenied();
    }

    private void RequireCreditReconciler(StaffAccount actor, string customer)
    {
        if (actor.Role == StaffRole.Accountant) return;
        if (actor.Role == StaffRole.Manager)
        {
            if (!CanManage(actor, new PolicyScope(customer, default))) throw new ScopeDenied();
            if (ActiveAccountantAvailable()) throw new ScopeDenied();
            return;
        }
        throw new ScopeDenied();
    }

    private static long CreditCeilingAmount(long amount)
    {
        if (amount <= 0) throw new PilotException("مبلغ سقف اعتبار باید عدد صحیح ریالی مثبت باشد.");
        return amount;
    }

    private static string? CreditReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.Length > 1000 || text.Any(char.IsControl))
            throw new PilotException("دلیل تغییر سقف اعتبار معتبر نیست.");
        return text;
    }

    private static string CreditNote(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new PilotException("توضیح مغایرت یا هم‌ترازی کیمیا الزامی است.");
        var text = value.Trim();
        if (text.Length > 1000 || text.Any(char.IsControl))
            throw new PilotException("توضیح مغایرت یا هم‌ترازی کیمیا معتبر نیست.");
        return text;
    }

    private CreditCeiling? CurrentCreditCeiling(string customer) =>
        state.CreditCeilings.LastOrDefault(entry => entry.Customer == customer);

    private long CurrentReconciliationVersion(string customer) =>
        state.CreditReconciliations.Where(entry => entry.Customer == customer).Select(entry => entry.Version)
            .DefaultIfEmpty(0).Max();

    // Q-03 balance mapping from the existing ReadBalance contract. Only a fresh snapshot yields a
    // "fresh" balance; stale keeps the existing freshness contract (never presented as fresh);
    // unavailable/missing/invalid never coerce to 0 or unlimited. A fresh snapshot whose Kimia CashIrr
    // is null is an explicit unknown balance.
    private static (long? BalanceIrr, string BalanceState, string? UnknownReason) CreditObservation(
        KimiaSnapshot? snapshot, string reading)
    {
        if (snapshot is not null && reading is "fresh" or "stale")
        {
            var known = snapshot.CashIrr is not null;
            var balanceState = reading == "fresh" && !known ? "unknown" : reading;
            var reason = !known ? "balance_unknown" : reading == "stale" ? "snapshot_stale" : null;
            return (snapshot.CashIrr, balanceState, reason);
        }
        return (null, reading, "snapshot_" + reading);
    }

    private KimiaDue CreditDue(DateTimeOffset now) => new(TehranClock.Day(now), KimiaAsset.Cash);

    private static bool CanReconcileNow(StaffAccount actor, string customer, bool accountantAvailable, Func<StaffAccount, PolicyScope?, bool> canManage) =>
        actor.Role == StaffRole.Accountant ||
        actor.Role == StaffRole.Manager && !accountantAvailable && canManage(actor, new PolicyScope(customer, default));

    // GET /api/customers/{id}/credit — Kimia-authoritative balance read at operation time plus the
    // append-only ceiling and reconciliation history. Reader roles are the existing TradeReader roles.
    internal async Task<CreditView> ReadCredit(StaffAccount actor, Guid id, CancellationToken ct)
    {
        string customer;
        lock (gate)
        {
            TradeReader(actor);
            customer = Customer(id).KimiaCode;
        }
        var due = CreditDue(clock.GetUtcNow());
        var (snapshot, reading) = await ReadBalance(customer, due, ct);
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            TradeReader(actor);
            var profile = Customer(id);
            customer = profile.KimiaCode;
            var history = state.CreditCeilings.Where(entry => entry.Customer == customer).ToArray();
            var reconciliations = state.CreditReconciliations.Where(entry => entry.Customer == customer).ToArray();
            var current = history.LastOrDefault();
            var (balance, balanceState, unknownReason) = CreditObservation(snapshot, reading);
            var accountantAvailable = ActiveAccountantAvailable();
            return new CreditView(customer, current?.CeilingIrr, balance, "Kimia", snapshot?.AsOf, balanceState,
                unknownReason, history, reconciliations, current?.Version ?? 0,
                reconciliations.Length == 0 ? 0 : reconciliations.Max(entry => entry.Version),
                CanReconcileNow(actor, customer, accountantAvailable, CanManage));
        }
    }

    internal CreditCeilingPreview PreviewCreditCeiling(StaffAccount actor, Guid id, CreditCeilingInput input)
    {
        lock (gate)
        {
            var profile = Customer(id);
            RequireCreditCeilingManager(actor, profile.KimiaCode);
            var amount = CreditCeilingAmount(input.AmountIrr);
            var reason = CreditReason(input.Reason);
            var current = CurrentCreditCeiling(profile.KimiaCode);
            if (input.ExpectedVersion != (current?.Version ?? 0)) throw new CreditConflict();
            var now = clock.GetUtcNow();
            var lifetime = managerSettings.PreviewSeconds ?? 300;
            var preview = new CreditCeilingPreview(Guid.NewGuid(), id, profile.KimiaCode, current?.CeilingIrr,
                amount, reason, current?.Version ?? 0, now.AddSeconds(lifetime));
            creditCeilingPreviews[actor.TelegramId] = preview;
            return preview;
        }
    }

    internal CreditCeiling ConfirmCreditCeiling(StaffAccount actor, Guid id, Guid previewId)
    {
        lock (gate)
        {
            // APR-02B rev4.21: the legacy current actor or the existing authorized Owner-role panel
            // session may execute the approved Owner/admin mutation (credit-ceiling confirm only;
            // the Accountant/Manager reconcile path below stays legacy-only, APR-03).
            if (!IsCurrentOwnerAdminActor(actor)) throw new ScopeDenied();
            var profile = Customer(id);
            RequireCreditCeilingManager(actor, profile.KimiaCode);
            var now = clock.GetUtcNow();
            var current = CurrentCreditCeiling(profile.KimiaCode);
            if (creditCeilingPreviews.TryGetValue(actor.TelegramId, out var pending) && pending.Preview == previewId)
            {
                if (pending.CustomerId != id || pending.ConfirmBefore <= now ||
                    pending.BaseVersion != (current?.Version ?? 0))
                {
                    creditCeilingPreviews.Remove(actor.TelegramId);
                    throw new CreditConflict();
                }
                var amount = CreditCeilingAmount(pending.AmountIrr);
                var reason = CreditReason(pending.Reason);
                var saved = new CreditCeiling(profile.KimiaCode, amount, checked((current?.Version ?? 0) + 1),
                    actor.TelegramId, now, reason);
                SaveSecurity(() =>
                {
                    state.CreditCeilings.Add(saved);
                    Log("credit_ceiling", null, null,
                        FormattableString.Invariant($"actor={actor.TelegramId};customer={saved.Customer};version={saved.Version};ceilingIrr={saved.CeilingIrr};previousIrr={(current is null ? "none" : current.CeilingIrr.ToString(CultureInfo.InvariantCulture))};reason={(saved.Reason is null ? "none" : "provided")}"));
                });
                creditCeilingPreviews.Remove(actor.TelegramId);
                creditCeilingConfirmations[(actor.TelegramId, previewId)] = saved;
                return saved;
            }
            if (creditCeilingConfirmations.TryGetValue((actor.TelegramId, previewId), out var completed) &&
                completed.Customer == profile.KimiaCode && completed.Version == (current?.Version ?? 0))
                return completed;
            throw new CreditConflict();
        }
    }

    // POST /api/customers/{id}/credit/reconcile — records the observed Kimia state and audit as an
    // append-only observation. It never rewrites the Kimia snapshot, never changes the ceiling and never
    // invents a balancing formula; the latest verified Kimia balance stays authoritative at operation.
    internal async Task<CreditReconciliation> ReconcileCredit(StaffAccount actor, Guid id, CreditReconcileInput input, CancellationToken ct)
    {
        string customer;
        lock (gate)
        {
            customer = Customer(id).KimiaCode;
            RequireCreditReconciler(actor, customer);
            _ = CreditNote(input.Note);
        }
        var due = CreditDue(clock.GetUtcNow());
        var (snapshot, reading) = await ReadBalance(customer, due, ct);
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentActor(actor)) throw new ScopeDenied();
            var profile = Customer(id);
            customer = profile.KimiaCode;
            RequireCreditReconciler(actor, customer);
            var note = CreditNote(input.Note);
            var version = CurrentReconciliationVersion(customer);
            if (input.ExpectedVersion != version) throw new CreditConflict();
            var observed = snapshot is not null && reading is "fresh" or "stale";
            var record = new CreditReconciliation(Guid.NewGuid(), customer, observed ? snapshot!.CashIrr : null,
                reading, observed ? snapshot!.AsOf : null, note, actor.Role, actor.TelegramId, clock.GetUtcNow(),
                checked(version + 1));
            SaveSecurity(() =>
            {
                state.CreditReconciliations.Add(record);
                Log("credit_reconciliation", null, null,
                    FormattableString.Invariant($"actor={actor.TelegramId};role={StaffRoleKey(actor.Role)};customer={record.Customer};version={record.Version};state={record.State};balanceIrr={(record.KimiaBalanceIrr is long balance ? balance.ToString(CultureInfo.InvariantCulture) : "unknown")};asOf={(record.AsOf is { } at ? at.ToString("O", CultureInfo.InvariantCulture) : "unknown")}"));
            });
            return record;
        }
    }
}