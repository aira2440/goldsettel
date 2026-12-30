using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed partial class Pilot
{
    internal object CustomerGroups(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            DossierAudit(actor, "dossier_groups", id, "accessed");
            return state.Bindings.Where(x => x.Customer == profile.KimiaCode).Select(x => new
            {
                chatId = StoreUnits.Id(x.ChatId), x.Version, x.ValidFrom, x.RevokedAt, actor = StoreUnits.Id(x.Actor),
                title = x.RevokedAt is null ? state.Groups.FirstOrDefault(g => g.ChatId == x.ChatId)?.Title : null
            }).ToArray();
        }
    }

    internal string CustomerLink(StaffAccount actor, Guid id, JsonElement chat)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            return LinkCode(actor, Customer(id).KimiaCode, CustomerIdentifiers.GroupId(chat));
        }
    }

    internal void CustomerRevoke(StaffAccount actor, Guid id, JsonElement chat, int? expectedVersion)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            var group = CustomerIdentifiers.GroupId(chat);
            var binding = ActiveBinding(group);
            if (binding?.Customer != profile.KimiaCode) throw new ScopeDenied();
            if (binding.Version != expectedVersion) throw new CustomerConflict();
            Revoke(actor, group);
        }
    }
}

internal sealed record GroupDiscovery(Guid Id, Guid CustomerId, long Actor, string ChallengeHash,
    DateTimeOffset CreatedAt, DateTimeOffset Expires, string State = "pending", long? ChatId = null,
    string? Title = null, DateTimeOffset? ObservedAt = null, DateTimeOffset? ConfirmedAt = null);

// C11M — pure single-active-group rules and read-only conflict detection (no state mutation here).
internal sealed record GroupConflictEntry(string CustomerCode, string Type, string ConflictVersion,
    BindingVersion[] ActiveBindings, Group[] GroupRows, bool BlocksNewBinding);

internal sealed record ConflictActiveBindingView(string ChatId, int Version, DateTimeOffset? ValidFrom, string Actor, string Title);
internal sealed record ConflictGroupRowView(string ChatId, string Title, int MemberCount, bool Bound);
internal sealed record GroupConflictView(string CustomerCode, string CustomerName, string Type, string ConflictVersion,
    ConflictActiveBindingView[] ActiveBindings, ConflictGroupRowView[] GroupRows, bool BlocksNewBinding);

internal static class GroupRules
{
    internal static bool IsActive(BindingVersion binding) => binding.RevokedAt is null;

    internal static bool HasActiveBinding(IEnumerable<BindingVersion> bindings, string customer) =>
        bindings.Any(x => x.Customer == customer && x.RevokedAt is null);

    internal static bool HasBlockingInvariantViolation(PilotState state) =>
        ViolatingCustomers(state.Bindings, state.Groups).Count > 0;

    private static List<string> ViolatingCustomers(IEnumerable<BindingVersion> bindings, IEnumerable<Group> groups) =>
        bindings.Where(IsActive).GroupBy(x => x.Customer).Where(g => g.Count() > 1).Select(g => g.Key)
            .Concat(groups.GroupBy(x => x.Customer).Where(g => g.Count() > 1).Select(g => g.Key))
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

    private static string DescribeViolations(IEnumerable<BindingVersion> bindings, IEnumerable<Group> groups, IEnumerable<string> codes)
    {
        var parts = new List<string>();
        foreach (var code in codes)
        {
            var active = bindings.Where(b => b.Customer == code && IsActive(b)).Select(b => StoreUnits.Id(b.ChatId)).Order(StringComparer.Ordinal).ToArray();
            var rows = groups.Where(g => g.Customer == code).Select(g => StoreUnits.Id(g.ChatId)).Order(StringComparer.Ordinal).ToArray();
            parts.Add($"customer {code} (active bindings: [{string.Join(",", active)}]; group rows: [{string.Join(",", rows)}])");
        }
        return "Single active group per customer violated: " + string.Join("; ", parts) + ". No changes were written.";
    }

