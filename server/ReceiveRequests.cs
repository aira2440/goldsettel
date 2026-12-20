using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed record ReceiveLimits(bool Split, long? MinimumIrr, long? MaximumIrr, int? Count, string? Method);
sealed record BankAccountVersion(int Version, string Kind, string Mask, string IdentifierEvidence,
    string? ActualOwner, string OwnerSource, string IdentifierSource, string Actor, DateTimeOffset At, bool Complete, string? Bank, string? ReportedBank);
sealed record AccountIdentifierEvidence(string Raw, string Normalized);
sealed record ReceiveFieldInput(string? Raw, string Source);
sealed record ReceiveRevision(int Version, int SourceRevision, int AccountVersion, long TotalIrr, string Unit,
    DateOnly Due, ReceiveLimits Limits, string Source, string Actor, DateTimeOffset At, IReadOnlyDictionary<string, ReceiveFieldInput> FieldInputs, string? OperationKey = null,
    long? IncreaseIrr = null);
sealed record AccountApproval(int AccountVersion, int SourceRevision, string Evidence, string Actor, DateTimeOffset At);
sealed record ReceiveHold(string Reason, string Actor, DateTimeOffset At);
sealed record NotificationReview(int OrderId, int AccountVersion, string Recipient, long? TelegramMessage, string Status);
sealed record ReceiveRequest(int Id, int MessageId, string IntroducingCustomer, BankAccountVersion[] Accounts,
    ReceiveRevision[] Revisions, AccountApproval[] Approvals, ReceiveHold[] Holds,
    NotificationReview[] Notifications, string Status);
sealed record ReceiveDraft(int MessageId, int SourceRevision, string? Kind, string? Identifier, string? ActualOwner,
    string? OwnerSource, string? IdentifierSource, string? Amount, string? Unit, string? Due, bool Split,
    string? Minimum, string? Maximum, int? Count, string? Method, string? Source, string? Bank = null, IReadOnlyDictionary<string, string>? FieldSources = null);
sealed record ReceiveChange(string? Action, int ExpectedVersion, string? Kind = null, string? Identifier = null, string? ActualOwner = null,
    string? OwnerSource = null, string? IdentifierSource = null, string? BankIdentifier = null, string? BankOwner = null, string? Evidence = null,
    string? DeltaIrr = null, string? Key = null, string? Reason = null, string? Bank = null, int? SourceRevision = null);
sealed class ReceiveConflict : Exception;

static class AccountFormat
{
    internal static string Digits(string value) => string.Concat(value.Select(character => character switch
    {
        >= '۰' and <= '۹' => (char)('0' + character - '۰'),
        >= '٠' and <= '٩' => (char)('0' + character - '٠'),
        _ => character
    }));

    internal static (string Text, bool Complete) Parse(string kind, string value)
    {
        var normalized = Digits(value).Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (kind == "legacy") return (Digits(value).Trim(), false);
        if (kind == "card")
        {
            if (!Regex.IsMatch(normalized, @"\A[0-9]{16}\z") || normalized.All(c => c == '0')) return (normalized, false);
            var sum = normalized.Select((digit, index) =>
            {
                var product = (digit - '0') * (index % 2 == 0 ? 2 : 1);
                return product > 9 ? product - 9 : product;
            }).Sum();
            return (normalized, sum % 10 == 0);
        }
        if (kind != "iban" || !Regex.IsMatch(normalized, @"\AIR[0-9]{24}\z")) return (normalized, false);
        var remainder = 0;
        foreach (var digit in normalized[4..] + "1827" + normalized[2..4])
            remainder = (remainder * 10 + digit - '0') % 97;
        return (normalized, remainder == 1);
    }
}

sealed partial class Pilot
{
    private readonly bool receiveApprovalsEnabled;
    private readonly Dictionary<string, string> receiveBanks;

    private static string Required(string? value, string error) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 512 ? throw new PilotException(error) : value.Trim();

