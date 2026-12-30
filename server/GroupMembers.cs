using System.Security.Cryptography;
using System.Text.Json;

sealed record GroupMemberObservation(long ChatId, long UserId, string? FirstName, string? LastName, string? Username, bool IsBot,
    string Source, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? JoinedAt, DateTimeOffset? LeftAt,
    int MessageCount, string Status, DateTimeOffset? FlaggedAt = null, long? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);
sealed record GroupMemberEvent(Guid Id, long ChatId, long UserId, string Kind, DateTimeOffset At,
    long? AcknowledgedBy = null, DateTimeOffset? AcknowledgedAt = null);
sealed record MemberEnrollment(long ChatId, DateTimeOffset Expires);
sealed record MemberEnrollmentPrompt(string Code, DateTimeOffset Expires)
{
    public string Command => "/member " + Code;
}

sealed partial class Pilot
{
    private readonly Dictionary<string, MemberEnrollment> memberEnrollments = new(StringComparer.Ordinal);

    private void RestoreMemberEnrollments(KeyValuePair<string, MemberEnrollment>[] before)
    {
        memberEnrollments.Clear();
        foreach (var item in before) memberEnrollments.Add(item.Key, item.Value);
    }

    private static string? MemberText(JsonElement value, string name) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(item.GetString()) ? item.GetString()!.Trim() : null;

    private static string? MemberName(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // C11H (Q-39): Telegram ChatMemberRestricted carries is_member; only JSON boolean true means the
    // user is currently a member. false, missing or malformed values are conservatively treated as
    // not currently a member (never fabricating membership).
    private static bool RestrictedIsMember(JsonElement member) =>
        member.ValueKind == JsonValueKind.Object &&
        member.TryGetProperty("is_member", out var isMember) && isMember.ValueKind == JsonValueKind.True;

    // Existing access data is only materialized as observations; no authorization is derived from it.
    private void BootstrapMemberObservations()
    {
        var now = clock.GetUtcNow();
        foreach (var binding in state.Bindings.Where(x => x.RevokedAt is null).ToArray())
        {
            if (AppAccount.IsChannel(binding.ChatId)) continue;
            var group = state.Groups.FirstOrDefault(x => x.ChatId == binding.ChatId);
            // C11M: load/bootstrap never repairs or invents group records; a binding whose group row is
            // missing stays exactly as stored and is reported by the explicit conflict/consistency handling.
            if (group is null) continue;
            foreach (var user in group.Members)
                AddLegacyObservation(binding.ChatId, user, null, null, null, now);
            foreach (var user in staff)
                AddLegacyObservation(binding.ChatId, user, null, null, null, now);
            if (group.Roles is not null)
                foreach (var user in group.Roles.Keys)
                    AddLegacyObservation(binding.ChatId, user, null, null, null, now);
            var profile = state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == binding.Customer);
            if (profile?.TelegramUserId is long profileUser)
                AddLegacyObservation(binding.ChatId, profileUser, profile.FirstName, profile.LastName, profile.TelegramUsername, now);
        }
        foreach (var representative in state.Representatives.Where(x => x.Status == "GRANTED" && x.TelegramUserId > 0))
            foreach (var membership in representative.Memberships)
            {
                var binding = ActiveBinding(membership.ChatId);
                if (binding is null || AppAccount.IsChannel(membership.ChatId) || binding.Version != membership.BindingVersion) continue;
                AddLegacyObservation(membership.ChatId, representative.TelegramUserId, representative.FullName, null, null, now);
            }
    }

    private void AddLegacyObservation(long chatId, long userId, string? firstName, string? lastName, string? username, DateTimeOffset now)
    {
        if (userId <= 0 || chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null) return;
        if (state.GroupMembers.Any(x => x.ChatId == chatId && x.UserId == userId)) return;
        state.GroupMembers.Add(new GroupMemberObservation(chatId, userId, MemberName(firstName), MemberName(lastName), MemberName(username), false,
            "legacy_grant", now, now, null, null, 0, "present"));
    }

