using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed class PilotException(string message) : Exception(message);

sealed record Group(string Customer, long ChatId, string Title, List<long> Members, Dictionary<long, StaffRole>? Roles = null);
sealed record Incoming(int Id, long ChatId, long MessageId, long Sender, string Customer, string Kind,
    string Text, DateTimeOffset SentAt, string Mode, string Status, string? File = null, string? Digest = null,
    int? OrderId = null, string? Raw = null, string? Intent = null, string? Hint = null, bool Edited = false, bool Quarantined = false, int Revision = 0, int Binding = 1);
sealed record Order(int Id, string Receiver, string Payer, string Day, long Amount, long Paid, string Destination,
    int SourceId, long? ReceiverChat, long? PayerChat, long? TelegramMessage = null, string SendStatus = "pending", bool Quarantined = false, int ReceiverBinding = 1, int PayerBinding = 1);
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
    public List<BindingVersion> Bindings { get; init; } = [];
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
    private readonly Dictionary<string, LinkChallenge> links = new(StringComparer.Ordinal);
    private readonly long? configuredOwner;
    private readonly TimeProvider clock;
    private readonly string statePath;
    private PilotState state;
    private PilotState? committed;
    private readonly RuntimeStore? relational;
    private readonly FileStream writerLease;
    internal string? OwnerCode { get; private set; }
    internal string DataPath { get; }
    internal static string Today => DateTimeOffset.UtcNow.ToOffset(Tehran).ToString("yyyy-MM-dd");

    public Pilot(PilotSettings settings, TimeProvider? clock = null)
    {
        settings.ValidateStaff();
        configuredOwner = settings.Staff.SingleOrDefault(x => x.Role == StaffRole.Owner)?.TelegramId;
        this.clock = clock ?? TimeProvider.System;
        DataPath = settings.DataPath;
        Directory.CreateDirectory(DataPath);
        statePath = Path.Combine(DataPath, "store.json");
        writerLease = new FileStream(Path.Combine(DataPath, "store.writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (File.Exists(Path.Combine(DataPath, "store.rollback.pending"))) throw new PilotException("بازیابی هنوز تأیید نشده است.");
            if (!string.IsNullOrWhiteSpace(settings.StoreConnection))
            {
                relational = new RuntimeStore(settings.StoreConnection, DataPath, settings.ActivateStagedStore, configuredOwner);
                state = relational.Load();
                committed = Clone(state);
            }
            else
            {
                if (File.Exists(Path.Combine(DataPath, "store.postgres"))) throw new PilotException("پوشه به پایگاه تراکنشی منتقل شده است؛ بازگشت خودکار به JSON ممنوع است.");
                state = File.Exists(statePath) ? JsonSerializer.Deserialize<PilotState>(File.ReadAllText(statePath), Json)
                    ?? throw new InvalidDataException("Pilot state is empty.") : new PilotState();
            }
            if ((state.Owner is long owner && configuredOwner != owner) ||
                (!string.IsNullOrEmpty(settings.Telegram.Token) && configuredOwner is null) ||
                (state.Owner is null && state.Groups.Count > 0))
                throw new PilotException("شناسه مالک تلگرام را پیش از راه‌اندازی یا مهاجرت در تنظیمات خصوصی تأیید کنید.");
            if (state.Bindings.Count == 0 && state.Groups.Count > 0 && state.Owner is long legacyOwner)
            {
                foreach (var group in state.Groups)
                {
                    state.Bindings.Add(new(group.ChatId, group.Customer, 1, legacyOwner, null));
                    Log("group_migrate", group.ChatId, null, $"actor={legacyOwner};version=1");
                }
            }
            if (state.Owner is null && configuredOwner is not null) OwnerCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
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
            if (state.Owner is not null || configuredOwner != user || OwnerCode is null || OwnerCode != code) return false;
            SaveSecurity(() =>
            {
                state.Owner = user;
                Log("owner_bootstrap", null, null, $"actor={user}");
            });
            OwnerCode = null;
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

    internal bool IsOwner(long actor)
    {
        lock (gate) return configuredOwner == actor && state.Owner == actor;
    }

    private BindingVersion? ActiveBinding(long chat) =>
        state.Bindings.LastOrDefault(x => x.ChatId == chat && x.RevokedAt is null);
    private bool Bound(long chat, string customer, int version) =>
        ActiveBinding(chat) is { } binding && binding.Customer == customer && binding.Version == version;
    private bool CanRead(StaffAccount actor, Incoming row, StaffRole? role = StaffRole.Operator) =>
        row.Mode == "sample" ? IsOwner(actor.TelegramId) :
        Bound(row.ChatId, row.Customer, row.Binding) && HasRole(actor, row.ChatId, role);

    private bool HasRole(StaffAccount actor, long chat, StaffRole? required = null)
    {
        if (IsOwner(actor.TelegramId)) return true;
        if (actor.Role is not (StaffRole.Operator or StaffRole.Accountant)) return false;
        var roles = state.Groups.FirstOrDefault(x => x.ChatId == chat)?.Roles;
        return roles is not null && roles.TryGetValue(actor.TelegramId, out var role) &&
            (required is null ? role is StaffRole.Operator or StaffRole.Accountant : role == required);
    }

    private bool CanRead(StaffAccount actor, Order order) =>
        order.PayerChat is not long payer || order.ReceiverChat is not long receiver
            ? IsOwner(actor.TelegramId)
            : Bound(payer, order.Payer, order.PayerBinding) && Bound(receiver, order.Receiver, order.ReceiverBinding) &&
              (HasRole(actor, payer) || HasRole(actor, receiver));

    internal PilotState ScopedSnapshot(StaffAccount actor)
    {
        lock (gate)
        {
            var copy = Clone(state);
            if (IsOwner(actor.TelegramId)) return copy;
            copy.Orders.RemoveAll(order => !CanRead(actor, order));
            var evidence = copy.Messages.Where(row => CanRead(actor, row, null)).Select(row => row.Id).ToHashSet();
            var orders = copy.Orders.Select(order => order.Id).ToHashSet();
            copy.Entries.RemoveAll(entry => !evidence.Contains(entry.MessageId) || !orders.Contains(entry.OrderId));
            copy.Messages.RemoveAll(row => !CanRead(actor, row));
            copy.Groups.Clear();
            copy.Activity.Clear();
            copy.Owner = null;
            return copy;
        }
    }

    internal T WithMessage<T>(StaffAccount actor, int id, Func<Incoming,T> action)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == id);
            if (row is null || !CanRead(actor, row)) throw new ScopeDenied();
            return action(row);
        }
    }

    internal T WithOrder<T>(StaffAccount actor, int id, Func<Order,T> action)
    {
        lock (gate)
        {
            var order = state.Orders.FirstOrDefault(x => x.Id == id);
            if (order is null || !CanRead(actor, order)) throw new ScopeDenied();
            return action(order);
        }
    }

    private void SaveSecurity(Action mutation)
    {
        var before = Clone(state);
        try { mutation(); Save(); }
        catch { state = before; throw; }
    }

    internal string LinkCode(StaffAccount actor, string customer, long chat)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            if (!Customers.Contains(customer) || chat >= 0 || ActiveBinding(chat) is not null)
                throw new PilotException("شناسهٔ گروه و مشتری معتبر و آزاد را وارد کنید.");
            var now = clock.GetUtcNow();
            foreach (var key in links.Where(x => x.Value.Expires <= now || x.Value.ChatId == chat).Select(x => x.Key).ToList())
                links.Remove(key);
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            links.Add(code, new(customer, chat, actor.TelegramId, now.AddMinutes(5)));
            return code;
        }
    }

    internal Group? BindPrivate(long sender, string code)
    {
        lock (gate)
        {
            if (!IsOwner(sender) || !links.TryGetValue(code, out var challenge) ||
                challenge.Actor != sender || challenge.Expires <= clock.GetUtcNow() || ActiveBinding(challenge.ChatId) is not null)
                return null;
            var group = new Group(challenge.Customer, challenge.ChatId, "", [], []);
            var version = state.Bindings.Where(x => x.ChatId == group.ChatId).Select(x => x.Version).DefaultIfEmpty().Max() + 1;
            SaveSecurity(() =>
            {
                state.Bindings.Add(new(group.ChatId, group.Customer, version, sender, clock.GetUtcNow()));
                state.Groups.RemoveAll(x => x.ChatId == group.ChatId);
                state.Groups.Add(group);
                Log("group_link", group.ChatId, null, $"actor={sender};version={version}");
            });
            links.Remove(code);
            return group;
        }
    }

    internal void RejectCommand(long chat, long sender, long message)
    {
        lock (gate) SaveSecurity(() => Log("authorization_denied", chat, message, $"actor={sender}"));
    }

    internal void RejectPanel(long actor)
    {
        lock (gate) SaveSecurity(() => Log("authorization_denied", null, null, $"actor={actor}"));
    }

    internal void Revoke(StaffAccount actor, long chat)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            var binding = ActiveBinding(chat) ?? throw new ScopeDenied();
            SaveSecurity(() =>
            {
                state.Bindings[state.Bindings.IndexOf(binding)] = binding with { RevokedAt = clock.GetUtcNow() };
                Log("group_revoke", chat, null, $"actor={actor.TelegramId};version={binding.Version}");
            });
        }
    }

    internal Group Allow(StaffAccount actor, long chat, long user, StaffRole? role)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            if (user <= 0 || role is StaffRole.Owner || role is { } value && !Enum.IsDefined(value) || ActiveBinding(chat) is null)
                throw new PilotException("گروه، شناسه یا نقش معتبر نیست.");
            var index = state.Groups.FindIndex(x => x.ChatId == chat);
            var group = state.Groups[index];
            var roles = group.Roles is null ? [] : new Dictionary<long, StaffRole>(group.Roles);
            var members = group.Members.ToList();
            if (role is { } grant) { roles[user] = grant; if (!members.Contains(user)) members.Add(user); }
            else { roles.Remove(user); members.Remove(user); }
            var updated = group with { Members = members, Roles = roles };
            SaveSecurity(() =>
            {
                state.Groups[index] = updated;
                Log("membership_change", chat, null, $"actor={actor.TelegramId};member={user};role={role}");
            });
            return updated;
        }
    }

    internal Incoming? AddIncoming(long chat, long message, long sender, string kind, string text,
        DateTimeOffset sent, long? reply, string? fileId, string extension, string? replyText, long? updateId = null, string? title = null)
    {
        lock (gate)
        {
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chat);
            var binding = ActiveBinding(chat);
            if (group is null || binding is null || configuredOwner is null || state.Owner != configuredOwner ||
                (!IsOwner(sender) && !group.Members.Contains(sender))) return null;
            if (state.Messages.Any(x => x.ChatId == chat && x.MessageId == message)) return null;
            var order = state.Orders.FirstOrDefault(x => !x.Quarantined && x.PayerChat == chat && x.PayerBinding == binding.Version && reply is not null && x.TelegramMessage == reply);
            var row = new Incoming(state.Messages.Count + 1, chat, message, sender, group.Customer, kind, text, sent,
                "live", "received", OrderId: order?.Id, Binding: binding.Version);
            var groupIndex = state.Groups.IndexOf(group);
            if (!string.IsNullOrWhiteSpace(title)) state.Groups[groupIndex] = group with { Title = title };
            state.Messages.Add(row);
            if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, 0, StoreUnits.Id(sourceUpdate), JsonSerializer.Serialize(row, Json)));
            state.PendingTelegram.Add(new(row.Id, fileId, extension, replyText));
            Log(kind, chat, message, "دریافت شد");
            try { Save(updateId); }
            catch
            {
                if (relational is not null) throw;
                if (updateId is not null) state.Revisions.RemoveAt(state.Revisions.Count - 1);
                state.Groups[groupIndex] = group;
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
            if (!Bound(chat, row.Customer, row.Binding) ||
                (!IsOwner(sender) && !state.Groups.Any(group => group.ChatId == chat && group.Members.Contains(sender)))) return;
            if (updateId is long edit && state.Revisions.Any(x => x.InboxId == row.Id && x.UpdateId == StoreUnits.Id(edit))) return;
            var revision = updateId is null ? row.Revision : checked(row.Revision + 1);
            state.Messages[i] = row with { Edited = true, Revision = revision };
            if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, revision, StoreUnits.Id(sourceUpdate), evidence ?? ""));
            Log("edited", chat, message, "ویرایش ثبت شد. داده قبلی حفظ شد.");
            Save(updateId);
        }
    }

    internal Task ConfirmReceipt(Incoming row, Func<Task> send)
    {
        lock (gate) return Bound(row.ChatId, row.Customer, row.Binding) ? send() : Task.CompletedTask;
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
            if (!Customers.Contains(source.Customer))
                throw new PilotException("این مشتری برای مسیر آزمایشی دستور پیکربندی نشده است.");
            var payer = Customers.First(x => x != source.Customer);
            var receiverBinding = ActiveBinding(source.ChatId);
            var payerBindings = state.Bindings.Where(x => x.RevokedAt is null && x.Customer == payer).ToList();
            var payerBinding = input.PayerChatId is long selected
                ? payerBindings.SingleOrDefault(x => x.ChatId == selected)
                : payerBindings.Count == 1 ? payerBindings[0] : null;
            if (source.Mode == "live" && (receiverBinding is null || receiverBinding.Version != source.Binding || receiverBinding.Customer != source.Customer || payerBinding is null))
                throw new PilotException("هر دو گروه را پیش از صدور دستور متصل کنید.");
            var committed = state.Orders.Where(x => !x.Quarantined && x.Day == input.Day && x.Payer == payer
                && (x.PayerChat is not null) == (source.Mode == "live")).Sum(x => x.Amount);
            var amount = Math.Min(input.AmountToman, MockDebt - committed);
            if (amount <= 0) throw new PilotException("در این سررسید مانده آزاد ماک کافی نیست.");
            var order = new Order(state.Orders.Count + 1, source.Customer, payer, input.Day, amount,
                0, input.Destination, source.Id, source.Mode == "live" ? receiverBinding!.ChatId : null,
                source.Mode == "live" ? payerBinding!.ChatId : null, ReceiverBinding: receiverBinding?.Version ?? 1, PayerBinding: payerBinding?.Version ?? 1);
            state.Orders.Add(order);
            state.Messages[source.Id - 1] = source with { Status = "ordered" };
            Log("order", source.ChatId, source.MessageId, $"GS-{order.Id}");
            Save();
            return order;
        }
    }

    internal bool StartOrderSend(int id, long chat)
    {
        lock (gate)
        {
            var index = state.Orders.FindIndex(x => x.Id == id && !x.Quarantined && x.SendStatus == "pending");
            if (index < 0) return false;
            var order = state.Orders[index];
            if (order.PayerChat != chat || !Bound(chat, order.Payer, order.PayerBinding) ||
                order.ReceiverChat is not long receiver || !Bound(receiver, order.Receiver, order.ReceiverBinding)) return false;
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

    internal bool StartDelivery(int id, long chat)
    {
        lock (gate)
        {
            var i = state.Entries.FindIndex(x => x.MessageId == id && !x.Quarantined && x.Delivery == "pending");
            if (i < 0) return false;
            var order = state.Orders[state.Entries[i].OrderId - 1];
            if (order.ReceiverChat != chat || !Bound(chat, order.Receiver, order.ReceiverBinding) ||
                order.PayerChat is not long payer || !Bound(payer, order.Payer, order.PayerBinding)) return false;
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
        state.Activity.Add(new(clock.GetUtcNow(), kind, chat, message, outcome));
}
