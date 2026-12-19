using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed class PilotException(string message) : Exception(message);

sealed record Group(string Customer, long ChatId, string Title, List<long> Members);
sealed record Incoming(int Id, long ChatId, long MessageId, long Sender, string Customer, string Kind,
    string Text, DateTimeOffset SentAt, string Mode, string Status, string? File = null, string? Digest = null,
    int? OrderId = null, string? Raw = null, string? Intent = null, string? Hint = null, bool Edited = false, bool Quarantined = false, int Revision = 0);
sealed record Order(int Id, string Receiver, string Payer, string Day, long Amount, long Paid, string Destination,
    int SourceId, long? ReceiverChat, long? PayerChat, long? TelegramMessage = null, string SendStatus = "pending", bool Quarantined = false);
sealed record Entry(int MessageId, int OrderId, string Bank, string Method, string Reference, string Day, long Amount,
    string Destination, string DebtDoc, string CreditDoc, string Debtor, string Creditor, string Delivery = "pending", bool Quarantined = false);
sealed record Activity(DateTimeOffset At, string Kind, long? Chat, long? Message, string Outcome);
sealed record TelegramWork(int MessageId, string? FileId, string Extension, string? ReplyText);
sealed record TelegramJob(Incoming Message, TelegramWork Work);
sealed record SourceRevision(int InboxId, int Revision, string UpdateId, string Evidence);
sealed record PilotState
{
    public long? Owner { get; set; }
    public long Offset { get; set; }
    public long? Bot { get; set; }
    public List<Group> Groups { get; init; } = [];
    public List<Incoming> Messages { get; init; } = [];
    public List<Order> Orders { get; init; } = [];
    public List<Entry> Entries { get; init; } = [];
    public List<Activity> Activity { get; init; } = [];
    public List<SourceRevision> Revisions { get; init; } = [];
    public List<TelegramWork> PendingTelegram { get; init; } = [];
}
sealed record Delivery(Order Order, Entry Entry);