    // Save guard (fail-closed): saving may never introduce or worsen a single-active violation. A persisted
    // state that already carries conflicts (seeded legacy/conflicting state) stays readable and can be saved by
    // audit/approval bookkeeping and by the explicit resolution flow, which strictly reduces violations; any
    // binding attempt is additionally rejected at the application layer with the 409 conflict payload.
    internal static string? ValidateSave(PilotState incoming, PilotState? baseline)
    {
        var baseBindings = baseline?.Bindings ?? [];
        var baseGroups = baseline?.Groups ?? [];
        var codes = incoming.Bindings.Select(x => x.Customer).Concat(incoming.Groups.Select(x => x.Customer))
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var worse = new List<string>();
        foreach (var code in codes)
        {
            var active = incoming.Bindings.Count(b => b.Customer == code && IsActive(b));
            var rows = incoming.Groups.Count(g => g.Customer == code);
            var baseActive = baseBindings.Count(b => b.Customer == code && IsActive(b));
            var baseRows = baseGroups.Count(g => g.Customer == code);
            if (active > Math.Max(1, baseActive) || rows > Math.Max(1, baseRows)) worse.Add(code);
        }
        if (worse.Count > 0) return DescribeViolations(incoming.Bindings, incoming.Groups, worse.OrderBy(x => x, StringComparer.Ordinal));
        return null;
    }

    // Unsafe/unreadable persisted shapes that the explicit conflict flow cannot represent or resolve:
    // more than one active binding for one chat, duplicate group rows for one chat, an active binding
    // pointing at another customer's group row, or an active binding whose group row is missing without
    // any archived snapshot. Load/startup fails closed on these (no auto-repair, no winner selection).
    internal static string? UnsafeState(PilotState state)
    {
        var active = state.Bindings.Where(IsActive).ToArray();
        var duplicateChats = active.GroupBy(x => x.ChatId).Where(g => g.Count() > 1)
            .Select(g => StoreUnits.Id(g.Key)).Order(StringComparer.Ordinal).ToArray();
        if (duplicateChats.Length > 0)
            return "Unsafe group state: multiple active bindings for chat(s) " + string.Join(",", duplicateChats) + "; no automatic repair was applied.";
        var duplicateGroups = state.Groups.GroupBy(x => x.ChatId).Where(g => g.Count() > 1)
            .Select(g => StoreUnits.Id(g.Key)).Order(StringComparer.Ordinal).ToArray();
        if (duplicateGroups.Length > 0)
            return "Unsafe group state: duplicate group rows for chat(s) " + string.Join(",", duplicateGroups) + "; no automatic repair was applied.";
        foreach (var binding in active.OrderBy(x => x.ChatId))
        {
            var rows = state.Groups.Where(g => g.ChatId == binding.ChatId).ToArray();
            if (rows.Length == 1 && rows[0].Customer != binding.Customer)
                return $"Unsafe group state: active binding for chat {StoreUnits.Id(binding.ChatId)} belongs to customer {binding.Customer} but its group row belongs to {rows[0].Customer}; no automatic repair was applied.";
            if (rows.Length == 0 && !state.ArchivedGroups.Any(a => a.Group.ChatId == binding.ChatId && a.Group.Customer == binding.Customer))
                return $"Unsafe group state: active binding for chat {StoreUnits.Id(binding.ChatId)} ({binding.Customer}) has no group row and no archived snapshot; no automatic repair was applied.";
        }
        return null;
    }

