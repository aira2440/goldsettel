internal sealed record RepresentativeMembership(long ChatId, int BindingVersion);
internal sealed record CustomerRepresentative(Guid Id, Guid CustomerId, string? FullName, string? Mobile, long TelegramUserId,
    RepresentativeMembership[] Memberships, string Status, DateTimeOffset CreatedAt, long? CreatedBy, DateTimeOffset? GrantedAt = null,
    long? GrantedBy = null, DateTimeOffset? RevokedAt = null, long? RevokedBy = null, long Version = 1);
internal sealed record RepresentativeChange(Guid CustomerId, Guid RepresentativeId, string Action, DateTimeOffset At, long? Actor,
    CustomerRepresentative? Before, CustomerRepresentative After);
internal sealed record RepresentativeDraft(string? FullName, string? Mobile, string? TelegramUserId, string[]? Groups, long? ExpectedVersion = null);
internal sealed record RepresentativeCommand(long ExpectedVersion);
internal sealed record MemberRepresentativeAccessInput(string? Action, Guid RepresentativeId, long ExpectedVersion);

sealed partial class Pilot
{
    private bool CurrentMember(string code, RepresentativeMembership membership) =>
        Bound(membership.ChatId, code, membership.BindingVersion);

    private void BootstrapRepresentatives()
    {
        foreach (var binding in state.Bindings.Where(x => x.RevokedAt is null))
        {
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            var group = state.Groups.FirstOrDefault(x => x.ChatId == binding.ChatId);
            if (group is null) continue;
            foreach (var user in group.Members.Where(x => x > 0 && !staff.Contains(x) && group.Roles?.ContainsKey(x) != true))
            {
                if (state.Representatives.Any(x => x.CustomerId == profile.Id && x.TelegramUserId == user &&
                    x.Memberships.Any(m => m.ChatId == group.ChatId && m.BindingVersion == binding.Version))) continue;
                RecordLegacyRepresentative(profile, binding, user, true, null);
            }
        }
    }

    private void RecordLegacyRepresentative(CustomerProfile profile, BindingVersion binding, long user, bool enabled, long? actor)
    {
        var old = state.Representatives.SingleOrDefault(x => x.CustomerId == profile.Id && x.TelegramUserId == user && x.Status == "GRANTED");
        // C11I: an explicit enable (SetCustomerSender) validates the proposed final identity state
        // before recording the legacy representative. Startup bootstrap (actor null) reconstructs
        // persisted legacy rows unchanged so existing conflicts stay flagged and readable.
        if (enabled && actor is not null && IdentityConflictFor(user, excludeRepresentativeId: old?.Id ?? Guid.Empty))
            throw new PilotException(MemberIdentityConflictMessage);
        var membership = new RepresentativeMembership(binding.ChatId, binding.Version);
        var now = clock.GetUtcNow();
        if (old is null)
        {
            if (!enabled) return;
            var created = new CustomerRepresentative(Guid.NewGuid(), profile.Id, null, null, user, [membership],
                "GRANTED", now, actor, actor is null ? null : now, actor);
            state.Representatives.Add(created);
            state.RepresentativeChanges.Add(new(profile.Id, created.Id, actor is null ? "bootstrap" : "legacy-grant", now, actor, null, created));
            return;
        }
        var memberships = old.Memberships.Where(x => x != membership).ToList();
        if (enabled) memberships.Add(membership);
        var updated = old with { Memberships = memberships.ToArray(), Status = memberships.Count == 0 ? "REVOKED" : "GRANTED",
            RevokedAt = memberships.Count == 0 ? now : null, RevokedBy = memberships.Count == 0 ? actor : null, Version = old.Version + 1 };
        RecordRepresentative(old, updated, enabled ? "legacy-grant" : "legacy-revoke", actor);
    }

    private void RecordRepresentative(CustomerRepresentative? old, CustomerRepresentative updated, string action, long? actor)
    {
        if (old is null) state.Representatives.Add(updated);
        else state.Representatives[state.Representatives.IndexOf(old)] = updated;
        state.RepresentativeChanges.Add(new(updated.CustomerId, updated.Id, action, clock.GetUtcNow(), actor, old, updated));
    }