    // Called from Telegram.Handle inside CaptureTelegram; the envelope and observation share one save.
    // C11C: passive chat observation runs for every group/supergroup member update (never private/channel);
    // member rows are still materialized only for connected groups, so unconnected chats store no sender data.
    internal void RecordChatMember(JsonElement chatMember, string source = "chat_member")
    {
        lock (gate)
        {
            if (!chatMember.TryGetProperty("chat", out var chat) || !chat.TryGetProperty("id", out var chatIdValue) ||
                !chatIdValue.TryGetInt64(out var chatId) || chatId >= 0 || AppAccount.IsChannel(chatId))
                return;
            var hasMember = chatMember.TryGetProperty("new_chat_member", out var member) && member.ValueKind == JsonValueKind.Object;
            var status = hasMember && member.TryGetProperty("status", out var statusValue) && statusValue.ValueKind == JsonValueKind.String
                ? statusValue.GetString() : null;
            if (source == "my_chat_member")
                ObserveChat(chatId, MemberText(chat, "title"), MemberText(chat, "type"), "my_chat_member", status switch
                {
                    "member" or "administrator" or "creator" => true,
                    "restricted" => RestrictedIsMember(member),
                    "left" or "kicked" => false,
                    _ => null
                });
            else
                ObserveChat(chatId, MemberText(chat, "title"), MemberText(chat, "type"), "chat_member", null);
            if (ActiveBinding(chatId) is null || !hasMember)
                return;
            if (!member.TryGetProperty("user", out var user))
                return;
            if (!user.TryGetProperty("id", out var userIdValue) || !userIdValue.TryGetInt64(out var userId) || userId <= 0 ||
                user.TryGetProperty("is_bot", out var isBot) && isBot.ValueKind == JsonValueKind.True)
                return;
            if (chatMember.TryGetProperty("from", out var actor))
            {
                if (actor.TryGetProperty("id", out var actorIdValue) && (!actorIdValue.TryGetInt64(out var actorId) || actorId <= 0))
                    return;
                if (actor.TryGetProperty("is_bot", out var actorBot) && actorBot.ValueKind == JsonValueKind.True)
                    return;
            }
            var mapped = status switch
            {
                "member" or "administrator" or "creator" => "present",
                "restricted" => RestrictedIsMember(member) ? "present" : "left",
                "left" or "kicked" => "left",
                _ => null
            };
            if (mapped is null) return;
            ApplyMemberObservation(chatId, userId, MemberText(user, "first_name"), MemberText(user, "last_name"),
                MemberText(user, "username"), false, "chat_member", mapped, 0, clock.GetUtcNow());
        }
    }

    // Called from Telegram.Handle inside CaptureTelegram for group messages, including quarantined senders.
    internal void ObserveSender(long chatId, long userId, string? firstName, string? lastName, string? username, bool isBot)
    {
        lock (gate)
        {
            if (userId <= 0 || isBot || chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null) return;
            ApplyMemberObservation(chatId, userId, firstName, lastName, username, false, "message", "present", 1, clock.GetUtcNow());
        }
    }

    private void ApplyMemberObservation(long chatId, long userId, string? firstName, string? lastName, string? username,
        bool isBot, string source, string status, int messageIncrement, DateTimeOffset now)
    {
        var first = MemberName(firstName);
        var last = MemberName(lastName);
        var handle = MemberName(username);
        var index = state.GroupMembers.FindIndex(x => x.ChatId == chatId && x.UserId == userId);
        if (index < 0)
        {
            var left = status == "left";
            state.GroupMembers.Add(new GroupMemberObservation(chatId, userId, first, last, handle, isBot, source, now, now,
                left ? null : now, left ? now : null, messageIncrement, status, left ? now : null));
            AppendMemberEvent(chatId, userId, left ? "left" : "joined", now);
            return;
        }
        var current = state.GroupMembers[index];
        var updated = current with
        {
            FirstName = first ?? current.FirstName,
            LastName = last ?? current.LastName,
            Username = handle ?? current.Username,
            LastSeen = now,
            MessageCount = checked(current.MessageCount + messageIncrement)
        };
        if (current.Status == status)
        {
            state.GroupMembers[index] = updated;
            return;
        }
        if (status == "left")
        {
            state.GroupMembers[index] = updated with
            {
                Status = "left", LeftAt = now, FlaggedAt = now, AcknowledgedBy = null, AcknowledgedAt = null
            };
            AppendMemberEvent(chatId, userId, "left", now);
            return;
        }
        state.GroupMembers[index] = updated with
        {
            Status = "present", JoinedAt = now, LeftAt = null, FlaggedAt = null, AcknowledgedBy = null, AcknowledgedAt = null
        };
        AppendMemberEvent(chatId, userId, "joined", now);
    }

    private void AppendMemberEvent(long chatId, long userId, string kind, DateTimeOffset now)
    {
        state.GroupMemberEvents.Add(new GroupMemberEvent(Guid.NewGuid(), chatId, userId, kind, now));
        Log("group_member", chatId, null, $"user={userId};kind={kind}");
    }

