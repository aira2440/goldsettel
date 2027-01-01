using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// C11B — panel staff directory, role/scope management and existing-format (64-char hex) access keys.
// The existing 64-character access-key authentication and the existing Telegram-based independent
// approval challenge are preserved; only key hashes are persisted and a raw key is returned once.
sealed record StaffCreateInput(string? TelegramUserId, string? DisplayName, string? Role,
    string[]? ManagerCustomers = null, bool? ManagerGlobalEmergency = null);
sealed record StaffUpdateInput(string? DisplayName = null, string? Role = null, string[]? ManagerCustomers = null,
    bool? ManagerGlobalEmergency = null, long ExpectedVersion = 0);
sealed record StaffVersionInput(long ExpectedVersion);
sealed record StaffViewItem(string TelegramUserId, string DisplayName, int Role, string RoleKey, bool Active, string Source,
    bool HasAccessKey, int KeyVersion, DateTimeOffset? KeyIssuedAt, DateTimeOffset? KeyRevokedAt, string[] ManagerCustomers,
    bool ManagerGlobalEmergency, long Version, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);
sealed record StaffListResult(StaffViewItem[] Items);
sealed record StaffKeyIssued(string AccessKey, int KeyVersion, DateTimeOffset IssuedAt);
sealed class StaffConflict(string message) : Exception(message);

sealed partial class Pilot
{
    private const string OwnerProtectedMessage = "حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست.";
    private const string ManagerScopeMessage = "مدیر بدون دامنه به داده‌های مشتریان دسترسی ندارد؛ دامنهٔ مشتریان را تعیین کنید.";

    // Effective staff identities (active or inactive directory entries plus configured staff). Used by
    // identity-separation guards so a staff Telegram id can never become a customer or representative.
    private HashSet<long> staff
    {
        get
        {
            var ids = new HashSet<long>(configStaff);
            foreach (var entry in state.StaffDirectory ?? []) ids.Add(entry.TelegramUserId);
            return ids;
        }
    }

    // Effective review/assignment staff accounts: active directory entries holding a key plus legacy
    // configured accounts not superseded by a directory entry. Resolved live on every access.
    private StaffAccount[] reviewStaff
    {
        get
        {
            lock (gate)
            {
                var directory = state.StaffDirectory ?? [];
                var accounts = new List<StaffAccount>();
                foreach (var entry in directory)
                    if (entry.Active && entry.TokenSha256 is { } hash)
                        accounts.Add(new StaffAccount(entry.TelegramUserId, entry.Role, hash));
                foreach (var account in settings.Staff)
                    if (!directory.Any(entry => entry.TelegramUserId == account.TelegramId))
                        accounts.Add(account);
                return accounts.ToArray();
            }
        }
    }

