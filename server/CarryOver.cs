using System.Globalization;
using System.Text.Json.Serialization;

// D03A1 — carry-over selection backend (Q-25 approved 2026-12-25; C-03 unchanged).
// Carry-over never changes Obligation.Due or its overdue state/history: the original obligation row
// is only read. The selected amount is snapshotted in CarryOver/CarryOverItem and scheduled in a
// separate NextDayExecution record for the next day (no financial effect before the D03A2 run).
sealed record CarryOver(Guid Id, DateOnly FromDay, DateOnly ToDay, CarryOverItem[] Items, string Status,
    long Version, long CreatedBy, DateTimeOffset CreatedAt, string? Reason);
sealed record CarryOverItem(Guid ObligationId, long AmountIrr, DateOnly OriginalDue, string OriginalOverdueStatus);
sealed record NextDayExecution(Guid Id, Guid CarryOverId, Guid ObligationId, long AmountIrr, DateOnly ExecutionDay,
    string Status, string? OperationKey, DateTimeOffset UpdatedAt);
sealed record CarryOverItemInput(Guid ObligationId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long AmountIrr);
sealed record CarryOverInput(DateOnly Day, CarryOverItemInput[]? Items, string? Reason = null);

sealed partial class Pilot
{
    internal const string OverdueStatusOverdue = "overdue";
    internal const string OverdueStatusNotOverdue = "not_overdue";
    internal const string CarryOverLockActiveAllocation = "active_allocation";
    internal const string CarryOverLockScheduled = "carry_over_scheduled";

    private void CarryOverRole(StaffAccount actor)
    {
        if (actor.Role is not (StaffRole.Owner or StaffRole.Operator or StaffRole.Manager)) throw new ScopeDenied();
        if (actor.Role == StaffRole.Owner && !IsOwner(actor.TelegramId)) throw new ScopeDenied();
    }

    private static DateOnly ParseCarryOverDay(string? day)
    {
        if (string.IsNullOrWhiteSpace(day) ||
            !DateOnly.TryParseExact(day.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ||
            parsed == default)
            throw new PilotException("روز تسویهٔ تهران معتبر نیست.");
        return parsed;
    }

    private static DateOnly CarryOverToDay(DateOnly day) => day.AddDays(1);

    // Overdue uses the existing approved due instant TehranClock.At(Due, TehranClock.Cutoff) = 18:00
    // Asia/Tehran (Q-23/C-03); the same instant the allocation criteria/urgency and deadline guards use.
    // It is only a snapshot/derived read — never written to the obligation and never cleared.
    private static string OriginalOverdueStatus(Obligation obligation, DateTimeOffset now) =>
        now >= TehranClock.At(obligation.Due, TehranClock.Cutoff) ? OverdueStatusOverdue : OverdueStatusNotOverdue;

    private bool HasActiveAllocationHold(Guid obligationId) =>
        state.PaymentShares.Any(share => share.ObligationId == obligationId && share.Status == "pending");

    private NextDayExecution? ActiveCarryOver(Guid obligationId) =>
        state.NextDayExecutions.Where(item => item.ObligationId == obligationId && item.Status == "scheduled")
            .OrderByDescending(item => item.UpdatedAt).ThenByDescending(item => item.Id).FirstOrDefault();

    private static bool SameCarryOverItems(CarryOver existing, CarryOverItemInput[] items)
    {
        if (existing.Items.Length != items.Length) return false;
        var saved = existing.Items.ToDictionary(item => item.ObligationId);
        return items.All(item => saved.TryGetValue(item.ObligationId, out var current) && current.AmountIrr == item.AmountIrr);
    }

    private static string? CarryOverReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var trimmed = reason.Trim();
        if (trimmed.Length > 512) throw new PilotException("دلیل انتقال حداکثر ۵۱۲ نویسه است.");
        return trimmed;
    }

    private static long CarryOverTotal(IEnumerable<CarryOverItem> items)
    {
        var total = 0L;
        foreach (var item in items) total = checked(total + item.AmountIrr);
        return total;
    }

    private static long CarryOverTotal(IEnumerable<CarryOverItemInput> items)
    {
        var total = 0L;
        foreach (var item in items) total = checked(total + item.AmountIrr);
        return total;
    }

    private static object CarryOverView(CarryOver carry, IEnumerable<NextDayExecution> executions) => new
    {
        carry.Id, carry.FromDay, carry.ToDay, carry.Items, carry.Status, carry.Version, carry.CreatedBy,
        carry.CreatedAt, carry.Reason, totalIrr = CarryOverTotal(carry.Items),
        nextDayExecutions = executions.Select(NextDayExecutionView).ToArray()
    };

    private static object NextDayExecutionView(NextDayExecution execution) => new
    {
        execution.Id, execution.CarryOverId, execution.ObligationId, execution.AmountIrr, execution.ExecutionDay,
        execution.Status, execution.OperationKey, execution.UpdatedAt
    };