    internal MemberEnrollmentPrompt StartMemberEnrollment(StaffAccount actor, long chatId)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            if (chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null)
                throw new PilotException("گروه متصل برای ثبت‌نام عضو یافت نشد.");
            var now = clock.GetUtcNow();
            foreach (var key in memberEnrollments.Where(x => x.Value.Expires <= now || x.Value.ChatId == chatId).Select(x => x.Key).ToList())
                memberEnrollments.Remove(key);
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var expires = now.AddMinutes(5);
            memberEnrollments.Add(code, new(chatId, expires));
            return new(code, expires);
        }
    }

    internal bool EnrollMember(long userId, string code, string? firstName, string? lastName, string? username)
    {
        lock (gate)
        {
            if (userId <= 0 || string.IsNullOrWhiteSpace(code)) return false;
            var normalized = code.Trim();
            if (!memberEnrollments.TryGetValue(normalized, out var enrollment)) return false;
            if (enrollment.Expires <= clock.GetUtcNow())
            {
                memberEnrollments.Remove(normalized);
                return false;
            }
            if (AppAccount.IsChannel(enrollment.ChatId) || ActiveBinding(enrollment.ChatId) is null) return false;
            ApplyMemberObservation(enrollment.ChatId, userId, firstName, lastName, username, false, "enrollment", "present", 0, clock.GetUtcNow());
            memberEnrollments.Remove(normalized);
            return true;
        }
    }

    // C10B — owner/operator member APIs, leave flag/notification acknowledgement and
    // Operator/Accountant-only role assignment (approved 2026-12-21 C-10/OI-11 baseline).
    // Observation never grants access; every mutation reuses the existing owner rules.

    internal const string MemberCoverageNote =
        "ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویتشان دریافت شده است؛ فهرست کامل نیست. اعضای ساکت از طریق /member ثبت‌نام می‌کنند.";

    private bool CanViewMembers(StaffAccount actor, long chat) =>
        !AppAccount.IsChannel(chat) && ActiveBinding(chat) is not null &&
        (IsOwner(actor.TelegramId) && actor.Role == StaffRole.Owner ||
         actor.Role == StaffRole.Operator && HasRole(actor, chat, StaffRole.Operator));

    private bool CanSeeMemberEvents(StaffAccount actor, long chat) =>
        IsOwner(actor.TelegramId) && actor.Role == StaffRole.Owner || CanViewMembers(actor, chat);

    internal void RequireMemberGroupOwner(StaffAccount actor, long chatId)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner || AppAccount.IsChannel(chatId) ||
                ActiveBinding(chatId) is null)
                throw new ScopeDenied();
        }
    }

    internal object ListMembers(StaffAccount actor, long chatId, string? search, string? status, int page, int pageSize)
    {
        lock (gate)
        {
            if (!CanViewMembers(actor, chatId)) throw new ScopeDenied();
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chatId);
            var binding = ActiveBinding(chatId);
            var boundProfile = binding is null ? null : state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == binding.Customer);
            IEnumerable<GroupMemberObservation> query = state.GroupMembers.Where(x => x.ChatId == chatId);
            var term = (search ?? "").Trim();
            if (term.Length > 0)
            {
                var handle = term.TrimStart('@');
                query = query.Where(x =>
                    string.Equals(x.UserId.ToString(), term, StringComparison.Ordinal) ||
                    (x.FirstName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.LastName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.Username ?? "").Contains(handle, StringComparison.OrdinalIgnoreCase));
            }
            var statusFilter = (status ?? "").Trim().ToLowerInvariant();
            query = statusFilter switch
            {
                "" => query,
                "flagged" => query.Where(x => x.Status == "left" && x.FlaggedAt is not null && x.AcknowledgedAt is null),
                _ => query.Where(x => x.Status == statusFilter)
            };
            var ordered = query
                .OrderBy(x => x.Status == "present" ? 0 : x.Status == "left" ? 1 : 2)
                .ThenBy(x => string.Join(" ", new[] { x.FirstName, x.LastName }.Where(v => !string.IsNullOrWhiteSpace(v))), StringComparer.Ordinal)
                .ThenBy(x => x.UserId)
                .ToArray();
            var total = ordered.Length;
            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);
            var ownerView = IsOwner(actor.TelegramId) && actor.Role == StaffRole.Owner;
            var items = ordered.Skip((safePage - 1) * safeSize).Take(safeSize)
                .Select(x => MemberObservationView(x, group, binding, boundProfile, ownerView)).ToArray();
            var refreshedAt = state.GroupMembers.Where(x => x.ChatId == chatId && x.Source == "admin")
                .Select(x => (DateTimeOffset?)x.LastSeen).Max();
            return new { chatId, refreshedAt, items, total, note = MemberCoverageNote };
        }
    }

    private object MemberObservationView(GroupMemberObservation x, Group? group, BindingVersion? binding, CustomerProfile? boundProfile,
        bool ownerView)
    {
        StaffRole? role = group?.Roles is not null && group.Roles.TryGetValue(x.UserId, out var groupRole) ? groupRole : null;
        var staffAccount = reviewStaff.FirstOrDefault(account => account.TelegramId == x.UserId);
        var profile = state.CustomerProfiles.FirstOrDefault(item => item.TelegramUserId == x.UserId);
        var representative = boundProfile is null || binding is null ? null :
            state.Representatives.LastOrDefault(r => r.CustomerId == boundProfile.Id && r.TelegramUserId == x.UserId &&
                r.Memberships.Any(m => m.ChatId == x.ChatId && m.BindingVersion == binding.Version));
        var identity = ClassifyMember(x, binding, boundProfile);
        return new
        {
            x.UserId, x.FirstName, x.LastName, x.Username, x.IsBot, x.Status, x.Source,
            x.FirstSeen, x.LastSeen, x.JoinedAt, x.LeftAt, x.MessageCount, x.FlaggedAt,
            x.AcknowledgedAt, x.AcknowledgedBy,
            role,
            staffRole = staffAccount?.Role,
            customerId = profile?.Id,
            customerCode = profile?.KimiaCode,
            representativeStatus = representative?.Status,
            senderAccess = SenderDisposition(x.ChatId, x.UserId) == "received",
            memberType = identity.MemberType,
            indicators = MemberIndicators(identity),
            conflict = identity.Conflict,
            representativeId = identity.MatchedRepresentative?.Id,
            representativeVersion = identity.MatchedRepresentative?.Version,
            panelAccount = ownerView ? MemberPanelAccount(identity) : null
        };
    }

    // C11D — read-only member identity classification and three-plane access read model.
    // Effective staff = persisted directory entries (C11B) ∪ legacy config staff; classification is
    // derived on every read and never grants access, changes roles or resolves conflicts. Conflicts
    // are flagged only; no state is mutated and no token hash/key/password/passkey is ever exposed.
    private sealed record MemberIdentity(string MemberType, bool Staff, bool StaffActive, bool Representative,
        bool Customer, bool PanelAccount, bool Conflict, StaffDirectoryEntry? Directory, StaffAccount? LegacyConfig,
        CustomerRepresentative? MatchedRepresentative, CustomerProfile? Profile);

    private MemberIdentity ClassifyMember(GroupMemberObservation x, BindingVersion? binding, CustomerProfile? boundProfile)
    {
        var directory = DirectoryEntry(x.UserId);
        var legacyConfig = settings.Staff.FirstOrDefault(account => account.TelegramId == x.UserId);
        var effectiveStaff = directory is not null || legacyConfig is not null;
        // A directory entry supersedes the config entry for the same TelegramUserId (active or inactive).
        var staffActive = directory is not null ? directory.Active : legacyConfig is not null;
        var panelAccount = directory is not null;
        var profile = state.CustomerProfiles.FirstOrDefault(item => item.TelegramUserId == x.UserId);
        var representative = boundProfile is null || binding is null ? null :
            state.Representatives.LastOrDefault(r => r.CustomerId == boundProfile.Id && r.TelegramUserId == x.UserId &&
                r.Memberships.Any(m => m.ChatId == x.ChatId && m.BindingVersion == binding.Version));
        var representativeIndicator = representative is not null && representative.Status != "REVOKED";
        var customer = profile is not null;
        var conflict = (effectiveStaff ? 1 : 0) + (representativeIndicator ? 1 : 0) + (customer ? 1 : 0) > 1;
        var memberType = effectiveStaff ? "staff" : representativeIndicator ? "representative" : customer ? "customer" : "unclassified";
        return new(memberType, effectiveStaff, staffActive, representativeIndicator, customer, panelAccount, conflict,
            directory, legacyConfig, representative, profile);
    }

    private static object MemberIndicators(MemberIdentity identity) =>
        new
        {
            staff = identity.Staff,
            staffActive = identity.StaffActive,
            representative = identity.Representative,
            customer = identity.Customer,
            panelAccount = identity.PanelAccount
        };

    private static object? MemberPanelAccount(MemberIdentity identity)
    {
        if (identity.Directory is { } entry)
            return new { telegramUserId = StoreUnits.Id(entry.TelegramUserId), role = (int)entry.Role, active = entry.Active, source = "directory" };
        if (identity.LegacyConfig is { } account)
            return new { telegramUserId = StoreUnits.Id(account.TelegramId), role = (int)account.Role, active = true, source = "legacy-config" };
        return null;
    }

    private static string MemberDisplayName(GroupMemberObservation x)
    {
        var name = string.Join(" ", new[] { x.FirstName, x.LastName }.Where(v => !string.IsNullOrWhiteSpace(v))).Trim();
        if (string.IsNullOrWhiteSpace(name)) name = x.Username ?? "";
        return string.IsNullOrWhiteSpace(name) ? x.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture) : name;
    }

    // Owner-only three-plane access read model for one observed member (read-only).
    internal object MemberAccess(StaffAccount actor, long chatId, long userId)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            var member = state.GroupMembers.FirstOrDefault(x => x.ChatId == chatId && x.UserId == userId) ?? throw new AppNotFound();
            var group = state.Groups.FirstOrDefault(x => x.ChatId == chatId);
            var binding = ActiveBinding(chatId);
            var boundProfile = binding is null ? null : state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == binding.Customer);
            var identity = ClassifyMember(member, binding, boundProfile);
            StaffRole? role = group?.Roles is not null && group.Roles.TryGetValue(member.UserId, out var groupRole) ? groupRole : null;
            var planeProfile = (boundProfile is null ? null :
                    state.CustomerProfiles.FirstOrDefault(p => p.TelegramUserId == member.UserId && p.KimiaCode == boundProfile.KimiaCode))
                ?? state.CustomerProfiles.FirstOrDefault(p => p.TelegramUserId == member.UserId);
            var matched = identity.MatchedRepresentative;
            var membershipCurrent = matched is not null && binding is not null &&
                matched.Memberships.Any(m => m.ChatId == chatId && m.BindingVersion == binding.Version);
            object webPanel;
            if (identity.Directory is { } entry)
                webPanel = new
                {
                    linked = true, telegramUserId = StoreUnits.Id(entry.TelegramUserId), displayName = entry.DisplayName,
                    role = (int)entry.Role, active = entry.Active, source = "directory"
                };
            else if (identity.LegacyConfig is { } account)
                webPanel = new
                {
                    linked = true, telegramUserId = StoreUnits.Id(account.TelegramId), displayName = StaffRoleLabel(account.Role),
                    role = (int)account.Role, active = true, source = "legacy-config"
                };
            else
                webPanel = new
                {
                    linked = false, telegramUserId = (string?)null, displayName = (string?)null,
                    role = (int?)null, active = (bool?)null, source = (string?)null
                };
            var appRows = appAccounts
                .Where(a => boundProfile is not null && string.Equals(a.KimiaCode, boundProfile.KimiaCode, StringComparison.Ordinal))
                .Select(a => new
                {
                    channelId = StoreUnits.Id(a.ChannelId),
                    version = a.Version,
                    active = appSimulationEnabled && AppAccountCurrent(a)
                }).ToArray();
            return new
            {
                member = new
                {
                    userId = member.UserId,
                    displayName = MemberDisplayName(member),
                    status = member.Status,
                    source = member.Source,
                    lastSeen = member.LastSeen,
                    isBot = member.IsBot
                },
                memberType = identity.MemberType,
                indicators = MemberIndicators(identity),
                conflict = identity.Conflict,
                planes = new
                {
                    telegramGroup = new
                    {
                        role,
                        senderAccess = SenderDisposition(member.ChatId, member.UserId) == "received",
                        representativeStatus = matched?.Status,
                        representativeId = matched?.Id,
                        representativeVersion = matched?.Version,
                        customerCode = planeProfile?.KimiaCode,
                        customerId = planeProfile?.Id,
                        membershipCurrent
                    },
                    webPanel,
                    customerApp = new { simulationEnabled = appSimulationEnabled, accounts = appRows }
                }
            };
        }
    }

    // C11D — static read-only three-plane permission catalog (design section 10 exact contract);
    // no enforcement change and no new permission flags.
    private const string AccessRolesJson = """
{
  "planes": [
    { "key": "telegram_group", "label": "دسترسی گروه تلگرام", "note": "فقط در گروه متصل اثر دارد؛ عضویت مجوز نیست." },
    { "key": "web_panel", "label": "دسترسی پنل وب", "note": "ورود با نام کاربری و گذرواژه؛ جدا از گروه و اپ مشتری." },
    { "key": "customer_app", "label": "دسترسی اپ مشتری", "note": "حساب شبیه‌سازی‌شدهٔ مشتری؛ در این نسخه فقط نمایش خواندنی." }
  ],
  "roles": {
    "telegram_group": [
      { "key": "group_operator", "label": "اپراتور گروه", "assignable": true, "summary": "مشاهده و کارهای گروهی مجاز طبق قواعد موجود گروه/صف" },
      { "key": "group_accountant", "label": "حسابدار گروه", "assignable": true, "summary": "کارهای حسابداری مجاز طبق قواعد موجود گروه" },
      { "key": "customer_sender", "label": "فرستندهٔ مجاز مشتری", "assignable": true, "summary": "ارسال پیام/فیش در همان گروه متصل" },
      { "key": "representative", "label": "نمایندهٔ مشتری", "assignable": true, "summary": "نمایندهٔ همان مشتری در گروه‌های متصل؛ اعطا/لغو مستقل" }
    ],
    "web_panel": [
      { "key": "owner", "label": "مالک", "assignable": false, "summary": "همهٔ بخش‌ها و عملیات حساس با تأیید مستقل" },
      { "key": "manager", "label": "مدیر", "assignable": true, "summary": "داشبورد تسویه، گزارش‌ها و سیاست‌های مشتریان در دامنهٔ تعیین‌شده" },
      { "key": "operator", "label": "اپراتور", "assignable": true, "summary": "صف پیام، درخواست‌ها، صف فیش، بستن روز، دستورها (مطابق نقش‌های موجود)" },
      { "key": "accountant", "label": "حسابدار", "assignable": true, "summary": "صف پیام، دستورها، داشبورد (مطابق نقش‌های موجود)" },
      { "key": "support", "label": "پشتیبان", "assignable": true, "summary": "بدون دسترسی به صفحه‌های عملیاتی پنل (مطابق رفتار موجود)" }
    ],
    "customer_app": [
      { "key": "app_account", "label": "حساب اپ مشتری", "assignable": false, "summary": "حساب شبیه‌سازی‌شدهٔ مشتری؛ تنظیم فعلی از پیکربندی" }
    ]
  }
}
""";

    internal static JsonElement AccessRolesCatalog() => JsonDocument.Parse(AccessRolesJson).RootElement.Clone();

    internal Group AssignMemberRole(StaffAccount actor, long chatId, long userId, StaffRole? role)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            if (role is { } value && value is not (StaffRole.Operator or StaffRole.Accountant))
                throw new PilotException("فقط نقش اپراتور یا حسابدار قابل تخصیص است.");
            if (userId <= 0) throw new PilotException("شناسهٔ عضو معتبر نیست.");
            GuardMemberIdentityConflict(chatId, userId);
            return Allow(actor, chatId, userId, role);
        }
    }

    internal object LinkMemberCustomer(StaffAccount actor, long chatId, long userId, Guid customerId, long? expectedVersion)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            if (userId <= 0) throw new PilotException("شناسهٔ عضو معتبر نیست.");
            GuardMemberIdentityConflict(chatId, userId);
            var old = Customer(customerId);
            if (expectedVersion != old.Version) throw new CustomerConflict();
            var draft = new CustomerDraft(old.KimiaCode, old.Type, old.FirstName, old.LastName, old.OrganizationName,
                old.DisplayName, old.Mobile, StoreUnits.Id(userId), old.TelegramUsername, old.Version);
            return EditCustomer(actor, customerId, draft);
        }
    }

    internal object RegisterMemberRepresentative(StaffAccount actor, long chatId, long userId, RepresentativeDraft input)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            if (userId <= 0) throw new PilotException("شناسهٔ عضو معتبر نیست.");
            GuardMemberIdentityConflict(chatId, userId);
            var binding = ActiveBinding(chatId)!;
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            var groups = input.Groups is { Length: > 0 } chosen ? chosen : [StoreUnits.Id(chatId)];
            var draft = input with { TelegramUserId = StoreUnits.Id(userId), Groups = groups, ExpectedVersion = null };
            return CreateRepresentative(actor, profile.Id, draft);
        }
    }

    // C11E — identity conflict guard. Members carrying more than one identity (effective staff,
    // customer or active representative) are flagged conflict=true by C11D; every member mutation
    // fails closed until the conflict is resolved explicitly (never auto-resolved, no access change).
    internal const string MemberIdentityConflictMessage = "تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.";

    private MemberIdentity ClassifyIdentity(long chatId, long userId)
    {
        var binding = ActiveBinding(chatId);
        var boundProfile = binding is null ? null : state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == binding.Customer);
        var member = state.GroupMembers.FirstOrDefault(x => x.ChatId == chatId && x.UserId == userId)
            ?? new GroupMemberObservation(chatId, userId, null, null, null, false, "member", clock.GetUtcNow(), clock.GetUtcNow(),
                null, null, 0, "present");
        return ClassifyMember(member, binding, boundProfile);
    }

    private void GuardMemberIdentityConflict(long chatId, long userId)
    {
        if (userId <= 0 || chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null) return;
        if (ClassifyIdentity(chatId, userId).Conflict) throw new PilotException(MemberIdentityConflictMessage);
    }

    // C11E — resolves the bound customer profile of a connected group for the member-scoped
    // representative approval intent/route; fails closed when the chat is not connected.
    internal Guid? MemberRouteCustomerId(long chatId)
    {
        lock (gate)
        {
            if (chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is not { } binding) return null;
            return state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == binding.Customer)?.Id;
        }
    }

    internal Guid RequireMemberRouteCustomer(StaffAccount actor, long chatId)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            var binding = ActiveBinding(chatId)!;
            return state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer).Id;
        }
    }

    // C11E — member-scoped sender access route: existing SetCustomerSender semantics with the
    // C11D identity conflict guard; the legacy /api/customer-sender route is unchanged.
    internal void SetMemberSenderAccess(StaffAccount actor, long chatId, long userId, bool enabled)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            GuardMemberIdentityConflict(chatId, userId);
            SetCustomerSender(actor, chatId, userId, enabled);
        }
    }

    internal object ApplyMemberRefresh(StaffAccount actor, long chatId, JsonElement admins)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            if (admins.ValueKind != JsonValueKind.Array) throw new PilotException("پاسخ فهرست مدیران تلگرام معتبر نیست.");
            var now = clock.GetUtcNow();
            var merged = 0;
            SaveSecurity(() =>
            {
                foreach (var admin in admins.EnumerateArray())
                {
                    if (admin.ValueKind != JsonValueKind.Object || !admin.TryGetProperty("user", out var user) ||
                        user.ValueKind != JsonValueKind.Object) continue;
                    if (!user.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var userId) || userId <= 0) continue;
                    if (user.TryGetProperty("is_bot", out var isBot) && isBot.ValueKind == JsonValueKind.True) continue;
                    MergeAdminObservation(chatId, userId, MemberText(user, "first_name"), MemberText(user, "last_name"),
                        MemberText(user, "username"), now);
                    merged++;
                }
                RescanMemberEnvelopes(chatId, now);
                Log("group_member_refresh", chatId, null, $"actor={actor.TelegramId};admins={merged}");
            });
            return ListMembers(actor, chatId, null, null, 1, 25);
        }
    }

    private void MergeAdminObservation(long chatId, long userId, string? firstName, string? lastName, string? username, DateTimeOffset now)
    {
        if (userId <= 0 || chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null) return;
        var first = MemberName(firstName);
        var last = MemberName(lastName);
        var handle = MemberName(username);
        var index = state.GroupMembers.FindIndex(x => x.ChatId == chatId && x.UserId == userId);
        if (index < 0)
        {
            state.GroupMembers.Add(new GroupMemberObservation(chatId, userId, first, last, handle, false,
                "admin", now, now, now, null, 0, "present"));
            return;
        }
        var current = state.GroupMembers[index];
        var updated = current with
        {
            FirstName = first ?? current.FirstName,
            LastName = last ?? current.LastName,
            Username = handle ?? current.Username,
            LastSeen = now
        };
        if (current.Status == "present")
        {
            state.GroupMembers[index] = updated;
            return;
        }
        state.GroupMembers[index] = updated with
        {
            Status = "present", JoinedAt = now, LeftAt = null, FlaggedAt = null, AcknowledgedBy = null, AcknowledgedAt = null
        };
        AppendMemberEvent(chatId, userId, "joined", now);
    }

    // Envelopes captured before the observation model may still hold message senders.
    // Only missing senders are added; existing observations and message counts stay untouched.
    private void RescanMemberEnvelopes(long chatId, DateTimeOffset now)
    {
        var senders = new Dictionary<long, (string? First, string? Last, string? Username, int Count)>();
        foreach (var envelope in state.TelegramEnvelopes)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(Originals.Open(Convert.FromBase64String(envelope.Ciphertext)));
            }
            catch (Exception error) when (error is FormatException or InvalidDataException or CryptographicException or JsonException)
            {
                continue;
            }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("message", out var message) ||
                    message.ValueKind != JsonValueKind.Object ||
                    !message.TryGetProperty("from", out var from) || from.ValueKind != JsonValueKind.Object ||
                    !message.TryGetProperty("chat", out var chat) || chat.ValueKind != JsonValueKind.Object) continue;
                if (from.TryGetProperty("is_bot", out var isBot) && isBot.ValueKind == JsonValueKind.True) continue;
                if (!chat.TryGetProperty("id", out var chatValue) || !chatValue.TryGetInt64(out var envelopeChat) ||
                    envelopeChat != chatId) continue;
                if (!from.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var userId) || userId <= 0) continue;
                var first = MemberText(from, "first_name");
                var last = MemberText(from, "last_name");
                var username = MemberText(from, "username");
                senders[userId] = senders.TryGetValue(userId, out var existing)
                    ? (existing.First ?? first, existing.Last ?? last, existing.Username ?? username, existing.Count + 1)
                    : (first, last, username, 1);
            }
        }
        foreach (var item in senders)
        {
            if (state.GroupMembers.Any(x => x.ChatId == chatId && x.UserId == item.Key)) continue;
            state.GroupMembers.Add(new GroupMemberObservation(chatId, item.Key, MemberName(item.Value.First),
                MemberName(item.Value.Last), MemberName(item.Value.Username), false, "message", now, now, now, null,
                item.Value.Count, "present"));
        }
    }

    internal object ListMemberEvents(StaffAccount actor, bool? unacknowledged)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Operator)) throw new ScopeDenied();
            IEnumerable<GroupMemberEvent> query = state.GroupMemberEvents.Where(e => CanSeeMemberEvents(actor, e.ChatId));
            if (unacknowledged == true) query = query.Where(e => e.AcknowledgedAt is null);
            var items = query.OrderByDescending(e => e.At).Select(MemberEventView).ToArray();
            return new { items, total = items.Length };
        }
    }

    private object MemberEventView(GroupMemberEvent e)
    {
        var observation = state.GroupMembers.FirstOrDefault(x => x.ChatId == e.ChatId && x.UserId == e.UserId);
        var displayName = observation is null ? "" :
            string.Join(" ", new[] { observation.FirstName, observation.LastName }.Where(v => !string.IsNullOrWhiteSpace(v))).Trim();
        if (string.IsNullOrWhiteSpace(displayName)) displayName = observation?.Username ?? "";
        if (string.IsNullOrWhiteSpace(displayName)) displayName = e.UserId.ToString();
        var chatTitle = state.Groups.FirstOrDefault(group => group.ChatId == e.ChatId)?.Title ?? "";
        return new
        {
            e.Id, e.ChatId, e.UserId, displayName, chatTitle, e.Kind, e.At, e.AcknowledgedAt, e.AcknowledgedBy
        };
    }

    internal object AcknowledgeMemberEvent(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Operator)) throw new ScopeDenied();
            var index = state.GroupMemberEvents.FindIndex(e => e.Id == id);
            if (index < 0 || !CanSeeMemberEvents(actor, state.GroupMemberEvents[index].ChatId)) throw new ScopeDenied();
            var current = state.GroupMemberEvents[index];
            if (current.AcknowledgedAt is not null) return MemberEventView(current);
            var now = clock.GetUtcNow();
            var updated = current with { AcknowledgedAt = now, AcknowledgedBy = actor.TelegramId };
            SaveSecurity(() =>
            {
                state.GroupMemberEvents[index] = updated;
                var observationIndex = state.GroupMembers.FindIndex(x => x.ChatId == updated.ChatId && x.UserId == updated.UserId);
                if (observationIndex >= 0)
                {
                    var member = state.GroupMembers[observationIndex];
                    if (member.Status == "left" && member.AcknowledgedAt is null)
                        state.GroupMembers[observationIndex] = member with { AcknowledgedAt = now, AcknowledgedBy = actor.TelegramId };
                }
                Log("group_member_ack", updated.ChatId, null,
                    $"actor={actor.TelegramId};event={updated.Id};user={updated.UserId};kind={updated.Kind}");
            });
            return MemberEventView(updated);
        }
    }

    internal int UnacknowledgedMemberAlertCount(StaffAccount actor)
    {
        lock (gate)
        {
            if (actor.Role is not (StaffRole.Owner or StaffRole.Operator)) return 0;
            return state.GroupMemberEvents.Count(e => e.AcknowledgedAt is null && CanSeeMemberEvents(actor, e.ChatId));
        }
    }
}
