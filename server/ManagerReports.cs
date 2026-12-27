using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text.Json;

sealed record ManagerReportSettings(bool Enabled = false, TimeOnly? SendAt = null, long[]? Recipients = null);
sealed record ReportMetric(string Key, int? Count, string? AmountIrr, string[] Ids);
sealed record ReportAttempt(DateTimeOffset At, string Outcome);
sealed record ManagerReportPayload(DateOnly Day, string Scope, string[] Customers, ReportMetric[] Metrics)
{
    internal string Text()
    {
        var lines = new List<string> { FormattableString.Invariant($"گزارش روزانهٔ تسویهٔ {Day:yyyy-MM-dd}") };
        lines.Add(Scope switch
        {
            "unknown" => "دامنه: نامشخص",
            "all" => "دامنه: همهٔ مشتریان",
            _ => "دامنه: مشتریان " + string.Join("، ", Customers)
        });
        foreach (var metric in Metrics)
        {
            var label = ManagerReports.PersianLabels.GetValueOrDefault(metric.Key, metric.Key);
            var count = metric.Count is int value ? value.ToString(CultureInfo.InvariantCulture) : "نامشخص";
            var amount = metric.AmountIrr is null ? "" : " · " + metric.AmountIrr + " ریال";
            lines.Add(label + ": " + count + amount);
        }
        return string.Join("\n", lines);
    }
}
sealed record ManagerReport(string Key, DateOnly Day, long Recipient, string RecipientRole, string Status = "queued",
    long? Message = null, ReportAttempt[]? Attempts = null, ManagerReportPayload? Payload = null, string? Text = null,
    DateTimeOffset? QueuedAt = null);

internal static class ManagerReports
{
    internal static readonly string[] MetricKeys = ["due", "settled", "outstanding", "partial", "paid", "non_payment",
        "timing_open", "incomplete_pair", "delivery_failure", "cancelled", "unknown_due", "unknown_timing"];

    internal static readonly Dictionary<string, string> PersianLabels = new(StringComparer.Ordinal)
    {
        ["due"] = "دستورهای سررسید روز", ["settled"] = "تسویه‌شدهٔ کامل", ["outstanding"] = "ماندهٔ باز",
        ["partial"] = "تکمیل جزئی", ["paid"] = "پرداخت تأییدشده", ["non_payment"] = "عدم واریز گزارش‌شده",
        ["timing_open"] = "موارد زمانی باز", ["incomplete_pair"] = "جفت‌های ناتمام",
        ["delivery_failure"] = "تحویل ناموفق خلاصه", ["cancelled"] = "لغوشده‌ها",
        ["unknown_due"] = "سررسید نامشخص", ["unknown_timing"] = "زمان نامشخص"
    };

    internal static string DayKey(DateOnly day, long recipient) =>
        FormattableString.Invariant($"report:{day:yyyy-MM-dd}:{recipient}");
}

sealed partial class Pilot
{
    private readonly ManagerReportSettings managerReports;

    private StaffAccount? ReportRecipient(long recipient)
    {
        if (!(managerReports.Recipients ?? []).Contains(recipient)) return null;
        var account = reviewStaff.FirstOrDefault(item => item.TelegramId == recipient);
        if (account is null) return null;
        if (account.Role == StaffRole.Owner) return IsOwner(account.TelegramId) ? account : null;
        if (account.Role == StaffRole.Manager && ManagerScopeFor(account.TelegramId) is { } scope &&
            (scope.Customers.Length != 0 || scope.GlobalEmergency)) return account;
        return null;
    }

    // Caller holds the lock and SaveSecurity: one durable report per day and recipient.
    private void QueueManagerReports(DateOnly day, DateTimeOffset now)
    {
        if (!managerReports.Enabled || RecoveryHeld || EmergencyStopped()) return;
        if (managerReports.SendAt is { } sendAt && now < TehranClock.At(day, sendAt)) return;
        foreach (var recipient in managerReports.Recipients ?? [])
        {
            if (ReportRecipient(recipient) is not { } account) continue;
            var key = ManagerReports.DayKey(day, recipient);
            if (state.ManagerReports.Any(item => item.Key == key)) continue;
            var payload = BuildManagerReport(account, day);
            state.ManagerReports.Add(new(key, day, recipient, account.Role.ToString().ToLowerInvariant(),
                Payload: payload, Text: payload.Text(), QueuedAt: now));
        }
    }

    private bool ManagerReportsPending(DateOnly day, DateTimeOffset now) => managerReports.Enabled &&
        managerReports.SendAt is { } sendAt && Closed(day) && now >= TehranClock.At(day, sendAt) &&
        (managerReports.Recipients ?? []).Any(recipient => ReportRecipient(recipient) is not null &&
            state.ManagerReports.All(item => item.Key != ManagerReports.DayKey(day, recipient)));

