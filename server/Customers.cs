using System.Globalization;
using System.Text.RegularExpressions;

internal sealed record CustomerProfile(Guid Id, string KimiaCode, string? Type, string? FirstName, string? LastName,
    string? OrganizationName, string? DisplayName, string? Mobile, long? TelegramUserId, string? TelegramUsername,
    string Status, string KimiaVerification, bool RequiresCompletion, DateTimeOffset CreatedAt, long? CreatedBy,
    DateTimeOffset UpdatedAt, long? UpdatedBy, long Version, Guid? CreationKey = null);
internal sealed record CustomerChange(Guid CustomerId, string Action, DateTimeOffset At, long? Actor,
    string? Reason, CustomerProfile? Before, CustomerProfile After);
internal sealed record CustomerDraft(string? KimiaCode, string? Type, string? FirstName, string? LastName,
    string? OrganizationName, string? DisplayName, string? Mobile, string? TelegramUserId, string? TelegramUsername,
    long? ExpectedVersion = null, Guid? Key = null);
internal sealed record CustomerStatusInput(string? Status, long ExpectedVersion, string? Reason);
internal sealed record CustomerListFilter(string? Search = null, string? Status = null, string? Type = null, int Page = 1, int PageSize = 25,
    string? Group = null, string? Tracking = null);
internal sealed class CustomerConflict : Exception;

