using System.Security.Cryptography;
using System.Text.Json;

sealed class PilotException(string message) : Exception(message);

sealed record Group(string Customer, long ChatId, string Title, List<long> Members, Dictionary<long, StaffRole>? Roles = null)
{
    public string ChatIdText => StoreUnits.Id(ChatId);
    public string[] MemberIds => Members.Select(StoreUnits.Id).ToArray();
}
sealed record Incoming(int Id, long ChatId, long MessageId, long Sender, string Customer, string Kind,
    string Text, DateTimeOffset SentAt, string Mode, string Status, string? File = null, string? Digest = null,
    int? OrderId = null, string? Raw = null, string? Intent = null, string? Hint = null, bool Edited = false, bool Quarantined = false, int Revision = 0, int Binding = 1,
    DateTimeOffset? ReceivedAt = null, long? ReplyTo = null, int? QuestionSourceId = null, string? Source = null,
    string? MediaState = null, string? Mime = null, int? MediaBytes = null, string? StorageDigest = null,
    string? Failure = null, int Attempts = 0, DateTimeOffset? RetryAt = null, MessageProposal[]? Proposals = null, ReceiptReading[]? ReceiptReadings = null, ReviewCase[]? Reviews = null, AppSource? AppSource = null);
sealed record Order(int Id, string Receiver, string Payer, string Day, long Amount, long Paid, string Destination,
    int SourceId, long? ReceiverChat, long? PayerChat, long? TelegramMessage = null, string SendStatus = "pending", bool Quarantined = false, int ReceiverBinding = 1, int PayerBinding = 1, bool EvidenceChanged = false, int? ReceiveRequestId = null, int? AccountVersion = null, bool NotificationReviewPending = false, long? AllocationAmountIrr = null, Guid? AllocationPlanId = null,
    long? QueuedBy = null, InstructionCancellation? Cancellation = null, long? PaidAmountIrr = null)
{
    public bool AppInstruction => PayerChat is long payer && AppAccount.IsChannel(payer);
    public string InstructionStatus => Cancellation is { } cancellation
        ? cancellation.VerifiedAt is null ? "cancellationPending" : "cancelled"
        : SendStatus == "sent" ? "confirmed" : SendStatus;
    internal bool MayHaveReachedPayer => SendStatus is "sent" or "confirmed" or "sending" or "unknown";
    internal bool MatchesInstructionReply(long reply) => TelegramMessage == reply || Cancellation?.NoticeMessage == reply;
    internal long StoredAmountIrr => AllocationAmountIrr ?? StoreUnits.ToIrr(Amount);
    internal long StoredPaidIrr => PaidAmountIrr ?? StoreUnits.ToIrr(Paid);
    public string? PaidToman => PaidAmountIrr is long irr ? (irr / 10m).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    public string? RemainingToman => PaidAmountIrr is long ? ((StoredAmountIrr - StoredPaidIrr) / 10m)
        .ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
    public string? AllocationToman => AllocationAmountIrr is long irr ? (irr / 10m).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
}
sealed record Entry(int MessageId, int OrderId, string Bank, string Method, string Reference, string Day, long Amount,
    string Destination, string DebtDoc, string CreditDoc, string Debtor, string Creditor, string Delivery = "pending", bool Quarantined = false, bool EvidenceChanged = false);
sealed record Activity(DateTimeOffset At, string Kind, long? Chat, long? Message, string Outcome, int? RelatedSourceId = null);
sealed record TelegramWork(int MessageId, string? FileId, string Extension, string? ReplyText, string? Mime = null);
sealed record TelegramJob(Incoming Message, TelegramWork Work);
sealed record TelegramEnvelope(string UpdateId, DateTimeOffset ReceivedAt, string Ciphertext, string Disposition);
sealed record SourceRevision(int InboxId, int Revision, string UpdateId, string Evidence);
sealed record PilotState
{
    public long? Owner { get; set; }
    public long Offset { get; set; }
    public long? Bot { get; set; }
    public List<BindingVersion> Bindings { get; init; } = [];
    public List<CustomerProfile> CustomerProfiles { get; init; } = [];
    public List<CustomerChange> CustomerChanges { get; init; } = [];
    public List<CustomerRepresentative> Representatives { get; init; } = [];
    public List<RepresentativeChange> RepresentativeChanges { get; init; } = [];
    public List<GroupDiscovery> Discoveries { get; init; } = [];
    public List<Group> Groups { get; init; } = [];
    public List<Incoming> Messages { get; init; } = [];
    public List<ReceiveRequest> ReceiveRequests { get; init; } = [];
    public List<ManagerPolicy> Policies { get; init; } = [];
    public List<AllocationReservation> Allocations { get; init; } = [];
    public List<DayClosure> DayClosures { get; init; } = [];
    public List<DayNotice> DayNotices { get; init; } = [];
    public List<ManagerReport> ManagerReports { get; init; } = [];
    public List<DateOnly> ReminderDays { get; init; } = [];
    public List<TimingCase> TimingCases { get; init; } = [];
    public List<PaymentClaim> PaymentClaims { get; init; } = [];
    public List<PostingOperation> Postings { get; init; } = [];
    public List<NonPaymentReport> NonPaymentReports { get; init; } = [];
    public List<ExtraLedgerItem> ExtraLedger { get; init; } = [];
    public List<Order> Orders { get; init; } = [];
    public List<Entry> Entries { get; init; } = [];
    public List<Activity> Activity { get; init; } = [];
    public List<SourceRevision> Revisions { get; init; } = [];
    public List<TelegramEnvelope> TelegramEnvelopes { get; init; } = [];
    public List<TelegramWork> MediaReferences { get; init; } = [];
    public List<TelegramWork> PendingTelegram { get; init; } = [];
    public List<ReleaseFlag> ReleaseFlags { get; init; } = [];
    public List<ReleaseEvent> ReleaseEvents { get; init; } = [];
    public List<ShadowDecision> ShadowDecisions { get; init; } = [];
    public List<GroupMemberObservation> GroupMembers { get; init; } = [];
    public List<GroupMemberEvent> GroupMemberEvents { get; init; } = [];
    public List<Trade> Trades { get; init; } = [];
    public List<TradeChange> TradeChanges { get; init; } = [];
    public List<TradeReview> TradeReviews { get; init; } = [];
    public List<Obligation> Obligations { get; init; } = [];
    public List<TradePosting> TradePostings { get; init; } = [];
    public List<ObligationShare> PaymentShares { get; init; } = [];
    public List<StaffDirectoryEntry>? StaffDirectory { get; set; } = [];
    public List<ArchivedGroup> ArchivedGroups { get; init; } = [];
    public List<ObservedChat> ObservedChats { get; init; } = [];
    public List<QueueInactivityWarningSettings> QueueWarningSettings { get; init; } = [];
    public List<QueueInactivityWarningEvent> QueueWarnings { get; init; } = [];
    public List<CreditCeiling> CreditCeilings { get; init; } = [];
    public List<CreditReconciliation> CreditReconciliations { get; init; } = [];
    public List<AllocationCriteriaSettings> AllocationCriteriaSettings { get; init; } = [];
    // D03A1 — additive trailing lists; older projections load them as empty.
    public List<CarryOver> CarryOvers { get; init; } = [];
    public List<NextDayExecution> NextDayExecutions { get; init; } = [];
    // D06B1 — additive trailing customer creditor balances; older projections load it as empty.
    public List<CustomerCreditorBalance> CreditorBalances { get; init; } = [];
    // AUTH-01 — additive trailing panel accounts and credentials; older v23 JSON/projections load them empty.
    public List<PanelAccount> PanelAccounts { get; init; } = [];
    public List<PanelCredential> PanelCredentials { get; init; } = [];
    // D08B1 — additive trailing manual-netting proposals; older JSON/projections load it empty.
    public List<NettingProposal> NettingProposals { get; init; } = [];
}

