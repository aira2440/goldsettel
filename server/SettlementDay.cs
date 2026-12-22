using System.Globalization;
using System.Text.Json;

sealed record SettlementDaySettings(TimeOnly? ReminderAt = null, DateOnly[]? AutomaticCloseDays = null,
    bool Notify = false, bool CaseDecisionsEnabled = false);
sealed record DayOutstanding(int OrderId, long OutstandingIrr);
sealed record DayClosure(DateOnly Day, DateTimeOffset ClosedAt, long Actor, StaffRole Role, string Evidence, DayOutstanding[] Outstanding)
{
    public string Key => FormattableString.Invariant($"day:{Day:yyyy-MM-dd}:close");
}
sealed record DayNotice(string Key, DateOnly Day, string Kind, long Chat, string Customer, int Binding,
    string Status = "queued", long? Message = null);
sealed record CloseDayInput(DateOnly Day, string? Evidence);
sealed record TimingAssessment(string Reason, DateOnly? BankDay, TimeOnly? BankTime, string? Precision,
    DateTimeOffset SentAt, DateTimeOffset? IngestedAt, DateOnly? Due, DateTimeOffset? ClosedAt);
sealed record TimingObservation(int ReadingVersion, TimingAssessment Timing, long? HeldIrr, int? OrderId,
    string Evidence, DateTimeOffset RecordedAt);
sealed record TimingCase(string Id, int MessageId, string SlipId, int Revision, int ReadingVersion, TimingAssessment Timing,
    long? HeldIrr, int? OrderId, string Evidence, DateTimeOffset RecordedAt, StaffRole ResponsibleRole = StaffRole.Operator,
    Guid? AllocationPlanId = null, string? Payer = null, string? Receiver = null, string? OriginalDigest = null,
    long Version = 1, string Status = "pending", ReviewApproval? Disposition = null, string? FinalReference = null, TimingObservation[]? History = null,
    long? Owner = null, TimingCaseEvent[]? Actions = null, TimingCreditProposal? CreditProposal = null,
    TimingCreditProposal? DecisionBasis = null, TimingDecisionSource? DecisionSource = null);
sealed record ExtraLedgerItem(string CaseId, long? AmountIrr);

internal static class TehranClock
{
    internal static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    internal static readonly TimeOnly Cutoff = new(18, 0);
    internal static DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
    internal static DateTimeOffset At(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time);
        return new(local, Zone.GetUtcOffset(local));
    }
}

sealed partial class Pilot
{
    private readonly SettlementDaySettings settlementDays;

    private bool Closed(DateOnly due) => state.DayClosures.Any(item => item.Day == due);