sealed partial class Pilot
{
    private void CustomerOwner(StaffAccount actor)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
    }
    private CustomerProfile Customer(Guid id) => state.CustomerProfiles.SingleOrDefault(x => x.Id == id) ?? throw new ScopeDenied();
    private CustomerProfile? CustomerByCode(string? code) =>
        state.CustomerProfiles.SingleOrDefault(x => x.KimiaCode == code) ??
        (state.CustomerProfiles.Where(x => CustomerIdentifiers.Normalize(x.KimiaCode) == CustomerIdentifiers.Normalize(code))
            .Take(2).ToArray() is { Length: 1 } matches ? matches[0] : null);

    // Legacy profiles have no invented contact data. Preserve their existing operational eligibility.
    // Codes already referenced by financial records are never rewritten.
    private void BootstrapCustomers(IEnumerable<string> configured)
    {
        var existing = state.CustomerProfiles.Select(x => x.KimiaCode).ToHashSet(StringComparer.Ordinal);
        var codes = configured.Concat(state.Bindings.Select(x => x.Customer)).Concat(state.Groups.Select(x => x.Customer))
            .Concat(state.Messages.Select(x => x.Customer)).Concat(state.Orders.SelectMany(x => new[] { x.Payer, x.Receiver }))
            .Concat(state.ReceiveRequests.Select(x => x.IntroducingCustomer))
            .Concat(state.Allocations.SelectMany(x => x.Shares.Select(s => s.Payer)))
            .Concat(state.Entries.SelectMany(x => new[] { x.Debtor, x.Creditor }))
            .Concat(state.Postings.SelectMany(x => new[] { x.Payer, x.Receiver }));
        foreach (var code in codes.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
        {
            if (!existing.Add(code)) continue;
            var at = clock.GetUtcNow();
            var profile = new CustomerProfile(Guid.NewGuid(), code, null, null, null, null, null, null, null, null,
                "ACTIVE", "unavailable", true, at, null, at, null, 1);
            state.CustomerProfiles.Add(profile);
            state.CustomerChanges.Add(new(profile.Id, "bootstrap", at, null, null, null, profile));
        }
    }

    private bool CustomerActive(string code) =>
        state.CustomerProfiles.Any(x => x.KimiaCode == code && x.Status == "ACTIVE");

    private void RequireActive(string code)
    {
        var customer = state.CustomerProfiles.SingleOrDefault(x => x.KimiaCode == code)
            ?? throw new PilotException("مشتری موردنظر یافت نشد.");
        if (customer.Status == "INACTIVE") throw new PilotException("مشتری غیرفعال است.");
        if (customer.Status == "BLOCKED") throw new PilotException("مشتری مسدود است.");
    }

    private static string? ProfileText(string? value, int max = 250)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > max || trimmed.Any(char.IsControl)) throw new PilotException("اطلاعات مشتری نامعتبر است.");
        return trimmed;
    }

    internal static string NormalizeMobile(string? input)
    {
        var value = CustomerIdentifiers.Normalize(input);
        if (Regex.IsMatch(value, @"\A09[0-9]{9}\z")) return "+98" + value[1..];
        if (Regex.IsMatch(value, @"\A00989[0-9]{9}\z")) return "+" + value[2..];
        if (Regex.IsMatch(value, @"\A989[0-9]{9}\z")) return "+" + value;
        if (Regex.IsMatch(value, @"\A\+989[0-9]{9}\z")) return value;
        throw new PilotException("شماره موبایل ایران معتبر نیست؛ با ۰۹ یا ۹۸+ وارد کنید.");
    }

    private static string NewKimiaCode(string? raw)
    {
        var code = CustomerIdentifiers.Normalize(raw);
        if (code.Length is < 1 or > 128 || code.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) ||
            char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new PilotException("کد مشتری کیمیا معتبر نیست.");
        return code;
    }

    private CustomerProfile ValidProfile(CustomerDraft input, CustomerProfile basis, StaffAccount actor)
    {
        if (input.Type is not ("Individual" or "Organization")) throw new PilotException("نوع مشتری را انتخاب کنید.");
        var first = ProfileText(input.FirstName); var last = ProfileText(input.LastName);
        var organization = ProfileText(input.OrganizationName);
        if (input.Type == "Individual" && (first is null || last is null))
            throw new PilotException("نام و نام خانوادگی مشتری را وارد کنید.");
        if (input.Type == "Organization" && organization is null)
            throw new PilotException("نام سازمان را وارد کنید.");
        var mobile = NormalizeMobile(input.Mobile);
        long? user = string.IsNullOrWhiteSpace(input.TelegramUserId) ? null : CustomerIdentifiers.UserId(input.TelegramUserId);
        if (user is long identity && staff.Contains(identity))
            throw new PilotException("شناسه تلگرام مشتری باید از هویت کارکنان مستقل باشد.");
        if (user is long conflicting && IdentityConflictFor(conflicting, excludeProfileId: basis.Id))
            throw new PilotException(MemberIdentityConflictMessage);
        var username = ProfileText(input.TelegramUsername, 64)?.TrimStart('@');
        if (username is not null && !Regex.IsMatch(username, @"\A[A-Za-z0-9_]{1,64}\z"))
            throw new PilotException("نام کاربری تلگرام نامعتبر است.");
        return basis with { Type = input.Type, FirstName = first, LastName = last, OrganizationName = organization,
            DisplayName = ProfileText(input.DisplayName) ?? (input.Type == "Organization" ? organization : first + " " + last),
            Mobile = mobile, TelegramUserId = user, TelegramUsername = username, RequiresCompletion = false,
            UpdatedAt = clock.GetUtcNow(), UpdatedBy = actor.TelegramId };
    }

    private object CustomerView(CustomerProfile profile) => new
    {
        profile.Id, profile.KimiaCode, profile.Type, profile.FirstName, profile.LastName, profile.OrganizationName,
        profile.DisplayName, profile.Mobile, telegramUserId = profile.TelegramUserId?.ToString(CultureInfo.InvariantCulture),
        profile.TelegramUsername, profile.Status, profile.KimiaVerification, locallyRegistered = true,
        profile.RequiresCompletion, profile.CreatedAt, createdBy = profile.CreatedBy?.ToString(CultureInfo.InvariantCulture),
        profile.UpdatedAt, updatedBy = profile.UpdatedBy?.ToString(CultureInfo.InvariantCulture), profile.Version,
        groupCount = state.Bindings.Count(x => x.Customer == profile.KimiaCode && x.RevokedAt is null),
        representativeCount = state.Representatives.Count(x => x.CustomerId == profile.Id && x.Status == "GRANTED" && x.Memberships.Any(m => CurrentMember(profile.KimiaCode, m))),
        balanceAvailability = "not_checked",
        lastActivity = state.Messages.Where(x => x.Customer == profile.KimiaCode)
            .Select(x => x.ReceivedAt ?? x.SentAt).Append(profile.UpdatedAt).Max()
    };

    internal object ListCustomers(StaffAccount actor, CustomerListFilter filter)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            if (filter.Page < 1 || filter.PageSize is < 1 or > 100 || filter.Search?.Length > 250 ||
                filter.Group?.Length > 250 || filter.Tracking?.Length > 250 ||
                filter.Status is not (null or "" or "ACTIVE" or "INACTIVE" or "BLOCKED") ||
                filter.Type is not (null or "" or "Individual" or "Organization"))
                throw new PilotException("فیلتر یا صفحه نامعتبر است.");
            var q = CustomerIdentifiers.Normalize(filter.Search);
            var scoped = string.IsNullOrWhiteSpace(filter.Group) && string.IsNullOrWhiteSpace(filter.Tracking) ? null :
                DossierSearchCodes(actor, CustomerIdentifiers.Normalize(filter.Group), CustomerIdentifiers.Normalize(filter.Tracking));
            var results = state.CustomerProfiles.Where(x =>
                (scoped is null || scoped.Contains(x.KimiaCode)) &&
                (string.IsNullOrEmpty(filter.Status) || x.Status == filter.Status) &&
                (string.IsNullOrEmpty(filter.Type) || x.Type == filter.Type) &&
                (q.Length == 0 || new[] { x.KimiaCode, x.FirstName, x.LastName, x.OrganizationName, x.DisplayName, x.Mobile,
                    x.Mobile is { } m && m.StartsWith("+98") ? "0" + m[3..] : null,
                    x.TelegramUserId?.ToString(CultureInfo.InvariantCulture) }.Any(v =>
                        v is not null && CustomerIdentifiers.Normalize(v).Contains(q, StringComparison.OrdinalIgnoreCase))))
                .OrderBy(x => x.KimiaCode, StringComparer.Ordinal).ToArray();
            var skip = (long)(filter.Page - 1) * filter.PageSize;
            DossierAudit(actor, "dossier_search", null, $"count={results.Length}");
            return new { total = results.Length, filter.Page, filter.PageSize,
                items = skip >= results.Length ? [] : results.Skip((int)skip).Take(filter.PageSize).Select(CustomerView).ToArray() };
        }
    }

    internal object GetCustomer(StaffAccount actor, Guid id)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var profile = CustomerView(Customer(id));
            DossierAudit(actor, "dossier_profile", id, "accessed");
            return profile;
        }
    }

    internal object CreateCustomer(StaffAccount actor, CustomerDraft input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var code = NewKimiaCode(input.KimiaCode);
            if (input.Key == Guid.Empty) throw new PilotException("کلید ثبت مشتری معتبر نیست.");
            var now = clock.GetUtcNow();
            var profile = ValidProfile(input, new(Guid.NewGuid(), code, null, null, null, null, null, null, null, null,
                "ACTIVE", "unavailable", false, now, actor.TelegramId, now, actor.TelegramId, 1, input.Key), actor);
            if (input.Key is Guid key && state.CustomerProfiles.FirstOrDefault(x => x.CreationKey == key) is { } replay)
            {
                var original = state.CustomerChanges.First(x => x.CustomerId == replay.Id && x.Action == "create").After;
                if (original.KimiaCode != code || original.Type != profile.Type || original.FirstName != profile.FirstName ||
                    original.LastName != profile.LastName || original.OrganizationName != profile.OrganizationName ||
                    original.DisplayName != profile.DisplayName || original.Mobile != profile.Mobile ||
                    original.TelegramUserId != profile.TelegramUserId || original.TelegramUsername != profile.TelegramUsername)
                    throw new CustomerConflict();
                return CustomerView(replay);
            }
            if (state.CustomerProfiles.Any(x => CustomerIdentifiers.Normalize(x.KimiaCode) == code))
                throw new CustomerConflict();
            SaveSecurity(() =>
            {
                state.CustomerProfiles.Add(profile);
                state.CustomerChanges.Add(new(profile.Id, "create", now, actor.TelegramId, null, null, profile));
            });
            return CustomerView(profile);
        }
    }

    internal object EditCustomer(StaffAccount actor, Guid id, CustomerDraft input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var old = Customer(id);
            if (input.ExpectedVersion != old.Version) throw new CustomerConflict();
            if (input.KimiaCode is not null && input.KimiaCode != old.KimiaCode)
                throw new PilotException("کد تاریخی کیمیا قابل تغییر نیست.");
            var updated = ValidProfile(input, old with { Version = checked(old.Version + 1) }, actor);
            SaveSecurity(() =>
            {
                state.CustomerProfiles[state.CustomerProfiles.IndexOf(old)] = updated;
                state.CustomerChanges.Add(new(id, "edit", updated.UpdatedAt, actor.TelegramId, null, old, updated));
            });
            return CustomerView(updated);
        }
    }

    internal object ChangeCustomerStatus(StaffAccount actor, Guid id, CustomerStatusInput input)
    {
        lock (gate)
        {
            CustomerOwner(actor);
            var old = Customer(id);
            if (old.Version != input.ExpectedVersion) throw new CustomerConflict();
            if (input.Status is not ("ACTIVE" or "INACTIVE" or "BLOCKED")) throw new PilotException("وضعیت مشتری نامعتبر است.");
            if (old.Status == input.Status) return CustomerView(old);
            var reason = ProfileText(input.Reason, 1000);
            if ((old.Status == "BLOCKED" || input.Status == "BLOCKED") && reason is null)
                throw new PilotException("دلیل مسدود یا رفع مسدودی را وارد کنید.");
            var updated = old with { Status = input.Status, Version = checked(old.Version + 1),
                UpdatedAt = clock.GetUtcNow(), UpdatedBy = actor.TelegramId };
            SaveSecurity(() =>
            {
                state.CustomerProfiles[state.CustomerProfiles.IndexOf(old)] = updated;
                state.CustomerChanges.Add(new(id, "status", updated.UpdatedAt, actor.TelegramId, reason, old, updated));
                if (updated.Status != "ACTIVE")
                    for (int i = 0; i < state.Discoveries.Count; i++)
                        if (state.Discoveries[i].CustomerId == id && state.Discoveries[i].State is "pending" or "observed")
                            state.Discoveries[i] = state.Discoveries[i] with { State = "superseded" };
            });
            if (updated.Status != "ACTIVE")
                foreach (var key in links.Where(x => x.Value.Customer == old.KimiaCode).Select(x => x.Key).ToArray())
                    links.Remove(key);
            return CustomerView(updated);
        }
    }
}