sealed partial class Pilot : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Customers = ["12", "21"];
    private readonly object gate = new();
    private readonly Dictionary<string, LinkChallenge> links = new(StringComparer.Ordinal);
    private static readonly TimeSpan AuditThrottleWindow = TimeSpan.FromSeconds(60);
    private const int AuditThrottleLimit = 10_000;
    private readonly Dictionary<(string Kind, long Chat, long User), DateTimeOffset> auditThrottle = [];
    private readonly long? configuredOwner;
    private readonly PilotSettings settings;
    private readonly HashSet<long> configStaff;
    private bool capturing;
    private readonly int? mediaAccessDays;
    internal bool LogBootstrapCode { get; }
    internal Originals Originals { get; }
    private readonly TimeProvider clock;
    private readonly string statePath;
    private PilotState state;
    private PilotState? committed;
    private readonly RuntimeStore? relational;
    private readonly FileStream writerLease;
    internal string? OwnerCode { get; private set; }
    internal string DataPath { get; }

    public Pilot(PilotSettings settings, TimeProvider? clock = null, IKimiaBalances? balances = null, IKimiaPosting? posting = null)
    {
        settings.ValidateStaff();
        this.settings = settings;
        mediaAccessDays = settings.Operations.MediaAccessDays;
        LogBootstrapCode = !settings.Operations.Managed;
        appAccounts = settings.AppAccounts;
        appSimulationEnabled = settings.AppSimulationEnabled;
        matching = settings.PaymentMatching;
        trackingPatterns = CompileTrackingRules(matching);
        if (matching.SplitApprovers is { } approvers &&
            (approvers.Distinct().Count() != approvers.Length || approvers.Any(id =>
                !settings.Staff.Any(actor => actor.TelegramId == id && actor.Role is StaffRole.Owner or StaffRole.Operator))))
            throw new PilotException("مجوز تأیید تقسیم باید به کارکنان پنل با دسترسی بررسی فیش داده شود.");
        settlementDays = settings.SettlementDays;
        managerReports = settings.ManagerReports ?? new();
        managerSettings = settings.ManagerPolicy;
        managerCommandsEnabled = settings.ManagerCommandsEnabled;
        allocationEnabled = settings.AllocationEnabled;
        instructionDispatchEnabled = settings.InstructionDispatchEnabled;
        this.balances = balances;
        this.posting = posting;
        mockPostingEnabled = settings.MockPostingEnabled;
        summaryRecipients = [.. settings.SummaryRecipients ?? []];
        receiveApprovalsEnabled = settings.ReceiveApprovalsEnabled;
        receiveBanks = settings.ReceiveBanks;
        reviewPolicy = settings.ReviewQueue;
        configStaff = settings.Staff.Select(x => x.TelegramId).ToHashSet();
        configuredOwner = settings.Staff.SingleOrDefault(x => x.Role == StaffRole.Owner)?.TelegramId;
        this.clock = clock ?? TimeProvider.System;
        DataPath = settings.DataPath;
        Directory.CreateDirectory(DataPath);
        statePath = Path.Combine(DataPath, "store.json");
        Originals = new Originals(DataPath);
        writerLease = new FileStream(Path.Combine(DataPath, "store.writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            InitializeRecovery();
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
                committed = Clone(state);
            }
            ValidateStateIdentity();
            ValidateStaffDirectory();
            // AUTH-01: invalid persisted panel account/credential data fails closed; no auth behavior changes.
            PanelAccountRules.Validate(state);
            if (state.TelegramEnvelopes.FirstOrDefault() is { } envelope)
                Originals.Open(Convert.FromBase64String(envelope.Ciphertext));
            else if (state.ReceiveRequests.FirstOrDefault()?.Accounts.FirstOrDefault() is { } account)
                Originals.Open(Convert.FromBase64String(account.IdentifierEvidence));
            else if (state.Messages.FirstOrDefault(x => x.StorageDigest is not null) is { } original && Originals.Read(original) is null)
                throw new IOException("Stored original cannot be verified.");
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
            BootstrapCustomers(Customers.Concat(settings.AllocationCustomers));
            BootstrapRepresentatives();
            BootstrapMemberObservations();
            BootstrapObservedChats();
            // C11M: truly unsafe or unreadable group shapes fail closed at startup (no auto-repair). A safely
            // readable conflicting state (multiple active bindings / group rows / stale channel rows) loads
            // for read-only Owner inspection and explicit approved resolution instead.
            if (GroupRules.UnsafeState(state) is { } unsafeState) throw new PilotException(unsafeState);
            if (state.Owner is null && configuredOwner is not null)
                OwnerCode = settings.Operations.Managed ? settings.OwnerBootstrapCode : Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            // A restart cannot prove an operation in flight was delivered.
            for (var index = 0; index < state.DayNotices.Count; index++)
                if (state.DayNotices[index].Status == "sending")
                    state.DayNotices[index] = state.DayNotices[index] with { Status = "unknown" };
            for (var index = 0; index < state.ManagerReports.Count; index++)
                if (state.ManagerReports[index].Status == "sending")
                    state.ManagerReports[index] = state.ManagerReports[index] with { Status = "unknown" };
            for (int i = 0; i < state.Orders.Count; i++)
            {
                var order = state.Orders[i];
                if (order.SendStatus == "sending") order = order with { SendStatus = "unknown" };
                if (order.Cancellation is { NoticeStatus: "sending" } cancellation)
                    order = order with { Cancellation = cancellation with { NoticeStatus = "unknown" } };
                state.Orders[i] = order;
            }
            for (var index = 0; index < state.ReceiveRequests.Count; index++)
            {
                var request = state.ReceiveRequests[index];
                state.ReceiveRequests[index] = request with { Notifications = request.Notifications
                    .Select(notice => notice.Status == "sending" ? notice with { Status = "unknown" } : notice).ToArray() };
            }
            for (int i = 0; i < state.Entries.Count; i++)
                if (state.Entries[i].Delivery == "sending") state.Entries[i] = state.Entries[i] with { Delivery = "unknown" };
            foreach (var work in state.PendingTelegram.Where(x => !string.IsNullOrEmpty(x.FileId)))
                if (!state.MediaReferences.Any(x => x.MessageId == work.MessageId))
                {
                    state.MediaReferences.Add(work);
                    var row = state.Messages[work.MessageId - 1];
                    state.Messages[work.MessageId - 1] = row with { MediaState = "pending", Mime = work.Mime };
                }
            for (var index = 0; index < state.Postings.Count; index++)
                if (state.Postings[index].Delivery is { State: "sending" } delivery)
                    state.Postings[index] = state.Postings[index] with { Delivery = delivery with { State = "unknown" } };
            RecordRecoveryStart();
            // C11M: a safely readable state with group conflicts (multi active bindings or multiple group rows)
            // starts without an automatic startup rewrite so stored conflicting records stay exactly as stored.
            // Owner can inspect them read-only and resolve through the explicit approved route; startup never
            // deletes, repairs, merges or picks a winner. Ordinary audit/approval bookkeeping saves and the
            // explicit resolution (which strictly reduces conflicts) are allowed by the save guard.
            if (!GroupRules.HasBlockingInvariantViolation(state)) Save();
            OpenRecoveryIfAudited();
        }
        catch { relational?.Dispose(); writerLease.Dispose(); throw; }
    }

    // The engine addresses messages and orders by position (Id - 1); a gap would silently
    // read or overwrite the wrong row. Reject non-contiguous state before any write path runs.
    private void ValidateStateIdentity()
    {
        if (state.Messages.Any(row => row.Id <= 0) || state.Messages.Where((row, index) => row.Id != index + 1).Any() ||
            state.Orders.Where((order, index) => order.Id != index + 1).Any())
            throw new PilotException("شناسه‌های پیام یا دستور پیوسته نیستند؛ پیش از ادامه داده را تطبیق دهید.");
    }

    public void Dispose() { relational?.Dispose(); writerLease.Dispose(); }
    internal void RollbackTo(string destination) { lock (gate) { if (RecoveryHeld || relational is null) throw new PilotException("پایگاه تراکنشی فعال نیست یا بازیابی هنوز بسته است."); relational.RollbackTo(state, DataPath, destination); } }
    private static PilotState Clone(PilotState value) => JsonSerializer.Deserialize<PilotState>(JsonSerializer.Serialize(value, Json), Json)!;

    private void Save(long? updateId = null)
    {
        if (capturing) return;
        if (relational is not null)
        {
            try { relational.Save(state, DataPath, updateId); committed = Clone(state); }
            catch { state = Clone(committed!); throw; }
            return;
        }
        var violation = GroupRules.ValidateSave(state, committed);
        if (violation is not null) throw new InvalidDataException(violation);
        PanelAccountRules.Validate(state);
        var temp = statePath + ".tmp";
        if (new FileInfo(temp).LinkTarget is not null) throw new IOException("State staging path must be a regular file.");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(temp, options))
        { JsonSerializer.Serialize(file, state, Json); file.Flush(true); }
        File.Move(temp, statePath, true);
        committed = Clone(state);
    }

    internal PilotState Snapshot()
    {
        lock (gate) return JsonSerializer.Deserialize<PilotState>(JsonSerializer.Serialize(state, Json), Json)!;
    }

    internal bool StoreReady { get { lock (gate) return relational?.IsReady() ?? true; } }

    internal long TelegramOffset { get { lock (gate) return state.Offset; } }
    internal int TelegramQueueCount { get { lock (gate) return state.PendingTelegram.Count; } }

    internal TelegramJob? NextTelegramJob(bool? media = null)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var work = state.PendingTelegram.FirstOrDefault(x => (media is null || media == (x.FileId is not null))
                && (state.Messages[x.MessageId - 1].RetryAt is not { } retry || retry <= now));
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

    // No network call may run inside this boundary. Private replies are sent only after commit.
    internal string? CaptureTelegram(long update, string raw, Func<(string Disposition, string? Reply)> capture)
    {
        lock (gate)
        {
            if (RecoveryHeld) return null;
            var next = checked(update + 1);
            if (next <= state.Offset || state.TelegramEnvelopes.Any(x => x.UpdateId == StoreUnits.Id(update))) return null;
            var before = Clone(state);
            var priorLinks = links.ToArray();
            var priorEnrollments = memberEnrollments.ToArray();
            var priorApprovals = customerApprovals.ToArray();
            var priorCode = OwnerCode;
            try
            {
                (string Disposition, string? Reply) result;
                capturing = true;
                try { result = capture(); }
                catch (Exception problem) when (problem is JsonException or KeyNotFoundException or FormatException or ArgumentOutOfRangeException or InvalidOperationException)
                {
                    state = Clone(before);
                    links.Clear();
                    foreach (var link in priorLinks) links.Add(link.Key, link.Value);
                    RestoreMemberEnrollments(priorEnrollments);
                    RestoreCustomerApprovals(priorApprovals);
                    OwnerCode = priorCode;
                    result = ("invalid", null);
                }
                finally { capturing = false; }
                state.TelegramEnvelopes.Add(new(StoreUnits.Id(update), clock.GetUtcNow(),
                    Convert.ToBase64String(Originals.Seal(System.Text.Encoding.UTF8.GetBytes(raw))), result.Disposition));
                state.Offset = next;
                Save(update);
                return result.Reply;
            }
            catch
            {
                state = before;
                links.Clear();
                foreach (var link in priorLinks) links.Add(link.Key, link.Value);
                RestoreMemberEnrollments(priorEnrollments);
                RestoreCustomerApprovals(priorApprovals);
                OwnerCode = priorCode;
                throw;
            }
        }
    }

    internal string SenderDisposition(long chat, long user)
    {
        lock (gate)
        {
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chat);
            if (staff.Contains(user) || group?.Roles?.ContainsKey(user) == true) return "staff";
            if (ActiveBinding(chat) is not { } binding || !CustomerActive(binding.Customer) || group?.Members.Contains(user) != true)
                return "quarantined";
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            return state.Representatives.Any(r => r.CustomerId == profile.Id && r.TelegramUserId == user &&
                r.Status == "GRANTED" && r.Memberships.Contains(new RepresentativeMembership(chat, binding.Version))) ? "received" : "quarantined";
        }
    }

    internal void SetCustomerSender(StaffAccount actor, long chat, long user, bool enabled)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner || AppAccount.IsChannel(chat) || ActiveBinding(chat) is null)
                throw new ScopeDenied();
            var index = state.Groups.FindIndex(x => x.ChatId == chat);
            var group = state.Groups[index];
            if (user <= 0 || staff.Contains(user) || group.Roles?.ContainsKey(user) == true)
                throw new PilotException("فرستندهٔ مشتری باید شناسهٔ مستقل از کارکنان داشته باشد.");
            var binding = ActiveBinding(chat)!;
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            if (enabled)
            {
                RequireActive(profile.KimiaCode);
                if (state.Representatives.Any(x => x.CustomerId == profile.Id && x.TelegramUserId == user && x.Status == "PENDING"))
                    throw new PilotException("نماینده ثبت‌شده را از پرونده مشتری تأیید کنید.");
                var legacy = state.Representatives.FirstOrDefault(x => x.CustomerId == profile.Id && x.TelegramUserId == user && x.Status == "GRANTED");
                if (IdentityConflictFor(user, excludeRepresentativeId: legacy?.Id ?? Guid.Empty))
                    throw new PilotException(MemberIdentityConflictMessage);
            }
            var members = group.Members.Where(x => x != user).ToList();
            if (enabled) members.Add(user);
            SaveSecurity(() =>
            {
                state.Groups[index] = group with { Members = members };
                RecordLegacyRepresentative(profile, binding, user, enabled, actor.TelegramId);
                Log("customer_sender", chat, null, $"actor={actor.TelegramId};sender={user};enabled={enabled}");
            });
        }
    }

    private static bool OwnerCodeMatches(string expected, string supplied)
    {
        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expected);
        var suppliedBytes = System.Text.Encoding.UTF8.GetBytes(supplied);
        return expectedBytes.Length == suppliedBytes.Length && CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }

    internal bool TryOwn(long user, string code)
    {
        lock (gate)
        {
            if (state.Owner is not null || configuredOwner != user || OwnerCode is not { } expected || !OwnerCodeMatches(expected, code)) return false;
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

    internal string[] CustomerCodes { get { lock (gate) return state.CustomerProfiles.Select(x => x.KimiaCode).Order(StringComparer.Ordinal).ToArray(); } }

    internal bool IsOwner(long actor)
    {
        lock (gate)
        {
            if (configuredOwner == actor && state.Owner == actor) return true;
            // AUTH-02: an in-memory panel session whose single selected role is Owner for an active
            // Owner-primary panel account is authorized as Owner. Synthetic in-memory actor keys are
            // negative and belong to no Telegram/config identity; revoked/expired sessions are removed.
            // APR-02B: the Owner/admin gate revalidates the live account and credential (version and
            // forced password change) exactly like request session resolution, so a rotated/revoked
            // credential or a pending forced change can never keep Owner authority inside a handler.
            if (!panelSessionIdsByActorKey.TryGetValue(actor, out var sessionId) ||
                !panelSessionsById.TryGetValue(sessionId, out var session) ||
                session.Role != StaffRole.Owner || clock.GetUtcNow() >= session.ExpiresAt) return false;
            var (account, credential) = PanelCredentialFor(session.AccountId);
            return account is { Active: true } && account.Version == session.AccountVersion &&
                account.PrimaryRole == StaffRole.Owner && PanelRoleAuthorized(account, StaffRole.Owner) &&
                credential is not null && credential.Version == session.CredentialVersion && !credential.MustChangePassword;
        }
    }

    // APR-02B — Owner/admin approval gate migration. Revalidates a challenge's recorded in-panel
    // requester against the live in-memory session, active account, account/credential version,
    // authorized selected role and forced-change state. The approval adapter uses this so an
    // Owner/admin gate challenge is issued and consumed only while the requesting panel session is
    // still live and authorized; legacy 64-character key requesters never carry a requester record.
    internal bool PanelApprovalRequesterLive(CustomerApprovalRequester requester)
    {
        lock (gate)
        {
            if (!panelSessionsById.TryGetValue(requester.SessionId, out var session) ||
                session.AccountId != requester.AccountId || session.Role != requester.Role ||
                clock.GetUtcNow() >= session.ExpiresAt ||
                !panelSessionIdsByActorKey.TryGetValue(session.ActorKey, out var mapped) || mapped != session.Id) return false;
            var (account, credential) = PanelCredentialFor(session.AccountId);
            return account is { Active: true } && account.Version == session.AccountVersion &&
                credential is not null && credential.Version == session.CredentialVersion &&
                !credential.MustChangePassword && PanelRoleAuthorized(account, session.Role);
        }
    }

    // APR-02B rev4.21 (owner-approved narrow ownership correction): the existing authorized
    // Owner-role panel session is accepted by the legacy-only Owner/admin actor guards in the owned
    // handler files (allocation criteria settings, credit ceiling confirm, Owner-role review
    // queue/split/timing, receive requests, instruction dispatch). It reuses the unchanged legacy
    // actor check (IsCurrentActor) and the existing live in-panel session validation
    // (IsCurrentPanelSessionActor + IsOwner: live session, active account, account/credential
    // version, authorized Owner role, no forced password change). No other panel role
    // (Manager/Operator/Accountant/Support) and no legacy key fallback is added; those remain
    // legacy-only (APR-03).
    internal bool IsOwnerPanelSession(StaffAccount actor) =>
        actor.Role == StaffRole.Owner && IsOwner(actor.TelegramId) && IsCurrentPanelSessionActor(actor);

    internal bool IsCurrentOwnerAdminActor(StaffAccount actor) =>
        IsCurrentActor(actor) || IsOwnerPanelSession(actor);

    private BindingVersion? ActiveBinding(long chat) =>
        AppAccount.IsChannel(chat) ? AppChannel(chat) is { } account ? AppBinding(account) : null :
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
        if (AppAccount.IsChannel(chat))
            return actor.Role == StaffRole.Operator && required is null or StaffRole.Operator &&
                AppChannel(chat)?.ReviewOperators?.Contains(actor.TelegramId) == true;
        // AUTH-04: a panel-session Operator/Accountant resolves object access only through the
        // explicit panel-account GroupScope on a known group; no implicit all-groups scope, no
        // Telegram-keyed group-role fallback and no app-channel scope bypass.
        if (actor.PanelAccountId is not null)
            return TryPanelAccountForActor(actor, out var panelAccount) &&
                (required is null || actor.Role == required) &&
                (panelAccount.GroupScope?.Contains(chat) ?? false) &&
                state.Groups.Any(group => group.ChatId == chat);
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
            copy.PaymentClaims.Clear();
            copy.PaymentShares.Clear();
            copy.Postings.Clear();
            copy.NonPaymentReports.Clear();
            for (var index = 0; index < copy.Orders.Count; index++)
            {
                var order = copy.Orders[index];
                if (!IsOwner(actor.TelegramId))
                {
                    var cancellation = order.Cancellation;
                    copy.Orders[index] = order = order with
                    {
                        QueuedBy = null,
                        Cancellation = cancellation is null ? null : cancellation with { Evidence = null, Reason = "", RequestedBy = 0, VerifiedBy = null }
                    };
                }
                if (order.ReceiveRequestId is int requestId)
                {
                    var mask = copy.ReceiveRequests.FirstOrDefault(request => request.Id == requestId)?.Accounts
                        .FirstOrDefault(account => account.Version == order.AccountVersion)?.Mask ?? "••••";
                    copy.Orders[index] = order with { Destination = mask };
                }
            }
            copy.Activity.RemoveAll(item => item.Kind.StartsWith("dossier_", StringComparison.Ordinal));
            if (!IsOwner(actor.TelegramId))
            {
                copy.ReleaseFlags.Clear();
                copy.ReleaseEvents.Clear();
                copy.ShadowDecisions.Clear();
            }
            if (IsOwner(actor.TelegramId)) return copy;
            copy.ReceiveRequests.RemoveAll(request => !copy.Messages.Any(row => row.Id == request.MessageId && ReviewScope(actor, row)));
            copy.Orders.RemoveAll(order => !CanRead(actor, order));
            var evidence = copy.Messages.Where(row => CanRead(actor, row, null)).Select(row => row.Id).ToHashSet();
            var orders = copy.Orders.Select(order => order.Id).ToHashSet();
            copy.Entries.RemoveAll(entry => !evidence.Contains(entry.MessageId) || !orders.Contains(entry.OrderId));
            copy.Messages.RemoveAll(row => !CanRead(actor, row));
            copy.DayClosures.Clear();
            copy.DayNotices.Clear();
            copy.ManagerReports.Clear();
            copy.ReminderDays.Clear();
            copy.TimingCases.RemoveAll(item => !evidence.Contains(item.MessageId));
            var caseIds = copy.TimingCases.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            copy.ExtraLedger.RemoveAll(item => !caseIds.Contains(item.CaseId));
            copy.Groups.Clear();
            copy.ArchivedGroups.Clear();
            copy.ObservedChats.Clear();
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

    private void SaveSecurity(Action mutation, long? updateId = null)
    {
        var before = Clone(state);
        try { mutation(); Save(updateId); }
        catch { state = before; throw; }
    }

    internal string LinkCode(StaffAccount actor, string? customer, long chat)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            customer = (CustomerByCode(customer) ?? throw new PilotException("مشتری موردنظر یافت نشد.")).KimiaCode;
            RequireActive(customer);
            EnsureFreeGroup(customer, chat);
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
                challenge.Actor != sender || challenge.Expires <= clock.GetUtcNow() || ActiveBinding(challenge.ChatId) is not null || !CustomerActive(challenge.Customer))
                return null;
            // C11M: single active group per customer — a pending legacy link code cannot bind a second group
            // or bypass an unresolved conflict. Rejected without state change.
            if (GroupRules.HasActiveBinding(state.Bindings, challenge.Customer) || GroupConflictsFor(challenge.Customer).Count > 0) return null;
            Group? group = null;
            SaveSecurity(() => group = AddBinding(challenge.Customer, challenge.ChatId, "", sender));
            links.Remove(code);
            return group;
        }
    }

    // F-05: bound durable audit writes caused by unauthorized Telegram input to one per
    // (kind, chat, sender) per 60 s. In-memory only; callers hold lock (gate).
    private bool AllowAuditWrite(string kind, long chat, long user)
    {
        var now = clock.GetUtcNow();
        var key = (kind, chat, user);
        if (auditThrottle.TryGetValue(key, out var last) && now - last < AuditThrottleWindow) return false;
        if (auditThrottle.Count > AuditThrottleLimit) auditThrottle.Clear();
        auditThrottle[key] = now;
        return true;
    }

    private void ResetAuditThrottle(long chat, long user)
    {
        auditThrottle.Remove(("authorization_denied", chat, user));
        auditThrottle.Remove(("intake_quarantine", chat, user));
    }

    internal void RejectCommand(long chat, long sender, long message)
    {
        lock (gate)
        {
            if (!AllowAuditWrite("authorization_denied", chat, sender)) return;
            SaveSecurity(() => Log("authorization_denied", chat, message, $"actor={sender}"));
        }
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
            if (AppAccount.IsChannel(chat)) throw new ScopeDenied();
            var binding = ActiveBinding(chat) ?? throw new ScopeDenied();
            // C11M: explicit disconnect archives the full Group snapshot (Reason="revoke") and frees the
            // customer's single-active slot in the same transaction; binding history is retained.
            // C11F: every removed live Group row is archived in full, even when an earlier lifecycle snapshot
            // exists for the same chat/customer (append-only history); idempotency applies only when the
            // live row is already missing.
            var now = clock.GetUtcNow();
            var groupIndex = state.Groups.FindIndex(x => x.ChatId == chat && x.Customer == binding.Customer);
            var archived = state.ArchivedGroups.Any(a => a.Group.ChatId == chat && a.Group.Customer == binding.Customer);
            if (groupIndex < 0 && !archived)
                throw new PilotException("رکورد گروه برای این اتصال فعال یافت نشد؛ ابتدا تعارض اتصال گروه را بررسی کنید.");
            SaveSecurity(() =>
            {
                state.Bindings[state.Bindings.IndexOf(binding)] = binding with { RevokedAt = now };
                Log("group_revoke", chat, null, $"actor={actor.TelegramId};version={binding.Version}");
                if (groupIndex >= 0)
                {
                    var group = state.Groups[groupIndex];
                    state.Groups.RemoveAt(groupIndex);
                    var snapshot = new ArchivedGroup(Guid.NewGuid(), group, now, actor.TelegramId, "revoke");
                    state.ArchivedGroups.Add(snapshot);
                    Log("group_archived", chat, null, $"actor={actor.TelegramId};customer={group.Customer};reason=revoke;archive={snapshot.Id:D}");
                }
            });
        }
    }

    internal Group Allow(StaffAccount actor, long chat, long user, StaffRole? role)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            if (AppAccount.IsChannel(chat) || user <= 0 || role is { } value && value is not (StaffRole.Operator or StaffRole.Accountant) || ActiveBinding(chat) is null)
                throw new PilotException("گروه، شناسه یا نقش معتبر نیست.");
            var index = state.Groups.FindIndex(x => x.ChatId == chat);
            var group = state.Groups[index];
            var binding = ActiveBinding(chat)!;
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            if (role is not null && state.Representatives.Any(r => r.TelegramUserId == user && r.Status != "REVOKED"))
                throw new PilotException("نماینده مشتری نمی‌تواند نقش کارمند داشته باشد.");
            var roles = group.Roles is null ? [] : new Dictionary<long, StaffRole>(group.Roles);
            var members = group.Members.ToList();
            if (role is { } grant) { roles[user] = grant; if (!members.Contains(user)) members.Add(user); }
            else { roles.Remove(user); members.Remove(user); }
            var updated = group with { Members = members, Roles = roles };
            SaveSecurity(() =>
            {
                state.Groups[index] = updated;
                if (role is null && group.Roles?.ContainsKey(user) != true)
                    RecordLegacyRepresentative(profile, binding, user, false, actor.TelegramId);
                Log("membership_change", chat, null, $"actor={actor.TelegramId};member={user};role={role}");
            });
            return updated;
        }
    }

    internal Incoming? AddIncoming(long chat, long message, long sender, string kind, string text,
        DateTimeOffset sent, long? reply, string? fileId, string extension, string? replyText, long? updateId = null, string? title = null, string? mime = null, string? evidence = null)
    {
        lock (gate)
        {
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chat);
            var binding = ActiveBinding(chat);
            if (AppAccount.IsChannel(chat) || group is null || binding is null || !CustomerActive(binding.Customer) || configuredOwner is null || state.Owner != configuredOwner ||
                (!IsOwner(sender) && SenderDisposition(chat, sender) != "received")) return null;
            if (state.Messages.Any(x => x.ChatId == chat && x.MessageId == message)) return null;
            if (ReleaseStageState(chat, "intake") == "disabled")
            {
                SaveSecurity(() => Log("release_intake_blocked", chat, message, "stage=intake;state=disabled"));
                return null;
            }
            var order = state.Orders.FirstOrDefault(x => !x.Quarantined && x.PayerChat == chat && x.PayerBinding == binding.Version && reply is long replyId && x.MatchesInstructionReply(replyId));
            var question = state.Activity.LastOrDefault(x => x.Kind == "question" && x.Chat == chat && x.Message == reply);
            var questionSource = question?.RelatedSourceId is int sourceId
                && state.Messages.Any(x => x.Id == sourceId && x.ChatId == chat && x.Binding == binding.Version)
                ? (int?)sourceId : null;
            var orphan = reply is not null && order is null && questionSource is null
                && !state.Messages.Any(x => x.ChatId == chat && x.MessageId == reply && x.Binding == binding.Version);
            var row = new Incoming(state.Messages.Count + 1, chat, message, sender, group.Customer, kind, text, sent,
                "live", "received", OrderId: order?.Id, Binding: binding.Version, ReceivedAt: capturing ? clock.GetUtcNow() : null,
                ReplyTo: reply, QuestionSourceId: questionSource, Hint: orphan ? "پیام مرجع پیدا نشد؛ ارتباط را بررسی کنید." : null,
                Source: "telegram", MediaState: fileId is null ? null : "pending", Mime: mime);
            var groupIndex = state.Groups.IndexOf(group);
            if (!string.IsNullOrWhiteSpace(title)) state.Groups[groupIndex] = group with { Title = title };
            state.Messages.Add(row);
            if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, 0, StoreUnits.Id(sourceUpdate), evidence ?? JsonSerializer.Serialize(row, Json)));
            var work = new TelegramWork(row.Id, fileId, extension, replyText, mime);
            state.PendingTelegram.Add(work);
            if (fileId is not null) state.MediaReferences.Add(work);
            Log(kind, chat, message, "دریافت شد");
            try { Save(updateId); }
            catch
            {
                if (relational is not null) throw;
                if (updateId is not null) state.Revisions.RemoveAt(state.Revisions.Count - 1);
                state.Groups[groupIndex] = group;
                state.Messages.RemoveAt(state.Messages.Count - 1);
                state.PendingTelegram.RemoveAt(state.PendingTelegram.Count - 1);
                if (fileId is not null) state.MediaReferences.RemoveAt(state.MediaReferences.Count - 1);
                state.Activity.RemoveAt(state.Activity.Count - 1);
                throw;
            }
            // An accepted message proves the sender is authorized now; a later unauthorized
            // event (for example after access is revoked) is a new access-transition violation
            // that must still be audited. Unauthorized senders never reach this point.
            ResetAuditThrottle(chat, sender);
            return row;
        }
    }

    internal Task<T> StartTelegramWork<T>(TelegramJob job, Func<Task<T>> start)
    {
        lock (gate)
        {
            if (RecoveryHeld || !IsCurrentJob(job) || !JobPermitted(job.Message)) throw new ScopeDenied();
            return start();
        }
    }

    internal void QuarantineTelegram(long chat, long sender, long id)
    {
        lock (gate)
        {
            if (!AllowAuditWrite("intake_quarantine", chat, sender)) return;
            SaveSecurity(() => Log("intake_quarantine", chat, id, "sender_scope"));
        }
    }

    internal bool CheckTelegramJob(TelegramJob job)
    {
        lock (gate) return IsCurrentJob(job) && JobPermitted(job.Message);
    }

    private bool IsCurrentJob(TelegramJob job) =>
        state.PendingTelegram.Contains(job.Work) && state.Messages[job.Message.Id - 1] == job.Message;

    private bool JobPermitted(Incoming row) =>
        row.Mode == "app" ? row.AppSource is not null && AppAccount.IsChannel(row.ChatId) && Bound(row.ChatId, row.Customer, row.Binding) :
        row.Mode == "manual" ? !AppAccount.IsChannel(row.ChatId) && Bound(row.ChatId, row.Customer, row.Binding) :
        Bound(row.ChatId, row.Customer, row.Binding) &&
        (row.ReceivedAt is null || SenderDisposition(row.ChatId, row.Sender) == "received");

    internal void StopInvalidJob(TelegramJob job)
    {
        lock (gate)
        {
            if (!IsCurrentJob(job) || JobPermitted(job.Message)) return;
            SaveSecurity(() =>
            {
                var row = job.Message;
                state.Messages[row.Id - 1] = row with { Quarantined = true, Status = "quarantined", MediaState = row.MediaState is null ? null : "quarantined" };
                state.PendingTelegram.Remove(job.Work);
                Log("intake_quarantine", row.ChatId, row.MessageId, "scope");
            });
        }
    }

    internal void FailMedia(TelegramJob job, string failure, bool transient)
    {
        lock (gate)
        {
            if (RecoveryHeld || !IsCurrentJob(job) || !JobPermitted(job.Message)) return;
            var row = job.Message;
            var attempt = checked(row.Attempts + 1);
            DateTimeOffset? retry = transient && attempt < 3 ? clock.GetUtcNow().AddSeconds(2 * attempt) : null;
            SaveSecurity(() =>
            {
                state.Messages[row.Id - 1] = row with
                {
                    Attempts = attempt, RetryAt = retry, Failure = failure, MediaState = retry is null ? "failed" : "retry",
                    Status = "review", Hint = "دریافت فایل انجام نشد. وضعیت و تلاش دوباره را بررسی کنید."
                };
                if (retry is null) state.PendingTelegram.Remove(job.Work);
                Log("media_failure", row.ChatId, row.MessageId, failure);
            });
        }
    }

    internal void RetryMedia(StaffAccount actor, int id)
    {
        WithMessage(actor, id, row =>
        {
            var work = state.MediaReferences.SingleOrDefault(x => x.MessageId == row.Id);
            if (row.MediaState != "failed" || work is null || row.Quarantined || !JobPermitted(row))
                throw new PilotException("این پیوست برای تلاش دوباره آماده نیست.");
            SaveSecurity(() =>
            {
                state.Messages[id - 1] = row with { RetryAt = null, Attempts = 0, Failure = null, MediaState = "pending", Status = "received" };
                state.PendingTelegram.Add(work);
                Log("media_retry", row.ChatId, row.MessageId, $"actor={actor.TelegramId}");
            });
            return true;
        });
    }

    internal Incoming Import(StaffAccount actor, ManualInput input)
    {
        lock (gate)
        {
            if (AppAccount.IsChannel(input.ChatId) || !Bound(input.ChatId, input.Customer, ActiveBinding(input.ChatId)?.Version ?? 0) || !HasRole(actor, input.ChatId, StaffRole.Operator))
                throw new ScopeDenied();
            RequireActive(input.Customer);
            if (string.IsNullOrWhiteSpace(input.Source) || input.Source.Length > 250 ||
                input.Text?.Length > 16000 || input.SentAt == default ||
                (string.IsNullOrWhiteSpace(input.Text) && input.ContentBase64 is null))
                throw new PilotException("منبع، مشتری، زمان اصلی و متن یا فایل را وارد کنید.");
            var id = state.Messages.Count + 1;
            SavedOriginal? file = null;
            if (input.ContentBase64 is not null)
            {
                if (input.ContentBase64.Length > (Originals.Limit + 2) / 3 * 4)
                    throw new PilotException("فایل از ۸ مگابایت بزرگ‌تر است.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(input.ContentBase64); }
                catch (FormatException) { throw new PilotException("فایل دستی قابل خواندن نیست."); }
                file = Originals.Store(id, Originals.Extension(input.Mime), bytes);
            }
            var row = new Incoming(id, input.ChatId, 0, actor.TelegramId, input.Customer, file is null ? "text" : "document",
                input.Text ?? "", input.SentAt, "manual", "review", File: file?.Name, Digest: file?.Digest,
                Binding: ActiveBinding(input.ChatId)!.Version, ReceivedAt: clock.GetUtcNow(), Source: input.Source,
                Intent: "unclear", Hint: "مدرک دستی برای بررسی ثبت شد.", MediaState: file is null ? null : "stored",
                MediaBytes: file?.Bytes, Mime: file is null ? null : input.Mime, StorageDigest: file?.StorageDigest);
            SaveSecurity(() =>
            {
                state.Messages.Add(row);
                state.Revisions.Add(new(id, 0, $"manual:{id}", JsonSerializer.Serialize(row, Json)));
                Log("manual_import", input.ChatId, null, $"actor={actor.TelegramId};id={id}");
            });
            return row;
        }
    }

    internal bool CompleteTelegram(TelegramJob job, string intent, string hint, SavedOriginal? file, string? raw, MessageProposal? proposal = null, ReceiptReading? reading = null)
    {
        lock (gate)
        {
            if (RecoveryHeld || !IsCurrentJob(job) || !JobPermitted(job.Message)) return false;
            if (reading is not null && (file is null || reading.AttachmentId != job.Message.Id ||
                reading.SourceRevision != job.Message.Revision || reading.OriginalDigest != file.Digest))
                throw new PilotException("نسخهٔ خوانش با اصل فایل منطبق نیست.");
            if (job.Message.Kind == "text" && job.Message.OrderId is not null && intent == "receipt")
            {
                intent = "unclear";
                hint = "متن به دستور مرتبط است. برای ثبت سند اصل فیش لازم است.";
            }
            Analyse(job.Message.Id, intent, hint, file?.Name, file?.Digest, raw, file, proposal, reading: reading);
            return true;
        }
    }

    internal void Analyse(int id, string intent, string hint, string? file, string? digest, string? raw, SavedOriginal? original = null, MessageProposal? proposal = null, bool reanalysis = false, ReceiptReading? reading = null)
    {
        lock (gate)
        {
            var index = state.Messages.FindIndex(x => x.Id == id);
            var item = state.Messages[index];
            var duplicate = digest is not null && state.Messages.Any(x => x.Id != id && x.Digest == digest);
            var status = item.Status == "extra" ? "extra" : duplicate ? "duplicate" : intent == "ordinary" &&
                (item.Status == "ignored" || item.Status == "received" && item.Hint is null) ? "ignored" : "review";
            var proposals = item.Proposals ?? [];
            state.Messages[index] = item with { Intent = intent, Hint = item.Status == "received" && item.Hint is not null && item.Failure is null ? item.Hint + " " + hint : hint,
                File = file, Digest = digest, Raw = raw, Status = status, RetryAt = null,
                MediaState = original is null ? item.MediaState : "stored", MediaBytes = original?.Bytes ?? item.MediaBytes,
                StorageDigest = original?.StorageDigest ?? item.StorageDigest, Failure = null,
                Attempts = original is null ? item.Attempts : checked(item.Attempts + 1),
                ReceiptReadings = reading is null ? item.ReceiptReadings : AppendReceipt(item, reading),
                Proposals = proposal is null ? item.Proposals : [.. proposals, proposal with { Version = checked(proposals.Length + 1) }] };
            var pendingIndex = reanalysis ? -1 : state.PendingTelegram.FindIndex(work => work.MessageId == id);
            var pending = pendingIndex >= 0 ? state.PendingTelegram[pendingIndex] : null;
            if (pendingIndex >= 0) state.PendingTelegram.RemoveAt(pendingIndex);
            Log("analysis", item.ChatId, item.MessageId, status);
            var timingCases = state.TimingCases.ToArray();
            var extra = state.ExtraLedger.ToArray();
            try
            {
                RecordReceiptTiming(state.Messages[index]);
                Save();
            }
            catch
            {
                if (relational is not null) throw;
                state.TimingCases.Clear();
                state.TimingCases.AddRange(timingCases);
                state.ExtraLedger.Clear();
                state.ExtraLedger.AddRange(extra);
                state.Messages[index] = item;
                if (pending is not null) state.PendingTelegram.Insert(pendingIndex, pending);
                state.Activity.RemoveAt(state.Activity.Count - 1);
                throw;
            }
        }
    }

    private static ReceiptReading[] AppendReceipt(Incoming row, ReceiptReading reading)
    {
        var history = row.ReceiptReadings ?? [];
        var version = checked(history.Length + 1);
        var pages = reading.Pages.Select(page => page with
        {
            Slips = page.Slips.Select(slip => slip with
            {
                Evidence = slip.Evidence.Select(field => field with { Version = version }).ToArray()
            }).ToArray()
        }).ToArray();
        return [.. history, reading with { Version = version, Pages = pages }];
    }

    internal (Incoming Row, byte[] Bytes) ReceiptForAnalysis(StaffAccount actor, int id)
    {
        return WithMessage(actor, id, row =>
        {
            if (row.Edited || row.Quarantined || row.Status == "booked" || state.Entries.Any(entry => entry.MessageId == row.Id) ||
                row.Kind is not ("photo" or "document") || row.Digest is null)
                throw new PilotException("اصل این فیش برای خواندن دوباره در دسترس نیست.");
            return (row, Originals.Read(row) ?? throw new PilotException("اصل فایل قابل بازیابی نیست."));
        });
    }

    internal ReceiptReading SaveReceiptAnalysis(StaffAccount actor, Incoming original, ReceiptReading reading)
    {
        return WithMessage(actor, original.Id, row =>
        {
            if (row != original || row.Edited || row.Quarantined || row.Status == "booked" ||
                state.Entries.Any(entry => entry.MessageId == row.Id) || row.Id != reading.AttachmentId || row.Digest != reading.OriginalDigest || row.Revision != reading.SourceRevision)
                throw new PilotException("در زمان خواندن، وضعیت مدرک تغییر کرد.");
            var versions = AppendReceipt(row, reading);
            SaveSecurity(() =>
            {
                InvalidatePaymentClaims(row.Id, null, "receipt_reading_changed", StoreUnits.Id(actor.TelegramId),
                    clock.GetUtcNow(), (long)versions[^1].Version << 32);
                state.Messages[row.Id - 1] = row with { ReceiptReadings = versions };
                RecordReceiptTiming(state.Messages[row.Id - 1]);
                Log("receipt_analysis", row.ChatId, row.MessageId, reading.Outcome);
            });
            return versions[^1];
        });
    }

    internal AnalysisSource ProposalInput(Incoming row)
    {
        lock (gate)
        {
            var context = row.ReplyTo is long reply && row.Mode == "live"
                ? state.Messages.FirstOrDefault(x => x.ChatId == row.ChatId && x.MessageId == reply &&
                    x.Mode == "live" && x.Binding == row.Binding && x.Customer == row.Customer &&
                    x.Id != row.Id && !x.Quarantined && !x.Edited && JobPermitted(x))
                : null;
            var replyAllowed = row.ReplyTo is not null &&
                (context is not null || row.OrderId is not null || row.QuestionSourceId is not null);
            var chat = StoreUnits.Id(row.ChatId);
            ProposalReply? reference = replyAllowed && row.ReplyTo is long id
                ? new(chat, StoreUnits.Id(id), context?.Id, context?.Revision) : null;
            return new(new(row.Id, row.Revision, chat, StoreUnits.Id(row.MessageId)), row.Text,
                row.SentAt, reference, context?.Text);
        }
    }

    private bool CanReanalyse(Incoming row) =>
        row.Mode != "app" && row.Kind == "text" && !row.Quarantined && !row.Edited && (row.Status is "review" or "ignored")
        && !string.IsNullOrWhiteSpace(row.Text) && (row.Mode != "live" || JobPermitted(row))
        && !state.Orders.Any(x => x.SourceId == row.Id) && !state.Entries.Any(x => x.MessageId == row.Id);

    internal Incoming TextForAnalysis(int id)
    {
        lock (gate)
        {
            var row = state.Messages.FirstOrDefault(x => x.Id == id && CanReanalyse(x));
            return row ?? throw new PilotException("این پیام متنی برای تحلیل دوباره در دسترس نیست.");
        }
    }

    internal MessageProposal SaveTextAnalysis(Incoming original, MessageProposal proposal)
    {
        lock (gate)
        {
            var index = state.Messages.FindIndex(x => x.Id == original.Id);
            if (index < 0 || state.Messages[index] != original || !CanReanalyse(state.Messages[index]))
                throw new PilotException("در زمان تحلیل، وضعیت پیام تغییر کرد. پرونده را دوباره بررسی کنید.");
            var intent = proposal.Outcome == "parsed" ? proposal.Intent : original.Intent ?? "unclear";
            var hint = proposal.Hint;
            if (original.OrderId is not null && intent == "receipt")
            {
                intent = "unclear";
                hint = "متن به دستور مرتبط است. برای ثبت سند اصل فیش لازم است.";
            }
            Analyse(original.Id, intent, hint, original.File, original.Digest, original.Raw, proposal: proposal, reanalysis: true);
            return state.Messages[index].Proposals![^1];
        }
    }

    internal bool MarkEdited(long chat, long message, long sender, long? updateId = null, string? evidence = null)
    {
        lock (gate)
        {
            var i = state.Messages.FindIndex(x => x.ChatId == chat && x.MessageId == message && x.Sender == sender);
            if (i < 0) return false;
            var row = state.Messages[i];
            if (!Bound(chat, row.Customer, row.Binding) ||
                (!IsOwner(sender) && !state.Groups.Any(group => group.ChatId == chat && group.Members.Contains(sender)))) return false;
            if (updateId is long edit && state.Revisions.Any(x => x.InboxId == row.Id && x.UpdateId == StoreUnits.Id(edit))) return false;
            var revision = updateId is null ? row.Revision : checked(row.Revision + 1);
            SaveSecurity(() =>
            {
                state.Messages[i] = row with { Edited = true, Revision = revision };
                if (updateId is long sourceUpdate) state.Revisions.Add(new(row.Id, revision, StoreUnits.Id(sourceUpdate), evidence ?? ""));
                for (var index = 0; index < state.Orders.Count; index++)
                    if (state.Orders[index] is { } order && order.SourceId == row.Id)
                        state.Orders[index] = order with { EvidenceChanged = true,
                            NotificationReviewPending = order.NotificationReviewPending ||
                                order.PayerChat is not null && order.MayHaveReachedPayer };
                for (var index = 0; index < state.Entries.Count; index++)
                    if (state.Entries[index].MessageId == row.Id)
                        state.Entries[index] = state.Entries[index] with { EvidenceChanged = true };
                for (var index = 0; index < state.ReceiveRequests.Count; index++)
                {
                    var request = state.ReceiveRequests[index];
                    if (request.MessageId == row.Id && request.Status != "cancelled")
                        state.ReceiveRequests[index] = HoldReceiveRequest(request, "source_changed", StoreUnits.Id(sender), clock.GetUtcNow());
                }
                Log("edited", chat, message, "ویرایش ثبت شد. داده قبلی حفظ شد.");
                InvalidatePaymentClaims(row.Id, null, "source_edited", StoreUnits.Id(sender), clock.GetUtcNow(),
                    row.Reviews?.Select(r => r.Version).DefaultIfEmpty().Max() ?? 0);
            }, updateId);
            return true;
        }
    }

    internal Task ConfirmReceipt(Incoming row, Func<Task> send)
    {
        lock (gate) return !RecoveryHeld && row.Mode == "live" && !AppAccount.IsChannel(row.ChatId) && JobPermitted(row) ? send() : Task.CompletedTask;
    }

    internal void OrderSent(int id, long? message, string status)
    {
        lock (gate)
        {
            var i = state.Orders.FindIndex(x => x.Id == id && !x.Quarantined && x.SendStatus == "sending");
            if (i < 0) throw new PilotException("تلاش ارسال فعال برای این دستور پیدا نشد.");
            var order = state.Orders[i];
            SaveSecurity(() =>
            {
                state.Orders[i] = order with { TelegramMessage = message, SendStatus = status };
                var requestIndex = state.ReceiveRequests.FindIndex(request => request.Id == order.ReceiveRequestId);
                if (requestIndex >= 0)
                {
                    var request = state.ReceiveRequests[requestIndex];
                    state.ReceiveRequests[requestIndex] = request with { Notifications = request.Notifications
                        .Select(notice => notice.OrderId == id ? notice with { TelegramMessage = message, Status = status } : notice).ToArray() };
                }
                Log("order_delivery", order.PayerChat, message, status);
            });
        }
    }

    internal object AddOfflineSample()
    {
        lock (gate)
        {
            var existing = state.Messages.FirstOrDefault(x => x.Mode == "sample" && !x.Quarantined);
            if (existing is not null) return new { existing.Id };
            var id = state.Messages.Count + 1;
            var sent = clock.GetUtcNow();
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
            return state.Messages.FirstOrDefault(x => x.Id == id && !x.Quarantined && !x.Edited && x.Mode == "live" && x.Status == "review" && JobPermitted(x))
                ?? throw new PilotException("این پیام قابل پیگیری در گروه نیست.");
        }
    }

    internal void QuestionSent(long chat, long message, int source)
    {
        lock (gate)
        {
            Log("question", chat, message, "ارسال شد", source);
            Save();
        }
    }

    private void Log(string kind, long? chat, long? message, string outcome, int? relatedSource = null) =>
        state.Activity.Add(new(clock.GetUtcNow(), kind, chat, message, outcome, relatedSource));
}