    // Legacy staging requires zero conflicts: reject the whole snapshot before any row is inserted.
    internal static void ValidateLegacySnapshot(PilotState state)
    {
        var entries = new List<string>();
        foreach (var group in state.Groups.GroupBy(x => x.Customer).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
            entries.Add($"customer {group.Key} (group rows: [{string.Join(",", group.Select(x => StoreUnits.Id(x.ChatId)).Order(StringComparer.Ordinal))}])");
        foreach (var group in state.Bindings.Where(IsActive).GroupBy(x => x.Customer).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
            entries.Add($"customer {group.Key} (active bindings: [{string.Join(",", group.Select(x => StoreUnits.Id(x.ChatId)).Order(StringComparer.Ordinal))}])");
        if (entries.Count > 0)
            throw new InvalidDataException("Legacy snapshot conflicts with the single active group per customer rule; no rows inserted; " + string.Join("; ", entries));
        if (UnsafeState(state) is { } unsafeState)
            throw new InvalidDataException("Legacy snapshot has an unsafe group state; no rows inserted; " + unsafeState);
    }

    internal static List<GroupConflictEntry> Detect(PilotState state, string? customerCode = null)
    {
        var codes = state.Bindings.Select(x => x.Customer).Concat(state.Groups.Select(x => x.Customer))
            .Distinct(StringComparer.Ordinal)
            .Where(code => customerCode is null || string.Equals(code, customerCode, StringComparison.Ordinal))
            .OrderBy(code => code, StringComparer.Ordinal);
        var conflicts = new List<GroupConflictEntry>();
        foreach (var code in codes)
        {
            var active = state.Bindings.Where(x => x.Customer == code && IsActive(x))
                .OrderBy(x => x.ChatId).ThenBy(x => x.Version).ThenBy(x => x.Actor).ToArray();
            var rows = state.Groups.Where(x => x.Customer == code)
                .OrderBy(x => x.ChatId).ThenBy(x => x.Title, StringComparer.Ordinal).ToArray();
            var types = new List<string>();
            if (active.Length > 1) types.Add("multi_active_bindings");
            if (rows.Length > 1) types.Add("multiple_group_rows");
            if (rows.Any(g => !active.Any(b => b.ChatId == g.ChatId))) types.Add("stale_channel_row");
            if (types.Count == 0) continue;
            var version = ConflictVersion(state, code, types);
            foreach (var type in types)
                conflicts.Add(new GroupConflictEntry(code, type, version, active, rows, true));
        }
        return conflicts;
    }

    // C11G (A03): the stale-state token hashes exact group content, not counts. Members are sorted ids
    // inside a [ ] list; roles are sorted (user=role) pairs inside a [ ] list; the free-text title is
    // length-prefixed so a title containing ':' or '|' cannot imitate another field or row. Any member
    // swap or role value change that keeps counts equal therefore changes the version, and identical
    // state always yields the same hash.
    internal static string ConflictVersion(PilotState state, string code, IEnumerable<string> types)
    {
        var active = state.Bindings.Where(x => x.Customer == code && IsActive(x))
            .OrderBy(x => x.ChatId).ThenBy(x => x.Version).ThenBy(x => x.Actor)
            .Select(x => $"{x.ChatId}:{x.Version}:{x.Actor}:{x.ValidFrom?.UtcTicks}");
        var rows = state.Groups.Where(x => x.Customer == code)
            .OrderBy(x => x.ChatId).ThenBy(x => x.Title, StringComparer.Ordinal).ThenBy(x => x.Members.Count)
            .Select(x =>
            {
                var title = x.Title ?? string.Empty;
                var members = "[" + string.Join(",", x.Members.Order()) + "]";
                var roles = "[" + string.Join(",", (x.Roles ?? new()).OrderBy(p => p.Key).Select(p => $"{p.Key}={(int)p.Value}")) + "]";
                return $"{x.ChatId}:{title.Length}:{title}:{members}:{roles}";
            });
        var archives = state.ArchivedGroups.Where(x => x.Group.Customer == code).OrderBy(x => x.Id)
            .Select(x => $"{x.Id:D}:{x.Group.ChatId}:{x.Reason}");
        var text = $"customer={code};types={string.Join(",", types.Order(StringComparer.Ordinal))};active={string.Join("|", active)};groups={string.Join("|", rows)};archived={string.Join("|", archives)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

sealed partial class Pilot
{
    private const string ActiveGroupExistsMessage = "این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.";
    private const string ConflictMustResolveMessage = "برای این مشتری تعارض اتصال گروه حل‌نشده وجود دارد؛ ابتدا تعارض را رفع کنید.";

    private static string DiscoveryHash(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    private object DiscoveryView(GroupDiscovery d, string? command = null) => new
    {
        d.Id, state = d.State != "confirmed" && d.Expires <= clock.GetUtcNow() ? "expired" : d.State, d.Expires,
        d.Title, maskedChatId = d.ChatId is long chat ? "−••••" + StoreUnits.Id(chat)[Math.Max(1, StoreUnits.Id(chat).Length - 4)..] : null,
        command
    };

    private string CustomerDisplayName(string code)
    {
        var profile = state.CustomerProfiles.FirstOrDefault(x => x.KimiaCode == code);
        if (profile is null) return code;
        if (!string.IsNullOrWhiteSpace(profile.DisplayName)) return profile.DisplayName!;
        if (!string.IsNullOrWhiteSpace(profile.OrganizationName)) return profile.OrganizationName!;
        var name = $"{profile.FirstName} {profile.LastName}".Trim();
        return name.Length > 0 ? name : code;
    }

    private List<GroupConflictEntry> GroupConflictsFor(string customer) => GroupRules.Detect(state, customer);

    private GroupConflictView ConflictView(GroupConflictEntry conflict) => new(
        conflict.CustomerCode, CustomerDisplayName(conflict.CustomerCode), conflict.Type, conflict.ConflictVersion,
        conflict.ActiveBindings.Select(b => new ConflictActiveBindingView(StoreUnits.Id(b.ChatId), b.Version, b.ValidFrom,
            StoreUnits.Id(b.Actor), state.Groups.FirstOrDefault(g => g.ChatId == b.ChatId)?.Title ?? "")).ToArray(),
        conflict.GroupRows.Select(g => new ConflictGroupRowView(StoreUnits.Id(g.ChatId), g.Title, g.Members.Count,
            conflict.ActiveBindings.Any(b => b.ChatId == g.ChatId))).ToArray(),
        conflict.BlocksNewBinding);

    private ConflictActiveBindingView[] ActiveBindingViews(string customer) =>
        state.Bindings.Where(x => x.Customer == customer && x.RevokedAt is null)
            .OrderBy(x => x.ChatId).ThenBy(x => x.Version)
            .Select(b => new ConflictActiveBindingView(StoreUnits.Id(b.ChatId), b.Version, b.ValidFrom, StoreUnits.Id(b.Actor),
                state.Groups.FirstOrDefault(g => g.ChatId == b.ChatId)?.Title ?? "")).ToArray();

    private ConflictGroupRowView[] GroupRowViews(string customer)
    {
        var active = state.Bindings.Where(x => x.Customer == customer && x.RevokedAt is null).Select(x => x.ChatId).ToHashSet();
        return state.Groups.Where(x => x.Customer == customer).OrderBy(x => x.ChatId)
            .Select(g => new ConflictGroupRowView(StoreUnits.Id(g.ChatId), g.Title, g.Members.Count, active.Contains(g.ChatId))).ToArray();
    }

    // GET /api/groups/conflicts — read-only, Owner only; never mutates or repairs state.
    internal object GroupConflicts(StaffAccount actor)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            return new { conflicts = GroupRules.Detect(state).Select(ConflictView).ToArray() };
        }
    }

    private void EnsureCustomerMayBind(string customer)
    {
        var conflicts = GroupConflictsFor(customer);
        if (conflicts.Count > 0)
            throw new GroupConflictException(ConflictMustResolveMessage, ConflictView(conflicts[0]));
        if (GroupRules.HasActiveBinding(state.Bindings, customer))
            throw new PilotException(ActiveGroupExistsMessage);
    }

    // Single-active invariant on every binding path. Keeps the existing per-chat validation messages.
    private void EnsureFreeGroup(string customer, long chat)
    {
        if (chat >= 0) throw new PilotException("شناسه گروه تلگرام باید با علامت منفی آغاز شود.");
        var conflicts = GroupConflictsFor(customer);
        if (conflicts.Count > 0)
            throw new GroupConflictException(ConflictMustResolveMessage, ConflictView(conflicts[0]));
        if (ActiveBinding(chat) is { } binding)
            throw new PilotException(binding.Customer == customer ? "این گروه قبلاً به همین مشتری متصل شده است." : "این گروه قبلاً به مشتری دیگری متصل شده است.");
        if (GroupRules.HasActiveBinding(state.Bindings, customer))
            throw new PilotException(ActiveGroupExistsMessage);
        // A leftover group row for another customer must never be silently replaced by a new binding.
        if (state.Groups.Any(x => x.ChatId == chat && x.Customer != customer))
            throw new PilotException("این گروه رکورد گروهی برای مشتری دیگری دارد؛ ابتدا تعارض اتصال گروه را بررسی کنید.");
    }

    internal object StartDiscovery(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            RequireActive(profile.KimiaCode);
            EnsureCustomerMayBind(profile.KimiaCode);
            var now = clock.GetUtcNow();
            var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            var discovery = new GroupDiscovery(Guid.NewGuid(), id, actor.TelegramId, DiscoveryHash(token), now, now.AddMinutes(5));
            SaveSecurity(() =>
            {
                for (int i = 0; i < state.Discoveries.Count; i++)
                    if (state.Discoveries[i].CustomerId == id && state.Discoveries[i].State is "pending" or "observed")
                        state.Discoveries[i] = state.Discoveries[i] with { State = "superseded" };
                state.Discoveries.Add(discovery);
            });
            return DiscoveryView(discovery, "/discover " + token);
        }
    }

    internal object ReadDiscovery(StaffAccount actor, Guid id, Guid discoveryId)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var discovery = state.Discoveries.SingleOrDefault(x => x.Id == discoveryId && x.CustomerId == id && x.Actor == actor.TelegramId)
                ?? throw new ScopeDenied();
            return DiscoveryView(discovery);
        }
    }