    // Directory-first authentication: an active directory entry with a matching hash wins; legacy
    // config tokens are accepted only for Telegram ids that have no directory entry (active or inactive).
    internal StaffAccount? AuthenticatePanel(byte[] digest)
    {
        lock (gate)
        {
            var directory = state.StaffDirectory ?? [];
            foreach (var entry in directory)
                if (entry.Active && entry.TokenSha256 is { } hash &&
                    CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(hash)))
                    return new StaffAccount(entry.TelegramUserId, entry.Role, hash);
            foreach (var account in settings.Staff)
                if (!directory.Any(entry => entry.TelegramUserId == account.TelegramId) &&
                    CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(account.TokenSha256)))
                    return account;
            return null;
        }
    }

    // Manager scope comes from the directory entry when one exists (any role), otherwise from the
    // legacy configured scopes by Telegram id. A manager without scope fails closed.
    // C11J: an inactive directory entry yields no scope and still supersedes legacy config scope
    // (no fallback to managerSettings.Scopes for ids that have a directory entry).
    internal ManagerScope? ManagerScopeFor(long telegramId)
    {
        lock (gate)
        {
            // AUTH-04: an in-memory panel-session actor key resolves only to its explicit panel-account
            // CustomerScope (Manager selected role) and never falls back to Telegram-keyed directory or
            // legacy config scopes; an empty scope fails closed (no implicit all-customers scope).
            if (panelSessionIdsByActorKey.TryGetValue(telegramId, out var panelSessionId) &&
                panelSessionsById.TryGetValue(panelSessionId, out var panelSession))
            {
                var actor = new StaffAccount(telegramId, panelSession.Role, "", panelSession.AccountId, panelSession.Id);
                return TryPanelAccountForActor(actor, out var panelAccount) && panelSession.Role == StaffRole.Manager
                    ? new ManagerScope(panelAccount.CustomerScope ?? [], false) : null;
            }
            if ((state.StaffDirectory ?? []).FirstOrDefault(entry => entry.TelegramUserId == telegramId) is { } entry)
                return entry.Role == StaffRole.Manager && entry.Active
                    ? new ManagerScope(entry.ManagerCustomers ?? [], entry.ManagerGlobalEmergency) : null;
            return managerSettings.Scopes?.GetValueOrDefault(telegramId);
        }
    }

    // C11J — an actor captured at request start must still be the current panel account before any
    // sensitive mutation: an active directory entry with the same role and key hash, or a legacy
    // config account not superseded by a directory entry. Deactivated, role-changed or key-rotated
    // actors fail closed.
    internal bool IsCurrentActor(StaffAccount actor)
    {
        lock (gate)
        {
            if (DirectoryEntry(actor.TelegramId) is { } entry)
                return entry.Active && entry.Role == actor.Role &&
                    string.Equals(entry.TokenSha256, actor.TokenSha256, StringComparison.OrdinalIgnoreCase);
            return settings.Staff.Any(account => account.TelegramId == actor.TelegramId && account.Role == actor.Role &&
                string.Equals(account.TokenSha256, actor.TokenSha256, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static StaffRole StaffRoleFromKey(string? role, bool allowMissing, StaffRole current) => role switch
    {
        null when allowMissing => current,
        null => throw new PilotException("نقش پنل الزامی است."),
        "manager" => StaffRole.Manager,
        "operator" => StaffRole.Operator,
        "accountant" => StaffRole.Accountant,
        "support" => StaffRole.Support,
        "owner" => throw new PilotException("نقش مالک قابل تخصیص نیست؛ حساب مالک فقط از راه‌اندازی اولیه شناخته می‌شود."),
        _ => throw new PilotException("نقش پنل معتبر نیست.")
    };

    internal static string StaffRoleKey(StaffRole role) => role switch
    {
        StaffRole.Owner => "owner",
        StaffRole.Operator => "operator",
        StaffRole.Accountant => "accountant",
        StaffRole.Manager => "manager",
        StaffRole.Support => "support",
        _ => throw new PilotException("نقش پنل معتبر نیست.")
    };

    private static string StaffRoleLabel(StaffRole role) => role switch
    {
        StaffRole.Owner => "مالک",
        StaffRole.Operator => "اپراتور",
        StaffRole.Accountant => "حساب‌دار",
        StaffRole.Manager => "مدیر",
        StaffRole.Support => "پشتیبان",
        _ => throw new PilotException("نقش پنل معتبر نیست.")
    };

    private static int StaffRoleRank(StaffRole role) => role switch
    {
        StaffRole.Owner => 0,
        StaffRole.Manager => 1,
        StaffRole.Operator => 2,
        StaffRole.Accountant => 3,
        StaffRole.Support => 4,
        _ => 5
    };

    private static string CleanStaffDisplayName(string? value)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is < 1 or > 100) throw new PilotException("نام نمایشی باید بین ۱ تا ۱۰۰ نویسه باشد.");
        return name;
    }

    private static string[] CleanManagerCustomers(string[]? values)
    {
        if (values is null) return [];
        var result = new List<string>();
        foreach (var raw in values)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value) || value.Length > 128)
                throw new PilotException("کد مشتری دامنهٔ مدیر معتبر نیست.");
            if (!result.Contains(value, StringComparer.Ordinal)) result.Add(value);
        }
        return [.. result];
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string NewAccessKey() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static PilotException InvalidStaffDirectory() => new("دایرکتوری کاربران پنل معتبر نیست.");

    private void StaffOwnerActor(StaffAccount actor)
    {
        if (actor.Role != StaffRole.Owner || !IsOwner(actor.TelegramId)) throw new ScopeDenied();
    }

    private StaffDirectoryEntry? DirectoryEntry(long telegramUserId) =>
        (state.StaffDirectory ?? []).FirstOrDefault(entry => entry.TelegramUserId == telegramUserId);

    private (StaffDirectoryEntry? Entry, StaffAccount? Config) FindStaff(long telegramUserId) =>
        (DirectoryEntry(telegramUserId), settings.Staff.FirstOrDefault(account => account.TelegramId == telegramUserId));

    // Materializes the legacy config shape (with legacy Manager scope) without persisting it.
    private StaffDirectoryEntry LegacyEntry(StaffAccount account, Func<DateTimeOffset> now)
    {
        var scope = account.Role == StaffRole.Manager ? managerSettings.Scopes?.GetValueOrDefault(account.TelegramId) : null;
        var customers = account.Role == StaffRole.Manager ? CleanManagerCustomers(scope?.Customers) : [];
        return new StaffDirectoryEntry(Guid.NewGuid(), account.TelegramId, StaffRoleLabel(account.Role), account.Role, true,
            account.TokenSha256, 0, null, null, null, null,
            customers.Length > 0 ? customers : null, account.Role == StaffRole.Manager && scope?.GlobalEmergency == true,
            0, now(), null, now(), null);
    }

    private bool HashInUse(string hash, long telegramUserId)
    {
        var directory = state.StaffDirectory ?? [];
        foreach (var entry in directory)
            if (entry.TelegramUserId != telegramUserId && string.Equals(entry.TokenSha256, hash, StringComparison.OrdinalIgnoreCase))
                return true;
        foreach (var account in settings.Staff)
            if (account.TelegramId != telegramUserId && !directory.Any(entry => entry.TelegramUserId == account.TelegramId) &&
                string.Equals(account.TokenSha256, hash, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private StaffViewItem StaffView(StaffDirectoryEntry entry) =>
        new(StoreUnits.Id(entry.TelegramUserId), entry.DisplayName, (int)entry.Role, StaffRoleKey(entry.Role), entry.Active,
            "directory", entry.TokenSha256 is not null, entry.KeyVersion, entry.KeyIssuedAt, entry.KeyRevokedAt,
            entry.ManagerCustomers ?? [], entry.ManagerGlobalEmergency, entry.Version, entry.CreatedAt, entry.UpdatedAt);

    // Validates persisted directory state on load and before each staff mutation commit. Invalid state
    // fails closed; entries are never silently dropped.
    private void ValidateStaffDirectory()
    {
        var directory = state.StaffDirectory ?? [];
        var ids = new HashSet<long>();
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var superseded = directory.Select(entry => entry.TelegramUserId).ToHashSet();
        StaffDirectoryEntry? owner = null;
        foreach (var entry in directory)
        {
            if (entry is null || entry.TelegramUserId <= 0 || !ids.Add(entry.TelegramUserId) || !Enum.IsDefined(entry.Role))
                throw InvalidStaffDirectory();
            if (entry.DisplayName is null || entry.DisplayName.Length is < 1 or > 100 ||
                !string.Equals(entry.DisplayName, entry.DisplayName.Trim(), StringComparison.Ordinal))
                throw InvalidStaffDirectory();
            if (entry.TokenSha256 is not null &&
                (!Regex.IsMatch(entry.TokenSha256, @"\A[0-9a-f]{64}\z") || !hashes.Add(entry.TokenSha256)))
                throw InvalidStaffDirectory();
            if (entry.KeyVersion < 0 || entry.Version < 1 || (entry.TokenSha256 is not null && entry.KeyVersion < 1))
                throw InvalidStaffDirectory();
            if (entry.Role == StaffRole.Owner)
            {
                if (owner is not null || configuredOwner != entry.TelegramUserId || !entry.Active) throw InvalidStaffDirectory();
                owner = entry;
            }
            // The configured Owner cannot be superseded by a non-owner directory entry.
            if (entry.TelegramUserId == configuredOwner && entry.Role != StaffRole.Owner) throw InvalidStaffDirectory();
            if (entry.ManagerCustomers is { } customers &&
                (customers.Length == 0 || customers.Any(customer => string.IsNullOrWhiteSpace(customer) ||
                    !string.Equals(customer, customer.Trim(), StringComparison.Ordinal) || customer.Length > 128) ||
                 customers.Distinct(StringComparer.Ordinal).Count() != customers.Length))
                throw InvalidStaffDirectory();
            if (entry.Role == StaffRole.Manager && !entry.ManagerGlobalEmergency && entry.ManagerCustomers is not { Length: > 0 })
                throw InvalidStaffDirectory();
            if (entry.Role != StaffRole.Manager && (entry.ManagerGlobalEmergency || entry.ManagerCustomers is { Length: > 0 }))
                throw InvalidStaffDirectory();
            if (state.CustomerProfiles.Any(profile => profile.TelegramUserId == entry.TelegramUserId) ||
                state.Representatives.Any(representative => representative.TelegramUserId == entry.TelegramUserId))
                throw InvalidStaffDirectory();
        }
        foreach (var account in settings.Staff)
            if (!superseded.Contains(account.TelegramId) && account.TokenSha256 is not null && !hashes.Add(account.TokenSha256))
                throw InvalidStaffDirectory();
    }

    private List<StaffDirectoryEntry> DirectoryForWrite()
    {
        state.StaffDirectory ??= [];
        return state.StaffDirectory;
    }

    private static StaffConflict StaleStaff() => new("اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.");

    internal StaffListResult ListStaff(StaffAccount actor)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var directory = state.StaffDirectory ?? [];
            var superseded = directory.Select(entry => entry.TelegramUserId).ToHashSet();
            var items = new List<StaffViewItem>();
            foreach (var entry in directory) items.Add(StaffView(entry));
            foreach (var account in settings.Staff)
            {
                if (superseded.Contains(account.TelegramId)) continue;
                var scope = account.Role == StaffRole.Manager ? managerSettings.Scopes?.GetValueOrDefault(account.TelegramId) : null;
                items.Add(new StaffViewItem(StoreUnits.Id(account.TelegramId), StaffRoleLabel(account.Role), (int)account.Role,
                    StaffRoleKey(account.Role), true, "legacy-config", true, 0, null, null,
                    account.Role == StaffRole.Manager ? CleanManagerCustomers(scope?.Customers) : [],
                    account.Role == StaffRole.Manager && scope?.GlobalEmergency == true, 0, null, null));
            }
            return new StaffListResult([.. items
                .OrderBy(item => item.Role is >= 0 and <= 4 ? StaffRoleRank((StaffRole)item.Role) : 5)
                .ThenBy(item => item.DisplayName, StringComparer.Ordinal)
                .ThenBy(item => item.TelegramUserId.Length)
                .ThenBy(item => item.TelegramUserId, StringComparer.Ordinal)]);
        }
    }

    // C11I — one shared identity-conflict helper (Q-38). Counts the identity categories that would
    // share telegramUserId in the proposed final state: effective staff, a customer profile and a
    // non-REVOKED representative. A non-null excludeProfileId / excludeRepresentativeId names the
    // profile / representative being created or updated: its own persisted row is excluded from the
    // scan and it counts once as the proposed identity. Conflict when more than one identity would
    // hold the Telegram id; never silently remove or merge identities. Called with no exclusions
    // (CreateStaff) it counts only the persisted identities, exactly as before.
    private bool IdentityConflictFor(long telegramUserId, Guid? excludeProfileId = null, Guid? excludeRepresentativeId = null)
    {
        var identities =
            (staff.Contains(telegramUserId) ? 1 : 0) +
            (excludeProfileId is not null || state.CustomerProfiles.Any(profile => profile.TelegramUserId == telegramUserId && profile.Id != excludeProfileId) ? 1 : 0) +
            (excludeRepresentativeId is not null || state.Representatives.Any(representative => representative.TelegramUserId == telegramUserId && representative.Status != "REVOKED" && representative.Id != excludeRepresentativeId) ? 1 : 0);
        return identities > 1;
    }

    // C11E — panel-account link from a member: identities that already carry more than one of the
    // staff / customer / active-representative identities are conflicting members (C11D
    // conflict=true) and fail closed until the conflict is resolved explicitly; single-identity
    // collisions keep the existing C11B conflict messages.
    private bool StaffIdentityConflict(long telegramUserId) => IdentityConflictFor(telegramUserId);

    internal StaffViewItem CreateStaff(StaffAccount actor, StaffCreateInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var telegramUserId = CustomerIdentifiers.UserId(input.TelegramUserId);
            var displayName = CleanStaffDisplayName(input.DisplayName);
            var role = StaffRoleFromKey(input.Role, allowMissing: false, default);
            if (StaffIdentityConflict(telegramUserId)) throw new PilotException(MemberIdentityConflictMessage);
            if (DirectoryEntry(telegramUserId) is not null || settings.Staff.Any(account => account.TelegramId == telegramUserId))
                throw new StaffConflict("این شناسهٔ تلگرام قبلاً به‌عنوان کاربر پنل ثبت شده است.");
            if (state.CustomerProfiles.Any(profile => profile.TelegramUserId == telegramUserId) ||
                state.Representatives.Any(representative => representative.TelegramUserId == telegramUserId))
                throw new StaffConflict("این شناسهٔ تلگرام متعلق به مشتری یا نماینده است و نمی‌تواند کاربر پنل شود.");
            var customers = CleanManagerCustomers(input.ManagerCustomers);
            var global = role == StaffRole.Manager && input.ManagerGlobalEmergency == true;
            if (role == StaffRole.Manager && customers.Length == 0 && !global) throw new PilotException(ManagerScopeMessage);
            var now = clock.GetUtcNow();
            var entry = new StaffDirectoryEntry(Guid.NewGuid(), telegramUserId, displayName, role, true, null, 0, null, null,
                null, null, role == StaffRole.Manager && customers.Length > 0 ? customers : null, global, 1, now, actor.TelegramId,
                now, actor.TelegramId);
            StaffViewItem? view = null;
            SaveSecurity(() =>
            {
                DirectoryForWrite().Add(entry);
                ValidateStaffDirectory();
                Log("staff_created", null, null, $"actor={actor.TelegramId};target={telegramUserId};role={StaffRoleKey(role)}");
                view = StaffView(entry);
            });
            return view!;
        }
    }

    internal StaffViewItem UpdateStaff(StaffAccount actor, long telegramUserId, StaffUpdateInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var (entry, config) = FindStaff(telegramUserId);
            if (entry is null && config is null) throw new AppNotFound();
            var currentRole = entry?.Role ?? config!.Role;
            var version = entry?.Version ?? 0;
            if (input.ExpectedVersion != version) throw StaleStaff();
            if (currentRole == StaffRole.Owner)
            {
                // Owner: role/identity/active are protected. Only the display name of an existing
                // directory Owner entry may be edited; a config-only Owner is never converted here
                // (that would drop its key without a rotation).
                if (input.Role is not null || input.ManagerCustomers is { Length: > 0 } || input.ManagerGlobalEmergency == true ||
                    entry is null)
                    throw new PilotException(OwnerProtectedMessage);
                var ownerName = input.DisplayName is null ? entry.DisplayName : CleanStaffDisplayName(input.DisplayName);
                var ownerNow = clock.GetUtcNow();
                var ownerUpdated = entry with { DisplayName = ownerName, Version = checked(entry.Version + 1), UpdatedAt = ownerNow, UpdatedBy = actor.TelegramId };
                StaffViewItem? ownerView = null;
                SaveSecurity(() =>
                {
                    var directory = DirectoryForWrite();
                    directory[directory.FindIndex(item => item.TelegramUserId == telegramUserId)] = ownerUpdated;
                    ValidateStaffDirectory();
                    Log("staff_updated", null, null, $"actor={actor.TelegramId};target={telegramUserId};role=owner");
                    ownerView = StaffView(ownerUpdated);
                });
                return ownerView!;
            }
            var role = StaffRoleFromKey(input.Role, allowMissing: true, currentRole);
            var displayName = input.DisplayName is null
                ? (entry?.DisplayName ?? StaffRoleLabel(currentRole)) : CleanStaffDisplayName(input.DisplayName);
            var legacyScope = currentRole == StaffRole.Manager ? managerSettings.Scopes?.GetValueOrDefault(telegramUserId) : null;
            var currentCustomers = entry is not null ? entry.ManagerCustomers : legacyScope?.Customers;
            var currentGlobal = entry is not null ? entry.ManagerGlobalEmergency : legacyScope?.GlobalEmergency == true;
            var customers = input.ManagerCustomers is null ? CleanManagerCustomers(currentCustomers) : CleanManagerCustomers(input.ManagerCustomers);
            var global = input.ManagerGlobalEmergency ?? currentGlobal;
            if (role != StaffRole.Manager) { customers = []; global = false; }
            else if (customers.Length == 0 && !global) throw new PilotException(ManagerScopeMessage);
            var now = clock.GetUtcNow();
            var updated = entry is null
                ? new StaffDirectoryEntry(Guid.NewGuid(), telegramUserId, displayName, role, true, null, 0, null, null, null, null,
                    customers.Length > 0 ? customers : null, global, 1, now, actor.TelegramId, now, actor.TelegramId)
                : entry with { DisplayName = displayName, Role = role, ManagerCustomers = customers.Length > 0 ? customers : null,
                    ManagerGlobalEmergency = global, Version = checked(entry.Version + 1), UpdatedAt = now, UpdatedBy = actor.TelegramId };
            StaffViewItem? view = null;
            SaveSecurity(() =>
            {
                var directory = DirectoryForWrite();
                var index = directory.FindIndex(item => item.TelegramUserId == telegramUserId);
                if (index >= 0) directory[index] = updated; else directory.Add(updated);
                ValidateStaffDirectory();
                Log("staff_updated", null, null, $"actor={actor.TelegramId};target={telegramUserId};role={StaffRoleKey(role)}");
                view = StaffView(updated);
            });
            return view!;
        }
    }

    internal StaffViewItem DeactivateStaff(StaffAccount actor, long telegramUserId, StaffVersionInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var (entry, config) = FindStaff(telegramUserId);
            if (entry is null && config is null) throw new AppNotFound();
            var currentRole = entry?.Role ?? config!.Role;
            var version = entry?.Version ?? 0;
            if (input.ExpectedVersion != version) throw StaleStaff();
            if (currentRole == StaffRole.Owner) throw new PilotException(OwnerProtectedMessage);
            if (entry is { Active: false }) throw new PilotException("کاربر پنل غیرفعال است.");
            var now = clock.GetUtcNow();
            var updated = entry is null
                ? LegacyEntry(config!, () => now) with { Active = false, TokenSha256 = null, KeyRevokedAt = now, KeyRevokedBy = actor.TelegramId,
                    Version = 1, CreatedAt = now, CreatedBy = actor.TelegramId, UpdatedAt = now, UpdatedBy = actor.TelegramId }
                : entry with { Active = false, TokenSha256 = null, KeyRevokedAt = now, KeyRevokedBy = actor.TelegramId,
                    Version = checked(entry.Version + 1), UpdatedAt = now, UpdatedBy = actor.TelegramId };
            StaffViewItem? view = null;
            SaveSecurity(() =>
            {
                var directory = DirectoryForWrite();
                var index = directory.FindIndex(item => item.TelegramUserId == telegramUserId);
                if (index >= 0) directory[index] = updated; else directory.Add(updated);
                ValidateStaffDirectory();
                Log("staff_deactivated", null, null, $"actor={actor.TelegramId};target={telegramUserId}");
                Log("staff_key_revoked", null, null, $"actor={actor.TelegramId};target={telegramUserId};keyVersion={updated.KeyVersion}");
                view = StaffView(updated);
            });
            return view!;
        }
    }

    internal StaffViewItem ReactivateStaff(StaffAccount actor, long telegramUserId, StaffVersionInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var entry = DirectoryEntry(telegramUserId);
            var config = settings.Staff.FirstOrDefault(account => account.TelegramId == telegramUserId);
            if (entry is null && config is null) throw new AppNotFound();
            if (entry is null) throw new PilotException("کاربر پنل فعال است.");
            if (entry.Role == StaffRole.Owner) throw new PilotException(OwnerProtectedMessage);
            if (input.ExpectedVersion != entry.Version) throw StaleStaff();
            if (entry.Active) throw new PilotException("کاربر پنل فعال است.");
            var now = clock.GetUtcNow();
            var updated = entry with { Active = true, Version = checked(entry.Version + 1), UpdatedAt = now, UpdatedBy = actor.TelegramId };
            StaffViewItem? view = null;
            SaveSecurity(() =>
            {
                var directory = DirectoryForWrite();
                directory[directory.FindIndex(item => item.TelegramUserId == telegramUserId)] = updated;
                ValidateStaffDirectory();
                Log("staff_reactivated", null, null, $"actor={actor.TelegramId};target={telegramUserId}");
                view = StaffView(updated);
            });
            return view!;
        }
    }

    internal StaffKeyIssued IssueStaffKey(StaffAccount actor, long telegramUserId, StaffVersionInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var (entry, config) = FindStaff(telegramUserId);
            if (entry is null && config is null) throw new AppNotFound();
            var currentRole = entry?.Role ?? config!.Role;
            var version = entry?.Version ?? 0;
            if (input.ExpectedVersion != version) throw StaleStaff();
            if (entry is { Active: false }) throw new PilotException("برای کاربر غیرفعال نمی‌توان کلید دسترسی صادر کرد.");
            string accessKey, hash;
            do { accessKey = NewAccessKey(); hash = Sha256Hex(accessKey); } while (HashInUse(hash, telegramUserId));
            var now = clock.GetUtcNow();
            var updated = entry is null
                ? LegacyEntry(config!, () => now) with { TokenSha256 = hash, KeyVersion = 1, KeyIssuedAt = now, KeyIssuedBy = actor.TelegramId,
                    KeyRevokedAt = null, KeyRevokedBy = null, Version = 1, CreatedAt = now, CreatedBy = actor.TelegramId, UpdatedAt = now, UpdatedBy = actor.TelegramId }
                : entry with { TokenSha256 = hash, KeyVersion = checked(entry.KeyVersion + 1), KeyIssuedAt = now, KeyIssuedBy = actor.TelegramId,
                    KeyRevokedAt = null, KeyRevokedBy = null, Version = checked(entry.Version + 1), UpdatedAt = now, UpdatedBy = actor.TelegramId };
            StaffKeyIssued? issued = null;
            SaveSecurity(() =>
            {
                var directory = DirectoryForWrite();
                var index = directory.FindIndex(item => item.TelegramUserId == telegramUserId);
                if (index >= 0) directory[index] = updated; else directory.Add(updated);
                ValidateStaffDirectory();
                Log("staff_key_issued", null, null, $"actor={actor.TelegramId};target={telegramUserId};keyVersion={updated.KeyVersion}");
                issued = new StaffKeyIssued(accessKey, updated.KeyVersion, now);
            });
            return issued!;
        }
    }

    internal StaffViewItem RevokeStaffKey(StaffAccount actor, long telegramUserId, StaffVersionInput input)
    {
        lock (gate)
        {
            StaffOwnerActor(actor);
            var (entry, config) = FindStaff(telegramUserId);
            if (entry is null && config is null) throw new AppNotFound();
            var currentRole = entry?.Role ?? config!.Role;
            var version = entry?.Version ?? 0;
            if (input.ExpectedVersion != version) throw StaleStaff();
            if (currentRole == StaffRole.Owner) throw new PilotException("برای تغییر کلید مالک، کلید جدید صادر کنید.");
            if (entry is not null && entry.TokenSha256 is null) throw new PilotException("کلید دسترسی فعالی برای این کاربر وجود ندارد.");
            var now = clock.GetUtcNow();
            var updated = entry is null
                ? LegacyEntry(config!, () => now) with { TokenSha256 = null, KeyRevokedAt = now, KeyRevokedBy = actor.TelegramId,
                    Version = 1, CreatedAt = now, CreatedBy = actor.TelegramId, UpdatedAt = now, UpdatedBy = actor.TelegramId }
                : entry with { TokenSha256 = null, KeyRevokedAt = now, KeyRevokedBy = actor.TelegramId,
                    Version = checked(entry.Version + 1), UpdatedAt = now, UpdatedBy = actor.TelegramId };
            StaffViewItem? view = null;
            SaveSecurity(() =>
            {
                var directory = DirectoryForWrite();
                var index = directory.FindIndex(item => item.TelegramUserId == telegramUserId);
                if (index >= 0) directory[index] = updated; else directory.Add(updated);
                ValidateStaffDirectory();
                Log("staff_key_revoked", null, null, $"actor={actor.TelegramId};target={telegramUserId};keyVersion={updated.KeyVersion}");
                view = StaffView(updated);
            });
            return view!;
        }
    }
}