    private int[] EligibleDayOrders(DateOnly day) => state.Orders.Where(order => !order.Quarantined &&
        order.Cancellation?.VerifiedAt is null &&
        DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) &&
        due == day && Outstanding(order) > 0).Select(order => order.Id).ToArray();

    private long Outstanding(Order order)
    {
        var share = order.AllocationPlanId is { } plan ? state.Allocations.FirstOrDefault(item => item.PlanId == plan)?
            .Shares.SingleOrDefault(share => share.OrderId == order.Id) : null;
        var paid = share?.Verified is { Length: > 0 } applications
            ? applications.Where(payment => payment.CorrectionKey is null).Sum(payment => payment.AmountIrr) : order.StoredPaidIrr;
        return Math.Max(0, checked(order.StoredAmountIrr - paid - (share?.ReleasedIrr ?? 0)));
    }

    private void QueueDayNotices(DateOnly day, string kind, IEnumerable<int> orders)
    {
        var recipients = state.Orders.Where(order => orders.Contains(order.Id) && order.MayHaveReachedPayer)
            .SelectMany(order => new[] { (Chat: order.PayerChat, Customer: order.Payer, Binding: order.PayerBinding),
                (Chat: order.ReceiverChat, Customer: order.Receiver, Binding: order.ReceiverBinding) })
            .Where(item => item.Chat is long chat && !AppAccount.IsChannel(chat) && Bound(chat, item.Customer, item.Binding)).Distinct();
        foreach (var item in recipients)
        {
            var key = FormattableString.Invariant($"day:{day:yyyy-MM-dd}:{kind}:{item.Chat}:{item.Binding}");
            if (state.DayNotices.All(notice => notice.Key != key))
                state.DayNotices.Add(new(key, day, kind, item.Chat!.Value, item.Customer, item.Binding));
        }
    }

    private DayClosure CloseSettlementDayCore(DateOnly day, DateTimeOffset now, long actor, string evidence)
    {
        if (state.DayClosures.FirstOrDefault(item => item.Day == day) is { } saved) return saved;
        if (now < TehranClock.At(day, TehranClock.Cutoff))
            throw new PilotException("بستن روز از ساعت ۱۸ تهران به بعد ممکن است.");
        var ids = EligibleDayOrders(day);
        var outstanding = state.Orders.Where(order => ids.Contains(order.Id))
            .Select(order => new DayOutstanding(order.Id, Outstanding(order))).ToArray();
        var closure = new DayClosure(day, now, actor, StaffRole.Owner, evidence, outstanding);
        SaveSecurity(() =>
        {
            state.DayClosures.Add(closure);
            QueueDayNotices(day, "close", ids);
            QueueManagerReports(day, now);
            for (var index = 0; index < state.TimingCases.Count; index++)
            {
                var item = state.TimingCases[index];
                if (item.Timing.Due == day && item.Timing.ClosedAt is null && item.Status != "closed")
                    state.TimingCases[index] = item with { Timing = item.Timing with { ClosedAt = now },
                        Version = checked(item.Version + 1) };
            }
            Log("settlement_close", null, null, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        });
        return closure;
    }

    internal DayClosure CloseSettlementDay(StaffAccount actor, CloseDayInput input)
    {
        lock (gate)
        {
            if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
            if (input.Day == default) throw new PilotException("تاریخ روز تسویه الزامی است.");
            return CloseSettlementDayCore(input.Day, clock.GetUtcNow(), actor.TelegramId, Required(input.Evidence, "دلیل بستن روز"));
        }
    }

    internal void RunSettlementSchedule()
    {
        lock (gate)
        {
            if (RecoveryHeld || configuredOwner is not long owner || !IsOwner(owner) || EmergencyStopped()) return;
            var now = clock.GetUtcNow();
            var day = TehranClock.Day(now);
            if (settlementDays.AutomaticCloseDays?.Contains(day) == true && now >= TehranClock.At(day, TehranClock.Cutoff))
                CloseSettlementDayCore(day, now, owner, "برنامهٔ روزهای صریح در تنظیمات خصوصی");
            if (ManagerReportsPending(day, now)) SaveSecurity(() => QueueManagerReports(day, now));
            if (settlementDays.ReminderAt is not { } remind || Closed(day) ||
                now < TehranClock.At(day, remind) || now >= TehranClock.At(day, TehranClock.Cutoff) ||
                settlementDays.AutomaticCloseDays?.Contains(day) != true) return;
            var ids = EligibleDayOrders(day);
            // Capture the recipient set once for the scheduled reminder.
            if (state.ReminderDays.Contains(day)) return;
            SaveSecurity(() =>
            {
                state.ReminderDays.Add(day);
                QueueDayNotices(day, "reminder", ids);
            });
        }
    }

    internal async Task<bool> DispatchDayNotice(Func<long, string, CancellationToken, Task<long>> send, CancellationToken ct)
    {
        DayNotice notice;
        Task<long> response;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !settlementDays.Notify || configuredOwner is not long owner || !IsOwner(owner) || EmergencyStopped()) return false;
            var index = state.DayNotices.FindIndex(item => item.Status == "queued");
            if (index < 0) return false;
            notice = state.DayNotices[index];
            bool Eligible() => !AppAccount.IsChannel(notice.Chat) && Bound(notice.Chat, notice.Customer, notice.Binding) && (notice.Kind != "reminder" ||
                (!Closed(notice.Day) && clock.GetUtcNow() < TehranClock.At(notice.Day, TehranClock.Cutoff)));
            SaveSecurity(() => state.DayNotices[index] = notice with { Status = Eligible() ? "sending" : "held" });
            if (state.DayNotices[index].Status == "held") return true;
            if (!Eligible() || EmergencyStopped())
            {
                SaveSecurity(() => state.DayNotices[index] = notice with { Status = "held" });
                return true;
            }
            var date = notice.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            response = Attempt(notice.Kind == "close" ? $"روز تسویهٔ {date} بسته شد." :
                $"یادآوری روز تسویهٔ {date}، مهلت صدور دستور ساعت ۱۸ تهران است.");
        }

        long? delivered = null;
        var status = "unknown";
        try
        {
            var id = await response;
            if (id > 0) { delivered = id; status = "confirmed"; }
        }
        catch (TelegramFailure failure) { if (failure.Definite) status = "failed"; }
        catch (Exception failure) when (failure is OperationCanceledException or JsonException or KeyNotFoundException or
            FormatException or InvalidOperationException or TimeoutException or HttpRequestException or IOException) { }

        lock (gate)
        {
            var index = state.DayNotices.FindIndex(item => item.Key == notice.Key);
            SaveSecurity(() => state.DayNotices[index] = notice with { Status = status, Message = delivered });
        }
        return true;

        async Task<long> Attempt(string text) => await send(notice.Chat, text, ct);
    }

    private TimingAssessment AssessTiming(Incoming row, ReviewCase item, Slip? slip)
    {
        var day = BankDay(item, slip);
        var time = BankTime(item, slip);
        var precision = time is null ? null : Field(item, slip, "time")?.Length == 5 ? "minute" : "second";
        var orderId = item.OrderId ?? row.OrderId;
        var order = state.Orders.FirstOrDefault(order => order.Id == orderId);
        var due = DateOnly.TryParseExact(order?.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var orderDay)
            ? orderDay : day;
        var closed = state.DayClosures.FirstOrDefault(day => day.Day == due)?.ClosedAt;
        string reason;
        if (row.Status == "extra") reason = "LegacyExtra";
        else if (day is null || time is null) reason = "UnknownTime";
        else if (time == TehranClock.Cutoff) reason = precision == "minute" ? "BoundaryPrecision" : "BoundaryPending";
        else if (closed is { } actual && TehranClock.At(day.Value, time.Value) >= actual) reason = "PostCloseExtra";
        else if (day != due || row.Mode != "sample" && TehranClock.Day(row.SentAt) < day) reason = "BankDateConflict";
        else if (time > TehranClock.Cutoff) reason = "AfterCutoffReview";
        else if (row.Mode != "sample" && due is { } deadline && row.SentAt >= TehranClock.At(deadline, TehranClock.Cutoff))
            reason = "LateSubmission";
        else if (order is not null && ReceiptAmount(item, slip) > Outstanding(order)) reason = "OverShare";
        else reason = "OrdinaryEligible";
        return new(reason, day, time, precision, row.SentAt, row.ReceivedAt, due, closed);
    }

    private static long? ReceiptAmount(ReviewCase item, Slip? slip) =>
        long.TryParse(Field(item, slip, "amount"), NumberStyles.None, CultureInfo.InvariantCulture, out var amount) && amount > 0 ? amount : null;

    private void RecordTiming(Incoming row, ReviewCase item, Slip? slip)
    {
        var timing = AssessTiming(row, item, slip);
        if (timing.Reason == "LegacyExtra") return;
        var id = FormattableString.Invariant($"receipt:{row.Id}:{row.Revision}:{item.SlipId}");
        var orderId = item.OrderId ?? row.OrderId;
        var order = state.Orders.FirstOrDefault(order => order.Id == orderId);
        var evidence = item.Fields.TryGetValue("time", out var manual) ? manual.Source : "خوانش بانک";
        var amount = ReceiptAmount(item, slip);
        var now = clock.GetUtcNow();
        var index = state.TimingCases.FindIndex(current => current.Id == id);
        if (index >= 0)
        {
            var current = state.TimingCases[index];
            if (current.Status == "closed") return;
            var observations = current.History ?? [];
            var observed = new TimingObservation(item.ReadingVersion, timing, amount, orderId, evidence, now);
            if (observations.LastOrDefault() is { } previous && (observed with { RecordedAt = previous.RecordedAt }) == previous)
                return;
            // A confirmed exact-boundary reading requires authorized disposition in S16A.
            var boundary = current.Timing.Reason == "BoundaryPending";
            var clarifiedUnknown = current.Timing.Reason == "UnknownTime" && current.Status == "pending" &&
                timing.Reason == "OrdinaryEligible";
            var retainHold = boundary || current.Disposition is not null || !clarifiedUnknown &&
                ManagedTimingReason(current.Timing.Reason) && !ManagedTimingReason(timing.Reason);
            var assessment = retainHold ? current.Timing with { Due = current.Timing.Due ?? timing.Due,
                ClosedAt = current.Timing.ClosedAt ?? timing.ClosedAt } : timing;
            var status = current.Status is "claimed" or "awaitingEvidence" or "decided" ? current.Status :
                assessment.Reason == "OrdinaryEligible" ? "clarified" : "pending";
            state.TimingCases[index] = current with { Timing = assessment, HeldIrr = amount ?? current.HeldIrr,
                OrderId = orderId ?? current.OrderId, AllocationPlanId = order?.AllocationPlanId ?? current.AllocationPlanId,
                Receiver = order?.Receiver ?? current.Receiver, Status = status, ReadingVersion = item.ReadingVersion,
                Version = checked(current.Version + 1), History = [..observations, observed] };
        }
        else
        {
            if (timing.Reason == "OrdinaryEligible") return;
            var observed = new TimingObservation(item.ReadingVersion, timing, amount, orderId, evidence, now);
            state.TimingCases.Add(new(id, row.Id, item.SlipId, row.Revision, item.ReadingVersion, timing,
                amount, orderId, evidence, now, AllocationPlanId: order?.AllocationPlanId, Payer: row.Customer,
                Receiver: order?.Receiver, OriginalDigest: row.Digest, History: [observed]));
        }
        if (timing.Reason == "PostCloseExtra" && state.TimingCases.First(current => current.Id == id).Timing.Reason == "PostCloseExtra")
        {
            var entry = state.ExtraLedger.FindIndex(current => current.CaseId == id);
            if (entry < 0) state.ExtraLedger.Add(new(id, amount));
            else if (amount is not null) state.ExtraLedger[entry] = new(id, amount);
        }
    }

    private void RecordReceiptTiming(Incoming row)
    {
        if (row.Intent != "receipt" && row.ReceiptReadings?.Length is not > 0) return;
        foreach (var (_, slip, item) in ReviewCases(row)) RecordTiming(row, item, slip);
        var original = state.TimingCases.FindIndex(item => item.MessageId == row.Id && item.Revision == row.Revision &&
            item.SlipId == "original" && item.Timing.Reason == "UnknownTime" && item.Status == "pending");
        if (original >= 0 && ReviewCases(row).Any(item => item.Slip is not null))
        {
            var item = state.TimingCases[original];
            state.TimingCases[original] = item with { Status = "superseded", Version = checked(item.Version + 1) };
        }
    }

    private TimingAssessment ReviewTiming(Incoming row, ReviewCase item, Slip? slip)
    {
        var timing = AssessTiming(row, item, slip);
        var held = state.TimingCases.FirstOrDefault(current => current.MessageId == row.Id &&
            current.Revision == row.Revision && current.Status is not ("superseded" or "clarified") && ManagedTimingReason(current.Timing.Reason) &&
            (current.SlipId == item.SlipId || current.SlipId == "original" || slip is null));
        return held?.Timing ?? timing;
    }

    internal object SettlementDayView(StaffAccount actor)
    {
        lock (gate)
        {
            var owner = actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId);
            var now = clock.GetUtcNow();
            var today = TehranClock.Day(now);
            var cases = from item in state.TimingCases
                        where item.Status is not ("superseded" or "clarified")
                        join row in state.Messages on item.MessageId equals row.Id
                        where TimingCaseScope(actor, row, item)
                        select (Item: item, Row: row);
            var visible = cases.ToArray();
            var extraCases = visible.Where(entry => entry.Item.Timing.Reason == "PostCloseExtra")
                .Select(entry => entry.Item.Id).ToHashSet(StringComparer.Ordinal);
            return new
            {
                today, canClose = owner, holidayRules = "operator_review",
                cases = visible.Select(entry =>
                {
                    var (item, row) = entry;
                    var managed = ManagedTimingReason(item.Timing.Reason);
                    var manager = actor.Role == StaffRole.Manager;
                    var active = item.Status is "pending" or "claimed" or "awaitingEvidence";
                    var creditIsCurrent = item.CreditProposal is { } proposal && CreditProposalIsCurrent(row, item, proposal);
                    return new
                    {
                        item.Id, item.MessageId, item.SlipId, item.Timing, item.Evidence, item.History,
                        originalDay = item.History?.FirstOrDefault()?.Timing.Due ?? item.Timing.Due,
                        currentDay = today, ageDays = Math.Max(0, today.DayNumber - TehranClock.Day(item.RecordedAt).DayNumber),
                        heldIrr = item.HeldIrr?.ToString(CultureInfo.InvariantCulture), item.OrderId,
                        receiveRequestId = state.Orders.FirstOrDefault(order => order.Id == item.OrderId)?.ReceiveRequestId,
                        responsibleRole = item.ResponsibleRole.ToString().ToLowerInvariant(), item.Status, item.Version,
                        owner = item.Owner is long assignee ? StoreUnits.Id(assignee) : null,
                        canOpenEvidence = !manager, item.Disposition, item.FinalReference, actions = item.Actions ?? [],
                        creditProposal = creditIsCurrent,
                        creditProposalStale = item.CreditProposal is not null && !creditIsCurrent,
                        assignmentTargets = managed && active && !manager && (owner || item.Owner is null || item.Owner == actor.TelegramId)
                            ? reviewStaff.Where(target => (owner || target == actor) && ReviewScope(target, row))
                                .Select(target => StoreUnits.Id(target.TelegramId)).ToArray() : [],
                        canRequestEvidence = managed && !manager && (item.Status is "claimed" or "awaitingEvidence") &&
                            (owner || item.Owner == actor.TelegramId),
                        canDecide = managed && manager && TimingDecisionsEnabled() && (item.Status is "claimed" or "awaitingEvidence"),
                        canFinalize = managed && manager && TimingDecisionsEnabled() && item.Status == "decided",
                        canReturnToEvidence = managed && manager && TimingDecisionsEnabled() && item.Status == "decided"
                    };
                }).ToArray(),
                extraLedger = state.ExtraLedger.Where(item => extraCases.Contains(item.CaseId))
                    .Select(item => new { item.CaseId, amountIrr = item.AmountIrr?.ToString(CultureInfo.InvariantCulture) }),
                closedDays = owner ? state.DayClosures.Select(item => new { item.Key, item.Day, item.ClosedAt, item.Evidence, outstanding = item.Outstanding
                    .Select(amount => new { amount.OrderId, outstandingIrr = amount.OutstandingIrr.ToString(CultureInfo.InvariantCulture) }) }).ToArray() : null,
                notices = owner ? state.DayNotices.Select(item => new { item.Day, item.Kind, item.Status }).ToArray() : null
            };
        }
    }
}

sealed class SettlementScheduleWorker(Pilot pilot) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { pilot.RunSettlementSchedule(); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.WriteLine($"Settlement day requires reconciliation: {problem.GetType().Name}");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }
}
