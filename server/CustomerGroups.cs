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

sealed partial class Pilot
{
    private static string DiscoveryHash(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    private object DiscoveryView(GroupDiscovery d, string? command = null) => new
    {
        d.Id, state = d.State != "confirmed" && d.Expires <= clock.GetUtcNow() ? "expired" : d.State, d.Expires,
        d.Title, maskedChatId = d.ChatId is long chat ? "−••••" + StoreUnits.Id(chat)[Math.Max(1, StoreUnits.Id(chat).Length - 4)..] : null,
        command
    };

    internal object StartDiscovery(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            RequireActive(profile.KimiaCode);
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

    private void EnsureFreeGroup(string customer, long chat)
    {
        if (chat >= 0) throw new PilotException("شناسه گروه تلگرام باید با علامت منفی آغاز شود.");
        if (ActiveBinding(chat) is { } binding)
            throw new PilotException(binding.Customer == customer ? "این گروه قبلاً به همین مشتری متصل شده است." : "این گروه قبلاً به مشتری دیگری متصل شده است.");
    }

    private Group AddBinding(string customer, long chat, string title, long actor)
    {
        var group = new Group(customer, chat, title, [], []);
        var version = state.Bindings.Where(x => x.ChatId == chat).Select(x => x.Version).DefaultIfEmpty().Max() + 1;
        state.Bindings.Add(new(chat, customer, version, actor, clock.GetUtcNow()));
        state.Groups.RemoveAll(x => x.ChatId == chat);
        state.Groups.Add(group);
        Log("group_link", chat, null, $"actor={actor};version={version}");
        return group;
    }
}
