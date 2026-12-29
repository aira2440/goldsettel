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
}
