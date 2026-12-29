using System.Text;

// C11C — passive chat discovery and panel group binding/inventory (Q-30 + revised Q-36).
// Only chat identity/title/type/membership is observed for unconnected group chats; message content,
// sender data and receipts are never stored for unconnected chats. Discovery/binding grants no member
// role or access, never auto-binds and never changes existing sender/authorization behavior.
sealed partial class Pilot
{
    private const string GroupNotObservedMessage = "گروه در فهرست شناسایی‌شده‌های فعال نیست؛ ابتدا ربات را به گروه اضافه کنید.";

    private static string? SanitizeObservedTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            if (!char.IsControl(ch)) builder.Append(ch);
        var cleaned = builder.ToString().Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length > 250 ? cleaned[..250] : cleaned;
    }

    private static string InferredObservedType(long chatId) =>
        StoreUnits.Id(chatId).StartsWith("-100", StringComparison.Ordinal) ? "supergroup" : "group";

    // Upserts the passive chat observation by ChatId (FirstSeen preserved). Runs inside the existing
    // Telegram capture/save boundary; never calls Save directly. The chat_observed audit row is written
    // only on first observation (no audit flood on later messages/member updates).
    internal void ObserveChat(long chatId, string? title, string? type, string source, bool? currentlyMember)
    {
        lock (gate)
        {
            if (chatId >= 0 || AppAccount.IsChannel(chatId)) return;
            var normalizedType = type is "group" or "supergroup" ? type
                : string.IsNullOrWhiteSpace(type) ? "supergroup" : null;
            if (normalizedType is null) return;
            var cleanTitle = SanitizeObservedTitle(title);
            var now = clock.GetUtcNow();
            var index = state.ObservedChats.FindIndex(x => x.ChatId == chatId);
            if (index < 0)
            {
                var member = currentlyMember ?? false;
                state.ObservedChats.Add(new ObservedChat(chatId, cleanTitle, normalizedType, source, now, now, member));
                Log("chat_observed", chatId, null, $"source={source};member={(member ? "true" : "false")}");
                return;
            }
            var current = state.ObservedChats[index];
            state.ObservedChats[index] = current with
            {
                Title = cleanTitle ?? current.Title,
                Type = normalizedType,
                Source = source,
                LastSeen = now,
                CurrentlyMember = currentlyMember ?? current.CurrentlyMember
            };
        }
    }

    // A bound chat is always known to the inventory: legacy bindings without a prior passive observation
    // get a silent legacy-source ObservedChat so a later disconnect returns the chat to discovered.
    private void EnsureBoundChatObserved(long chat, string? title)
    {
        var clean = SanitizeObservedTitle(title);
        var index = state.ObservedChats.FindIndex(x => x.ChatId == chat);
        if (index < 0)
        {
            var now = clock.GetUtcNow();
            state.ObservedChats.Add(new ObservedChat(chat, clean, InferredObservedType(chat), "legacy", now, now, true));
            return;
        }
        var current = state.ObservedChats[index];
        if (string.IsNullOrWhiteSpace(current.Title) && clean is not null)
            state.ObservedChats[index] = current with { Title = clean };
    }

    // Startup bootstrap (mirrors BootstrapMemberObservations, silent, no audit): active bindings that
    // predate passive observation get a legacy-source ObservedChat so inventory and post-disconnect
    // discovery cover every connected chat after upgrade.
    private void BootstrapObservedChats()
    {
        var now = clock.GetUtcNow();
        foreach (var binding in state.Bindings.Where(GroupRules.IsActive).ToArray())
        {
            if (binding.ChatId >= 0 || AppAccount.IsChannel(binding.ChatId)) continue;
            if (state.ObservedChats.Any(x => x.ChatId == binding.ChatId)) continue;
            var group = state.Groups.FirstOrDefault(x => x.ChatId == binding.ChatId);
            state.ObservedChats.Add(new ObservedChat(binding.ChatId, SanitizeObservedTitle(group?.Title),
                InferredObservedType(binding.ChatId), "legacy", now, now, true));
        }
    }

    private ConnectedGroupView ConnectedView(BindingVersion binding)
    {
        var group = state.Groups.FirstOrDefault(g => g.ChatId == binding.ChatId);
        var observed = state.ObservedChats.FirstOrDefault(x => x.ChatId == binding.ChatId);
        var members = state.GroupMembers.Where(x => x.ChatId == binding.ChatId).ToArray();
        return new ConnectedGroupView(
            StoreUnits.Id(binding.ChatId), binding.Customer, CustomerDisplayName(binding.Customer),
            group?.Title ?? observed?.Title ?? "", binding.Version, binding.ValidFrom, StoreUnits.Id(binding.Actor),
            members.Length, members.Length == 0 ? null : members.Max(x => x.LastSeen));
    }

    private PendingChallengeView PendingChallengeView(GroupDiscovery d, DateTimeOffset now)
    {
        var profile = state.CustomerProfiles.FirstOrDefault(x => x.Id == d.CustomerId);
        var code = profile?.KimiaCode ?? "";
        var chat = d.ChatId;
        var stateName = d.State != "confirmed" && d.Expires <= now ? "expired" : d.State;
        var canConfirm = d.State == "observed" && d.Expires > now && chat is long candidate && profile is not null
            && profile.Status == "ACTIVE"
            && GroupConflictsFor(profile.KimiaCode).Count == 0
            && !GroupRules.HasActiveBinding(state.Bindings, profile.KimiaCode)
            && ActiveBinding(candidate) is null
            && !state.Groups.Any(x => x.ChatId == candidate && x.Customer != profile.KimiaCode);
        var chatText = chat is long id ? StoreUnits.Id(id) : null;
        return new PendingChallengeView(d.Id, code, stateName, d.Title,
            chatText is null ? null : "−••••" + chatText[Math.Max(1, chatText.Length - 4)..], d.Expires, canConfirm);
    }

    // GET /api/groups/inventory — Owner only, read-only. Legacy link codes/secrets are never returned.
    internal object GroupInventory(StaffAccount actor, Telegram? telegram)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var connected = state.Bindings.Where(GroupRules.IsActive)
                .GroupBy(b => b.Customer, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(b => b.Version).ThenByDescending(b => b.ValidFrom).First())
                .Select(ConnectedView).ToArray();
            var boundChats = state.Bindings.Where(GroupRules.IsActive).Select(b => b.ChatId).ToHashSet();
            var discovered = state.ObservedChats.Where(x => !boundChats.Contains(x.ChatId))
                .OrderByDescending(x => x.CurrentlyMember).ThenByDescending(x => x.LastSeen)
                .Select(x => new DiscoveredChatView(StoreUnits.Id(x.ChatId), x.Title, x.Type, x.Source, x.CurrentlyMember, x.FirstSeen, x.LastSeen))
                .ToArray();
            var conflicts = GroupRules.Detect(state).Select(ConflictView).ToArray();
            var now = clock.GetUtcNow();
            var pending = state.Discoveries.Where(d => d.State is "pending" or "observed")
                .OrderBy(d => d.CreatedAt).Select(d => PendingChallengeView(d, now)).ToArray();
            var username = telegram is { Enabled: true, Username: { Length: > 0 } name } ? name : null;
            return new GroupInventoryView(
                username, username is null ? null : $"https://t.me/{username}?startgroup=true",
                connected, discovered, conflicts, pending);
        }
    }

    // POST /api/groups/{chatId}/binding — Owner sensitive action (existing Telegram-based independent
    // approval via WithPanelApproval). Single active group per customer; idempotent for the same customer.
    internal object BindGroupFromPanel(StaffAccount actor, long chatId, GroupBindingInput input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            if (AppAccount.IsChannel(chatId)) throw new ScopeDenied();
            if (chatId >= 0) throw new PilotException("شناسه گروه تلگرام باید با علامت منفی آغاز شود.");
            var profile = input.CustomerId is Guid customerId
                ? Customer(customerId)
                : input.CustomerCode is { } rawCode && !string.IsNullOrWhiteSpace(rawCode)
                    ? CustomerByCode(rawCode) ?? throw new PilotException("مشتری موردنظر یافت نشد.")
                    : throw new PilotException("مشتری موردنظر یافت نشد.");
            var code = profile.KimiaCode;
            RequireActive(code);
            if (ActiveBinding(chatId) is { } existing)
            {
                if (existing.Customer == code)
                    return new GroupBindingResult(StoreUnits.Id(chatId), code, "bound", ConnectedView(existing));
                throw new PilotException("این گروه قبلاً به مشتری دیگری متصل شده است.");
            }
            var observed = state.ObservedChats.FirstOrDefault(x => x.ChatId == chatId);
            if (observed is null || !observed.CurrentlyMember)
                throw new PilotException(GroupNotObservedMessage);
            var conflicts = GroupConflictsFor(code);
            if (conflicts.Count > 0)
                throw new GroupConflictException(ConflictMustResolveMessage, ConflictView(conflicts[0]));
            EnsureFreeGroup(code, chatId);
            SaveSecurity(() => CreateBinding(code, chatId, observed.Title ?? "", actor.TelegramId, "panel"));
            var binding = ActiveBinding(chatId) ?? throw new PilotException(GroupNotObservedMessage);
            return new GroupBindingResult(StoreUnits.Id(chatId), code, "bound", ConnectedView(binding));
        }
    }
}

internal sealed record ConnectedGroupView(string ChatId, string CustomerCode, string CustomerName, string Title,
    int BindingVersion, DateTimeOffset? BoundAt, string BoundBy, int ObservedMembers, DateTimeOffset? LastObservedAt);
internal sealed record DiscoveredChatView(string ChatId, string? Title, string Type, string Source, bool CurrentlyMember,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen);
internal sealed record PendingChallengeView(Guid DiscoveryId, string CustomerCode, string State, string? Title,
    string? MaskedChatId, DateTimeOffset Expires, bool CanConfirm);
internal sealed record GroupInventoryView(string? BotUsername, string? AddToGroupUrl, ConnectedGroupView[] Connected,
    DiscoveredChatView[] Discovered, GroupConflictView[] Conflicts, PendingChallengeView[] PendingChallenges);
internal sealed record GroupBindingResult(string ChatId, string CustomerCode, string State, ConnectedGroupView Connected);