    private object RepresentativeView(CustomerRepresentative r, string code) => new
    {
        r.Id, r.CustomerId, r.FullName, r.Mobile, telegramUserId = StoreUnits.Id(r.TelegramUserId), r.Status,
        groups = r.Memberships.Where(m => CurrentMember(code, m)).Select(m => StoreUnits.Id(m.ChatId)).ToArray(),
        memberships = r.Memberships.Select(m => new { chatId = StoreUnits.Id(m.ChatId), m.BindingVersion, current = CurrentMember(code, m) }),
        r.CreatedAt, createdBy = r.CreatedBy?.ToString(), r.GrantedAt, grantedBy = r.GrantedBy?.ToString(),
        r.RevokedAt, revokedBy = r.RevokedBy?.ToString(), r.Version
    };

    internal object RepresentativesFor(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(id);
            DossierAudit(actor, "dossier_representatives", id, "accessed");
            return state.Representatives.Where(x => x.CustomerId == id).Select(r => RepresentativeView(r, profile.KimiaCode)).ToArray();
        }
    }

    private CustomerRepresentative Representative(Guid customer, Guid id) =>
        state.Representatives.SingleOrDefault(x => x.CustomerId == customer && x.Id == id) ?? throw new ScopeDenied();

    private CustomerRepresentative ValidRepresentative(CustomerProfile profile, CustomerRepresentative basis, RepresentativeDraft input)
    {
        var name = ProfileText(input.FullName) ?? throw new PilotException("نام نماینده را وارد کنید.");
        var mobile = NormalizeMobile(input.Mobile);
        var user = CustomerIdentifiers.UserId(input.TelegramUserId);
        if (staff.Contains(user) || state.Groups.Any(g => g.Roles?.ContainsKey(user) == true))
            throw new PilotException("نماینده مشتری نمی‌تواند از هویت کارکنان استفاده کند.");
        if (IdentityConflictFor(user, excludeRepresentativeId: basis.Id))
            throw new PilotException(MemberIdentityConflictMessage);
        if (state.Representatives.Any(x => x.CustomerId == profile.Id && x.Id != basis.Id && x.TelegramUserId == user && x.Status != "REVOKED"))
            throw new CustomerConflict();
        var groups = input.Groups ?? [];
        if (groups.Length is < 1 or > 100) throw new PilotException("حداقل یک گروه مجاز را انتخاب کنید.");
        var memberships = groups.Select(value =>
        {
            var chat = CustomerIdentifiers.GroupId(System.Text.Json.JsonSerializer.SerializeToElement(value));
            var binding = ActiveBinding(chat);
            if (binding is null || binding.Customer != profile.KimiaCode) throw new ScopeDenied();
            return new RepresentativeMembership(chat, binding.Version);
        }).Distinct().ToArray();
        return basis with { FullName = name, Mobile = mobile, TelegramUserId = user, Memberships = memberships };
    }

    internal object CreateRepresentative(StaffAccount actor, Guid customerId, RepresentativeDraft input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(customerId);
            RequireActive(profile.KimiaCode);
            var r = ValidRepresentative(profile, new(Guid.NewGuid(), customerId, null, null, 0, [], "PENDING", clock.GetUtcNow(), actor.TelegramId), input);
            SaveSecurity(() => RecordRepresentative(null, r, "register", actor.TelegramId));
            return RepresentativeView(r, profile.KimiaCode);
        }
    }

    internal object EditRepresentative(StaffAccount actor, Guid customerId, Guid repId, RepresentativeDraft input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(customerId);
            var old = Representative(customerId, repId);
            if (old.Version != input.ExpectedVersion) throw new CustomerConflict();
            if (old.Status == "REVOKED") throw new PilotException("نماینده لغوشده قابل تغییر نیست.");
            var updated = ValidRepresentative(profile, old with { Version = checked(old.Version + 1) }, input);
            if (old.Status == "GRANTED" && (old.TelegramUserId != updated.TelegramUserId ||
                !old.Memberships.ToHashSet().SetEquals(updated.Memberships)))
                throw new PilotException("برای تغییر هویت یا گروه‌های نماینده مجاز، ابتدا دسترسی را لغو کنید.");
            SaveSecurity(() => RecordRepresentative(old, updated, "edit", actor.TelegramId));
            return RepresentativeView(updated, profile.KimiaCode);
        }
    }

    // C11E — member-scoped representative grant/revoke. Resolves the bound customer of the chat,
    // verifies the representative belongs to that customer, matches the member and has a current
    // membership in this chat, then delegates to the existing ChangeRepresentativeAccess inside the
    // existing customer-scoped independent approval (WithCustomerApproval in Program.cs).
    internal object ChangeMemberRepresentativeAccess(StaffAccount actor, long chatId, long userId, MemberRepresentativeAccessInput input)
    {
        lock (gate)
        {
            RequireMemberGroupOwner(actor, chatId);
            if (userId <= 0) throw new PilotException("شناسهٔ عضو معتبر نیست.");
            GuardMemberIdentityConflict(chatId, userId);
            var grant = input.Action switch
            {
                "grant" => true,
                "revoke" => false,
                _ => throw new PilotException("اقدام دسترسی نماینده معتبر نیست.")
            };
            if (input.RepresentativeId == Guid.Empty) throw new PilotException("شناسهٔ نماینده معتبر نیست.");
            var binding = ActiveBinding(chatId)!;
            var profile = state.CustomerProfiles.Single(x => x.KimiaCode == binding.Customer);
            var representative = Representative(profile.Id, input.RepresentativeId);
            if (representative.TelegramUserId != userId) throw new PilotException("نماینده با این عضو گروه مطابقت ندارد.");
            if (!representative.Memberships.Any(m => m.ChatId == chatId && m.BindingVersion == binding.Version))
                throw new PilotException("نماینده عضویتی در این گروه ندارد.");
            return ChangeRepresentativeAccess(actor, profile.Id, input.RepresentativeId,
                new RepresentativeCommand(input.ExpectedVersion), grant);
        }
    }

    internal object ChangeRepresentativeAccess(StaffAccount actor, Guid customerId, Guid repId, RepresentativeCommand command, bool grant)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = Customer(customerId);
            var old = Representative(customerId, repId);
            if (old.Version != command.ExpectedVersion) throw new CustomerConflict();
            if (grant)
            {
                RequireActive(profile.KimiaCode);
                if (old.Status != "PENDING" || old.Memberships.Length == 0 ||
                    old.Memberships.Any(m => !CurrentMember(profile.KimiaCode, m)) ||
                    staff.Contains(old.TelegramUserId) ||
                    state.Groups.Any(g => g.Roles?.ContainsKey(old.TelegramUserId) == true))
                    throw new PilotException("نماینده یا اتصال گروه برای تأیید آماده نیست.");
                if (IdentityConflictFor(old.TelegramUserId, excludeRepresentativeId: old.Id))
                    throw new PilotException(MemberIdentityConflictMessage);
            }
            else if (old.Status == "REVOKED") return RepresentativeView(old, profile.KimiaCode);
            var now = clock.GetUtcNow();
            var updated = old with { Status = grant ? "GRANTED" : "REVOKED", Version = checked(old.Version + 1),
                GrantedAt = grant ? now : old.GrantedAt, GrantedBy = grant ? actor.TelegramId : old.GrantedBy,
                RevokedAt = grant ? null : now, RevokedBy = grant ? null : actor.TelegramId };
            SaveSecurity(() =>
            {
                foreach (var membership in old.Memberships.Where(m => CurrentMember(profile.KimiaCode, m)))
                {
                    var i = state.Groups.FindIndex(g => g.ChatId == membership.ChatId);
                    var group = state.Groups[i];
                    var members = group.Members.Where(u => u != old.TelegramUserId).ToList();
                    if (grant) members.Add(old.TelegramUserId);
                    state.Groups[i] = group with { Members = members };
                    Log("customer_sender", group.ChatId, null, $"actor={actor.TelegramId};sender={old.TelegramUserId};enabled={grant}");
                }
                RecordRepresentative(old, updated, grant ? "grant" : "revoke", actor.TelegramId);
            });
            return RepresentativeView(updated, profile.KimiaCode);
        }
    }
}
