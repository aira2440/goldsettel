using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

internal sealed record DossierFilter(string? Channel = null, string? Section = null, string? Status = null,
    DateOnly? From = null, DateOnly? To = null, string? RecordId = null, int Page = 1, int PageSize = 25);

internal sealed record DossierRow(string Section, string Kind, string Id, string Status, DateTimeOffset? At = null,
    string? InstructionId = null, string? PaymentId = null, string? ParentId = null, string? Channel = null,
    string? Tracking = null, string? TrackingLabel = null, string? Bank = null, string? BankTime = null,
    string? AmountIrr = null, string AmountState = "unrecorded", string? RefA = null, string? RefB = null,
    string? CollectionStatus = null, string? EvidenceId = null, string? DeliveryId = null, bool? FollowUp = null,
    string? BankStatus = null, string? EvidenceRevision = null, string? EvidenceSlipId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvidenceUrl = null);

internal sealed record DossierPage(string CustomerCode, int Total, int Page, int PageSize, DossierRow[] Items, bool ExportsEnabled = false);
internal sealed record DossierEvidence(Guid CustomerId, string Actor, int SourceId, int Revision, int Binding,
    string File, string? Digest, DateTimeOffset Expires);

internal sealed class DossierLinks
{
    // References are short-lived and deliberately invalid after a process restart.
    private readonly IDataProtector protector = new EphemeralDataProtectionProvider().CreateProtector("GoldSettle.Dossier.Evidence.v1");
    internal string Issue(DossierEvidence value) => protector.Protect(JsonSerializer.Serialize(value));
    internal DossierEvidence Open(string value)
    {
        if (value.Length > 4096) throw new ScopeDenied();
        try { return JsonSerializer.Deserialize<DossierEvidence>(protector.Unprotect(value)) ?? throw new ScopeDenied(); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException) { throw new ScopeDenied(); }
    }
}

sealed partial class Pilot
{
    private bool DossierSource(StaffAccount actor, Incoming row) =>
        !row.Quarantined && CanRead(actor, row);

    private bool DossierOrder(StaffAccount actor, Order order) =>
        CanRead(actor, order) && DossierBindingsCurrent(order);

    private bool DossierBindingsCurrent(Order order) =>
        !order.Quarantined &&
        (order.PayerChat is not long payer || Bound(payer, order.Payer, order.PayerBinding)) &&
        (order.ReceiverChat is not long receiver || Bound(receiver, order.Receiver, order.ReceiverBinding));

    private bool DossierOrderSide(StaffAccount actor, Order order, string code, string? channel) =>
        DossierOrder(actor, order) &&
        (order.Payer == code && (channel is null || order.PayerChat is long payer && StoreUnits.Id(payer) == channel) ||
         order.Receiver == code && (channel is null || order.ReceiverChat is long receiver && StoreUnits.Id(receiver) == channel));