    // The challenge in the group is public and grants no access. Only the authenticated
    // configured owner, from a genuine group update, can nominate that chat.
    internal bool ObserveDiscovery(long actor, long chat, string title, string challenge)
    {
        lock (gate)
        {
            if (!IsOwner(actor) || chat >= 0 || challenge.Length != 32 || ActiveBinding(chat) is not null) return false;
            var digest = DiscoveryHash(challenge);
            var discovery = state.Discoveries.SingleOrDefault(x => x.ChallengeHash == digest &&
                x.Actor == actor && x.State == "pending" && x.Expires > clock.GetUtcNow());
            if (discovery is null || !CustomerActive(Customer(discovery.CustomerId).KimiaCode)) return false;
            var customer = Customer(discovery.CustomerId).KimiaCode;
            // C11M: a customer with an active group or an unresolved conflict cannot advance discovery.
            if (GroupRules.HasActiveBinding(state.Bindings, customer) || GroupConflictsFor(customer).Count > 0) return false;
            if (state.Groups.Any(x => x.ChatId == chat && x.Customer != customer)) return false;
            SaveSecurity(() =>
            {
                state.Discoveries[state.Discoveries.IndexOf(discovery)] = discovery with
                {
                    State = "observed", ChatId = chat, Title = title[..Math.Min(title.Length, 250)], ObservedAt = clock.GetUtcNow()
                };
                Log("group_discovery", chat, null, $"actor={actor};challenge={discovery.Id}");
            });
            return true;
        }
    }

