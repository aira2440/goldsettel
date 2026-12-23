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

    // Existing access data is only materialized as observations; no authorization is derived from it.
    private void BootstrapMemberObservations()
    {
        var now = clock.GetUtcNow();
        foreach (var binding in state.Bindings.Where(x => x.RevokedAt is null).ToArray())
        {
            if (AppAccount.IsChannel(binding.ChatId)) continue;
            var group = state.Groups.FirstOrDefault(x => x.ChatId == binding.ChatId);
            if (group is null)
            {
                group = new Group(binding.Customer, binding.ChatId, "", []);
                state.Groups.Add(group);
            }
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
    internal void RecordChatMember(JsonElement chatMember)
    {
        lock (gate)
        {
            if (!chatMember.TryGetProperty("chat", out var chat) || !chat.TryGetProperty("id", out var chatIdValue) ||
                !chatIdValue.TryGetInt64(out var chatId) || chatId >= 0 || AppAccount.IsChannel(chatId) || ActiveBinding(chatId) is null)
                return;
            if (!chatMember.TryGetProperty("new_chat_member", out var member) || !member.TryGetProperty("user", out var user))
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
            var status = member.TryGetProperty("status", out var statusValue) && statusValue.ValueKind == JsonValueKind.String
                ? statusValue.GetString() : null;
            var mapped = status switch
            {
                "member" or "administrator" or "creator" or "restricted" => "present",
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
}