sealed class Pilot : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Customers = ["12", "21"];
    private static readonly TimeSpan Tehran = TimeSpan.FromMinutes(210);
    private const long MockDebt = 800_000_000;
    private readonly object gate = new();
    private readonly Dictionary<string, (string Code, DateTimeOffset Expires)> links = [];
    private readonly string statePath;
    private PilotState state;
    private PilotState? committed;
    private readonly RuntimeStore? relational;
    private readonly FileStream writerLease;
    internal string? OwnerCode { get; private set; }
    internal string DataPath { get; }
    internal static string Today => DateTimeOffset.UtcNow.ToOffset(Tehran).ToString("yyyy-MM-dd");

    public Pilot(PilotSettings settings)
    {
        DataPath = settings.DataPath;
        Directory.CreateDirectory(DataPath);
        statePath = Path.Combine(DataPath, "store.json");
        writerLease = new FileStream(Path.Combine(DataPath, "store.writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (File.Exists(Path.Combine(DataPath, "store.rollback.pending"))) throw new PilotException("بازیابی هنوز تأیید نشده است.");
            if (!string.IsNullOrWhiteSpace(settings.StoreConnection))
            {
                relational = new RuntimeStore(settings.StoreConnection, DataPath, settings.ActivateStagedStore);
                state = relational.Load();
                committed = Clone(state);
            }
            else
            {
                if (File.Exists(Path.Combine(DataPath, "store.postgres"))) throw new PilotException("پوشه به پایگاه تراکنشی منتقل شده است؛ بازگشت خودکار به JSON ممنوع است.");
                state = File.Exists(statePath) ? JsonSerializer.Deserialize<PilotState>(File.ReadAllText(statePath), Json)
                    ?? throw new InvalidDataException("Pilot state is empty.") : new PilotState();
            }
        if (state.Owner is null) OwnerCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        // A restart cannot prove an operation in flight was delivered.
        for (int i = 0; i < state.Orders.Count; i++)
            if (state.Orders[i].SendStatus == "sending") state.Orders[i] = state.Orders[i] with { SendStatus = "unknown" };
        for (int i = 0; i < state.Entries.Count; i++)
            if (state.Entries[i].Delivery == "sending") state.Entries[i] = state.Entries[i] with { Delivery = "unknown" };
        Save();
        }
        catch { relational?.Dispose(); writerLease.Dispose(); throw; }
    }

    public void Dispose() { relational?.Dispose(); writerLease.Dispose(); }
    internal void RollbackTo(string destination) { lock (gate) { if (relational is null) throw new PilotException("پایگاه تراکنشی فعال نیست."); relational.RollbackTo(state, DataPath, destination); } }
    private static PilotState Clone(PilotState value) => JsonSerializer.Deserialize<PilotState>(JsonSerializer.Serialize(value, Json), Json)!;

    private void Save(long? updateId = null)
    {
        if (relational is not null)
        {
            try { relational.Save(state, DataPath, updateId); committed = Clone(state); }
            catch { state = Clone(committed!); throw; }
            return;
        }
        var temp = statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
        File.Move(temp, statePath, true);
    }

    internal PilotState Snapshot()
    {
        lock (gate) return JsonSerializer.Deserialize<PilotState>(JsonSerializer.Serialize(state, Json), Json)!;
    }

    internal long TelegramOffset { get { lock (gate) return state.Offset; } }
    internal int TelegramQueueCount { get { lock (gate) return state.PendingTelegram.Count; } }

    internal TelegramJob? NextTelegramJob()
    {
        lock (gate)
        {
            var work = state.PendingTelegram.FirstOrDefault();
            return work is null ? null : new TelegramJob(state.Messages[work.MessageId - 1], work);
        }
    }

    internal void UpdateOffset(long offset)
    {
        lock (gate)
        {
            var previous = state.Offset;
            state.Offset = Math.Max(offset, previous);
            try { Save(offset > previous ? offset - 1 : null); }
            catch { state.Offset = previous; throw; }
        }
    }

    internal bool TryOwn(long user, string code)
    {
        lock (gate)
        {
            if (state.Owner is not null || OwnerCode is null || OwnerCode != code) return false;
            state.Owner = user;
            OwnerCode = null;
            Save();
            return true;
        }
    }

    internal void SetBot(long bot)
    {
        lock (gate)
        {
            if (state.Bot is long existing && existing != bot)
                throw new PilotException("این پوشه داده برای ربات دیگری است.");
            state.Bot = bot;
            Save();
        }
    }

    internal string LinkCode(string customer)
    {
        lock (gate)
        {
            if (!Customers.Contains(customer) || state.Owner is null)
                throw new PilotException("ابتدا اپراتور را ثبت کنید و مشتری ۱۲ یا ۲۱ را انتخاب کنید.");
            if (state.Groups.Any(x => x.Customer == customer))
                throw new PilotException("این مشتری قبلاً گروه دارد. اتصال موجود قابل جابه‌جایی نیست.");
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(10));
            links[customer] = (code, DateTimeOffset.UtcNow.AddMinutes(5));
            return code;
        }
    }

    internal Group Link(long sender, long chat, string title, string code)
    {
        lock (gate)
        {
            if (state.Owner != sender) throw new PilotException("اتصال گروه فقط با حساب اپراتور مجاز است.");
            var match = links.FirstOrDefault(x => x.Value.Code == code && x.Value.Expires > DateTimeOffset.UtcNow);
            if (match.Key is null) throw new PilotException("کد اتصال معتبر یا فعال نیست.");
            if (state.Groups.Any(x => x.ChatId == chat || x.Customer == match.Key))
                throw new PilotException("گروه یا مشتری قبلاً متصل است.");
            var group = new Group(match.Key, chat, title, []);
            state.Groups.Add(group);
            links.Remove(match.Key);
            Log("group_link", chat, null, $"مشتری {group.Customer} متصل شد");
            Save();
            return group;
        }
    }

    internal Group Allow(string customer, long user)
    {
        lock (gate)
        {
            if (user <= 0) throw new PilotException("شناسه عددی تلگرام معتبر نیست.");
            var group = state.Groups.FirstOrDefault(x => x.Customer == customer)
                ?? throw new PilotException("ابتدا گروه مشتری را متصل کنید.");
            if (!group.Members.Contains(user)) group.Members.Add(user);
            Save();
            return group;
        }
    }

    internal Incoming? AddIncoming(long chat, long message, long sender, string kind, string text,
        DateTimeOffset sent, long? reply, string? fileId, string extension, string? replyText, long? updateId = null)
    {
        lock (gate)
        {
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chat);
            if (group is null || (state.Owner != sender && !group.Members.Contains(sender))) return null;
            if (state.Messages.Any(x => x.ChatId == chat && x.MessageId == message)) return null;
            var order = state.Orders.FirstOrDefault(x => !x.Quarantined && x.PayerChat == chat && reply is not null && x.TelegramMessage == reply);
            var row = new Incoming(state.Messages.Count + 1, chat, message, sender, group.Customer, kind, text, sent,
                "live", "received", OrderId: order?.Id);
            state.Messages.Add(row);
            if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, 0, StoreUnits.Id(sourceUpdate), JsonSerializer.Serialize(row, Json)));
            state.PendingTelegram.Add(new(row.Id, fileId, extension, replyText));
            Log(kind, chat, message, "دریافت شد");
            try { Save(updateId); }
            catch
            {
                if (relational is not null) throw;
                if (updateId is not null) state.Revisions.RemoveAt(state.Revisions.Count - 1);
                state.Messages.RemoveAt(state.Messages.Count - 1);
                state.PendingTelegram.RemoveAt(state.PendingTelegram.Count - 1);
                state.Activity.RemoveAt(state.Activity.Count - 1);
                throw;
            }
            return row;
        }
    }

    internal void Analyse(int id, string intent, string hint, string? file, string? digest, string? raw)
    {
        lock (gate)
        {
            var index = state.Messages.FindIndex(x => x.Id == id);
            var item = state.Messages[index];
            var duplicate = digest is not null && state.Messages.Any(x => x.Id != id && x.Digest == digest);
            var status = duplicate ? "duplicate" : intent == "ordinary" ? "ignored" : "review";
            state.Messages[index] = item with { Intent = intent, Hint = hint, File = file, Digest = digest, Raw = raw, Status = status };
            var pendingIndex = state.PendingTelegram.FindIndex(work => work.MessageId == id);
            var pending = pendingIndex >= 0 ? state.PendingTelegram[pendingIndex] : null;
            if (pendingIndex >= 0) state.PendingTelegram.RemoveAt(pendingIndex);
            Log("analysis", item.ChatId, item.MessageId, status);
            try { Save(); }
            catch
            {
                if (relational is not null) throw;
                state.Messages[index] = item;
                if (pending is not null) state.PendingTelegram.Insert(pendingIndex, pending);
                state.Activity.RemoveAt(state.Activity.Count - 1);
                throw;
            }
        }
    }

    private static bool CanReanalyse(Incoming row) =>
        row.Kind == "text" && !row.Quarantined && !row.Edited && (row.Status is "review" or "ignored")
        && !string.IsNullOrWhiteSpace(row.Text);

    internal Incoming TextForAnalysis(int id)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == id && CanReanalyse(x));
            return row ?? throw new PilotException("این پیام متنی برای تحلیل دوباره در دسترس نیست.");
        }
    }

    internal void SaveTextAnalysis(Incoming original, string intent, string hint)
    {
        lock (gate)
        {
            var index = state.Messages.FindIndex(x => x.Id == original.Id);
            if (index < 0 || state.Messages[index] != original || !CanReanalyse(state.Messages[index]))
                throw new PilotException("در زمان تحلیل، وضعیت پیام تغییر کرد. پرونده را دوباره بررسی کنید.");
            if (original.OrderId is not null && intent == "receipt")
            {
                intent = "unclear";
                hint = "متن به دستور مرتبط است. برای ثبت سند اصل فیش لازم است.";
            }
            Analyse(original.Id, intent, hint, original.File, original.Digest, original.Raw);
        }
    }

    internal void MarkEdited(long chat, long message, long sender, long? updateId = null, string? evidence = null)
    {
        lock (gate)
        {
            var i = state.Messages.FindIndex(x => x.ChatId == chat && x.MessageId == message && x.Sender == sender);
            if (i < 0) return;
            var row = state.Messages[i];
            if (updateId is long edit && state.Revisions.Any(x => x.InboxId == row.Id && x.UpdateId == StoreUnits.Id(edit))) return;
            var revision = updateId is null ? row.Revision : checked(row.Revision + 1);
            state.Messages[i] = row with { Edited = true, Revision = revision };
            if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, revision, StoreUnits.Id(sourceUpdate), evidence ?? ""));
            Log("edited", chat, message, "ویرایش ثبت شد. داده قبلی حفظ شد.");
            Save(updateId);
        }
    }

    internal Order CreateOrder(OrderInput input)
    {
        lock (gate)
        {
            var source = state.Messages.FirstOrDefault(x => x.Id == input.MessageId)
                ?? throw new PilotException("پیام معرفی حساب پیدا نشد.");
            if (source.Quarantined || source.Edited || source.Status is not "review" || source.Intent is "receipt" or "increase" or "cancel")
                throw new PilotException("وضعیت این پیام اجازه ساخت دستور جدید نمی‌دهد.");
            if (state.Orders.Any(x => x.SourceId == source.Id)) throw new PilotException("برای این پیام دستور صادر شده است.");
            if (!DateOnly.TryParseExact(input.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new PilotException("تاریخ تسویه را با قالب YYYY-MM-DD وارد کنید.");
            if (input.AmountToman is <= 0 or > 100_000_000_000 || (input.Destination is null || !Regex.IsMatch(input.Destination, "^DEMO-[0-9]{4}$")))
                throw new PilotException("مبلغ مثبت و مقصد ساختگی مثل DEMO-4821 لازم است.");
            var payer = Customers.First(x => x != source.Customer);
            var receiverGroup = state.Groups.FirstOrDefault(x => x.Customer == source.Customer);
            var payerGroup = state.Groups.FirstOrDefault(x => x.Customer == payer);
            if (source.Mode == "live" && (receiverGroup is null || payerGroup is null))
                throw new PilotException("هر دو گروه را پیش از صدور دستور متصل کنید.");
            var committed = state.Orders.Where(x => !x.Quarantined && x.Day == input.Day && x.Payer == payer
                && (x.PayerChat is not null) == (source.Mode == "live")).Sum(x => x.Amount);
            var amount = Math.Min(input.AmountToman, MockDebt - committed);
            if (amount <= 0) throw new PilotException("در این سررسید مانده آزاد ماک کافی نیست.");
            var order = new Order(state.Orders.Count + 1, source.Customer, payer, input.Day, amount,
                0, input.Destination, source.Id, source.Mode == "live" ? receiverGroup?.ChatId : null,
                source.Mode == "live" ? payerGroup?.ChatId : null);
            state.Orders.Add(order);
            state.Messages[source.Id - 1] = source with { Status = "ordered" };
            Log("order", source.ChatId, source.MessageId, $"GS-{order.Id}");
            Save();
            return order;
        }
    }

    internal bool StartOrderSend(int id)
    {
        lock (gate)
        {
            var index = state.Orders.FindIndex(x => x.Id == id && !x.Quarantined && x.SendStatus == "pending");
            if (index < 0) return false;
            state.Orders[index] = state.Orders[index] with { SendStatus = "sending" };
            Save();
            return true;
        }
    }

    internal void OrderSent(int id, long? message, string status)
    {
        lock (gate)
        {
            var i = state.Orders.FindIndex(x => x.Id == id);
            var order = state.Orders[i];
            if (order.Quarantined) throw new PilotException("سوابق قرنطینه قابل ارسال نیستند.");
            state.Orders[i] = order with { TelegramMessage = message, SendStatus = status };
            Log("order_delivery", order.PayerChat, message, status);
            Save();
        }
    }

    internal Entry Review(ReviewInput input)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == input.MessageId);
            var order = state.Orders.FirstOrDefault(x => x.Id == input.OrderId);
            if (row is null || order is null || row.Quarantined || order.Quarantined || row.Status != "review" || row.Edited || row.Customer != order.Payer
                || row.OrderId is int linked && linked != order.Id || row.Intent is not ("receipt" or "unclear")
                || (row.Mode == "live") != (order.PayerChat is not null)
                || row.Mode == "live" && (row.File is null || row.ChatId != order.PayerChat))
                throw new PilotException("فیش و دستور با هم سازگار نیستند یا فیش آماده بررسی نیست.");
            if (input.PaymentDay != order.Day || !TimeOnly.TryParseExact(input.PaymentTime, "HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var paidTime))
                throw new PilotException("تاریخ پرداخت باید با سررسید دستور منطبق و ساعت معتبر باشد.");
            if (string.IsNullOrWhiteSpace(input.Bank) || string.IsNullOrWhiteSpace(input.Method)
                || input.Reference is null || !Regex.IsMatch(input.Reference, "^[0-9]{4,24}$") || input.Destination != order.Destination
                || input.AmountToman <= 0)
                throw new PilotException("مبلغ، مقصد، بانک، روش و پیگیری خوانا را از اصل فیش کنترل کنید.");
            string? blocked = null;
            if (state.Entries.Any(x => !x.Quarantined && x.Bank == input.Bank && x.Method == input.Method && x.Reference == input.Reference
                && x.Day == input.PaymentDay && x.Amount == input.AmountToman && x.Destination == input.Destination))
                blocked = "duplicate";
            else if (paidTime >= new TimeOnly(18, 0) || input.AmountToman > order.Amount - order.Paid)
                blocked = "extra";
            else if (row.Mode == "live")
            {
                var sent = row.SentAt.ToOffset(Tehran);
                if (DateOnly.FromDateTime(sent.DateTime).ToString("yyyy-MM-dd") != input.PaymentDay
                    || TimeOnly.FromDateTime(sent.DateTime) >= new TimeOnly(18, 0))
                    blocked = "late";
                else if (TimeOnly.FromDateTime(sent.DateTime) < paidTime)
                    throw new PilotException("زمان واریز بعد از زمان دریافت پیام است. مدرک را بررسی کنید.");
            }
            if (blocked is not null)
            {
                state.Messages[row.Id - 1] = row with { Status = blocked, OrderId = order.Id };
                Log("receipt_review", row.ChatId, row.MessageId, blocked);
                Save();
                throw new PilotException(blocked switch
                {
                    "duplicate" => "این پرداخت تکراری است. وضعیت در صف ثبت شد.",
                    "extra" => "اضافه‌واریزی به صف رسیدگی رفت.",
                    _ => "فیش دیرهنگام به صف رسیدگی رفت."
                });
            }
            var entry = new Entry(row.Id, order.Id, input.Bank, input.Method, input.Reference, input.PaymentDay,
                input.AmountToman, input.Destination, $"M-{row.Id:D5}-D", $"M-{row.Id:D5}-C", order.Payer, order.Receiver);
            state.Entries.Add(entry);
            state.Orders[order.Id - 1] = order with { Paid = order.Paid + input.AmountToman };
            state.Messages[row.Id - 1] = row with { Status = "booked", OrderId = order.Id };
            Log("booked", row.ChatId, row.MessageId, $"{entry.DebtDoc} / {entry.CreditDoc}");
            Save();
            return entry;
        }
    }

    internal Delivery GetDelivery(int id)
    {
        lock (gate)
        {
            var entry = state.Entries.FirstOrDefault(x => x.MessageId == id)
                ?? throw new PilotException("دو سند ماک برای این فیش پیدا نشد.");
            return new Delivery(state.Orders[entry.OrderId - 1], entry);
        }
    }

    internal bool StartDelivery(int id)
    {
        lock (gate)
        {
            var i = state.Entries.FindIndex(x => x.MessageId == id && !x.Quarantined && x.Delivery == "pending");
            if (i < 0) return false;
            state.Entries[i] = state.Entries[i] with { Delivery = "sending" };
            Save();
            return true;
        }
    }

    internal void DeliveryState(int id, long? chat, long? message, string status)
    {
        lock (gate)
        {
            var i = state.Entries.FindIndex(x => x.MessageId == id);
            if (state.Entries[i].Quarantined) throw new PilotException("سوابق قرنطینه قابل ارسال نیستند.");
            state.Entries[i] = state.Entries[i] with { Delivery = status };
            Log("receipt_delivery", chat, message, status);
            Save();
        }
    }

    internal object AddOfflineSample()
    {
        lock (gate)
        {
            var existing = state.Messages.FirstOrDefault(x => x.Mode == "sample" && !x.Quarantined);
            if (existing is not null) return new { existing.Id };
            var id = state.Messages.Count + 1;
            var sent = DateTimeOffset.UtcNow;
            state.Messages.Add(new(id, 0, 0, 0, "12", "text",
                "برای حساب آزمایشی DEMO-4821، هشتصد میلیون تومان برای امروز.", sent,
                "sample", "review", Intent: "account", Hint: "نمونه آفلاین. تاریخ و مبلغ را در پنل تأیید کنید."));
            state.Messages.Add(new(id + 1, 0, 0, 0, "21", "photo", "فیش اول بابت همان دستور", sent,
                "sample", "review", Raw: "TESTBANK | MOCK | 00041 | DEMO-4821 | 300000000 TOMAN | 17:30",
                Intent: "receipt", Hint: "نمونه ساختگی. ابتدا از پیام مشتری ۱۲ دستور بسازید."));
            state.Messages.Add(new(id + 2, 0, 0, 0, "21", "photo", "فیش دوم بابت همان دستور", sent,
                "sample", "review", Raw: "TESTBANK | MOCK | 00042 | DEMO-4821 | 500000000 TOMAN | 17:45",
                Intent: "receipt", Hint: "نمونه ساختگی. تاریخ را برابر سررسید دستور وارد کنید."));
            Save();
            return new { Id = id };
        }
    }

    internal Incoming QuestionTarget(int id)
    {
        lock (gate)
        {
            return state.Messages.FirstOrDefault(x => x.Id == id && !x.Quarantined && x.Mode == "live" && x.Status == "review")
                ?? throw new PilotException("این پیام قابل پیگیری در گروه نیست.");
        }
    }

    internal void QuestionSent(long chat, long message)
    {
        lock (gate)
        {
            Log("question", chat, message, "ارسال شد");
            Save();
        }
    }

    private void Log(string kind, long? chat, long? message, string outcome) =>
        state.Activity.Add(new(DateTimeOffset.UtcNow, kind, chat, message, outcome));
}
