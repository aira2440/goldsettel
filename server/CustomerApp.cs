using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed record AppAccount(Guid CustomerId, string KimiaCode, long ChannelId, int Version, string TokenSha256,
    bool SummaryConsent = false, long[]? ReviewOperators = null)
{
    // App channels occupy a separate internal namespace. They are never Telegram destinations.
    internal static bool IsChannel(long id) => id >= long.MaxValue / 2;
}

sealed record AppAccess;
sealed class AppNotFound : Exception;
sealed record AppRequest(Guid Key, string? Kind, string? Identifier, string? ActualOwner, string? Bank,
    string? Amount, string? Unit, string? Due, bool Split = false, string? Minimum = null, string? Maximum = null,
    int? Count = null, string? Method = null);
sealed record AppUpload(Guid Key, string? Mime, string? ContentBase64);
sealed record AppAttachment(int Id, string Status);
sealed record AppAction(Guid Key, string? Kind, string? Note = null);
sealed record AppSource(Guid Key, string Fingerprint);
sealed record AppInstruction(int Id, string InstructionId, string Role, string Due, string Status, string AmountIrr,
    string PaidIrr, string RemainingIrr, bool CanCopy, bool CanUpload);

sealed class CustomerAppIdentity(PilotSettings settings)
{
    internal AppAccount? Authenticate(string? header)
    {
        if (!settings.AppSimulationEnabled || header is null ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length != 71)
            return null;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(header[7..]));
        return settings.AppAccounts.SingleOrDefault(a =>
            CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(a.TokenSha256)));
    }
}

sealed partial class Pilot
{
    private readonly AppAccount[] appAccounts;
    private readonly bool appSimulationEnabled;

    private bool AppAccountCurrent(AppAccount account) =>
        state.CustomerProfiles.Any(c => c.Id == account.CustomerId && c.KimiaCode == account.KimiaCode && c.Status == "ACTIVE");

    private BindingVersion AppBinding(AppAccount account) => new(account.ChannelId, account.KimiaCode,
        account.Version, 0, null);

    private AppAccount? AppChannel(long channel) =>
        appAccounts.SingleOrDefault(a => a.ChannelId == channel && AppAccountCurrent(a));

    private void RequireApp(AppAccount account)
    {
        if (!appSimulationEnabled || !appAccounts.Contains(account) || !AppAccountCurrent(account))
            throw new ScopeDenied();
    }

    private bool OrderChannelCurrent(Order order) =>
        order.PayerChat is long payer && Bound(payer, order.Payer, order.PayerBinding) &&
        order.ReceiverChat is long receiver && Bound(receiver, order.Receiver, order.ReceiverBinding);

    private bool PayerEvidenceChannel(Incoming row, Order order) =>
        order.Payer == row.Customer && (order.PayerChat == row.ChatId && order.PayerBinding == row.Binding ||
            row.Mode == "app" && row.OrderId == order.Id && JobPermitted(row) &&
            order.PayerChat is long payer && Bound(payer, order.Payer, order.PayerBinding));

    private bool OwnAppOrder(Order order, AppAccount account) =>
        !order.Quarantined && (order.Payer == account.KimiaCode || order.Receiver == account.KimiaCode);

    private Order AppOrder(AppAccount account, int id)
    {
        RequireApp(account);
        return state.Orders.SingleOrDefault(o => o.Id == id && OwnAppOrder(o, account)) ?? throw new AppNotFound();
    }

    private bool AppCanCopy(AppAccount account, Order order) =>
        instructionDispatchEnabled && order.Payer == account.KimiaCode && order.InstructionStatus == "confirmed" &&
        CanDispatchInstruction(order, configuredOwner);

    private bool AppCanUpload(AppAccount account, Order order) =>
        order.Payer == account.KimiaCode && order.AllocationPlanId is not null && OrderChannelCurrent(order) &&
        !order.EvidenceChanged && order.MayHaveReachedPayer && order.Cancellation?.VerifiedAt is null;

    private AppInstruction AppInstructionView(AppAccount account, Order order) =>
        new(order.Id, FormattableString.Invariant($"GS-{order.Id}"),
            order.Payer == account.KimiaCode ? "payer" : "receiver", order.Day, order.InstructionStatus,
            IrrText(order.StoredAmountIrr), IrrText(order.StoredPaidIrr), IrrText(order.StoredAmountIrr - order.StoredPaidIrr),
            AppCanCopy(account, order), AppCanUpload(account, order));

    private static object AppRequestView(ReceiveRequest r) => new
    {
        r.Id, r.Status, due = r.Revisions[^1].Due, amountIrr = IrrText(r.Revisions[^1].TotalIrr),
        version = r.Revisions[^1].Version
    };