    private object NextDayExecutionDetail(NextDayExecution execution)
    {
        var carry = state.CarryOvers.FirstOrDefault(item => item.Id == execution.CarryOverId);
        var item = carry?.Items.FirstOrDefault(row => row.ObligationId == execution.ObligationId);
        var obligation = state.Obligations.FirstOrDefault(row => row.Id == execution.ObligationId);
        return new
        {
            execution.Id, execution.CarryOverId, execution.ObligationId, execution.AmountIrr, execution.ExecutionDay,
            execution.Status, execution.OperationKey, execution.UpdatedAt,
            fromDay = carry?.FromDay,
            originalDue = item?.OriginalDue ?? obligation?.Due,
            originalOverdueStatus = item?.OriginalOverdueStatus
        };
    }

    // D03A1 — POST /api/settlement-day/carry-over. Selects full/partial open obligation amounts for a
    // settlement day and schedules separate NextDayExecution rows for the next day. Idempotent for the
    // same day+items (+ amount) across retries and restarts; active allocation holds (pending
    // ObligationShare) and already scheduled carry-overs are locked and never moved. The original
    // Obligation.Due/OpenIrr/Version/history and all financial tables remain untouched; no effect before
    // the next-day run (D03A2). Closed-day state is not checked or modified (existing explicit close-day
    // handling only; no holiday calculator or 18:00 cutoff change).
    internal object CreateCarryOver(StaffAccount actor, CarryOverInput input)
    {
        lock (gate)
        {
            CarryOverRole(actor);
            if (input.Day == default) throw new PilotException("روز تسویهٔ تهران الزامی است.");
            if (input.Items is not { Length: > 0 } requested)
                throw new PilotException("حداقل یک تعهد برای انتقال انتخاب کنید.");
            var seen = new HashSet<Guid>();
            foreach (var item in requested)
            {
                if (item.ObligationId == Guid.Empty) throw new PilotException("شناسهٔ تعهد انتخاب‌شده معتبر نیست.");
                if (!seen.Add(item.ObligationId)) throw new PilotException("تعهد انتخاب‌شده تکراری است.");
                if (item.AmountIrr <= 0) throw new PilotException("مبلغ انتقال باید مثبت باشد.");
            }
            var reason = CarryOverReason(input.Reason);
            var now = clock.GetUtcNow();

            // Idempotent replay of the same operation (day + same item set and amounts). This is checked
            // before the locked-state guards so a retry after restart returns the same records unchanged.
            var replay = state.CarryOvers
                .Where(item => item.FromDay == input.Day && SameCarryOverItems(item, requested))
                .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).FirstOrDefault();
            if (replay is not null)
                return CarryOverView(replay, state.NextDayExecutions.Where(item => item.CarryOverId == replay.Id).ToArray());

            var items = new List<CarryOverItem>();
            foreach (var requestedItem in requested)
            {
                var obligation = state.Obligations.FirstOrDefault(item => item.Id == requestedItem.ObligationId)
                    ?? throw new PilotException("تعهد انتخاب‌شده یافت نشد.");
                if (obligation.Due != input.Day)
                    throw new PilotException("تعهد انتخاب‌شده متعلق به روز تسویهٔ درخواستی نیست.");
                if (obligation.OpenIrr <= 0)
                    throw new PilotException("تعهد انتخاب‌شده ماندهٔ باز ندارد.");
                if (requestedItem.AmountIrr > obligation.OpenIrr)
                    throw new PilotException("مبلغ انتقال بیشتر از ماندهٔ تعهد است.");
                if (HasActiveAllocationHold(obligation.Id))
                    throw new PilotException("تعهد دارای تخصیص فعال است و بدون تعیین تکلیف قابل انتقال نیست.");
                if (ActiveCarryOver(obligation.Id) is not null)
                    throw new PilotException("برای این تعهد انتقال به روز بعد قبلاً زمان‌بندی شده است.");
                items.Add(new CarryOverItem(obligation.Id, requestedItem.AmountIrr, obligation.Due,
                    OriginalOverdueStatus(obligation, now)));
            }

