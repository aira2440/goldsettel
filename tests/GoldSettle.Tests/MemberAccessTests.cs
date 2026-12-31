using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// C11D — member identity classification + three-plane access read model (read-only; no access
// granted, no state mutation, no token hash/key/password/passkey exposed). Synthetic data only;
// real host/API + disposable PostgreSQL ([StageFact]) for every contract scenario E2E-C11D-1…4.
public sealed partial class BaselineTests
{
    private static readonly string C11DAppToken = new('3', 64);
    private const long C11DChannel12 = long.MaxValue - 12;
    private static readonly DateTimeOffset C11DNow = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");

    private static readonly string C11DRolesCatalogJson = """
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

    private static string C11DHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static void C11DAssertNoSecrets(string json, params string[] secrets)
    {
        Assert.DoesNotContain("tokenSha256", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passkey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"hash\"", json, StringComparison.OrdinalIgnoreCase);
        foreach (var secret in secrets)
            if (secret.Length > 0) Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
    }

    private static async Task<JsonElement> C11DMembers(HttpClient client, long chat, int pageSize = 100)
    {
        using var response = await client.GetAsync($"/api/groups/{chat}/members?pageSize={pageSize}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement C11DItem(JsonElement page, long userId) =>
        page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("userId").GetInt64() == userId);

    private static void C11DAssertIndicators(JsonElement item, bool staff, bool staffActive, bool representative,
        bool customer, bool panelAccount)
    {
        var indicators = item.GetProperty("indicators");
        Assert.Equal(staff, indicators.GetProperty("staff").GetBoolean());
        Assert.Equal(staffActive, indicators.GetProperty("staffActive").GetBoolean());
        Assert.Equal(representative, indicators.GetProperty("representative").GetBoolean());
        Assert.Equal(customer, indicators.GetProperty("customer").GetBoolean());
        Assert.Equal(panelAccount, indicators.GetProperty("panelAccount").GetBoolean());
    }

    private static void C11DAssertPanelAccount(JsonElement item, string telegramUserId, int role, bool active, string source)
    {
        var account = item.GetProperty("panelAccount");
        Assert.Equal(JsonValueKind.Object, account.ValueKind);
        Assert.Equal(telegramUserId, account.GetProperty("telegramUserId").GetString());
        Assert.Equal(role, account.GetProperty("role").GetInt32());
        Assert.Equal(active, account.GetProperty("active").GetBoolean());
        Assert.Equal(source, account.GetProperty("source").GetString());
    }

    // Domain-state snapshot: the audit Activity list is excluded because route-level 403 denials
    // legitimately append authorization_denied audit rows (asserted separately).
    private static string C11DSnapshot(Pilot pilot) =>
        JsonSerializer.Serialize(pilot.Snapshot() with { Activity = [] }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static void C11DAssertOnlyDeniedAudit(PilotState before, PilotState after, params (long Actor, int Count)[] expected)
    {
        Assert.Equal(before.Activity, after.Activity.Take(before.Activity.Count));
        var added = after.Activity.Skip(before.Activity.Count).ToList();
        Assert.All(added, row => Assert.Equal("authorization_denied", row.Kind));
        foreach (var (actor, count) in expected)
            Assert.Equal(count, added.Count(row => row.Outcome == $"actor={actor}"));
        Assert.Equal(expected.Sum(x => x.Count), added.Count);
    }

    // E2E-C11D-1: exact classification/indicators for active + inactive directory staff, legacy
    // config staff, PENDING/GRANTED/REVOKED representatives, customer profile and unclassified.
    [StageFact]
    public async Task C11D_ListClassifiesMemberIdentitiesWithExactIndicators()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new StaffApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var profile12Id = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;

        // Directory staff: active and inactive, created through the real Owner approval flow.
        await approver.Ok(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880001", displayName = "اپراتور فعال", role = "operator" });
        await approver.Ok(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880002", displayName = "حساب‌دار غیرفعال", role = "accountant" });
        await approver.Ok(HttpMethod.Post, "/api/staff/880002/deactivate", new { expectedVersion = 1 });

        // Representatives through existing routes: PENDING, GRANTED and REVOKED.
        var pending = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880003/representative",
            new { fullName = "نماینده در انتظار", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880003" }));
        Assert.Equal("PENDING", pending.GetProperty("status").GetString());
        var granted = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880004/representative",
            new { fullName = "نماینده مجاز", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880004" }));
        var revoked = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880007/representative",
            new { fullName = "نماینده لغوشده", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880007" }));
        await approver.Ok(HttpMethod.Post, $"/api/customers/{profile12Id}/representatives/{granted.GetProperty("id").GetGuid()}/grant",
            new { expectedVersion = 1 });
        await approver.Ok(HttpMethod.Post, $"/api/customers/{profile12Id}/representatives/{revoked.GetProperty("id").GetGuid()}/grant",
            new { expectedVersion = 1 });
        await approver.Ok(HttpMethod.Post, $"/api/customers/{profile12Id}/representatives/{revoked.GetProperty("id").GetGuid()}/revoke",
            new { expectedVersion = 2 });

        // Customer profile owning Telegram id 880005 (created through the existing customer route).
        var customer = await CMRead(await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0088", "Individual", "مشتری", "آزمایشی", null, null, "۰۹۱۲۳۴۵۶۷۸۹", "880005", null, Key: Guid.NewGuid())));
        var customerId = customer.GetProperty("id").GetGuid();

        // Observations after all approval updates (ids above the approval sequence).
        telegram.Enqueue(MemberChatUpdate(101, Group12, 880001, "member"));
        telegram.Enqueue(MemberChatUpdate(102, Group12, 880002, "member"));
        telegram.Enqueue(MemberChatUpdate(103, Group12, 880003, "member"));
        telegram.Enqueue(MemberChatUpdate(104, Group12, 880004, "member"));
        telegram.Enqueue(MemberChatUpdate(105, Group12, 880005, "member"));
        telegram.Enqueue(MemberChatUpdate(106, Group12, 880006, "member"));
        telegram.Enqueue(MemberChatUpdate(107, Group12, 880007, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 108, "C11D member observations");

        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, OwnerToken, new string('b', 64), new string('c', 64));
            var page = JsonDocument.Parse(text).RootElement;

            var activeDirectory = C11DItem(page, 880001);
            Assert.Equal("staff", activeDirectory.GetProperty("memberType").GetString());
            C11DAssertIndicators(activeDirectory, true, true, false, false, true);
            Assert.False(activeDirectory.GetProperty("conflict").GetBoolean());
            C11DAssertPanelAccount(activeDirectory, "880001", (int)StaffRole.Operator, true, "directory");
            Assert.Equal(JsonValueKind.Null, activeDirectory.GetProperty("representativeId").ValueKind);
            Assert.Equal(JsonValueKind.Null, activeDirectory.GetProperty("representativeVersion").ValueKind);
            Assert.Equal(JsonValueKind.Null, activeDirectory.GetProperty("representativeStatus").ValueKind);
            Assert.Equal(JsonValueKind.Null, activeDirectory.GetProperty("role").ValueKind);
            Assert.Equal(JsonValueKind.Null, activeDirectory.GetProperty("staffRole").ValueKind);

            var inactiveDirectory = C11DItem(page, 880002);
            Assert.Equal("staff", inactiveDirectory.GetProperty("memberType").GetString());
            C11DAssertIndicators(inactiveDirectory, true, false, false, false, true);
            Assert.False(inactiveDirectory.GetProperty("conflict").GetBoolean());
            C11DAssertPanelAccount(inactiveDirectory, "880002", (int)StaffRole.Accountant, false, "directory");

            var legacyStaff = C11DItem(page, op.TelegramId);
            Assert.Equal("staff", legacyStaff.GetProperty("memberType").GetString());
            C11DAssertIndicators(legacyStaff, true, true, false, false, false);
            Assert.False(legacyStaff.GetProperty("conflict").GetBoolean());
            C11DAssertPanelAccount(legacyStaff, "102", (int)StaffRole.Operator, true, "legacy-config");
            Assert.Equal((int)StaffRole.Operator, legacyStaff.GetProperty("staffRole").GetInt32());

            var legacyAccountant = C11DItem(page, accountant.TelegramId);
            Assert.Equal("staff", legacyAccountant.GetProperty("memberType").GetString());
            C11DAssertIndicators(legacyAccountant, true, true, false, false, false);
            C11DAssertPanelAccount(legacyAccountant, "103", (int)StaffRole.Accountant, true, "legacy-config");

            var pendingItem = C11DItem(page, 880003);
            Assert.Equal("representative", pendingItem.GetProperty("memberType").GetString());
            C11DAssertIndicators(pendingItem, false, false, true, false, false);
            Assert.False(pendingItem.GetProperty("conflict").GetBoolean());
            Assert.Equal(pending.GetProperty("id").GetGuid(), pendingItem.GetProperty("representativeId").GetGuid());
            Assert.Equal(1, pendingItem.GetProperty("representativeVersion").GetInt64());
            Assert.Equal("PENDING", pendingItem.GetProperty("representativeStatus").GetString());
            Assert.Equal(JsonValueKind.Null, pendingItem.GetProperty("panelAccount").ValueKind);
            Assert.Equal(JsonValueKind.Null, pendingItem.GetProperty("customerId").ValueKind);
            Assert.Equal(JsonValueKind.Null, pendingItem.GetProperty("customerCode").ValueKind);

            var grantedItem = C11DItem(page, 880004);
            Assert.Equal("representative", grantedItem.GetProperty("memberType").GetString());
            C11DAssertIndicators(grantedItem, false, false, true, false, false);
            Assert.False(grantedItem.GetProperty("conflict").GetBoolean());
            Assert.Equal(granted.GetProperty("id").GetGuid(), grantedItem.GetProperty("representativeId").GetGuid());
            Assert.Equal(2, grantedItem.GetProperty("representativeVersion").GetInt64());
            Assert.Equal("GRANTED", grantedItem.GetProperty("representativeStatus").GetString());
            Assert.True(grantedItem.GetProperty("senderAccess").GetBoolean());
            Assert.Equal(JsonValueKind.Null, grantedItem.GetProperty("panelAccount").ValueKind);

            var revokedItem = C11DItem(page, 880007);
            Assert.Equal("unclassified", revokedItem.GetProperty("memberType").GetString());
            C11DAssertIndicators(revokedItem, false, false, false, false, false);
            Assert.False(revokedItem.GetProperty("conflict").GetBoolean());
            Assert.Equal("REVOKED", revokedItem.GetProperty("representativeStatus").GetString());
            Assert.Equal(revoked.GetProperty("id").GetGuid(), revokedItem.GetProperty("representativeId").GetGuid());
            Assert.Equal(3, revokedItem.GetProperty("representativeVersion").GetInt64());
            Assert.False(revokedItem.GetProperty("senderAccess").GetBoolean());

            var customerItem = C11DItem(page, 880005);
            Assert.Equal("customer", customerItem.GetProperty("memberType").GetString());
            C11DAssertIndicators(customerItem, false, false, false, true, false);
            Assert.False(customerItem.GetProperty("conflict").GetBoolean());
            Assert.Equal(customerId, customerItem.GetProperty("customerId").GetGuid());
            Assert.Equal("0088", customerItem.GetProperty("customerCode").GetString());
            Assert.Equal(JsonValueKind.Null, customerItem.GetProperty("panelAccount").ValueKind);
            Assert.Equal(JsonValueKind.Null, customerItem.GetProperty("representativeId").ValueKind);

            var unknownItem = C11DItem(page, 880006);
            Assert.Equal("unclassified", unknownItem.GetProperty("memberType").GetString());
            C11DAssertIndicators(unknownItem, false, false, false, false, false);
            Assert.False(unknownItem.GetProperty("conflict").GetBoolean());
            Assert.Equal(JsonValueKind.Null, unknownItem.GetProperty("panelAccount").ValueKind);
            Assert.Equal(JsonValueKind.Null, unknownItem.GetProperty("representativeId").ValueKind);
            Assert.Equal(JsonValueKind.Null, unknownItem.GetProperty("representativeVersion").ValueKind);
        }
    }

    // E2E-C11D-2: legacy conflicting identities (staff+customer and staff+representative) are
    // flagged with precedence, never auto-resolved and never changing roles or access.
    [StageFact]
    public async Task C11D_ConflictMembersAreFlaggedWithoutAutoResolutionOrAccessChange()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        var profileIndex = state.CustomerProfiles.FindIndex(x => x.KimiaCode == "12");
        var profile12 = state.CustomerProfiles[profileIndex];
        // Legacy conflict 1: configured staff Telegram id 102 is also the bound customer's Telegram identity.
        state.CustomerProfiles[profileIndex] = profile12 with { TelegramUserId = 102 };
        // Legacy conflict 2: configured staff Telegram id 103 is also a GRANTED representative of customer 12.
        var conflictRepId = Guid.NewGuid();
        state.Representatives.Add(new CustomerRepresentative(conflictRepId, profile12.Id, "نماینده تعارضی", null, 103,
            [new RepresentativeMembership(Group12, 1)], "GRANTED", C11DNow, Owner, C11DNow, Owner));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Allow(OwnerAccount, Group12, op.TelegramId, StaffRole.Operator);
        await WaitForMember(() => pilot.Snapshot().Bot is not null, "telegram identity saved");
        var beforeState = pilot.Snapshot();
        var before = C11DSnapshot(pilot);

        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            var staffCustomer = C11DItem(page, 102);
            Assert.Equal("staff", staffCustomer.GetProperty("memberType").GetString());
            C11DAssertIndicators(staffCustomer, true, true, false, true, false);
            Assert.True(staffCustomer.GetProperty("conflict").GetBoolean());
            Assert.Equal(profile12.Id, staffCustomer.GetProperty("customerId").GetGuid());
            Assert.Equal("12", staffCustomer.GetProperty("customerCode").GetString());
            C11DAssertPanelAccount(staffCustomer, "102", (int)StaffRole.Operator, true, "legacy-config");
            Assert.Equal(JsonValueKind.Null, staffCustomer.GetProperty("representativeId").ValueKind);

            var staffRepresentative = C11DItem(page, 103);
            Assert.Equal("staff", staffRepresentative.GetProperty("memberType").GetString());
            C11DAssertIndicators(staffRepresentative, true, true, true, false, false);
            Assert.True(staffRepresentative.GetProperty("conflict").GetBoolean());
            Assert.Equal(conflictRepId, staffRepresentative.GetProperty("representativeId").GetGuid());
            Assert.Equal(1, staffRepresentative.GetProperty("representativeVersion").GetInt64());
            Assert.Equal("GRANTED", staffRepresentative.GetProperty("representativeStatus").GetString());
            C11DAssertPanelAccount(staffRepresentative, "103", (int)StaffRole.Accountant, true, "legacy-config");
        }
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members/102/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("staff", access.GetProperty("memberType").GetString());
            Assert.True(access.GetProperty("conflict").GetBoolean());
            C11DAssertIndicators(access, true, true, false, true, false);
            var groupPlane = access.GetProperty("planes").GetProperty("telegramGroup");
            Assert.Equal("12", groupPlane.GetProperty("customerCode").GetString());
            Assert.Equal(profile12.Id, groupPlane.GetProperty("customerId").GetGuid());
            Assert.False(groupPlane.GetProperty("membershipCurrent").GetBoolean());
            var webPanel = access.GetProperty("planes").GetProperty("webPanel");
            Assert.True(webPanel.GetProperty("linked").GetBoolean());
            Assert.Equal("legacy-config", webPanel.GetProperty("source").GetString());
        }
        using (var response = await operatorClient.GetAsync($"/api/groups/{Group12}/members/103/access"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // No automatic resolution, no role/access change, no observation mutation; the only persisted
        // delta is the route-level authorization_denied audit row for the operator's 403.
        Assert.Equal(before, C11DSnapshot(pilot));
        var after = pilot.Snapshot();
        C11DAssertOnlyDeniedAudit(beforeState, after, (op.TelegramId, 1));
        Assert.Equal("GRANTED", after.Representatives.Single(x => x.Id == conflictRepId).Status);
        Assert.Equal(102L, after.CustomerProfiles.Single(x => x.KimiaCode == "12").TelegramUserId);
        Assert.Equal("staff", pilot.SenderDisposition(Group12, 102));
        Assert.Equal("staff", pilot.SenderDisposition(Group12, 103));
        Assert.False(pilot.Snapshot().Groups.Single(x => x.ChatId == Group12).Roles?.ContainsKey(880103) == true);
    }

    // E2E-C11D-3 + E2E-C11D-4: Owner three-plane /access (read-only app status, no token hash/key,
    // inactive directory staff staffActive=false, legacy config staff staffActive=true), operator 403
    // on /access and panelAccount omitted from the member list, exact /api/access/roles catalog.
    [StageFact]
    public async Task C11D_AccessPlanesRolesCatalogAndOperatorRestrictions()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant], appSimulationEnabled: true,
            appAccounts: state => [
                new AppAccount(state.CustomerProfiles.Single(c => c.KimiaCode == "12").Id, "12", C11DChannel12, 1, C11DHash(C11DAppToken))
            ]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        state.StaffDirectory =
        [
            new StaffDirectoryEntry(Guid.NewGuid(), 880101, "اپراتور فعال", StaffRole.Operator, true, null, 0, null, null, null, null,
                null, false, 1, C11DNow, Owner, C11DNow, Owner),
            new StaffDirectoryEntry(Guid.NewGuid(), 880102, "حساب‌دار غیرفعال", StaffRole.Accountant, false, null, 0, null, null,
                C11DNow, Owner, null, false, 2, C11DNow, Owner, C11DNow, Owner)
        ];
        state.GroupMembers.Add(new GroupMemberObservation(Group12, 880101, "Sara", "Synthetic", "sara_syn", false,
            "chat_member", C11DNow, C11DNow, C11DNow, null, 0, "present"));
        state.GroupMembers.Add(new GroupMemberObservation(Group12, 880102, "Nima", "Synthetic", "nima_syn", false,
            "chat_member", C11DNow, C11DNow, C11DNow, null, 0, "present"));
        state.GroupMembers.Add(new GroupMemberObservation(Group12, 880103, "Guest", "Synthetic", "guest_syn", false,
            "chat_member", C11DNow, C11DNow, C11DNow, null, 0, "present"));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        using var accountantClient = MemberClient(host, new string('c', 64));
        using var anonymous = host.CreateClient();
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Allow(OwnerAccount, Group12, op.TelegramId, StaffRole.Operator);
        var beforeState = pilot.Snapshot();
        var before = C11DSnapshot(pilot);
        var appHash = C11DHash(C11DAppToken);

        // Owner member list: directory staff panelAccount objects and indicators (no key material).
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, C11DAppToken, appHash);
            var page = JsonDocument.Parse(text).RootElement;
            var activeDirectory = C11DItem(page, 880101);
            Assert.Equal("staff", activeDirectory.GetProperty("memberType").GetString());
            C11DAssertIndicators(activeDirectory, true, true, false, false, true);
            Assert.False(activeDirectory.GetProperty("conflict").GetBoolean());
            C11DAssertPanelAccount(activeDirectory, "880101", (int)StaffRole.Operator, true, "directory");
            var inactiveDirectory = C11DItem(page, 880102);
            C11DAssertIndicators(inactiveDirectory, true, false, false, false, true);
            C11DAssertPanelAccount(inactiveDirectory, "880102", (int)StaffRole.Accountant, false, "directory");
            var legacyStaff = C11DItem(page, op.TelegramId);
            C11DAssertIndicators(legacyStaff, true, true, false, false, false);
            C11DAssertPanelAccount(legacyStaff, "102", (int)StaffRole.Operator, true, "legacy-config");
        }

        // Owner /access: active directory staff → staff plane + webPanel + read-only app status.
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members/880101/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, C11DAppToken, appHash, OwnerToken);
            var access = JsonDocument.Parse(text).RootElement;
            var member = access.GetProperty("member");
            Assert.Equal(880101, member.GetProperty("userId").GetInt64());
            Assert.Equal("Sara Synthetic", member.GetProperty("displayName").GetString());
            Assert.Equal("present", member.GetProperty("status").GetString());
            Assert.Equal("chat_member", member.GetProperty("source").GetString());
            Assert.Equal(C11DNow, member.GetProperty("lastSeen").GetDateTimeOffset());
            Assert.False(member.GetProperty("isBot").GetBoolean());
            Assert.Equal("staff", access.GetProperty("memberType").GetString());
            C11DAssertIndicators(access, true, true, false, false, true);
            Assert.False(access.GetProperty("conflict").GetBoolean());
            var groupPlane = access.GetProperty("planes").GetProperty("telegramGroup");
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("role").ValueKind);
            Assert.False(groupPlane.GetProperty("senderAccess").GetBoolean());
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("representativeStatus").ValueKind);
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("representativeId").ValueKind);
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("representativeVersion").ValueKind);
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("customerCode").ValueKind);
            Assert.Equal(JsonValueKind.Null, groupPlane.GetProperty("customerId").ValueKind);
            Assert.False(groupPlane.GetProperty("membershipCurrent").GetBoolean());
            var webPanel = access.GetProperty("planes").GetProperty("webPanel");
            Assert.True(webPanel.GetProperty("linked").GetBoolean());
            Assert.Equal("880101", webPanel.GetProperty("telegramUserId").GetString());
            Assert.Equal("اپراتور فعال", webPanel.GetProperty("displayName").GetString());
            Assert.Equal((int)StaffRole.Operator, webPanel.GetProperty("role").GetInt32());
            Assert.True(webPanel.GetProperty("active").GetBoolean());
            Assert.Equal("directory", webPanel.GetProperty("source").GetString());
            var customerApp = access.GetProperty("planes").GetProperty("customerApp");
            Assert.True(customerApp.GetProperty("simulationEnabled").GetBoolean());
            var account = Assert.Single(customerApp.GetProperty("accounts").EnumerateArray().ToArray());
            Assert.Equal(C11DChannel12.ToString(), account.GetProperty("channelId").GetString());
            Assert.Equal(1, account.GetProperty("version").GetInt32());
            Assert.True(account.GetProperty("active").GetBoolean());
        }

        // Inactive directory staff → staffActive=false and webPanel.active=false.
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members/880102/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("staff", access.GetProperty("memberType").GetString());
            C11DAssertIndicators(access, true, false, false, false, true);
            Assert.False(access.GetProperty("conflict").GetBoolean());
            var webPanel = access.GetProperty("planes").GetProperty("webPanel");
            Assert.True(webPanel.GetProperty("linked").GetBoolean());
            Assert.False(webPanel.GetProperty("active").GetBoolean());
            Assert.Equal("directory", webPanel.GetProperty("source").GetString());
            Assert.Equal((int)StaffRole.Accountant, webPanel.GetProperty("role").GetInt32());
        }

        // Legacy config staff without a directory entry → staffActive=true, panelAccount=false,
        // webPanel source legacy-config; group role (below) exposed in the telegram group plane.
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members/102/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("staff", access.GetProperty("memberType").GetString());
            C11DAssertIndicators(access, true, true, false, false, false);
            Assert.False(access.GetProperty("conflict").GetBoolean());
            var groupPlane = access.GetProperty("planes").GetProperty("telegramGroup");
            Assert.Equal((int)StaffRole.Operator, groupPlane.GetProperty("role").GetInt32());
            Assert.False(groupPlane.GetProperty("senderAccess").GetBoolean());
            var webPanel = access.GetProperty("planes").GetProperty("webPanel");
            Assert.True(webPanel.GetProperty("linked").GetBoolean());
            Assert.Equal("102", webPanel.GetProperty("telegramUserId").GetString());
            Assert.Equal("اپراتور", webPanel.GetProperty("displayName").GetString());
            Assert.Equal((int)StaffRole.Operator, webPanel.GetProperty("role").GetInt32());
            Assert.True(webPanel.GetProperty("active").GetBoolean());
            Assert.Equal("legacy-config", webPanel.GetProperty("source").GetString());
        }

        // Unclassified member: no web panel link; app accounts still match the bound customer.
        using (var response = await owner.GetAsync($"/api/groups/{Group12}/members/880103/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("unclassified", access.GetProperty("memberType").GetString());
            C11DAssertIndicators(access, false, false, false, false, false);
            var webPanel = access.GetProperty("planes").GetProperty("webPanel");
            Assert.False(webPanel.GetProperty("linked").GetBoolean());
            Assert.Equal(JsonValueKind.Null, webPanel.GetProperty("telegramUserId").ValueKind);
            Assert.Equal(JsonValueKind.Null, webPanel.GetProperty("displayName").ValueKind);
            Assert.Equal(JsonValueKind.Null, webPanel.GetProperty("role").ValueKind);
            Assert.Equal(JsonValueKind.Null, webPanel.GetProperty("active").ValueKind);
            Assert.Equal(JsonValueKind.Null, webPanel.GetProperty("source").ValueKind);
            Assert.Single(access.GetProperty("planes").GetProperty("customerApp").GetProperty("accounts").EnumerateArray().ToArray());
        }

        // Bound customer 21 has no app account → empty accounts list.
        using (var response = await owner.GetAsync($"/api/groups/{Group21}/members/102/access"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            var customerApp = access.GetProperty("planes").GetProperty("customerApp");
            Assert.True(customerApp.GetProperty("simulationEnabled").GetBoolean());
            Assert.Empty(customerApp.GetProperty("accounts").EnumerateArray().ToArray());
        }
        // Unknown member → 404.
        using (var missing = await owner.GetAsync($"/api/groups/{Group12}/members/999999/access"))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Operator member list: basic classification fields only, panelAccount omitted (null, no
        // telegramUserId details), no secrets.
        using (var response = await operatorClient.GetAsync($"/api/groups/{Group12}/members?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, C11DAppToken, appHash, new string('b', 64));
            Assert.DoesNotContain("telegramUserId", text, StringComparison.OrdinalIgnoreCase);
            var page = JsonDocument.Parse(text).RootElement;
            foreach (var item in page.GetProperty("items").EnumerateArray())
            {
                Assert.True(item.TryGetProperty("memberType", out _));
                Assert.True(item.TryGetProperty("indicators", out var indicators));
                Assert.True(indicators.TryGetProperty("panelAccount", out _));
                Assert.True(item.TryGetProperty("conflict", out _));
                Assert.True(item.TryGetProperty("representativeId", out _));
                Assert.True(item.TryGetProperty("representativeVersion", out _));
                Assert.Equal(JsonValueKind.Null, item.GetProperty("panelAccount").ValueKind);
            }
            var activeDirectory = C11DItem(page, 880101);
            Assert.Equal("staff", activeDirectory.GetProperty("memberType").GetString());
            C11DAssertIndicators(activeDirectory, true, true, false, false, true);
            var legacyStaff = C11DItem(page, op.TelegramId);
            C11DAssertIndicators(legacyStaff, true, true, false, false, false);
        }
        using (var denied = await operatorClient.GetAsync($"/api/groups/{Group12}/members/880101/access"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await accountantClient.GetAsync($"/api/groups/{Group12}/members"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await accountantClient.GetAsync($"/api/groups/{Group12}/members/880101/access"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var unauthorized = await anonymous.GetAsync($"/api/groups/{Group12}/members/880101/access"))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using (var unauthorized = await anonymous.GetAsync("/api/access/roles"))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        // /api/access/roles: exact static catalog for Owner and Operator; accountant 403; read-only.
        foreach (var client in new[] { owner, operatorClient })
        {
            using var response = await client.GetAsync("/api/access/roles");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text);
            var actual = JsonDocument.Parse(text).RootElement;
            var expected = JsonDocument.Parse(C11DRolesCatalogJson).RootElement;
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        }
        using (var denied = await accountantClient.GetAsync("/api/access/roles"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // Allowed read-only GETs left the persisted domain state untouched; the only persisted deltas
        // are the route-level authorization_denied audit rows for the four 403 denials (401 anonymous
        // requests are rejected before the Pilot is reached and write no audit row).
        Assert.Equal(before, C11DSnapshot(pilot));
        C11DAssertOnlyDeniedAudit(beforeState, pilot.Snapshot(), (op.TelegramId, 1), (accountant.TelegramId, 3));
    }

    // C11E — member access actions. Synthetic data only; real host/API + disposable PostgreSQL
    // ([StageFact]) for every contract scenario E2E-C11E-1…4.
    private const string C11EConflictMessage = "تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.";

    private sealed class C11EApprover(HttpClient client, FakeTelegram telegram, long sequence = 500)
    {
        private long update = sequence;
        public async Task<(Guid Id, string Command, string? Action)> Start(string path, string body, HttpMethod? method = null)
        {
            using var response = await CMApprovalRequest(client, path, body, method: method);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.TryGetProperty("approvalRequired", out var required) && required.GetBoolean(),
                $"expected approval challenge for {path}: {json}");
            var prompt = json.GetProperty("approval");
            return (prompt.GetProperty("id").GetGuid(), prompt.GetProperty("command").GetString()!,
                prompt.TryGetProperty("action", out var action) ? action.GetString() : null);
        }
        public async Task Confirm((Guid Id, string Command, string? Action) challenge) =>
            await CMApprovalConfirm(client, telegram, (challenge.Id, challenge.Command), ++update);
        public async Task<HttpResponseMessage> Send(string path, string body, Guid? approval = null, HttpMethod? method = null) =>
            await CMApprovalRequest(client, path, body, approval, method);
        public async Task<(HttpStatusCode Status, string Text)> Status(HttpMethod method, string path, object payload)
        {
            var body = StaffBody(payload);
            var challenge = await Start(path, body, method);
            await Confirm(challenge);
            using var response = await Send(path, body, challenge.Id, method);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        public async Task<JsonElement> Ok(HttpMethod method, string path, object payload)
        {
            var (status, text) = await Status(method, path, payload);
            Assert.True(status == HttpStatusCode.OK, $"{method} {path} -> {(int)status} {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }
    }

    private static string C11EError(string text) => JsonDocument.Parse(text).RootElement.GetProperty("error").GetString()!;

    private static string C11EFinancialSnapshot(Pilot pilot)
    {
        var state = pilot.Snapshot();
        return JsonSerializer.Serialize(new
        {
            state.Orders, state.Entries, state.Postings, state.PaymentClaims, state.PaymentShares,
            state.NonPaymentReports, state.ExtraLedger, state.Trades, state.TradePostings, state.Obligations, state.ReceiveRequests
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    // E2E-C11E-1: representative grant/revoke from the member route through the existing Telegram-based
    // independent approval channel (scope selected by the body action, bound to the chat's customer);
    // status/history/list updated; stale version 409; mismatch rejected; operator forbidden.
    [StageFact]
    public async Task C11E_MemberRouteRepresentativeAccessUsesTelegramApprovalAndRejectsMismatchAndStale()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        var profile12 = state.CustomerProfiles.Single(x => x.KimiaCode == "12");
        var foreignMembershipRepId = Guid.NewGuid();
        state.Representatives.Add(new CustomerRepresentative(foreignMembershipRepId, profile12.Id, "نمایندهٔ عضویت دیگر", null, 880405,
            [new RepresentativeMembership(-9999, 1)], "PENDING", C11DNow, Owner));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var approver = new C11EApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var profile12Id = profile12.Id;
        var financialBefore = C11EFinancialSnapshot(pilot);

        telegram.Enqueue(MemberChatUpdate(101, Group12, 880401, "member"));
        telegram.Enqueue(MemberChatUpdate(102, Group12, 880402, "member"));
        telegram.Enqueue(MemberChatUpdate(103, Group12, 880406, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 104, "C11E member observations");

        // Existing member representative registration creates PENDING only (no access granted).
        var rep = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880401/representative",
            new { fullName = "نمایندهٔ آزمایشی", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880401" }));
        var repId = rep.GetProperty("id").GetGuid();
        Assert.Equal("PENDING", rep.GetProperty("status").GetString());
        Assert.Equal(1, rep.GetProperty("version").GetInt64());

        var route = $"/api/groups/{Group12}/members/880401/representative-access";
        var grant = StaffBody(new { action = "grant", representativeId = repId, expectedVersion = 1L });

        // Only the Owner may use this route (operator 403 before any approval challenge).
        using (var forbidden = await operatorClient.PostAsJsonAsync(route,
            new { action = "grant", representativeId = repId, expectedVersion = 1L }))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Missing approval: existing challenge response with the exact grant operation label, no mutation.
        using (var missing = await CMApprovalRequest(owner, route, grant))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var json = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal("اعطای دسترسی نماینده", json.GetProperty("approval").GetProperty("action").GetString());
        }
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == repId).Status);

        // Real independent Telegram approval: pending until confirmed, then the exact body applies once.
        var grantChallenge = await approver.Start(route, grant);
        Assert.Equal("اعطای دسترسی نماینده", grantChallenge.Action);
        using (var pending = await approver.Send(route, grant, grantChallenge.Id))
        {
            Assert.Equal(HttpStatusCode.Forbidden, pending.StatusCode);
            Assert.Contains("approvalPending", await pending.Content.ReadAsStringAsync());
        }
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == repId).Status);
        await approver.Confirm(grantChallenge);
        using (var granted = await approver.Send(route, grant, grantChallenge.Id))
        {
            Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
            var text = await granted.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, OwnerToken);
            var view = JsonDocument.Parse(text).RootElement;
            Assert.Equal(repId, view.GetProperty("id").GetGuid());
            Assert.Equal(profile12Id, view.GetProperty("customerId").GetGuid());
            Assert.Equal("880401", view.GetProperty("telegramUserId").GetString());
            Assert.Equal("GRANTED", view.GetProperty("status").GetString());
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            Assert.Equal("101", view.GetProperty("grantedBy").GetString());
            Assert.Equal(new[] { "-1201" }, view.GetProperty("groups").EnumerateArray().Select(x => x.GetString()!).ToArray());
            Assert.Equal(1, view.GetProperty("memberships")[0].GetProperty("bindingVersion").GetInt32());
            Assert.True(view.GetProperty("memberships")[0].GetProperty("current").GetBoolean());
        }
        Assert.Equal("received", pilot.SenderDisposition(Group12, 880401));
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880401"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880401);
            Assert.Equal("representative", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, true, false, false);
            Assert.False(item.GetProperty("conflict").GetBoolean());
            Assert.Equal(repId, item.GetProperty("representativeId").GetGuid());
            Assert.Equal(2, item.GetProperty("representativeVersion").GetInt64());
            Assert.Equal("GRANTED", item.GetProperty("representativeStatus").GetString());
            Assert.True(item.GetProperty("senderAccess").GetBoolean());
        }
        using (var reps = await owner.GetAsync($"/api/customers/{profile12Id}/representatives"))
        {
            Assert.Equal(HttpStatusCode.OK, reps.StatusCode);
            var listed = (await reps.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == repId);
            Assert.Equal("GRANTED", listed.GetProperty("status").GetString());
            Assert.Equal(2, listed.GetProperty("version").GetInt64());
        }
        using (var history = await owner.GetAsync($"/api/customers/{profile12Id}/history?kind=representative&pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            var row = (await history.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == $"{repId}:2");
            Assert.Equal("representative", row.GetProperty("kind").GetString());
            Assert.Equal("grant", row.GetProperty("status").GetString());
            Assert.Equal("101", row.GetProperty("detail").GetProperty("actor").GetString());
            Assert.Equal("GRANTED", row.GetProperty("detail").GetProperty("newStatus").GetString());
        }
        // Replay of the consumed approval is rejected.
        using (var replay = await approver.Send(route, grant, grantChallenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        Assert.Equal("GRANTED", pilot.Snapshot().Representatives.Single(x => x.Id == repId).Status);

        // The approval is bound to the body action: a grant approval cannot apply a revoke body.
        var rep2 = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880406/representative",
            new { fullName = "نمایندهٔ دوم", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880406" }));
        var rep2Id = rep2.GetProperty("id").GetGuid();
        var route2 = $"/api/groups/{Group12}/members/880406/representative-access";
        var grant2 = StaffBody(new { action = "grant", representativeId = rep2Id, expectedVersion = 1L });
        var revoke2 = StaffBody(new { action = "revoke", representativeId = rep2Id, expectedVersion = 1L });
        var cross = await approver.Start(route2, grant2);
        await approver.Confirm(cross);
        using (var wrongAction = await approver.Send(route2, revoke2, cross.Id))
            Assert.Equal(HttpStatusCode.Forbidden, wrongAction.StatusCode);
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == rep2Id).Status);
        using (var crossOk = await approver.Send(route2, grant2, cross.Id))
            Assert.Equal(HttpStatusCode.OK, crossOk.StatusCode);
        Assert.Equal("GRANTED", pilot.Snapshot().Representatives.Single(x => x.Id == rep2Id).Status);

        // Revoke through the same member route and approval channel (distinct revoke scope/label).
        var revoke = StaffBody(new { action = "revoke", representativeId = repId, expectedVersion = 2L });
        using (var missingRevoke = await CMApprovalRequest(owner, route, revoke))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missingRevoke.StatusCode);
            var json = await missingRevoke.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("لغو دسترسی نماینده", json.GetProperty("approval").GetProperty("action").GetString());
        }
        var revokeChallenge = await approver.Start(route, revoke);
        Assert.Equal("لغو دسترسی نماینده", revokeChallenge.Action);
        await approver.Confirm(revokeChallenge);
        using (var revoked = await approver.Send(route, revoke, revokeChallenge.Id))
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            var view = await revoked.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(repId, view.GetProperty("id").GetGuid());
            Assert.Equal("REVOKED", view.GetProperty("status").GetString());
            Assert.Equal(3, view.GetProperty("version").GetInt64());
            Assert.Equal("101", view.GetProperty("grantedBy").GetString());
            Assert.Equal("101", view.GetProperty("revokedBy").GetString());
        }
        Assert.Equal("quarantined", pilot.SenderDisposition(Group12, 880401));
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880401"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880401);
            Assert.Equal("unclassified", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, false, false, false);
            Assert.Equal("REVOKED", item.GetProperty("representativeStatus").GetString());
            Assert.Equal(3, item.GetProperty("representativeVersion").GetInt64());
            Assert.False(item.GetProperty("senderAccess").GetBoolean());
        }
        using (var history = await owner.GetAsync($"/api/customers/{profile12Id}/history?kind=representative&pageSize=100"))
        {
            var row = (await history.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
                .Single(x => x.GetProperty("id").GetString() == $"{repId}:3");
            Assert.Equal("revoke", row.GetProperty("status").GetString());
            Assert.Equal("REVOKED", row.GetProperty("detail").GetProperty("newStatus").GetString());
        }

        // Stale expectedVersion is rejected with 409 before any challenge is issued.
        using (var stale = await CMApprovalRequest(owner, route,
            StaffBody(new { action = "revoke", representativeId = repId, expectedVersion = 2L })))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Member id mismatch: the representative belongs to another Telegram user (approved, then 400).
        var mismatch = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/880402/representative-access",
            new { action = "revoke", representativeId = repId, expectedVersion = 3L });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.Status);
        Assert.Equal("نماینده با این عضو گروه مطابقت ندارد.", C11EError(mismatch.Text));
        Assert.Equal("REVOKED", pilot.Snapshot().Representatives.Single(x => x.Id == repId).Status);

        // Representative of another customer (Group21 member belongs to customer 21) is not found in the
        // chat's bound customer 12: fail closed 403 before any challenge.
        var rep21 = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group21}/members/880403/representative",
            new { fullName = "نمایندهٔ مشتری دیگر", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880403" }));
        var rep21Id = rep21.GetProperty("id").GetGuid();
        using (var wrongCustomer = await CMApprovalRequest(owner, route,
            StaffBody(new { action = "grant", representativeId = rep21Id, expectedVersion = 1L })))
            Assert.Equal(HttpStatusCode.Forbidden, wrongCustomer.StatusCode);
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == rep21Id).Status);

        // Representative without a membership in this chat (seeded foreign membership) is rejected 400.
        var foreign = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/880405/representative-access",
            new { action = "grant", representativeId = foreignMembershipRepId, expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.Status);
        Assert.Equal("نماینده عضویتی در این گروه ندارد.", C11EError(foreign.Text));
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == foreignMembershipRepId).Status);

        // No financial side effects from member representative access actions.
        Assert.Equal(financialBefore, C11EFinancialSnapshot(pilot));
    }

    // E2E-C11E-2: C11D conflict members fail closed 400 with the exact conflict message for every
    // member mutation route and panel-account creation; no access, role or representative changes.
    [StageFact]
    public async Task C11E_ConflictMembersAreDeniedForAllMemberMutations()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        var profileIndex = state.CustomerProfiles.FindIndex(x => x.KimiaCode == "12");
        var profile12 = state.CustomerProfiles[profileIndex];
        var profile12Version = profile12.Version;
        // Legacy conflict 1: configured staff Telegram id 102 is also the bound customer's Telegram identity.
        state.CustomerProfiles[profileIndex] = profile12 with { TelegramUserId = 102 };
        // Legacy conflict 2: configured staff Telegram id 103 is also a GRANTED representative of customer 12.
        var conflictRepId = Guid.NewGuid();
        state.Representatives.Add(new CustomerRepresentative(conflictRepId, profile12.Id, "نمایندهٔ تعارضی", null, 103,
            [new RepresentativeMembership(Group12, 1)], "GRANTED", C11DNow, Owner, C11DNow, Owner));
        // Legacy conflict 3: a customer profile and a PENDING representative share 880502. The
        // persisted legacy state is seeded directly (C11I/Q-38 now rejects creating this conflict
        // through the routes); it stays flagged and readable until resolved explicitly.
        var conflictCustomerId = Guid.NewGuid();
        state.CustomerProfiles.Add(new CustomerProfile(conflictCustomerId, "0091", "Individual", "مشتری", "تعارضی", null,
            "مشتری تعارضی", "+989123456789", 880502, null, "ACTIVE", "unavailable", false, C11DNow, Owner, C11DNow, Owner, 1));
        var pendingRepId = Guid.NewGuid();
        state.Representatives.Add(new CustomerRepresentative(pendingRepId, profile12.Id, "نمایندهٔ تعارض مشتری", null, 880502,
            [new RepresentativeMembership(Group12, 1)], "PENDING", C11DNow, Owner));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new C11EApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var profile12Id = profile12.Id;
        var profile21Id = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "21").Id;
        var financialBefore = C11EFinancialSnapshot(pilot);

        // Precondition: C11D flags both legacy conflicts.
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var page = await list.Content.ReadFromJsonAsync<JsonElement>();
            var staffCustomer = C11DItem(page, 102);
            Assert.True(staffCustomer.GetProperty("conflict").GetBoolean());
            C11DAssertIndicators(staffCustomer, true, true, false, true, false);
            var staffRep = C11DItem(page, 103);
            Assert.True(staffRep.GetProperty("conflict").GetBoolean());
            C11DAssertIndicators(staffRep, true, true, true, false, false);
        }

        // Role mutation denied (approved body, conflict guard fails closed 400).
        var role = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/102/role", new { role = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, role.Status);
        Assert.Equal(C11EConflictMessage, C11EError(role.Text));

        // Sender access denied.
        var sender = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/102/sender-access", new { enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, sender.Status);
        Assert.Equal(C11EConflictMessage, C11EError(sender.Text));

        // Customer link denied.
        using (var link = await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/102/customer-link",
            new { customerId = profile21Id, expectedVersion = 1L }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, link.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await link.Content.ReadAsStringAsync()));
        }

        // Member representative registration denied.
        using (var register = await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/102/representative",
            new { fullName = "نمایندهٔ تعارض", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "102" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await register.Content.ReadAsStringAsync()));
        }

        // Member representative access (revoke of the GRANTED conflict rep) denied.
        var repAccess = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/103/representative-access",
            new { action = "revoke", representativeId = conflictRepId, expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.BadRequest, repAccess.Status);
        Assert.Equal(C11EConflictMessage, C11EError(repAccess.Text));

        // Panel-account creation from a conflict member denied (staff+customer).
        var staffCreate = await approver.Status(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "102", displayName = "کاربر تعارضی", role = "operator" });
        Assert.Equal(HttpStatusCode.BadRequest, staffCreate.Status);
        Assert.Equal(C11EConflictMessage, C11EError(staffCreate.Text));

        // Customer+representative conflict (persisted legacy seed): panel-account creation from that
        // member is denied by the same guard.
        var customerRepConflict = await approver.Status(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880502", displayName = "کاربر تعارضی دوم", role = "operator" });
        Assert.Equal(HttpStatusCode.BadRequest, customerRepConflict.Status);
        Assert.Equal(C11EConflictMessage, C11EError(customerRepConflict.Text));

        // Nothing was granted, resolved or persisted as a new staff/role/representative state.
        var after = pilot.Snapshot();
        var group12 = after.Groups.Single(x => x.ChatId == Group12);
        Assert.DoesNotContain(102, group12.Members);
        Assert.DoesNotContain(103, group12.Members);
        Assert.DoesNotContain(880502, group12.Members);
        Assert.False(group12.Roles?.ContainsKey(102) ?? false);
        Assert.False(group12.Roles?.ContainsKey(103) ?? false);
        Assert.False(group12.Roles?.ContainsKey(880502) ?? false);
        Assert.DoesNotContain(after.StaffDirectory ?? [], x => x.TelegramUserId is 102 or 880502);
        Assert.Equal("GRANTED", after.Representatives.Single(x => x.Id == conflictRepId).Status);
        Assert.Equal(1, after.Representatives.Single(x => x.Id == conflictRepId).Version);
        Assert.Equal("PENDING", after.Representatives.Single(x => x.Id == pendingRepId).Status);
        Assert.Equal(102L, after.CustomerProfiles.Single(x => x.Id == profile12Id).TelegramUserId);
        Assert.Equal(profile12Version, after.CustomerProfiles.Single(x => x.Id == profile12Id).Version);
        Assert.Equal(880502L, after.CustomerProfiles.Single(x => x.Id == conflictCustomerId).TelegramUserId);
        Assert.Equal(1, after.CustomerProfiles.Single(x => x.Id == conflictCustomerId).Version);
        Assert.Equal(financialBefore, C11EFinancialSnapshot(pilot));
    }

    // E2E-C11E-3: panel-account creation from a member reuses POST /api/staff (C11B) with the member's
    // Telegram id and the existing approval; C11D classifies staff + panelAccount; duplicate and
    // identity collisions rejected (409) and conflicts fail closed (400); key issued via C11B works.
    [StageFact]
    public async Task C11E_PanelAccountCreationFromMemberLinksStaffAndIssuesWorkingKey()
    {
        using var sandbox = new Sandbox();
        // Persisted legacy customer+representative conflict on 880605 (seeded directly: C11I/Q-38
        // rejects creating this conflict through the routes; it stays flagged until resolved).
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        var conflictCustomerId = Guid.NewGuid();
        var conflictRepId = Guid.NewGuid();
        var bound12Id = state.CustomerProfiles.Single(x => x.KimiaCode == "12").Id;
        state.CustomerProfiles.Add(new CustomerProfile(conflictCustomerId, "0092", "Individual", "مشتری", "تعارضی", null,
            "مشتری تعارضی", "+989123456789", 880605, null, "ACTIVE", "unavailable", false, C11DNow, Owner, C11DNow, Owner, 1));
        state.Representatives.Add(new CustomerRepresentative(conflictRepId, bound12Id, "نمایندهٔ تعارض مشتری", null, 880605,
            [new RepresentativeMembership(Group12, 1)], "PENDING", C11DNow, Owner));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new C11EApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var financialBefore = C11EFinancialSnapshot(pilot);

        telegram.Enqueue(MemberChatUpdate(101, Group12, 880601, "member"));
        telegram.Enqueue(MemberChatUpdate(102, Group12, 880602, "member"));
        telegram.Enqueue(MemberChatUpdate(103, Group12, 880605, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 104, "C11E member observations");

        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880601"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880601);
            Assert.Equal("unclassified", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, false, false, false);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("panelAccount").ValueKind);
        }

        // Create the panel account from the member via the existing C11B route and approval.
        var createBody = StaffBody(new { telegramUserId = "880601", displayName = "اپراتور از عضو", role = "operator" });
        using (var missing = await CMApprovalRequest(owner, "/api/staff", createBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var json = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal("ایجاد کاربر پنل", json.GetProperty("approval").GetProperty("action").GetString());
        }
        var createChallenge = await approver.Start("/api/staff", createBody);
        Assert.Equal("ایجاد کاربر پنل", createChallenge.Action);
        await approver.Confirm(createChallenge);
        using (var created = await approver.Send("/api/staff", createBody, createChallenge.Id))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var view = await created.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("880601", view.GetProperty("telegramUserId").GetString());
            Assert.Equal("اپراتور از عضو", view.GetProperty("displayName").GetString());
            Assert.Equal((int)StaffRole.Operator, view.GetProperty("role").GetInt32());
            Assert.Equal("operator", view.GetProperty("roleKey").GetString());
            Assert.True(view.GetProperty("active").GetBoolean());
            Assert.Equal("directory", view.GetProperty("source").GetString());
            Assert.False(view.GetProperty("hasAccessKey").GetBoolean());
            Assert.Equal(1, view.GetProperty("version").GetInt64());
        }

        // C11D list + /access show the member as staff with a directory panelAccount (no conflict).
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880601"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var text = await list.Content.ReadAsStringAsync();
            C11DAssertNoSecrets(text, OwnerToken);
            var item = C11DItem(JsonDocument.Parse(text).RootElement, 880601);
            Assert.Equal("staff", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, true, true, false, false, true);
            Assert.False(item.GetProperty("conflict").GetBoolean());
            C11DAssertPanelAccount(item, "880601", (int)StaffRole.Operator, true, "directory");
            // Keyless directory staff has no active review account yet (C11D read model unchanged).
            Assert.Equal(JsonValueKind.Null, item.GetProperty("staffRole").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("representativeId").ValueKind);
        }
        using (var access = await owner.GetAsync($"/api/groups/{Group12}/members/880601/access"))
        {
            Assert.Equal(HttpStatusCode.OK, access.StatusCode);
            var json = await access.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("staff", json.GetProperty("memberType").GetString());
            Assert.False(json.GetProperty("conflict").GetBoolean());
            var webPanel = json.GetProperty("planes").GetProperty("webPanel");
            Assert.True(webPanel.GetProperty("linked").GetBoolean());
            Assert.Equal("880601", webPanel.GetProperty("telegramUserId").GetString());
            Assert.Equal("اپراتور از عضو", webPanel.GetProperty("displayName").GetString());
            Assert.Equal((int)StaffRole.Operator, webPanel.GetProperty("role").GetInt32());
            Assert.True(webPanel.GetProperty("active").GetBoolean());
            Assert.Equal("directory", webPanel.GetProperty("source").GetString());
        }

        // Owner issues the existing-format 64-char key via C11B; only the hash is persisted and the key works.
        var issued = await approver.Ok(HttpMethod.Post, "/api/staff/880601/access-key/issue", new { expectedVersion = 1 });
        var accessKey = issued.GetProperty("accessKey").GetString()!;
        Assert.Matches(HexKey, accessKey);
        Assert.Equal(1, issued.GetProperty("keyVersion").GetInt32());
        var hash = Sha(accessKey);
        var keyed = pilot.Snapshot();
        Assert.Equal(hash, keyed.StaffDirectory!.Single(x => x.TelegramUserId == 880601).TokenSha256);
        Assert.DoesNotContain(keyed.Activity, x => x.Outcome.Contains(accessKey, StringComparison.Ordinal));
        using (var list = await owner.GetAsync("/api/staff"))
        {
            var text = await list.Content.ReadAsStringAsync();
            AssertNoKeyMaterial(text, accessKey, hash, OwnerToken);
            var row = StaffItem(JsonDocument.Parse(text).RootElement, 880601);
            Assert.True(row.GetProperty("hasAccessKey").GetBoolean());
            Assert.Equal(1, row.GetProperty("keyVersion").GetInt32());
            Assert.Equal("directory", row.GetProperty("source").GetString());
        }
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880601"))
        {
            var text = await list.Content.ReadAsStringAsync();
            Assert.True(list.StatusCode == HttpStatusCode.OK, $"members list -> {(int)list.StatusCode} {text}");
            var item = C11DItem(JsonDocument.Parse(text).RootElement, 880601);
            Assert.Equal("staff", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, true, true, false, false, true);
            Assert.Equal((int)StaffRole.Operator, item.GetProperty("staffRole").GetInt32());
        }
        using (var staffClient = StaffClient(host, accessKey))
        {
            using (var queue = await staffClient.GetAsync("/api/review/queue"))
                Assert.Equal(HttpStatusCode.OK, queue.StatusCode);
            Assert.Equal("operator", (await staffClient.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        }

        // Duplicate panel account for the same member is rejected 409 (no second directory entry).
        var duplicate = await approver.Status(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880601", displayName = "تکراری", role = "operator" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.Status);
        Assert.Contains("قبلاً به‌عنوان کاربر پنل ثبت شده است", C11EError(duplicate.Text));

        // Representative identity collision (single identity) still rejected 409 by the existing C11B check.
        var rep = await CMRead(await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/880602/representative",
            new { fullName = "نمایندهٔ عضو", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880602" }));
        Assert.Equal("PENDING", rep.GetProperty("status").GetString());
        var collision = await approver.Status(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880602", displayName = "برخورد نماینده", role = "operator" });
        Assert.Equal(HttpStatusCode.Conflict, collision.Status);
        Assert.Contains("مشتری یا نماینده", C11EError(collision.Text));

        // A customer profile cannot take a PENDING representative's Telegram id: C11I/Q-38 rejects the
        // transition fail-closed (400 exact conflict message, no profile created).
        var profileCountBefore = pilot.Snapshot().CustomerProfiles.Count;
        using (var rejected = await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0094", "Individual", "مشتری", "تعارضی", null, null, "۰۹۱۲۳۴۵۶۷۸۹", "880602", null, Key: Guid.NewGuid())))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await rejected.Content.ReadAsStringAsync()));
        }
        Assert.Equal(profileCountBefore, pilot.Snapshot().CustomerProfiles.Count);
        Assert.DoesNotContain(pilot.Snapshot().CustomerProfiles, x => x.KimiaCode == "0094");

        // Persisted legacy conflict (customer profile 0092 + PENDING representative on 880605): the
        // member is flagged and panel-account creation is denied by the same guard (400 exact message).
        var conflict = await approver.Status(HttpMethod.Post, "/api/staff",
            new { telegramUserId = "880605", displayName = "تعارض", role = "operator" });
        Assert.Equal(HttpStatusCode.BadRequest, conflict.Status);
        Assert.Equal(C11EConflictMessage, C11EError(conflict.Text));
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880605"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880605);
            Assert.Equal("representative", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, true, true, false);
            Assert.True(item.GetProperty("conflict").GetBoolean());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("panelAccount").ValueKind);
        }
        var final = pilot.Snapshot();
        Assert.Single(final.StaffDirectory!, x => x.TelegramUserId == 880601);
        Assert.DoesNotContain(final.StaffDirectory!, x => x.TelegramUserId is 880602 or 880605);
        Assert.Equal(880605L, final.CustomerProfiles.Single(x => x.Id == conflictCustomerId).TelegramUserId);
        Assert.Equal("PENDING", final.Representatives.Single(x => x.Id == conflictRepId).Status);
        Assert.Equal(financialBefore, C11EFinancialSnapshot(pilot));
    }

    // E2E-C11E-4: existing role/sender/customer-link mutations and the legacy /api/allow and
    // /api/customer-sender routes remain unchanged with their audit rows; operator/accountant 403;
    // permission catalog unchanged; no financial side effects.
    [StageFact]
    public async Task C11E_ExistingMemberMutationsRemainUnchangedWithAuditAndNoFinancialEffects()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        using var accountantClient = MemberClient(host, new string('c', 64));
        var approver = new C11EApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var profile12Id = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;
        var financialBefore = C11EFinancialSnapshot(pilot);

        telegram.Enqueue(MemberChatUpdate(101, Group12, 880701, "member"));
        telegram.Enqueue(MemberChatUpdate(102, Group12, 880702, "member"));
        telegram.Enqueue(MemberChatUpdate(103, Group12, 880703, "member"));
        telegram.Enqueue(MemberChatUpdate(104, Group12, 880704, "member"));
        telegram.Enqueue(MemberChatUpdate(105, Group12, 880705, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 106, "C11E existing mutation observations");

        // Role assignment: operator 403; Owner real approval assigns Operator and records membership_change.
        var roleRoute = $"/api/groups/{Group12}/members/880701/role";
        using (var forbidden = await operatorClient.PostAsJsonAsync(roleRoute, new { role = 1 }))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var roleChallenge = await approver.Start(roleRoute, StaffBody(new { role = 1 }));
        Assert.Equal("تعیین نقش عضو", roleChallenge.Action);
        await approver.Confirm(roleChallenge);
        using (var assigned = await approver.Send(roleRoute, StaffBody(new { role = 1 }), roleChallenge.Id))
            Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal(StaffRole.Operator, pilot.Snapshot().Groups.Single(x => x.ChatId == Group12).Roles![880701]);
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "membership_change" && x.Chat == Group12 &&
            x.Outcome == $"actor={Owner};member=880701;role=Operator");

        // Sender access: operator 403; enable grants via existing legacy representative rules, disable revokes.
        var senderRoute = $"/api/groups/{Group12}/members/880702/sender-access";
        using (var forbidden = await operatorClient.PostAsJsonAsync(senderRoute, new { enabled = true }))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var enableBody = StaffBody(new { enabled = true });
        var enableChallenge = await approver.Start(senderRoute, enableBody);
        Assert.Equal("دسترسی فرستنده", enableChallenge.Action);
        await approver.Confirm(enableChallenge);
        using (var enabled = await approver.Send(senderRoute, enableBody, enableChallenge.Id))
            Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal("received", pilot.SenderDisposition(Group12, 880702));
        Assert.Contains(pilot.Snapshot().Representatives, x => x.TelegramUserId == 880702 && x.CustomerId == profile12Id &&
            x.Status == "GRANTED" && x.Memberships.Any(m => m.ChatId == Group12 && m.BindingVersion == 1));
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "customer_sender" && x.Chat == Group12 &&
            x.Outcome == $"actor={Owner};sender=880702;enabled=True");
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880702"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880702);
            Assert.Equal("representative", item.GetProperty("memberType").GetString());
            Assert.Equal("GRANTED", item.GetProperty("representativeStatus").GetString());
            Assert.True(item.GetProperty("senderAccess").GetBoolean());
        }
        var disableBody = StaffBody(new { enabled = false });
        var disableChallenge = await approver.Start(senderRoute, disableBody);
        await approver.Confirm(disableChallenge);
        using (var disabled = await approver.Send(senderRoute, disableBody, disableChallenge.Id))
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal("quarantined", pilot.SenderDisposition(Group12, 880702));
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "customer_sender" && x.Chat == Group12 &&
            x.Outcome == $"actor={Owner};sender=880702;enabled=False");
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880702"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880702);
            Assert.False(item.GetProperty("senderAccess").GetBoolean());
            Assert.Equal("unclassified", item.GetProperty("memberType").GetString());
        }

        // Customer link: operator 403; Owner links through the existing edit/version rules (stale 409).
        var created = await CMRead(await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0093", "Individual", "نام آزمایشی", "نمونه", null, null, "۰۹۱۲۳۴۵۶۷۸۹", null, null, Key: Guid.NewGuid())));
        var customerId = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        var linkRoute = $"/api/groups/{Group12}/members/880703/customer-link";
        using (var forbidden = await operatorClient.PostAsJsonAsync(linkRoute, new { customerId, expectedVersion = 1L }))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var linked = await owner.PostAsJsonAsync(linkRoute, new { customerId, expectedVersion = 1L }))
        {
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            var view = await linked.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            Assert.Equal("880703", view.GetProperty("telegramUserId").GetString());
        }
        using (var stale = await owner.PostAsJsonAsync(linkRoute, new { customerId, expectedVersion = 1L }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var linkedSnapshot = pilot.Snapshot();
        Assert.Equal(880703L, linkedSnapshot.CustomerProfiles.Single(x => x.Id == customerId).TelegramUserId);
        Assert.Equal(2, linkedSnapshot.CustomerProfiles.Single(x => x.Id == customerId).Version);
        Assert.Contains(linkedSnapshot.CustomerChanges, x => x.CustomerId == customerId && x.Action == "edit" && x.Actor == Owner);
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880703"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880703);
            Assert.Equal("customer", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, false, true, false);
            Assert.False(item.GetProperty("conflict").GetBoolean());
            Assert.Equal(customerId, item.GetProperty("customerId").GetGuid());
            Assert.Equal("0093", item.GetProperty("customerCode").GetString());
        }

        // Existing /api/customer-sender route is unchanged (same approval label and audit; no conflict guard).
        var legacySender = StaffBody(new { chatId = Group12, userId = 880704, enabled = true });
        var legacySenderChallenge = await approver.Start("/api/customer-sender", legacySender);
        Assert.Equal("دسترسی فرستنده", legacySenderChallenge.Action);
        await approver.Confirm(legacySenderChallenge);
        using (var legacyEnabled = await approver.Send("/api/customer-sender", legacySender, legacySenderChallenge.Id))
            Assert.Equal(HttpStatusCode.OK, legacyEnabled.StatusCode);
        Assert.Equal("received", pilot.SenderDisposition(Group12, 880704));
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "customer_sender" && x.Chat == Group12 &&
            x.Outcome == $"actor={Owner};sender=880704;enabled=True");

        // Existing /api/allow route is unchanged: real approval, role assigned, membership_change audit.
        var allowBody = StaffBody(new { chatId = Group12, userId = 880705, role = 1 });
        var allowChallenge = await approver.Start("/api/allow", allowBody);
        Assert.Equal("عضویت کارکنان", allowChallenge.Action);
        await approver.Confirm(allowChallenge);
        using (var allowed = await approver.Send("/api/allow", allowBody, allowChallenge.Id))
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(StaffRole.Operator, pilot.Snapshot().Groups.Single(x => x.ChatId == Group12).Roles![880705]);
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "membership_change" && x.Chat == Group12 &&
            x.Outcome == $"actor={Owner};member=880705;role=Operator");

        // Operator and accountant 403 on all member mutation routes and panel-account creation.
        foreach (var client in new[] { operatorClient, accountantClient })
        {
            using (var denied = await client.PostAsJsonAsync($"/api/groups/{Group12}/members/880701/role", new { role = 1 }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsJsonAsync($"/api/groups/{Group12}/members/880701/sender-access", new { enabled = true }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsJsonAsync($"/api/groups/{Group12}/members/880701/customer-link", new { customerId, expectedVersion = 2L }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsJsonAsync($"/api/groups/{Group12}/members/880701/representative",
                new { fullName = "نمایندهٔ غیرمجاز", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880701" }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsJsonAsync($"/api/groups/{Group12}/members/880701/representative-access",
                new { action = "grant", representativeId = Guid.NewGuid(), expectedVersion = 1L }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var denied = await client.PostAsJsonAsync("/api/staff",
                new { telegramUserId = "880799", displayName = "غیرمجاز", role = "operator" }))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        // Permission catalog from C11D (no duplicate route): Owner/Operator exact catalog; accountant 403.
        foreach (var client in new[] { owner, operatorClient })
        {
            using var response = await client.GetAsync("/api/access/roles");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var actual = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(JsonSerializer.Serialize(JsonDocument.Parse(C11DRolesCatalogJson).RootElement), JsonSerializer.Serialize(actual));
        }
        using (var denied = await accountantClient.GetAsync("/api/access/roles"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // No financial side effects from any member access action.
        Assert.Equal(financialBefore, C11EFinancialSnapshot(pilot));
    }

    // C11I — identity-transition conflict guard on non-member routes (A06; Q-38 APPROVED). The
    // proposed final identity state is validated before mutation; new conflict-creating transitions
    // fail closed 400 with the existing conflict message; existing specific staff/group messages are
    // preserved; persisted legacy conflicts stay flagged and are only resolved explicitly. Synthetic
    // data only; real host/API + disposable PostgreSQL ([StageFact]) for E2E-C11I-1/2.
    [StageFact]
    public async Task C11E_IdentityTransitionsRejectNewConflicts()
    {
        const string staffCustomerMessage = "شناسه تلگرام مشتری باید از هویت کارکنان مستقل باشد.";
        const string staffRepresentativeMessage = "نماینده مشتری نمی‌تواند از هویت کارکنان استفاده کند.";
        const string staffSenderMessage = "فرستندهٔ مشتری باید شناسهٔ مستقل از کارکنان داشته باشد.";
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        var profile12 = state.CustomerProfiles.Single(x => x.KimiaCode == "12");
        // Persisted legacy conflicts (never auto-resolved; seeded directly because Q-38 now rejects
        // creating them through the routes):
        //  - 880820: customer profile 0097 + PENDING representative of customer 12 (grant rejection,
        //    existing conflict flag/guard and the explicit revoke resolution path);
        //  - 880821: customer profile 0098 + PENDING representative of customer 12 (explicit
        //    profile-clearing resolution path).
        var legacyProfileId = Guid.NewGuid();
        var legacyRepId = Guid.NewGuid();
        state.CustomerProfiles.Add(new CustomerProfile(legacyProfileId, "0097", "Individual", "مشتری", "قدیمی", null,
            "مشتری قدیمی", "+989123456789", 880820, null, "ACTIVE", "unavailable", false, C11DNow, Owner, C11DNow, Owner, 1));
        state.Representatives.Add(new CustomerRepresentative(legacyRepId, profile12.Id, "نمایندهٔ قدیمی", null, 880820,
            [new RepresentativeMembership(Group12, 1)], "PENDING", C11DNow, Owner));
        var clearProfileId = Guid.NewGuid();
        var clearRepId = Guid.NewGuid();
        state.CustomerProfiles.Add(new CustomerProfile(clearProfileId, "0098", "Individual", "مشتری", "پاک‌شدنی", null,
            "مشتری پاک‌شدنی", "+989123456789", 880821, null, "ACTIVE", "unavailable", false, C11DNow, Owner, C11DNow, Owner, 1));
        state.Representatives.Add(new CustomerRepresentative(clearRepId, profile12.Id, "نمایندهٔ پاک‌شدنی", null, 880821,
            [new RepresentativeMembership(Group12, 1)], "PENDING", C11DNow, Owner));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11DNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var approver = new C11EApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var profile12Id = profile12.Id;
        var financialBefore = C11EFinancialSnapshot(pilot);

        telegram.Enqueue(MemberChatUpdate(101, Group12, 880840, "member"));
        telegram.Enqueue(MemberChatUpdate(102, Group12, 880820, "member"));
        telegram.Enqueue(MemberChatUpdate(103, Group12, 880821, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 104, "C11I member observations");

        // (1) Unclassified member registered as PENDING representative via the member route, then
        // customer-link on the same member → 400 conflict; the profile stays unchanged.
        const long member = 880840;
        using (var repResponse = await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/{member}/representative",
            new { fullName = "نمایندهٔ عضو", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = member.ToString() }))
        {
            Assert.Equal(HttpStatusCode.OK, repResponse.StatusCode);
            var repView = await repResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PENDING", repView.GetProperty("status").GetString());
        }
        var linked = await CMRead(await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0095", "Individual", "نام آزمایشی", "نمونه", null, null, "۰۹۱۲۳۴۵۶۷۸۹", null, null, Key: Guid.NewGuid())));
        var linkedId = linked.GetProperty("id").GetGuid();
        Assert.Equal(1, linked.GetProperty("version").GetInt64());
        using (var conflictLink = await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/{member}/customer-link",
            new { customerId = linkedId, expectedVersion = 1L }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, conflictLink.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await conflictLink.Content.ReadAsStringAsync()));
        }
        var unchanged = await owner.GetFromJsonAsync<JsonElement>($"/api/customers/{linkedId}");
        Assert.Equal(1, unchanged.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("telegramUserId").ValueKind);
        Assert.DoesNotContain(pilot.Snapshot().CustomerChanges, x => x.CustomerId == linkedId && x.Action == "edit");

        // (2) Customer-scoped representative register for a customer-profile Telegram id → 400, no
        // representative created; a free customer profile id is still accepted (positive control).
        var customerProfile = await CMRead(await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0096", "Individual", "مشتری", "نمونه", null, null, "۰۹۱۲۳۴۵۶۷۸۹", "880801", null, Key: Guid.NewGuid())));
        var customerProfileId = customerProfile.GetProperty("id").GetGuid();
        Assert.Equal("880801", customerProfile.GetProperty("telegramUserId").GetString());
        var repsBefore = pilot.Snapshot().Representatives.Count;
        using (var register = await owner.PostAsJsonAsync($"/api/customers/{profile12Id}/representatives",
            new { fullName = "نمایندهٔ ممنوع", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880801", groups = new[] { Group12.ToString() } }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await register.Content.ReadAsStringAsync()));
        }
        Assert.Equal(repsBefore, pilot.Snapshot().Representatives.Count);
        Assert.DoesNotContain(pilot.Snapshot().Representatives, x => x.TelegramUserId == 880801);

        // A customer profile cannot take a PENDING representative's Telegram id either (400, no profile).
        var profilesBefore = pilot.Snapshot().CustomerProfiles.Count;
        using (var reverse = await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0094", "Individual", "مشتری", "معکوس", null, null, "۰۹۱۲۳۴۵۶۷۸۹", member.ToString(), null, Key: Guid.NewGuid())))
        {
            Assert.Equal(HttpStatusCode.BadRequest, reverse.StatusCode);
            Assert.Equal(C11EConflictMessage, C11EError(await reverse.Content.ReadAsStringAsync()));
        }
        Assert.Equal(profilesBefore, pilot.Snapshot().CustomerProfiles.Count);

        // A PENDING representative for a free id is still allowed; editing it to a customer-profile
        // Telegram id is rejected, while the same-rep edit without crossing identities succeeds.
        var rep = await CMRead(await owner.PostAsJsonAsync($"/api/customers/{profile12Id}/representatives",
            new { fullName = "نمایندهٔ سالم", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880830", groups = new[] { Group12.ToString() } }));
        var repId = rep.GetProperty("id").GetGuid();
        Assert.Equal("PENDING", rep.GetProperty("status").GetString());
        var editRoute = $"/api/customers/{profile12Id}/representatives/{repId}";
        var crossing = await approver.Status(HttpMethod.Put, editRoute,
            new { fullName = "نمایندهٔ سالم", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880820", groups = new[] { Group12.ToString() }, expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.BadRequest, crossing.Status);
        Assert.Equal(C11EConflictMessage, C11EError(crossing.Text));
        Assert.Equal(880830L, pilot.Snapshot().Representatives.Single(x => x.Id == repId).TelegramUserId);
        Assert.Equal(1, pilot.Snapshot().Representatives.Single(x => x.Id == repId).Version);
        var sameEdit = await approver.Status(HttpMethod.Put, editRoute,
            new { fullName = "نمایندهٔ سالم ویرایش", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880830", groups = new[] { Group12.ToString() }, expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.OK, sameEdit.Status);
        Assert.Equal(2, pilot.Snapshot().Representatives.Single(x => x.Id == repId).Version);

        // (3) Grant of a PENDING representative whose Telegram id equals a customer profile's → 400.
        var grant = await approver.Status(HttpMethod.Post, $"/api/customers/{profile12Id}/representatives/{legacyRepId}/grant",
            new { expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.BadRequest, grant.Status);
        Assert.Equal(C11EConflictMessage, C11EError(grant.Text));
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == legacyRepId).Status);
        Assert.Equal(1, pilot.Snapshot().Representatives.Single(x => x.Id == legacyRepId).Version);

        // (4) Legacy /api/customer-sender enable for a customer-profile Telegram id → 400; a free id
        // is still allowed (existing behaviour unchanged).
        var senderConflict = await approver.Status(HttpMethod.Post, "/api/customer-sender",
            new { chatId = Group12, userId = 880801, enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, senderConflict.Status);
        Assert.Equal(C11EConflictMessage, C11EError(senderConflict.Text));
        Assert.DoesNotContain(880801L, pilot.Snapshot().Groups.Single(x => x.ChatId == Group12).Members);
        Assert.DoesNotContain(pilot.Snapshot().Representatives, x => x.TelegramUserId == 880801);
        var senderOk = await approver.Status(HttpMethod.Post, "/api/customer-sender",
            new { chatId = Group12, userId = 880850, enabled = true });
        Assert.Equal(HttpStatusCode.OK, senderOk.Status);
        Assert.Equal("received", pilot.SenderDisposition(Group12, 880850));
        Assert.Contains(pilot.Snapshot().Representatives, x => x.TelegramUserId == 880850 && x.Status == "GRANTED" &&
            x.Memberships.Any(m => m.ChatId == Group12));

        // Existing specific messages for staff / group-role collisions are preserved.
        using (var staffCustomer = await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0099", "Individual", "نام", "خانوادگی", null, null, "۰۹۱۲۳۴۵۶۷۸۹", "102", null, Key: Guid.NewGuid())))
        {
            Assert.Equal(HttpStatusCode.BadRequest, staffCustomer.StatusCode);
            Assert.Equal(staffCustomerMessage, C11EError(await staffCustomer.Content.ReadAsStringAsync()));
        }
        using (var staffRep = await owner.PostAsJsonAsync($"/api/customers/{profile12Id}/representatives",
            new { fullName = "نمایندهٔ کارکنان", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "102", groups = new[] { Group12.ToString() } }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, staffRep.StatusCode);
            Assert.Equal(staffRepresentativeMessage, C11EError(await staffRep.Content.ReadAsStringAsync()));
        }
        var staffSender = await approver.Status(HttpMethod.Post, "/api/customer-sender",
            new { chatId = Group12, userId = 102, enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, staffSender.Status);
        Assert.Equal(staffSenderMessage, C11EError(staffSender.Text));

        // (6) Same-profile edit without crossing identities still succeeds.
        using (var sameProfile = await owner.PutAsJsonAsync($"/api/customers/{customerProfileId}",
            new CustomerDraft("0096", "Individual", "مشتری", "ویرایش‌شده", null, null, "۰۹۱۲۳۴۵۶۷۸۹", "880801", null, 1L)))
        {
            Assert.Equal(HttpStatusCode.OK, sameProfile.StatusCode);
            var view = await sameProfile.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, view.GetProperty("version").GetInt64());
            Assert.Equal("880801", view.GetProperty("telegramUserId").GetString());
        }

        // E2E-C11I-2: existing persisted legacy conflicts stay flagged and blocked, never auto-resolved.
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880820"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880820);
            Assert.Equal("representative", item.GetProperty("memberType").GetString());
            C11DAssertIndicators(item, false, false, true, true, false);
            Assert.True(item.GetProperty("conflict").GetBoolean());
            Assert.Equal("PENDING", item.GetProperty("representativeStatus").GetString());
        }
        var conflictRole = await approver.Status(HttpMethod.Post, $"/api/groups/{Group12}/members/880820/role", new { role = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, conflictRole.Status);
        Assert.Equal(C11EConflictMessage, C11EError(conflictRole.Text));
        Assert.Equal(880820L, pilot.Snapshot().CustomerProfiles.Single(x => x.Id == legacyProfileId).TelegramUserId);
        Assert.Equal("PENDING", pilot.Snapshot().Representatives.Single(x => x.Id == legacyRepId).Status);
        Assert.Equal(1, pilot.Snapshot().Representatives.Single(x => x.Id == legacyRepId).Version);

        // Explicit resolution paths remain: revoking the conflicting representative and clearing the
        // conflicting profile Telegram id both succeed and clear the flagged conflict.
        var revoke = await approver.Status(HttpMethod.Post, $"/api/customers/{profile12Id}/representatives/{legacyRepId}/revoke",
            new { expectedVersion = 1L });
        Assert.Equal(HttpStatusCode.OK, revoke.Status);
        Assert.Equal("REVOKED", pilot.Snapshot().Representatives.Single(x => x.Id == legacyRepId).Status);
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880820"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880820);
            Assert.Equal("customer", item.GetProperty("memberType").GetString());
            Assert.False(item.GetProperty("conflict").GetBoolean());
        }
        using (var clearProfile = await owner.PutAsJsonAsync($"/api/customers/{clearProfileId}",
            new CustomerDraft("0098", "Individual", "مشتری", "پاک‌شدنی", null, null, "۰۹۱۲۳۴۵۶۷۸۹", null, null, 1L)))
        {
            Assert.Equal(HttpStatusCode.OK, clearProfile.StatusCode);
            var view = await clearProfile.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(JsonValueKind.Null, view.GetProperty("telegramUserId").ValueKind);
        }
        using (var list = await owner.GetAsync($"/api/groups/{Group12}/members?search=880821"))
        {
            var item = C11DItem(await list.Content.ReadFromJsonAsync<JsonElement>(), 880821);
            Assert.Equal("representative", item.GetProperty("memberType").GetString());
            Assert.False(item.GetProperty("conflict").GetBoolean());
        }

        // Operator cannot use the customer-scoped routes (existing authorization unchanged).
        using (var denied = await operatorClient.PostAsJsonAsync($"/api/customers/{profile12Id}/representatives",
            new { fullName = "نمایندهٔ غیرمجاز", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = "880860", groups = new[] { Group12.ToString() } }))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // No financial side effects from any identity-transition rejection or resolution.
        Assert.Equal(financialBefore, C11EFinancialSnapshot(pilot));
    }
}