    internal object ManagerReportView(StaffAccount actor, DateOnly? day)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager)) throw new ScopeDenied();
            var owner = actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId);
            if (actor.Role == StaffRole.Manager && !(ManagerScopeFor(actor.TelegramId) is { } granted &&
                (granted.Customers.Length != 0 || granted.GlobalEmergency)))
                throw new ScopeDenied();
            var reports = state.ManagerReports
                .Where(item => owner || item.Recipient == actor.TelegramId)
                .Where(item => day is null || item.Day == day.Value)
                .Select(item => new { item.Key, item.Day, item.Recipient, item.RecipientRole, item.Status, item.Message,
                    item.Attempts, item.Payload, item.Text, item.QueuedAt }).ToArray();
            return new { reports };
        }
    }

    internal async Task<bool> DispatchManagerReport(Func<long, string, CancellationToken, Task<long>> send, CancellationToken ct)
    {
        ManagerReport report;
        Task<long> response;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (RecoveryHeld || !managerReports.Enabled || EmergencyStopped()) return false;
            var now = clock.GetUtcNow();
            var index = state.ManagerReports.FindIndex(item => item.Status == "queued" ||
                item.Status == "retry" && item.Attempts is { Length: > 0 } attempts && attempts[^1].At.AddSeconds(30) <= now);
            if (index < 0) return false;
            report = state.ManagerReports[index];
            if (ReportRecipient(report.Recipient) is null)
            {
                SaveSecurity(() => state.ManagerReports[state.ManagerReports.FindIndex(item => item.Key == report.Key)] =
                    report with { Status = "held" });
                return true;
            }
            var sending = report with { Status = "sending", Attempts = [..report.Attempts ?? [], new(now, "sending")] };
            SaveSecurity(() => state.ManagerReports[index] = sending);
            // A crash from here on leaves a durable uncertain send. Never blindly replay it.
            try { response = send(report.Recipient, report.Text ?? "", ct); }
            catch (Exception ex) { response = Task.FromException<long>(ex); }
        }
        long? message = null;
        var outcome = "unknown";
        try
        {
            var id = await response;
            if (id > 0) { message = id; outcome = "sent"; }
        }
        catch (TelegramFailure ex) when (ex.Definite || ex.Code == HttpStatusCode.TooManyRequests)
        { outcome = "retry"; }
        catch (Exception ex) when (ex is TelegramFailure or HttpRequestException or IOException or
            OperationCanceledException or TimeoutException or JsonException or InvalidOperationException or KeyNotFoundException)
        { outcome = "unknown"; }
        lock (gate)
        {
            var current = state.ManagerReports.Single(item => item.Key == report.Key);
            var attempts = current.Attempts?.ToArray() ?? [];
            attempts[^1] = attempts[^1] with { Outcome = outcome };
            if (outcome == "retry" && attempts.Length >= 3) outcome = "failed";
            var saved = current with { Status = outcome, Attempts = attempts, Message = message };
            SaveSecurity(() => state.ManagerReports[state.ManagerReports.FindIndex(item => item.Key == report.Key)] = saved);
        }
        return true;
    }

    // Figures come only from authoritative existing records, scoped exactly like Dashboard.
    internal ManagerReportPayload BuildManagerReport(StaffAccount actor, DateOnly day)
    {
        var codes = state.CustomerProfiles.Where(profile => CanReadPolicy(actor, profile.KimiaCode))
            .Select(profile => profile.KimiaCode).Order(StringComparer.Ordinal).ToArray();
        if (codes.Length == 0)
            return new(day, "unknown", [], ManagerReports.MetricKeys
                .Select(key => new ReportMetric(key, null, null, [])).ToArray());
        var rows = codes.SelectMany(code => DossierRows(actor, Guid.Empty, code, new(), dashboard: true))
            .DistinctBy(row => (row.Kind, row.Id)).ToLookup(row => row.Kind);
        var orders = state.Orders.Where(order => codes.Any(code => DashboardOrder(actor, order, code)))
            .ToDictionary(order => StoreUnits.Id(order.Id), StringComparer.Ordinal);
        var claims = state.PaymentClaims.Where(claim => orders.ContainsKey(StoreUnits.Id(claim.OrderId)))
            .ToDictionary(claim => claim.Id.ToString(), StringComparer.Ordinal);
        var postings = rows["posting"].ToLookup(row => row.PaymentId);
        var corrections = rows["correction"].ToLookup(row => (row.PaymentId, row.ParentId));
        var netByOrder = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        var paidCount = 0;
        var paidAmount = BigInteger.Zero;
        var nonPaymentCount = 0;
        var nonPaymentAmount = BigInteger.Zero;
        var nonPaymentIds = new List<string>();
        var incompleteIds = new List<string>();
        foreach (var payment in rows["payment"])
        {
            var claim = claims[payment.Id];
            var original = postings[payment.Id].SingleOrDefault(row => row.Id == claim.OperationKey);
            var verified = original is not null && CompleteDashboardPair(original);
            var correction = original is null ? null : corrections[(payment.Id, original.Id)].SingleOrDefault();
            var gross = verified ? DashboardAmount(original!) : BigInteger.Zero;
            var corrected = verified && correction is not null && CompleteDashboardPair(correction) &&
                DashboardAmount(correction) == gross;
            var net = corrected ? BigInteger.Zero : gross;
            netByOrder[payment.InstructionId!] = netByOrder.GetValueOrDefault(payment.InstructionId!) + net;
            if (claim.Identity.Day != day) continue;
            if (verified)
            {
                paidCount++;
                paidAmount += net;
            }
            if (payment.CollectionStatus == "reported_unpaid" && !corrected)
            {
                nonPaymentCount++;
                nonPaymentAmount += claim.Identity.AmountIrr;
                nonPaymentIds.Add(payment.Id);
            }
            foreach (var operation in postings[payment.Id].Concat(original is null ? [] : corrections[(payment.Id, original.Id)]))
            {
                if (CompleteDashboardPair(operation) && (operation.ParentId == payment.Id || corrected) ||
                    operation.Status is "cancelled" or "invalidated") continue;
                incompleteIds.Add(payment.Id);
            }
        }
        var dueCount = 0; var dueAmount = BigInteger.Zero;
        var settledCount = 0; var settledAmount = BigInteger.Zero;
        var outstandingCount = 0; var outstandingAmount = BigInteger.Zero;
        var partialCount = 0; var partialAmount = BigInteger.Zero;
        var cancelledCount = 0; var cancelledIds = new List<string>();
        var unknownDue = 0;
        var dueIds = new List<string>(); var settledIds = new List<string>();
        var outstandingIds = new List<string>(); var partialIds = new List<string>();
        foreach (var (id, order) in orders)
        {
            if (!DateOnly.TryParseExact(order.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
            {
                unknownDue++;
                continue;
            }
            if (due != day) continue;
            if (order.Cancellation?.VerifiedAt is not null)
            {
                cancelledCount++;
                cancelledIds.Add(id);
                continue;
            }
            if (order.AllocationPlanId is null || order.StoredAmountIrr <= 0) continue;
            var amount = (BigInteger)order.StoredAmountIrr;
            var net = netByOrder.GetValueOrDefault(id);
            dueCount++;
            dueAmount += amount;
            dueIds.Add(id);
            if (net >= amount)
            {
                settledCount++;
                settledAmount += amount;
                settledIds.Add(id);
            }
            else
            {
                var remaining = amount - net;
                outstandingCount++;
                outstandingAmount += remaining;
                outstandingIds.Add(id);
                if (net > 0)
                {
                    partialCount++;
                    partialAmount += net;
                    partialIds.Add(id);
                }
            }
        }
        var timingIds = new List<string>();
        var unknownTiming = 0;
        var timingCases = state.TimingCases.ToDictionary(row => row.Id, StringComparer.Ordinal);
        foreach (var row in rows["timing"].Where(row => row.Status is "pending" or "claimed" or "awaitingEvidence" or "decided"))
        {
            if (timingCases[row.Id].Timing.Due != day) continue;
            timingIds.Add(row.Id);
            if (timingCases[row.Id].Timing.Reason == "UnknownTime" &&
                (row.InstructionId is null || orders[row.InstructionId].Cancellation?.VerifiedAt is null)) unknownTiming++;
        }
        var payments = rows["payment"].ToDictionary(row => row.Id, StringComparer.Ordinal);
        var deliveryIds = rows["summary"]
            .Where(row => row.Status is "failed" or "unknown")
            .Where(row => (row.At ?? payments[row.PaymentId!].At) is { } at && TehranClock.Day(at) == day)
            .Select(row => row.PaymentId!).Distinct().ToList();
        static string? Amount(BigInteger value) => value.ToString(CultureInfo.InvariantCulture);
        var metrics = new[]
        {
            new ReportMetric("due", dueCount, Amount(dueAmount), [.. dueIds]),
            new ReportMetric("settled", settledCount, Amount(settledAmount), [.. settledIds]),
            new ReportMetric("outstanding", outstandingCount, Amount(outstandingAmount), [.. outstandingIds]),
            new ReportMetric("partial", partialCount, Amount(partialAmount), [.. partialIds]),
            new ReportMetric("paid", paidCount, Amount(paidAmount), []),
            new ReportMetric("non_payment", nonPaymentCount, Amount(nonPaymentAmount), [.. nonPaymentIds]),
            new ReportMetric("timing_open", timingIds.Count, null, [.. timingIds]),
            new ReportMetric("incomplete_pair", incompleteIds.Count, null, [.. incompleteIds.Distinct()]),
            new ReportMetric("delivery_failure", deliveryIds.Count, null, [.. deliveryIds]),
            new ReportMetric("cancelled", cancelledCount, null, [.. cancelledIds]),
            new ReportMetric("unknown_due", unknownDue, null, []),
            new ReportMetric("unknown_timing", unknownTiming, null, [])
        };
        var scope = actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId) ? "all" : "scoped";
        return new(day, scope, codes, metrics);
    }
}
