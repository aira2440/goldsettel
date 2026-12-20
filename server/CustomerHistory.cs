using System.Globalization;
using System.Numerics;

internal sealed record CustomerHistoryFilter(string? Kind = null, string? Status = null, DateOnly? From = null,
    DateOnly? To = null, int Page = 1, int PageSize = 25, string? RecordId = null);
internal sealed record CustomerHistoryRow(string Kind, string Id, string Label, string? Status, DateTimeOffset? At, object Detail);

sealed partial class Pilot
{
    internal async Task<object> CustomerBalances(StaffAccount actor, Guid id, DateOnly due, CancellationToken ct)
        => await CustomerBalancesFor(id, due, ct, () => CustomerOwner(actor), actor);

    private async Task<object> CustomerBalancesFor(Guid id, DateOnly due, CancellationToken ct, Action authorize, StaffAccount? staffActor = null)
    {
        string code;
        lock (gate) { authorize(); code = Customer(id).KimiaCode; }
        if (due == default) throw new PilotException("تاریخ سررسید لازم است.");
        var (snapshot, status) = await ReadBalance(code, new(due, KimiaAsset.Cash), ct);
        lock (gate)
        {
            authorize();
            var profile = Customer(id);
            if (staffActor is not null) DossierAudit(staffActor, "dossier_accounts", id, "accessed");
            if (snapshot is not null && (snapshot.Customer != code || snapshot.Due != new KimiaDue(due, KimiaAsset.Cash)))
            {
                snapshot = null;
                status = "unavailable";
            }
            if (snapshot is not null) status = SnapshotFresh(snapshot, clock.GetUtcNow()) ? "fresh" : "stale";
            var shares = state.Allocations.Where(a => a.Due == due).SelectMany(a => a.Shares).Where(s => s.Payer == code).ToArray();
            string Sum(IEnumerable<long> amounts) => amounts.Aggregate(BigInteger.Zero, (a, v) => a + v).ToString(CultureInfo.InvariantCulture);
            var orders = state.Orders.Where(o => (o.Payer == code || o.Receiver == code) && o.Day == due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray();
            var orderIds = orders.Select(o => o.Id).ToHashSet();
            var holds = state.Allocations.Where(a => a.Due == due).SelectMany(a => a.Shares)
                .Where(s => orderIds.Contains(s.OrderId)).ToDictionary(s => s.OrderId);
            var pending = state.PaymentClaims.Where(c => orderIds.Contains(c.OrderId)).ToArray();
            var postings = state.Postings.Where(p => orderIds.Contains(p.OrderId) && p.State == "verified" && p.OriginalKey is null).ToArray();
            var corrections = state.Postings.Where(p => orderIds.Contains(p.OrderId) && p.State == "verified" && p.OriginalKey is not null).ToArray();
            var relatedMessages = state.Messages.Where(m => m.Customer == code).Select(m => m.Id).ToHashSet();
            var cases = state.TimingCases.Where(c => c.Timing.Due == due &&
                (c.Payer == code || c.Receiver == code || relatedMessages.Contains(c.MessageId))).Select(c => c.Id).ToHashSet();
            var extra = state.ExtraLedger.Where(e => cases.Contains(e.CaseId)).ToArray();
            return new
            {
                customerId = id, customer = code, due, unit = "IRR", status,
                source = balances is PolicyFakeBalances ? "اطلاعات آزمایشی کیمیا" : "آداپتور مجاز کیمیا",
                snapshot?.Version, snapshot?.AsOf,
                cashIrr = snapshot?.CashIrr?.ToString(CultureInfo.InvariantCulture),
                reservedIrr = Sum(shares.Select(OpenHold)),
                availableIrr = status == "fresh" && snapshot is not null && profile.Status == "ACTIVE"
                    ? PayerCapacity(snapshot)?.ToString(CultureInfo.InvariantCulture) : null,
                receivableIrr = (string?)null, payableIrr = (string?)null, pendingIrr = pending.All(c => holds.ContainsKey(c.OrderId))
                    ? Sum(pending.Select(c => PendingOrdinary(c, holds[c.OrderId]))) : null,
                verifiedIrr = Sum(postings.Select(p => p.AmountIrr)),
                correctedIrr = Sum(corrections.Select(p => p.AmountIrr)),
                extraIrr = extra.Length != 0 && extra.All(x => x.AmountIrr.HasValue) ? Sum(extra.Select(x => x.AmountIrr!.Value)) : null,
                localAmountsSource = "سوابق داخلی؛ مانده قطعی کیمیا نیست",
                customerStatus = profile.Status
            };
        }
    }

    private static object? HistoryProfile(CustomerProfile? value) => value is null ? null : new
    {
        value.Id, value.KimiaCode, value.Type, value.FirstName, value.LastName, value.OrganizationName,
        value.DisplayName, value.Mobile, telegramUserId = value.TelegramUserId?.ToString(), value.TelegramUsername,
        value.Status, value.Version, value.KimiaVerification, value.RequiresCompletion
    };
    private static object? HistoryRepresentative(CustomerRepresentative? value) => value is null ? null : new
    {
        value.Id, value.FullName, value.Mobile, telegramUserId = StoreUnits.Id(value.TelegramUserId),
        groups = value.Memberships.Select(m => new { chatId = StoreUnits.Id(m.ChatId), m.BindingVersion }),
        value.Status, value.Version, value.GrantedAt, grantedBy = value.GrantedBy?.ToString(), value.RevokedAt, revokedBy = value.RevokedBy?.ToString()
    };

    internal object CustomerHistory(StaffAccount actor, Guid id, CustomerHistoryFilter filter, bool audit = false)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            var code = profile.KimiaCode;
            if (filter.Page < 1 || filter.PageSize is < 1 or > 100 || filter.From > filter.To ||
                filter.Kind?.Length > 50 || filter.Status?.Length > 100 || filter.RecordId?.Length > 250)
                throw new PilotException("فیلتر یا صفحه تاریخچه نامعتبر است.");
            var rows = new List<CustomerHistoryRow>();
            void Add(string kind, object id, string label, string? status, DateTimeOffset? at, object detail) =>
                rows.Add(new(kind, Convert.ToString(id, CultureInfo.InvariantCulture)!, label, status, at, detail));
            foreach (var e in state.CustomerChanges.Where(x => x.CustomerId == id))
                Add("audit", e.After.Version, "تغییر پرونده مشتری", e.Action, e.At, new
                { e.Reason, actor = e.Actor?.ToString(), previousStatus = e.Before?.Status, newStatus = e.After.Status, version = e.After.Version,
                    previousName = e.Before?.DisplayName, newName = e.After.DisplayName, previousMobile = e.Before?.Mobile, newMobile = e.After.Mobile, before = HistoryProfile(e.Before), after = HistoryProfile(e.After) });
            foreach (var b in state.Bindings.Where(x => x.Customer == code))
            {
                Add("group", StoreUnits.Id(b.ChatId) + ":" + b.Version + ":linked", "اتصال گروه", "linked", b.ValidFrom, new { chatId = StoreUnits.Id(b.ChatId), b.Version, actor = StoreUnits.Id(b.Actor) });
                if (b.RevokedAt is { } revoked)
                    Add("group", StoreUnits.Id(b.ChatId) + ":" + b.Version + ":revoked", "لغو اتصال گروه", "revoked", revoked, new { chatId = StoreUnits.Id(b.ChatId), b.Version, audit = state.Activity.LastOrDefault(a => a.Kind == "group_revoke" && a.Chat == b.ChatId && a.Outcome.EndsWith($";version={b.Version}", StringComparison.Ordinal))?.Outcome });
            }
            foreach (var r in state.RepresentativeChanges.Where(x => x.CustomerId == id))
                Add("representative", r.RepresentativeId + ":" + r.After.Version, "دسترسی نماینده", r.Action, r.At, new { name = r.After.FullName,
                    telegramUserId = StoreUnits.Id(r.After.TelegramUserId), actor = r.Actor?.ToString(), previousStatus = r.Before?.Status,
                    newStatus = r.After.Status, groups = r.After.Memberships.Select(m => StoreUnits.Id(m.ChatId)).ToArray(), r.After.Version, before = HistoryRepresentative(r.Before), after = HistoryRepresentative(r.After) });
            foreach (var entry in state.Activity.Where(a => a.Kind == "sensitive_approval" &&
                a.Outcome.Contains($";customer={id};", StringComparison.Ordinal)))
                Add("approval", entry.Outcome.Split(';')[1][3..] + ":" + entry.Outcome.Split(';')[^1], "تأیید مستقل", entry.Outcome.Split(';')[^1][8..], entry.At,
                    new { audit = entry.Outcome });
            var messages = state.Messages.Where(m => m.Customer == code).ToArray();
            var messageIds = messages.Select(m => m.Id).ToHashSet();
            var orders = state.Orders.Where(o => o.Payer == code || o.Receiver == code).ToArray();
            var orderIds = orders.Select(o => o.Id).ToHashSet();
            foreach (var m in messages)
            {
                Add("message", m.Id, m.Kind is "photo" or "document" ? "دریافت مدرک" : "دریافت پیام", m.Status, m.ReceivedAt ?? m.SentAt,
                    new { messageId = m.Id, chatId = StoreUnits.Id(m.ChatId), m.Revision, m.Kind, m.Quarantined, m.Mode });
                foreach (var r in m.Reviews ?? [])
                foreach (var h in r.History)
                    Add("review", m.Id + ":" + r.SlipId + ":" + h.Version, "تصمیم بررسی", h.Action, h.At,
                        new { messageId = m.Id, r.SlipId, h.Version, h.Actor, h.Action });
            }
            var requests = state.ReceiveRequests.Where(r => r.IntroducingCustomer == code).ToArray();
            var requestIds = requests.Select(r => r.Id).ToHashSet();
            foreach (var r in requests)
            foreach (var revision in r.Revisions)
                Add("receive", r.Id + ":" + revision.Version, "درخواست دریافت", r.Status, revision.At,
                    new { requestId = r.Id, r.MessageId, revision.Version, amountIrr = IrrText(revision.TotalIrr), revision.Due, revision.Actor });
            foreach (var a in state.Allocations)
            foreach (var s in a.Shares.Where(s => s.Payer == code || requestIds.Contains(a.RequestId)))
                Add("allocation", a.PlanId + ":" + s.OrderId, "رزرو تخصیص", s.RemainingIrr == 0 ? "closed" : "held", a.At,
                    new { a.RequestId, s.OrderId, a.Due, amountIrr = IrrText(s.AmountIrr), remainingIrr = IrrText(s.RemainingIrr), s.Payer });
            var planTimes = state.Allocations.ToDictionary(a => a.PlanId, a => a.At);
            foreach (var order in orders)
                Add("instruction", order.Id, "دستور پرداخت", order.InstructionStatus,
                    order.AllocationPlanId is Guid plan && planTimes.TryGetValue(plan, out var at) ? at : null,
                    new { orderId = order.Id, order.Payer, order.Receiver, order.Day, amountIrr = IrrText(order.StoredAmountIrr), paidIrr = IrrText(order.StoredPaidIrr),
                        statusHold = !CustomerActive(order.Payer) || !CustomerActive(order.Receiver) });
            var claims = state.PaymentClaims.Where(c => orderIds.Contains(c.OrderId) || messageIds.Contains(c.Evidence.MessageId)).ToArray();
            var claimIds = claims.Select(c => c.Id).ToHashSet();
            foreach (var c in claims)
                Add("payment", c.Id, "تطبیق پرداخت", c.Invalidation is null ? c.FinancialState : "invalidated", c.At,
                    new { c.OrderId, c.Evidence.MessageId, amountIrr = IrrText(c.Identity.AmountIrr), c.BankStatus, c.Identity.Bank,
                        c.Identity.Identifier, c.Identity.Day, c.Identity.Time, split = c.Split is not null, invalidationReason = c.Invalidation?.Reason });
            foreach (var c in claims)
            {
                if (c.Invalidation is { } invalid)
                    Add("payment", "invalidated:" + c.Id, "ابطال تطبیق", "invalidated", invalid.At,
                        new { invalid.Actor, invalid.Reason, invalid.CapacityReleased, invalid.ReviewVersion });
                if (c.Split is not { } split) continue;
                foreach (var proposal in split.Proposals)
                    Add("payment", proposal.Key, "پیشنهاد تفکیک", "proposed", proposal.At,
                        new { paymentId = c.Id, ordinaryIrr = IrrText(proposal.Ordinary), extraIrr = IrrText(proposal.Extra), proposal.Actor });
                if (split.Approval is { } approval)
                    Add("payment", approval.OrdinaryId, "تأیید تفکیک", "approved", approval.Audit.At,
                        new { paymentId = c.Id, approval.Audit.Actor, extraIrr = IrrText(approval.Surplus.AmountIrr) });
            }
            foreach (var c in state.TimingCases.Where(c => messageIds.Contains(c.MessageId) || c.Payer == code || c.Receiver == code))
                Add("timing", c.Id, "پرونده زمانی", c.Status, c.RecordedAt, new { c.MessageId, c.OrderId, c.Timing.Reason, c.Timing.Due, c.Timing.BankDay, c.Timing.BankTime });
            foreach (var e in state.Entries.Where(e => e.Debtor == code || e.Creditor == code))
                Add("document", e.MessageId + ":" + e.OrderId + ":" + e.DebtDoc, "سند تاریخی", "historical", null,
                    new { e.OrderId, e.MessageId, e.DebtDoc, e.CreditDoc, amountIrr = IrrText(StoreUnits.ToIrr(e.Amount)), e.Reference, e.Quarantined });
            foreach (var p in state.Postings.Where(p => p.Payer == code || p.Receiver == code))
                Add(p.OriginalKey is null ? "document" : "correction", p.Key, p.OriginalKey is null ? "ثبت سند" : "اصلاح مالی", p.State,
                    null, new { p.PaymentId, p.OrderId, p.OriginalKey, amountIrr = IrrText(p.AmountIrr), p.RefA, p.RefB, p.Reason });
            foreach (var n in state.NonPaymentReports.Where(n => claimIds.Contains(n.PaymentId)))
                Add("correction", n.PaymentId, "گزارش عدم واریز", "reported", n.Audit.At, new { n.Audit.Actor, n.Audit.Reason });
            // Read-only owner review view: never release reservations or mutate accounting.
            // A status hold is derived from the current authoritative customer/order state.
            if (profile.Status != "ACTIVE")
                foreach (var request in requests.Where(r => r.Status != "cancelled" && (r.Status != "approved" ||
                    state.Orders.Where(o => o.ReceiveRequestId == r.Id && !o.Quarantined).Select(o => o.StoredPaidIrr)
                        .Aggregate(BigInteger.Zero, (sum, paid) => sum + paid) < r.Revisions[^1].TotalIrr)))
                    Add("hold", "receive:" + request.Id, "درخواست نیازمند بررسی وضعیت مشتری", "review_required", profile.UpdatedAt,
                        new { requestId = request.Id, request.Status, reason = "customer_status", customerStatus = profile.Status });
            foreach (var order in orders.Where(o => o.StoredPaidIrr < o.StoredAmountIrr && o.InstructionStatus != "cancelled" &&
                         (!CustomerActive(o.Payer) || !CustomerActive(o.Receiver))))
                Add("hold", "order:" + order.Id, "دستور یا رزرو نیازمند بررسی وضعیت مشتری", "review_required", null,
                    new { orderId = order.Id, order.Payer, order.Receiver, order.InstructionStatus,
                        remainingIrr = IrrText(order.StoredAmountIrr - order.StoredPaidIrr), reason = "customer_status" });
            var blockedOrders = orders.Where(o => !CustomerActive(o.Payer) || !CustomerActive(o.Receiver))
                .Select(o => o.Id).ToHashSet();
            var verified = state.Postings.Where(p => p.OriginalKey == null && p.State == "verified")
                .Select(p => p.PaymentId).ToHashSet();
            foreach (var claim in claims.Where(c => c.Invalidation is null && blockedOrders.Contains(c.OrderId) &&
                         !verified.Contains(c.Id)))
                Add("hold", "payment:" + claim.Id, "ثبت مالی نیازمند بررسی وضعیت مشتری", "review_required", claim.At,
                    new { claim.OrderId, paymentId = claim.Id, amountIrr = IrrText(claim.Identity.AmountIrr), reason = "customer_status" });
            var filtered = rows.Where(r => (string.IsNullOrEmpty(filter.RecordId) || r.Id == filter.RecordId) &&
                (string.IsNullOrEmpty(filter.Kind) || r.Kind == filter.Kind) &&
                (string.IsNullOrEmpty(filter.Status) || r.Status == filter.Status) &&
                (filter.From is null && filter.To is null || r.At is { } at &&
                    (filter.From is null || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TehranClock.Zone).DateTime) >= filter.From) &&
                    (filter.To is null || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TehranClock.Zone).DateTime) <= filter.To)))
                .OrderByDescending(r => r.At).ThenBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
            var skip = (long)(filter.Page - 1) * filter.PageSize;
            if (audit) DossierAudit(actor, "dossier_history", id, $"count={filtered.Length}");
            return new { total = filtered.Length, filter.Page, filter.PageSize,
                items = skip >= filtered.Length ? [] : filtered.Skip((int)skip).Take(filter.PageSize).ToArray() };
        }
    }
}