    internal object ConfirmDiscovery(StaffAccount actor, Guid id, Guid discoveryId)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            RequireActive(profile.KimiaCode);
            var discovery = state.Discoveries.SingleOrDefault(x => x.Id == discoveryId && x.CustomerId == id && x.Actor == actor.TelegramId)
                ?? throw new ScopeDenied();
            if (discovery.State != "observed" || discovery.Expires <= clock.GetUtcNow() || discovery.ChatId is not long chat)
                throw new PilotException("فرمان گروه منقضی شده یا هنوز توسط مالک در تلگرام تأیید نشده است.");
            EnsureFreeGroup(profile.KimiaCode, chat);
            SaveSecurity(() =>
            {
                AddBinding(profile.KimiaCode, chat, discovery.Title ?? "", actor.TelegramId);
                state.Discoveries[state.Discoveries.IndexOf(discovery)] = discovery with { State = "confirmed", ConfirmedAt = clock.GetUtcNow() };
            });
            return new { chatId = StoreUnits.Id(chat), state = "confirmed" };
        }
    }

    private Group AddBinding(string customer, long chat, string title, long actor) => CreateBinding(customer, chat, title, actor, null);

    private Group CreateBinding(string customer, long chat, string title, long actor, string? source)
    {
        // C11M: last line of defense — every binding path (LinkCode+BindPrivate, ConfirmDiscovery, panel, future)
        // passes the single-active-group invariant here.
        EnsureFreeGroup(customer, chat);
        var group = new Group(customer, chat, title, [], []);
        var version = state.Bindings.Where(x => x.ChatId == chat).Select(x => x.Version).DefaultIfEmpty().Max() + 1;
        state.Bindings.Add(new(chat, customer, version, actor, clock.GetUtcNow()));
        state.Groups.RemoveAll(x => x.ChatId == chat);
        state.Groups.Add(group);
        // C11C: the bound chat is always present in the inventory (legacy bindings are seeded silently).
        EnsureBoundChatObserved(chat, title);
        Log("group_link", chat, null, source is null ? $"actor={actor};version={version}" : $"actor={actor};version={version};source={source}");
        return group;
    }

    // POST /api/groups/conflicts/{customerCode}/resolve — explicit Owner resolution with independent approval.
    // Deterministic exact sets; one transaction or none; every removed group row is archived in full first.
    internal object ResolveGroupConflict(StaffAccount actor, string customerCode, GroupConflictResolveInput input)
    {
        lock (gate)
        {
            if (!IsOwner(actor.TelegramId) || actor.Role != StaffRole.Owner) throw new ScopeDenied();
            var code = customerCode?.Trim() ?? "";
            var conflicts = GroupConflictsFor(code);
            if (conflicts.Count == 0)
                throw new PilotException("برای این مشتری تعارض اتصال گروه فعالی وجود ندارد.");
            var current = conflicts[0];
            if (!string.Equals(input.ConflictVersion?.Trim(), current.ConflictVersion, StringComparison.Ordinal))
                throw new GroupConflictException("نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض‌ها را دوباره بخوانید.", ConflictView(current));
            if (!input.Acknowledge)
                throw new PilotException("برای رفع تعارض، تأیید صریح (acknowledge: true) الزامی است.");
            long? keepChatId = null;
            if (input.KeepChatId is { } keepValue && keepValue.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                keepChatId = CustomerIdentifiers.GroupId(keepValue);
            var active = current.ActiveBindings;
            if (keepChatId is long keep && !active.Any(b => b.ChatId == keep))
                throw new PilotException("گروه انتخابی برای نگهداری باید یکی از اتصال‌های فعال همین مشتری باشد.");
            var keepBinding = keepChatId is long keepChat ? active.Where(b => b.ChatId == keepChat).OrderByDescending(b => b.Version).First() : null;
            var toRevoke = active.Where(b => !ReferenceEquals(b, keepBinding)).ToArray();
            var expectedRevoke = active.Where(b => keepChatId is not long k || b.ChatId != k).Select(b => b.ChatId).Distinct().OrderBy(x => x).ToArray();
            var groupRows = current.GroupRows;
            var keptGroupChat = keepChatId is long keptGroup && groupRows.Any(g => g.ChatId == keptGroup) ? keepChatId : null;
            var toArchive = groupRows.Where(g => keptGroupChat is not long k || g.ChatId != k).ToArray();
            var expectedArchive = toArchive.Select(g => g.ChatId).Distinct().OrderBy(x => x).ToArray();
            var suppliedRevoke = ParseConflictChatIds(input.RevokeChatIds, "revokeChatIds");
            var suppliedArchive = ParseConflictChatIds(input.ArchiveChatIds, "archiveChatIds");
            var expectedRevokeIds = expectedRevoke.Select(StoreUnits.Id).Order(StringComparer.Ordinal).ToArray();
            var expectedArchiveIds = expectedArchive.Select(StoreUnits.Id).Order(StringComparer.Ordinal).ToArray();
            if (!suppliedRevoke.Distinct().OrderBy(x => x).SequenceEqual(expectedRevoke))
                throw new PilotException("مجموعهٔ اتصال‌هایی که باید ابطال شوند با وضعیت فعلی سازگار نیست؛ مقدار مورد انتظار: [" + string.Join(",", expectedRevokeIds) + "]");
            if (!suppliedArchive.Distinct().OrderBy(x => x).SequenceEqual(expectedArchive))
                throw new PilotException("مجموعهٔ رکوردهای گروهی که باید بایگانی شوند با وضعیت فعلی سازگار نیست؛ مقدار مورد انتظار: [" + string.Join(",", expectedArchiveIds) + "]");
            if (keepChatId is long keepOverlap && (suppliedRevoke.Contains(keepOverlap) || suppliedArchive.Contains(keepOverlap)))
                throw new PilotException("گروه انتخابی برای نگهداری نباید در مجموعه‌های ابطال یا بایگانی باشد.");
            var revokedIds = toRevoke.Select(b => b.ChatId).Distinct().OrderBy(x => x).ToArray();
            var archivedIds = expectedArchive;
            var now = clock.GetUtcNow();
            SaveSecurity(() =>
            {
                foreach (var binding in toRevoke)
                    state.Bindings[state.Bindings.IndexOf(binding)] = binding with { RevokedAt = now };
                foreach (var group in toArchive)
                {
                    state.Groups.RemoveAll(x => x.ChatId == group.ChatId && x.Customer == group.Customer && x.Title == group.Title && x.Members.SequenceEqual(group.Members));
                    // C11F: every removed live Group row is archived in full, even when an older snapshot
                    // exists for the same chat/customer/title (append-only history).
                    var snapshot = new ArchivedGroup(Guid.NewGuid(), group, now, actor.TelegramId, "conflict_resolution");
                    state.ArchivedGroups.Add(snapshot);
                    Log("group_archived", group.ChatId, null, $"actor={actor.TelegramId};customer={group.Customer};reason=conflict_resolution;archive={snapshot.Id:D}");
                }
                Log("group_conflict_resolved", null, null,
                    $"actor={actor.TelegramId};customer={code};keep={(keepChatId is long kept ? StoreUnits.Id(kept) : "none")};revoked={string.Join(",", revokedIds.Select(StoreUnits.Id))};archived={string.Join(",", archivedIds.Select(StoreUnits.Id))};conflictVersion={current.ConflictVersion}");
            });
            return new
            {
                customerCode = code,
                resolved = true,
                keepChatId = keepChatId is long keptChat ? StoreUnits.Id(keptChat) : null,
                revokedChatIds = revokedIds.Select(StoreUnits.Id).Order(StringComparer.Ordinal).ToArray(),
                archivedChatIds = archivedIds.Select(StoreUnits.Id).Order(StringComparer.Ordinal).ToArray(),
                conflicts = GroupConflictsFor(code).Select(ConflictView).ToArray(),
                activeBindings = ActiveBindingViews(code),
                groupRows = GroupRowViews(code)
            };
        }
    }

    private static long[] ParseConflictChatIds(JsonElement[]? values, string name)
    {
        if (values is null) throw new PilotException($"{name} باید آرایه‌ای از شناسه‌های گروه باشد.");
        return values.Select(value => CustomerIdentifiers.GroupId(value)).ToArray();
    }
}