    internal object AppHome(AppAccount account)
    {
        lock (gate)
        {
            RequireApp(account);
            return new
            {
                adapter = "simulated", customer = account.KimiaCode,
                orders = state.Orders.Where(o => OwnAppOrder(o, account)).Select(o => AppInstructionView(account, o)).ToArray(),
                requests = state.ReceiveRequests.Where(r => r.IntroducingCustomer == account.KimiaCode).Select(AppRequestView).ToArray()
            };
        }
    }

    internal object AppOrderStatus(AppAccount account, int id)
    {
        lock (gate)
        {
            var order = AppOrder(account, id);
            var own = state.Messages.Where(m => m.OrderId == id && m.Customer == account.KimiaCode).ToArray();
            var payments = state.PaymentClaims.Where(c => c.OrderId == id).Select(c =>
            {
                var operations = state.Postings.Where(p => p.PaymentId == c.Id).ToArray();
                var report = state.NonPaymentReports.Any(r => r.PaymentId == c.Id);
                return new
                {
                    c.Id, status = c.Invalidation is null ? c.FinancialState : "review_required",
                    correction = operations.SingleOrDefault(p => p.OriginalKey is not null)?.State,
                    collection = report ? "reported_unpaid" : "unverified",
                    summary = order.ReceiverChat == account.ChannelId ? AppSettlementSummary(c.Id, account) : null
                };
            }).ToArray();
            return new
            {
                order = AppInstructionView(account, order), payments,
                uploads = own.Where(m => m.Mode == "app" && m.Kind == "document")
                    .Select(m => new { m.Id, m.Status, analysis = m.ReceiptReadings?.LastOrDefault()?.Outcome }).ToArray(),
                submissions = own.Where(m => m.Mode == "app" && m.Status == "recorded")
                    .Select(m => new { m.Id, m.Kind, m.Status, m.SentAt }).ToArray(),
                exceptions = state.TimingCases.Where(c => c.OrderId == id)
                    .Select(c => new { c.Timing.Reason, c.Status }).ToArray()
            };
        }
    }

    internal object AppCopyInstruction(AppAccount account, int id)
    {
        lock (gate)
        {
            var order = AppOrder(account, id);
            if (!AppCanCopy(account, order)) throw new AppNotFound();
            return new { text = InstructionText(order) };
        }
    }

    private Incoming? AppReplay(AppAccount account, Guid key, string fingerprint)
    {
        if (key == Guid.Empty) throw new PilotException("کلید درخواست لازم است.");
        var prior = state.Messages.SingleOrDefault(m => m.Mode == "app" && m.Customer == account.KimiaCode &&
            m.AppSource?.Key == key);
        if (prior is not null && prior.AppSource!.Fingerprint != fingerprint) throw new ReceiveConflict();
        return prior;
    }