            var carry = new CarryOver(Guid.NewGuid(), input.Day, CarryOverToDay(input.Day), items.ToArray(), "selected",
                1, actor.TelegramId, now, reason);
            var executions = items.Select(item => new NextDayExecution(Guid.NewGuid(), carry.Id, item.ObligationId,
                item.AmountIrr, carry.ToDay, "scheduled",
                FormattableString.Invariant($"carry:{carry.Id:N}:{item.ObligationId:N}"), now)).ToArray();
            var total = CarryOverTotal(items);
            SaveSecurity(() =>
            {
                state.CarryOvers.Add(carry);
                state.NextDayExecutions.AddRange(executions);
                Log("carry_over", null, null, FormattableString.Invariant(
                    $"id={carry.Id:D};fromDay={carry.FromDay:yyyy-MM-dd};toDay={carry.ToDay:yyyy-MM-dd};items={items.Count};totalIrr={total};status={carry.Status};version={carry.Version};actor={actor.TelegramId}"));
            });
            return CarryOverView(carry, executions);
        }
    }

    // D03A1 — GET /api/settlement-day/carry-over?day=. Read-only view of the day's open obligations
    // (original due/overdue snapshot preserved; locked active allocation or scheduled carry-over shown
    // with reason; carried and remainder-stays-today amounts), the day's carry-over records, and the
    // separate next-day executions. Never mutates state and never changes the 18:00 Tehran cutoff.
    internal object ReadCarryOver(StaffAccount actor, string? dayText)
    {
        lock (gate)
        {
            CarryOverRole(actor);
            var day = ParseCarryOverDay(dayText);
            var toDay = CarryOverToDay(day);
            var now = clock.GetUtcNow();
            var dayCarryOvers = state.CarryOvers.Where(item => item.FromDay == day)
                .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArray();
            var executions = state.NextDayExecutions
                .Where(item => item.ExecutionDay == day || dayCarryOvers.Any(carry => carry.Id == item.CarryOverId))
                .OrderBy(item => item.UpdatedAt).ThenBy(item => item.Id).ToArray();
            var snapshots = state.CarryOvers.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id)
                .SelectMany(item => item.Items)
                .GroupBy(item => item.ObligationId)
                .ToDictionary(group => group.Key, group => group.Last().OriginalOverdueStatus);
            var carriedByObligation = new Dictionary<Guid, long>();
            foreach (var item in state.CarryOvers.Where(item => item.Status is "selected" or "previewed" or "applied")
                .SelectMany(item => item.Items))
            {
                var current = carriedByObligation.GetValueOrDefault(item.ObligationId);
                carriedByObligation[item.ObligationId] = checked(current + item.AmountIrr);
            }

            var rows = new List<(Obligation Obligation, long Carried, bool Locked, string? LockReason,
                NextDayExecution? Execution, string Overdue)>();
            foreach (var obligation in state.Obligations.Where(item => item.Due == day && item.OpenIrr > 0)
                .OrderBy(item => item.Customer, StringComparer.Ordinal).ThenBy(item => item.Id))
            {
                var carried = carriedByObligation.GetValueOrDefault(obligation.Id);
                var hold = HasActiveAllocationHold(obligation.Id);
                var active = ActiveCarryOver(obligation.Id);
                var rowExecution = executions.Where(item => item.ObligationId == obligation.Id)
                    .OrderByDescending(item => item.UpdatedAt).ThenByDescending(item => item.Id).FirstOrDefault() ?? active;
                var locked = hold || active is not null;
                var lockReason = hold ? CarryOverLockActiveAllocation : active is not null ? CarryOverLockScheduled : null;
                var overdue = snapshots.TryGetValue(obligation.Id, out var snapshot)
                    ? snapshot : OriginalOverdueStatus(obligation, now);
                rows.Add((obligation, carried, locked, lockReason, rowExecution, overdue));
            }

            var obligations = rows.Select(row => new
            {
                obligationId = row.Obligation.Id,
                customer = row.Obligation.Customer,
                side = row.Obligation.Side,
                originalIrr = row.Obligation.OriginalIrr.ToString(CultureInfo.InvariantCulture),
                openIrr = row.Obligation.OpenIrr.ToString(CultureInfo.InvariantCulture),
                originalDue = row.Obligation.Due,
                originalOverdueStatus = row.Overdue,
                row.Locked,
                lockReason = row.LockReason,
                carriedIrr = row.Carried.ToString(CultureInfo.InvariantCulture),
                remainingTodayIrr = Math.Max(0, row.Obligation.OpenIrr - row.Carried).ToString(CultureInfo.InvariantCulture),
                nextDayExecution = row.Execution is null ? null : NextDayExecutionDetail(row.Execution)
            }).ToArray();

            var totalOriginal = 0L; var totalOpen = 0L; var totalCarried = 0L; var totalRemaining = 0L;
            foreach (var row in rows)
            {
                totalOriginal = checked(totalOriginal + row.Obligation.OriginalIrr);
                totalOpen = checked(totalOpen + row.Obligation.OpenIrr);
                totalCarried = checked(totalCarried + row.Carried);
                totalRemaining = checked(totalRemaining + Math.Max(0, row.Obligation.OpenIrr - row.Carried));
            }
            return new
            {
                day,
                toDay,
                cutoff = TehranClock.Cutoff.ToString("HH:mm", CultureInfo.InvariantCulture),
                timeZone = TehranClock.Zone.Id,
                holidayRules = "operator_review",
                obligations,
                carryOvers = dayCarryOvers.Select(item => CarryOverView(item,
                    state.NextDayExecutions.Where(execution => execution.CarryOverId == item.Id).ToArray())).ToArray(),
                nextDayExecutions = executions.Select(NextDayExecutionDetail).ToArray(),
                totals = new
                {
                    count = rows.Count,
                    selectedCount = rows.Count(row => row.Carried > 0),
                    lockedCount = rows.Count(row => row.Locked),
                    totalIrr = totalCarried.ToString(CultureInfo.InvariantCulture),
                    totalOriginalIrr = totalOriginal.ToString(CultureInfo.InvariantCulture),
                    totalOpenIrr = totalOpen.ToString(CultureInfo.InvariantCulture),
                    totalRemainingTodayIrr = totalRemaining.ToString(CultureInfo.InvariantCulture)
                }
            };
        }
    }
}