    private static long Irr(string? raw, string? unit)
    {
        if (raw is null || !long.TryParse(AccountFormat.Digits(raw.Trim()), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value <= 0 || unit is not ("irr" or "toman") || unit == "toman" && value > long.MaxValue / 10)
            throw new PilotException("مبلغ صحیح و واحد صریح لازم است.");
        return unit == "toman" ? value * 10 : value;
    }

    private BankAccountVersion Account(int version, string? kind, string? identifier, string? owner,
        string? ownerSource, string? identifierSource, string? reportedBank, string actor)
    {
        if (kind is not ("iban" or "card" or "legacy")) throw new PilotException("نوع شناسهٔ حساب را انتخاب کنید.");
        var raw = identifier?.Trim() ?? "";
        if (raw.Length > 128) throw new PilotException("شناسهٔ حساب بیش از حد طولانی است.");
        var parsed = AccountFormat.Parse(kind, raw);
        var evidence = Convert.ToBase64String(Originals.Seal(JsonSerializer.SerializeToUtf8Bytes(
            new AccountIdentifierEvidence(raw, parsed.Text))));
        var bankKey = parsed.Complete ? kind == "iban" ? "iban:" + parsed.Text[4..7] : "card:" + parsed.Text[..6] : "";
        var bank = receiveBanks.GetValueOrDefault(bankKey);
        var tail = parsed.Complete ? parsed.Text[^4..] : "";
        return new(version, kind, "••••" + tail, evidence,
            string.IsNullOrWhiteSpace(owner) ? null : Required(owner, "نام صاحب حساب نامعتبر است."),
            Required(ownerSource, "منشأ نام صاحب حساب لازم است."), Required(identifierSource, "منشأ مقصد لازم است."),
            actor, clock.GetUtcNow(), parsed.Complete, bank, reportedBank?.Trim());
    }

    private Incoming ReceiveSource(StaffAccount actor, int id)
    {
        var row = state.Messages.FirstOrDefault(x => x.Id == id);
        if (row is null || !ReviewScope(actor, row)) throw new ScopeDenied();
        return row;
    }

    private bool EligibleReceiveSource(Incoming row) =>
        !row.Quarantined && row.Kind != "voice" && row.Status == "review" &&
        (row.Mode != "app" || row.Kind == "text" && JobPermitted(row)) &&
        row.MediaState is not ("failed" or "pending" or "retry") && row.Intent is not ("receipt" or "increase" or "cancel") &&
        !ReviewCases(row).Any() && row.ReceiptReadings?.Length is not > 0 &&
        row.Reviews?.Any(item => item.SourceRevision == row.Revision && ActiveClaim(item, clock.GetUtcNow())) != true;

    internal object SaveLegacyDraft(StaffAccount actor, OrderInput input)
    {
        lock (gate)
        {
            var row = ReceiveSource(actor, input.MessageId);
            return CreateReceiveRequest(actor, new(row.Id, row.Revision, "legacy", input.Destination, null,
                "ثبت نشده", "ورودی فرم قدیمی", input.AmountToman.ToString(CultureInfo.InvariantCulture), "toman",
                input.Day, false, null, null, null, null, "ورودی فرم قدیمی"));
        }
    }

    internal object CreateReceiveRequest(StaffAccount actor, ReceiveDraft input)
    {
        lock (gate)
        {
            var source = ReceiveSource(actor, input.MessageId);
            var request = BuildReceiveRequest(source, input, StoreUnits.Id(actor.TelegramId));
            SaveSecurity(() => state.ReceiveRequests.Add(request));
            return ReceiveView(request);
        }
    }

    private ReceiveRequest BuildReceiveRequest(Incoming source, ReceiveDraft input, string actor)
    {
        RequireActive(source.Customer);
        if (source.Revision != input.SourceRevision) throw new ReceiveConflict();
        if (source.Edited || !EligibleReceiveSource(source) || state.Orders.Any(x => x.SourceId == source.Id))
            throw new PilotException("پیام برای ساخت پیش‌نویس درخواست حساب آماده نیست.");
        if (state.ReceiveRequests.Any(x => x.MessageId == source.Id)) throw new ReceiveConflict();
        if (!DateOnly.TryParseExact(input.Due is null ? null : AccountFormat.Digits(input.Due), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
            throw new PilotException("تاریخ سررسید میلادی لازم است.");
        var total = Irr(input.Amount, input.Unit);
        long? minimum = input.Minimum is null ? null : Irr(input.Minimum, input.Unit);
        long? maximum = input.Maximum is null ? null : Irr(input.Maximum, input.Unit);
        if (minimum > maximum || minimum > total || maximum > total || input.Count is <= 0)
            throw new PilotException("حدود درخواست با مبلغ سازگار نیست.");
        var account = Account(1, input.Kind, input.Identifier, input.ActualOwner, input.OwnerSource, input.IdentifierSource, input.Bank, actor);
        var origin = Required(input.Source, "منشأ مشخصات درخواست لازم است.");
        ReceiveFieldInput Input(string field, string? raw) => new(raw, input.FieldSources?.GetValueOrDefault(field) is { } own
            ? Required(own, "منشأ فیلد نامعتبر است.") : origin);
        var fieldInputs = new Dictionary<string, ReceiveFieldInput>(StringComparer.Ordinal)
        {
            ["amount"] = Input("amount", input.Amount), ["unit"] = Input("unit", input.Unit),
            ["due"] = Input("due", input.Due), ["split"] = Input("split", input.Split ? "true" : "false"),
            ["minimum"] = Input("minimum", input.Minimum), ["maximum"] = Input("maximum", input.Maximum),
            ["count"] = Input("count", input.Count?.ToString(CultureInfo.InvariantCulture)), ["method"] = Input("method", input.Method)
        };
        var revision = new ReceiveRevision(1, source.Revision, account.Version, total, input.Unit!, due,
            new(input.Split, minimum, maximum, input.Count, input.Method?.Trim()), origin,
            actor, clock.GetUtcNow(), fieldInputs);
        return new ReceiveRequest(state.ReceiveRequests.Count + 1, source.Id, source.Customer, [account], [revision], [], [], [], "draft");
    }

    internal static object ReceiveView(ReceiveRequest request) => new
    {
        request.Id, request.MessageId, request.IntroducingCustomer, request.Status,
        accounts = request.Accounts.Select(account => new
        {
            account.Version, account.Kind, account.Mask, account.ActualOwner, account.OwnerSource,
            account.IdentifierSource, account.Actor, account.At, account.Complete, account.Bank, account.ReportedBank
        }),
        revisions = request.Revisions.Select(revision => new
        {
            revision.Version, revision.SourceRevision, revision.AccountVersion,
            totalIrr = revision.TotalIrr.ToString(CultureInfo.InvariantCulture),
            totalToman = (revision.TotalIrr / 10m).ToString(CultureInfo.InvariantCulture),
            revision.Unit, revision.Due, revision.Source, revision.Actor, revision.At, revision.FieldInputs,
            limits = new { revision.Limits.Split, minimumIrr = revision.Limits.MinimumIrr?.ToString(CultureInfo.InvariantCulture),
                maximumIrr = revision.Limits.MaximumIrr?.ToString(CultureInfo.InvariantCulture), revision.Limits.Count, revision.Limits.Method }
        }),
        approvals = request.Approvals.Select(approval => new { approval.AccountVersion, approval.SourceRevision, approval.Actor, approval.At }),
        holds = request.Holds.Select(hold => new { hold.Actor, hold.At }),
        notifications = request.Notifications.Select(notification => new { notification.OrderId, notification.AccountVersion, notification.Status })
    };

    internal object[] ReceiveRequestsFor(StaffAccount actor)
    {
        lock (gate) return state.ReceiveRequests.Where(request =>
            state.Messages.Any(row => row.Id == request.MessageId && ReviewScope(actor, row))).Select(ReceiveView).ToArray();
    }

    internal object ChangeReceiveRequest(StaffAccount actor, int id, ReceiveChange change)
    {
        lock (gate)
        {
            var index = state.ReceiveRequests.FindIndex(request => request.Id == id);
            if (index < 0) throw new ScopeDenied();
            var request = state.ReceiveRequests[index];
            var source = ReceiveSource(actor, request.MessageId);
            if (source.Quarantined) throw new ScopeDenied();
            if (change.Action != "freeze") RequireActive(source.Customer);
            var current = request.Revisions[^1];
            var account = request.Accounts[^1];
            var actorId = StoreUnits.Id(actor.TelegramId);
            var now = clock.GetUtcNow();
            var next = current with { Version = checked(current.Version + 1), Actor = actorId, At = now, OperationKey = null, IncreaseIrr = null };
            if (change.Action == "increase")
            {
                var key = Required(change.Key, "کلید افزایش لازم است.");
                var delta = Irr(change.DeltaIrr, "irr");
                var increaseSource = Required(change.Evidence, "منشأ افزایش لازم است.");
                var matched = request.Revisions.FirstOrDefault(revision => revision.OperationKey == key);
                if (matched is not null)
                {
                    if (matched.IncreaseIrr != delta || matched.FieldInputs["increase"].Source != increaseSource) throw new ReceiveConflict();
                    return ReceiveView(request);
                }
                if (request.Status is "cancelled" or "frozen" || delta > long.MaxValue - current.TotalIrr)
                    throw new PilotException("درخواست قابل افزایش نیست.");
                var inputs = new Dictionary<string, ReceiveFieldInput>(current.FieldInputs, StringComparer.Ordinal)
                {
                    ["increase"] = new(change.DeltaIrr, increaseSource)
                };
                next = next with { TotalIrr = current.TotalIrr + delta, OperationKey = key, IncreaseIrr = delta, FieldInputs = inputs };
            }
            if (change.ExpectedVersion != current.Version) throw new ReceiveConflict();
            if (request.Status == "cancelled") throw new ReceiveConflict();
            switch (change.Action)
            {
                case "increase":
                    if (source.Revision != current.SourceRevision || !EligibleReceiveSource(source)) throw new ReceiveConflict();
                    break;
                case "destination":
                    if (!EligibleReceiveSource(source) || source.Edited &&
                        (change.SourceRevision != source.Revision || !state.Revisions.Any(revision =>
                            revision.InboxId == source.Id && revision.Revision == source.Revision)))
                        throw new ReceiveConflict();
                    var replacement = Account(checked(account.Version + 1), change.Kind, change.Identifier, change.ActualOwner,
                        change.OwnerSource, change.IdentifierSource, change.Bank, StoreUnits.Id(actor.TelegramId));
                    next = next with { AccountVersion = replacement.Version, SourceRevision = source.Revision };
                    request = HoldReceiveRequest(request, "destination_changed", actorId, now) with { Accounts = [.. request.Accounts, replacement] };
                    break;
                case "approve":
                    if (!receiveApprovalsEnabled || actorId == account.Actor) throw new ScopeDenied();
                    if (source.Revision != current.SourceRevision || !EligibleReceiveSource(source) ||
                        !account.Complete || account.ActualOwner is null || account.Bank is null || account.Bank != account.ReportedBank || request.Status == "approved")
                        throw new PilotException("حساب یا شواهد برای تأیید آماده نیست.");
                    var bankIdentifier = AccountFormat.Parse(account.Kind, Required(change.BankIdentifier, "شناسهٔ مدرک بانک لازم است."));
                    var original = JsonSerializer.Deserialize<AccountIdentifierEvidence>(Originals.Open(Convert.FromBase64String(account.IdentifierEvidence)))!;
                    if (!bankIdentifier.Complete || bankIdentifier.Text != original.Normalized ||
                        !string.Equals(change.BankOwner?.Trim(), account.ActualOwner, StringComparison.Ordinal))
                        throw new PilotException("شناسه یا نام صاحب حساب با مدرک بانک سازگار نیست.");
                    var evidence = Required(change.Evidence, "ارجاع به مدرک بانک لازم است.");
                    request = request with { Status = "approved", Approvals = [.. request.Approvals,
                        new(account.Version, source.Revision, evidence, actorId, now)] };
                    break;
                case "freeze":
                    request = HoldReceiveRequest(request, Required(change.Reason, "دلیل توقف لازم است."), actorId, now)
                        with { Status = "cancelled" };
                    break;
                default:
                    throw new PilotException("اقدام درخواست نامعتبر است.");
            }
            request = request with { Revisions = [.. request.Revisions, next] };
            SaveSecurity(() => state.ReceiveRequests[index] = request);
            return ReceiveView(request);
        }
    }

    private ReceiveRequest HoldReceiveRequest(ReceiveRequest request, string reason, string actor, DateTimeOffset now)
    {
        var notices = state.Orders.Where(order => order.ReceiveRequestId == request.Id && order.PayerChat is not null &&
            order.MayHaveReachedPayer &&
            !request.Notifications.Any(notice => notice.OrderId == order.Id))
            .Select(order => new NotificationReview(order.Id, order.AccountVersion ?? 0, StoreUnits.Id(order.PayerChat!.Value),
                order.TelegramMessage, order.SendStatus));
        return request with { Status = "frozen", Holds = [.. request.Holds, new(reason, actor, now)],
            Notifications = [.. request.Notifications, .. notices] };
    }

    private bool ReceiveAllowsDispatch(Order order)
    {
        if (order.ReceiveRequestId is not int id)
            return order.AccountVersion is null && state.Messages.Any(row => row.Id == order.SourceId &&
                !row.Edited && !row.Quarantined && row.Customer == order.Receiver);
        var request = state.ReceiveRequests.FirstOrDefault(request => request.Id == id);
        return request is not null && request.MessageId == order.SourceId && request.IntroducingCustomer == order.Receiver &&
            request.Status == "approved" && request.Accounts[^1].Version == order.AccountVersion &&
            request.Approvals.LastOrDefault()?.AccountVersion == order.AccountVersion &&
            state.Messages.Any(row => row.Id == order.SourceId && !row.Quarantined &&
                row.Revision == request.Revisions[^1].SourceRevision && EligibleReceiveSource(row));
    }
}