    private static string AppFingerprint(string action, object input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { action, input }, Json)));

    private Incoming NewAppSource(AppAccount account, Guid key, string fingerprint, string kind, string status,
        int? order = null, string text = "")
    {
        var id = state.Messages.Count + 1;
        var now = clock.GetUtcNow();
        return new(id, account.ChannelId, id, 0, account.KimiaCode, kind, text, now, "app", status,
            OrderId: order, Binding: account.Version, ReceivedAt: now, Source: "app",
            AppSource: new(key, fingerprint));
    }

    private void AppendAppSource(Incoming row)
    {
        state.Messages.Add(row);
        state.Revisions.Add(new(row.Id, 0, $"app:{row.Customer}:{row.AppSource!.Key:N}", JsonSerializer.Serialize(row, Json)));
        Log("app_" + row.Kind, null, null, row.Status, row.Id);
    }

    internal object AppCreateRequest(AppAccount account, AppRequest input)
    {
        lock (gate)
        {
            RequireApp(account);
            var fingerprint = AppFingerprint("request", input);
            if (AppReplay(account, input.Key, fingerprint) is { } prior)
                return AppRequestView(state.ReceiveRequests.Single(r => r.MessageId == prior.Id));
            var source = NewAppSource(account, input.Key, fingerprint, "text", "review", text: "درخواست اپ آزمایشی");
            const string evidence = "اظهار مشتری در اپ آزمایشی";
            var draft = new ReceiveDraft(source.Id, 0, input.Kind, input.Identifier, input.ActualOwner, evidence,
                evidence, input.Amount, input.Unit, input.Due, input.Split, input.Minimum, input.Maximum,
                input.Count, input.Method, evidence, input.Bank);
            var request = BuildReceiveRequest(source, draft, "app:" + account.CustomerId.ToString("N"));
            SaveSecurity(() => { AppendAppSource(source); state.ReceiveRequests.Add(request); });
            return AppRequestView(request);
        }
    }

    internal AppAttachment AppAttach(AppAccount account, int id, AppUpload input)
    {
        lock (gate)
        {
            var order = AppOrder(account, id);
            if (order.Payer != account.KimiaCode) throw new AppNotFound();
            if (input.Mime is not ("image/jpeg" or "image/png" or "image/webp" or "application/pdf") ||
                string.IsNullOrEmpty(input.ContentBase64) || input.ContentBase64.Length > (Originals.Limit + 2) / 3 * 4)
                throw new PilotException("تصویر یا PDF تا ۸ مگابایت انتخاب کنید.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(input.ContentBase64); }
            catch (FormatException) { throw new PilotException("فایل قابل خواندن نیست."); }
            var fingerprint = AppFingerprint("receipt", new { id, input.Mime, hash = Convert.ToHexString(SHA256.HashData(bytes)) });
            if (AppReplay(account, input.Key, fingerprint) is { } prior) return new(prior.Id, prior.Status);
            if (!AppCanUpload(account, order)) throw new AppNotFound();
            var row = NewAppSource(account, input.Key, fingerprint, "document", "review", id);
            var file = Originals.Store(row.Id, Originals.Extension(input.Mime), bytes);
            row = row with { File = file.Name, Digest = file.Digest, StorageDigest = file.StorageDigest,
                MediaState = "stored", MediaBytes = file.Bytes, Mime = input.Mime, Intent = "receipt" };
            SaveSecurity(() => AppendAppSource(row));
            return new(row.Id, row.Status);
        }
    }

    internal async Task AppReadReceipt(AppAccount account, int id, ReceiptReader reader, CancellationToken ct)
    {
        Incoming row;
        byte[] bytes;
        lock (gate)
        {
            RequireApp(account);
            row = state.Messages.Single(m => m.Id == id && m.Mode == "app" && m.Customer == account.KimiaCode);
            if (!JobPermitted(row) || row.Quarantined || row.ReceiptReadings?.Length > 0) return;
            bytes = Originals.Read(row) ?? throw new PilotException("اصل فایل قابل بازیابی نیست.");
        }

        var reading = await reader.Read(bytes, row.Mime, row.Digest!, row.Revision, ct, id);
        lock (gate)
        {
            RequireApp(account);
            ct.ThrowIfCancellationRequested();
            if (state.Messages[id - 1] != row || !JobPermitted(row)) return;
            SaveSecurity(() =>
            {
                state.Messages[id - 1] = row with { ReceiptReadings = AppendReceipt(row, reading) };
                RecordReceiptTiming(state.Messages[id - 1]);
                Log("receipt_analysis", null, null, reading.Outcome, id);
            });
        }
    }

    internal object AppSubmitAction(AppAccount account, int id, AppAction input)
    {
        lock (gate)
        {
            var order = AppOrder(account, id);
            if (input.Kind is not ("dispute" or "correction_requested" or "collection_claim" or "receipt_acknowledged"))
                throw new PilotException("نوع درخواست نامعتبر است.");
            if (input.Kind is "collection_claim" or "receipt_acknowledged" && order.Receiver != account.KimiaCode)
                throw new AppNotFound();
            var note = input.Kind == "receipt_acknowledged" && string.IsNullOrWhiteSpace(input.Note)
                ? "" : Required(input.Note, "شرح و مدرک مورد ادعا را وارد کنید.");
            var fingerprint = AppFingerprint("action", new { id, input.Kind, note });
            if (AppReplay(account, input.Key, fingerprint) is { } prior) return new { prior.Id, prior.Status };
            var row = NewAppSource(account, input.Key, fingerprint, input.Kind, "recorded", id, note);
            // Customer assertions are audit evidence. They never enter bank-status or posting decisions.
            SaveSecurity(() => AppendAppSource(row));
            return new { row.Id, row.Status };
        }
    }

    internal async Task<object> AppBalances(AppAccount account, DateOnly due, CancellationToken ct)
    {
        lock (gate) RequireApp(account);
        return await CustomerBalancesFor(account.CustomerId, due, ct, () => RequireApp(account));
    }

    internal object AppAssistant(AppAccount account, string topic, int? id)
    {
        lock (gate)
        {
            RequireApp(account);
            return topic switch
            {
                "obligations" when id is null => AppHome(account),
                "status" when id is int order => AppOrderStatus(account, order),
                _ => throw new PilotException("وضعیت یک دستور یا فهرست تعهدات خود را انتخاب کنید.")
            };
        }
    }
}