    private HashSet<string> DossierSearchCodes(StaffAccount actor, string? group, string? tracking)
    {
        var groups = state.Groups.Where(item => ActiveBinding(item.ChatId)?.Customer == item.Customer &&
            HasRole(actor, item.ChatId) && (string.IsNullOrEmpty(group) || StoreUnits.Id(item.ChatId) == group ||
                CustomerIdentifiers.Normalize(item.Title).Contains(group, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (string.IsNullOrEmpty(tracking))
            return groups.Select(item => item.Customer).ToHashSet(StringComparer.Ordinal);

        var orderIds = state.PaymentClaims.Where(item => item.Identity.Identifier == tracking).Select(item => item.OrderId).ToHashSet();
        var groupKeys = groups.Select(item => (item.Customer, (long?)item.ChatId)).ToHashSet();
        var parties = new HashSet<string>(StringComparer.Ordinal);
        foreach (var order in state.Orders.Where(item => orderIds.Contains(item.Id) && DossierOrder(actor, item)))
        {
            if (string.IsNullOrEmpty(group) || groupKeys.Contains((order.Payer, order.PayerChat))) parties.Add(order.Payer);
            if (string.IsNullOrEmpty(group) || groupKeys.Contains((order.Receiver, order.ReceiverChat))) parties.Add(order.Receiver);
        }
        return parties;
    }

    private void DossierAudit(StaffAccount actor, string kind, Guid? id, string outcome, int? source = null)
    {
        // Read-path audit must never mutate the store while the recovery hold is active.
        if (RecoveryHeld) return;
        var text = $"actor={StoreUnits.Id(actor.TelegramId)};customer={id};{outcome}";
        var entry = new Activity(clock.GetUtcNow(), kind, null, null, text, source);
        if (relational is not null)
        {
            // Single-row insert; in-memory state and the rollback snapshot stay aligned with the database.
            relational.AppendAudit(entry, state.Activity.Count + 1);
            state.Activity.Add(entry);
            if (committed is not null) committed.Activity.Add(entry);
            return;
        }
        var before = state.Activity.Count;
        state.Activity.Add(entry);
        try { Save(); }
        catch
        {
            if (state.Activity.Count == before + 1) state.Activity.RemoveAt(before);
            throw;
        }
    }

    private DossierRow[] DossierRows(StaffAccount actor, Guid id, string code, DossierFilter filter, bool dashboard = false)
    {
        var channel = string.IsNullOrEmpty(filter.Channel) ? null : CustomerIdentifiers.Normalize(filter.Channel);
        if (filter.Channel?.Length > 30 || filter.RecordId?.Length > 250 || filter.Status?.Length > 100 ||
            filter.From > filter.To || filter.Page < 1 || filter.PageSize is < 1 or > 100 ||
            filter.Section is not (null or "" or "trades" or "receipts" or "discrepancies" or "delivery"))
            throw new PilotException("فیلتر یا صفحهٔ پرونده نامعتبر است.");
        if (channel is not null && (!long.TryParse(channel, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var chat) ||
            StoreUnits.Id(chat) != channel || ActiveBinding(chat)?.Customer != code || !HasRole(actor, chat)))
        {
            DossierAudit(actor, "dossier_scope_denied", id, "channel");
            throw new ScopeDenied();
        }

        var rows = new List<DossierRow>();
        var sources = state.Messages.Where(row => row.Customer == code && row.Kind is ("photo" or "document") &&
            (channel is null || StoreUnits.Id(row.ChatId) == channel) && (dashboard ? DashboardSource(actor, row) : DossierSource(actor, row))).ToDictionary(row => row.Id);
        foreach (var source in sources.Values)
            rows.Add(new("receipts", "receipt", StoreUnits.Id(source.Id), source.MediaState ?? "unrecorded",
                source.ReceivedAt ?? source.SentAt, Channel: StoreUnits.Id(source.ChatId), EvidenceRevision: StoreUnits.Id(source.Revision)));
        var orders = state.Orders.Where(order => dashboard ? DashboardOrder(actor, order, code) : DossierOrderSide(actor, order, code, channel)).ToDictionary(order => order.Id);
        var planTimes = state.Allocations.ToDictionary(item => item.PlanId, item => item.At);
        string? OrderChannel(Order order) => (order.Payer == code ? order.PayerChat : order.ReceiverChat) is long chatId ? StoreUnits.Id(chatId) : null;
        foreach (var order in orders.Values)
            rows.Add(new("trades", "instruction", StoreUnits.Id(order.Id), order.InstructionStatus,
                order.AllocationPlanId is Guid plan && planTimes.TryGetValue(plan, out var at) ? at : null,
                InstructionId: StoreUnits.Id(order.Id), Channel: OrderChannel(order),
                AmountIrr: IrrText(order.StoredAmountIrr), AmountState: "recorded"));
        var postings = state.Postings.ToLookup(p => p.PaymentId);
        var reports = state.NonPaymentReports.ToLookup(r => r.PaymentId);
        foreach (var claim in state.PaymentClaims.Where(claim => orders.ContainsKey(claim.OrderId)))
        {
            var order = orders[claim.OrderId];
            var payment = claim.Id.ToString();
            var instruction = StoreUnits.Id(order.Id);
            var orderChannel = OrderChannel(order);
            var operations = postings[claim.Id].ToArray();
            var original = operations.SingleOrDefault(p => p.Key == claim.OperationKey);
            var reported = reports[claim.Id].Any();
            var collection = reported
                ? operations.Any(p => p.OriginalKey == original?.Key && p.OriginalKey is not null && p.State == "verified")
                    ? "corrected" : "reported_unpaid"
                : CollectionUnknown;
            var hasSource = sources.TryGetValue(claim.Evidence.MessageId, out var source);
            var evidence = hasSource && source!.Revision == claim.Evidence.Revision && source.Digest == claim.Evidence.Digest
                ? StoreUnits.Id(claim.Evidence.MessageId) : null;
            var delivery = order.Receiver == code && original?.Delivery is { } job && job.Recipient == order.ReceiverChat &&
                job.Binding == order.ReceiverBinding ? job : null;
            var deliveryId = delivery is null ? null : payment + ":delivery";
            rows.Add(new("trades", "payment", payment, claim.Invalidation is null ? original?.State ?? claim.FinancialState : "invalidated", claim.At,
                instruction, payment, Channel: orderChannel, Tracking: claim.Identity.Identifier, TrackingLabel: claim.IdentifierLabel,
                Bank: claim.Identity.Bank, BankTime: claim.Identity.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T" +
                    claim.Identity.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                AmountIrr: IrrText(claim.Identity.AmountIrr), AmountState: "recorded", CollectionStatus: collection,
                EvidenceId: evidence, DeliveryId: deliveryId, BankStatus: claim.BankStatus,
                EvidenceRevision: hasSource ? StoreUnits.Id(claim.Evidence.Revision) : null,
                EvidenceSlipId: hasSource ? claim.Evidence.SlipId : null));
            if (claim.Split?.Approval is { } approval && claim.Split.Proposals.LastOrDefault() is { } proposal)
            {
                rows.Add(new("trades", "ordinary", approval.OrdinaryId.ToString(), claim.Split.NonPayment is null ? "approved" : "reported_unpaid",
                    approval.Audit.At, instruction, payment, payment, orderChannel, AmountIrr: IrrText(proposal.Ordinary), AmountState: "recorded"));
                rows.Add(new("trades", "surplus", approval.Surplus.Id.ToString(), claim.Split.NonPayment is null ? "approved" : "reported_unpaid",
                    approval.Audit.At, instruction, payment, payment, orderChannel, AmountIrr: IrrText(approval.Surplus.AmountIrr), AmountState: "recorded"));
            }
            foreach (var posting in operations)
                rows.Add(new(posting.OriginalKey is null ? "trades" : "discrepancies",
                    posting.OriginalKey is null ? "posting" : "correction", posting.Key, posting.State, null,
                    instruction, payment, posting.OriginalKey ?? payment, orderChannel,
                    AmountIrr: IrrText(posting.AmountIrr), AmountState: "recorded",
                    RefA: posting.RefA, RefB: posting.RefB));
            foreach (var report in reports[claim.Id])
                rows.Add(new("discrepancies", "non_payment", report.Audit.Key.ToString(), collection, report.Audit.At,
                    instruction, payment, payment, orderChannel));
            if (claim.Invalidation is { } invalid)
                rows.Add(new("discrepancies", "invalidation", payment + ":invalidation", "invalidated", invalid.At,
                    instruction, payment, payment, orderChannel));
            if (delivery is not null)
                rows.Add(new("delivery", "summary", deliveryId!, delivery.State, delivery.Attempts.LastOrDefault()?.At,
                    instruction, payment, payment, orderChannel, FollowUp: delivery.FollowUp));
        }
        foreach (var item in state.TimingCases.Where(item => sources.ContainsKey(item.MessageId) ||
            item.OrderId is int orderId && orders.ContainsKey(orderId)))
        {
            var linkedOrder = item.OrderId is int orderId ? orders.GetValueOrDefault(orderId) : null;
            var evidenceSource = sources.GetValueOrDefault(item.MessageId);
            rows.Add(new("discrepancies", "timing", item.Id, item.Status, item.RecordedAt,
                InstructionId: linkedOrder is null ? null : StoreUnits.Id(linkedOrder.Id),
                Channel: evidenceSource is null ? linkedOrder is null ? null : OrderChannel(linkedOrder) : StoreUnits.Id(evidenceSource.ChatId),
                AmountIrr: item.HeldIrr is long known ? IrrText(known) : null,
                AmountState: item.HeldIrr.HasValue ? "recorded" : "unknown",
                EvidenceId: evidenceSource?.Revision == item.Revision ? StoreUnits.Id(item.MessageId) : null));
        }
        foreach (var entry in state.Entries.Where(entry => !entry.Quarantined && orders.ContainsKey(entry.OrderId) &&
            (entry.Debtor == code || entry.Creditor == code)))
            rows.Add(new("trades", "historical_posting", $"legacy:{entry.OrderId}:{entry.MessageId}:{entry.DebtDoc}", "historical",
                InstructionId: StoreUnits.Id(entry.OrderId), Channel: OrderChannel(orders[entry.OrderId]),
                AmountIrr: IrrText(StoreUnits.ToIrr(entry.Amount)), AmountState: "recorded",
                RefA: entry.DebtDoc, RefB: entry.CreditDoc));

        return rows.Where(row => (string.IsNullOrEmpty(filter.Section) || row.Section == filter.Section) &&
            (string.IsNullOrEmpty(filter.Status) || row.Status == filter.Status) &&
            (string.IsNullOrEmpty(filter.RecordId) || row.Id == filter.RecordId) &&
            (filter.From is null && filter.To is null || row.At is { } at &&
                (filter.From is null || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TehranClock.Zone).DateTime) >= filter.From) &&
                (filter.To is null || DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TehranClock.Zone).DateTime) <= filter.To)))
            .OrderByDescending(row => row.At).ThenBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal).ToArray();
    }

    internal DossierPage ReadDossier(StaffAccount actor, Guid id, DossierFilter filter, DossierLinks links)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var code = Customer(id).KimiaCode;
            var result = DossierRows(actor, id, code, filter);
            var skip = (long)(filter.Page - 1) * filter.PageSize;
            var page = skip >= result.Length ? [] : result.Skip((int)skip).Take(filter.PageSize).Select(row =>
            {
                if (row.Kind != "receipt") return row;
                var source = state.Messages.Single(item => StoreUnits.Id(item.Id) == row.Id);
                if (source.File is null) return row;
                var token = links.Issue(new(id, StoreUnits.Id(actor.TelegramId), source.Id, source.Revision,
                    source.Binding, source.File, source.Digest, clock.GetUtcNow().AddMinutes(5)));
                return row with { EvidenceUrl = $"/api/customers/{id}/dossier/evidence?ticket={token}" };
            }).ToArray();
            DossierAudit(actor, "dossier_view", id, $"section={filter.Section};count={page.Length}");
            return new(code, result.Length, filter.Page, filter.PageSize, page);
        }
    }

    internal DossierFile ExportDossier(StaffAccount actor, Guid id, DossierFilter filter, string format, bool enabled)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            if (!enabled)
            {
                DossierAudit(actor, "dossier_export_denied", id, "disabled");
                throw new ScopeDenied();
            }
            var code = Customer(id).KimiaCode;
            var rows = DossierRows(actor, id, code, filter);
            if (rows.Length > 10000) throw new PilotException("برای خروجی بیش از ۱۰٬۰۰۰ ردیف، بازه یا بخش را محدود کنید.");
            var file = DossierExport.Write(code, rows, format);
            DossierAudit(actor, "dossier_export", id, $"format={format};section={filter.Section};count={rows.Length}");
            return file;
        }
    }

    internal IResult OriginalFile(Incoming source)
    {
        if (!MediaAccessible(source)) return Results.NotFound();
        byte[]? bytes;
        try { bytes = Originals.Read(source); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new PilotException("اصل فایل قابل بازیابی نیست. مخزن و کلید را بررسی کنید."); }
        if (bytes is null) return Results.NotFound();
        var extension = Path.GetExtension(source.StorageDigest is null ? source.File : Path.GetFileNameWithoutExtension(source.File));
        return Results.File(bytes, "application/octet-stream", "receipt-" + source.Id + extension);
    }

    internal IResult ReadDossierEvidence(StaffAccount actor, Guid id, DossierEvidence ticket, bool download)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var customer = Customer(id);
            var source = state.Messages.SingleOrDefault(x => x.Id == ticket.SourceId);
            if (source is null || ticket.Actor != StoreUnits.Id(actor.TelegramId) || ticket.CustomerId != id ||
                ticket.Expires <= clock.GetUtcNow() || source.Customer != customer.KimiaCode ||
                !MediaAccessible(source) || source.File != ticket.File || source.Digest != ticket.Digest || source.Binding != ticket.Binding ||
                source.Revision != ticket.Revision || source.Kind is not ("photo" or "document") || !DossierSource(actor, source))
            {
                DossierAudit(actor, "dossier_evidence_denied", id, "expired_or_invalid");
                throw new ScopeDenied();
            }
            if (!download) return Results.NoContent();
            var file = OriginalFile(source);
            DossierAudit(actor, "dossier_evidence", id, "accessed", source.Id);
            return file;
        }
    }
}
