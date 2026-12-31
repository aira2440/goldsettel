using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// C11B — Owner panel staff directory, role/Manager scope management and existing-format (64-char hex)
// access keys. Real host/API + disposable PostgreSQL where marked [StageFact]; synthetic data only.
public sealed partial class BaselineTests
{
    private static readonly Regex HexKey = new(@"\A[0-9a-f]{64}\z");
    private static readonly StaffAccount StaffLegacyOperator = Account(106, StaffRole.Operator, new string('f', 64));
    private static readonly StaffAccount StaffLegacyAccountant = Account(107, StaffRole.Accountant, new string('g', 64));
    private static readonly StaffAccount StaffLegacySupport = Account(108, StaffRole.Support, new string('h', 64));
    private static readonly StaffAccount StaffConfigOperator = Account(102, StaffRole.Operator, new string('b', 64));
    private static readonly StaffAccount StaffConfigAccountant = Account(103, StaffRole.Accountant, new string('c', 64));
    private static readonly StaffAccount StaffConfigManager = Account(104, StaffRole.Manager, new string('d', 64));
    private static readonly StaffAccount StaffConfigSupport = Account(105, StaffRole.Support, new string('e', 64));

    private static HttpClient StaffClient(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static string StaffBody(object payload) =>
        JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static string Sha(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed class StaffApprover(HttpClient client, FakeTelegram telegram)
    {
        private long update;
        public async Task<(Guid Id, string Command, string? Action)> Start(HttpMethod method, string path, object payload)
        {
            var body = StaffBody(payload);
            using var response = await CMApprovalRequest(client, path, body, method: method);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.TryGetProperty("approvalRequired", out var required) && required.GetBoolean(),
                $"expected approval challenge for {method} {path}: {json}");
            var prompt = json.GetProperty("approval");
            return (prompt.GetProperty("id").GetGuid(), prompt.GetProperty("command").GetString()!,
                prompt.TryGetProperty("action", out var action) ? action.GetString() : null);
        }
        public async Task Confirm((Guid Id, string Command, string? Action) challenge) =>
            await CMApprovalConfirm(client, telegram, (challenge.Id, challenge.Command), ++update);
        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object payload, Guid? approval = null) =>
            await CMApprovalRequest(client, path, StaffBody(payload), approval, method);
        public async Task<JsonElement> Ok(HttpMethod method, string path, object payload)
        {
            var challenge = await Start(method, path, payload);
            await Confirm(challenge);
            using var response = await Send(method, path, payload, challenge.Id);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{method} {path} -> {(int)response.StatusCode} {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        public async Task<(HttpStatusCode Status, string Text)> Status(HttpMethod method, string path, object payload)
        {
            var challenge = await Start(method, path, payload);
            await Confirm(challenge);
            using var response = await Send(method, path, payload, challenge.Id);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    private static JsonElement[] StaffItems(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(x => x.Clone()).ToArray();
    private static JsonElement StaffItem(JsonElement list, long id) =>
        StaffItems(list).Single(x => x.GetProperty("telegramUserId").GetString() == id.ToString());

    private static void AssertNoKeyMaterial(string json, params string[] rawKeys)
    {
        Assert.DoesNotContain("tokenSha256", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"hash\"", json, StringComparison.OrdinalIgnoreCase);
        foreach (var key in rawKeys) Assert.DoesNotContain(key, json, StringComparison.Ordinal);
    }

    // E2E-C11B-1: Owner creates a Manager with customer scope through the real existing Telegram approval
    // challenge; directory persisted and listed without hash/key; key issued once; Manager authenticates
    // with the 64-char Bearer key, reaches scoped manager features and gets 403 on owner-only routes.
    [Fact]
    public async Task C11B_CreateManagerWithApprovalIssueKeyAndScopedAccess()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new StaffApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();

        using (var initial = await owner.GetAsync("/api/staff"))
        {
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            var text = await initial.Content.ReadAsStringAsync();
            AssertNoKeyMaterial(text, OwnerToken);
            var ownerRow = StaffItem(JsonDocument.Parse(text).RootElement, Owner);
            Assert.Equal("legacy-config", ownerRow.GetProperty("source").GetString());
            Assert.Equal(0, ownerRow.GetProperty("role").GetInt32());
            Assert.Equal("owner", ownerRow.GetProperty("roleKey").GetString());
            Assert.Equal(0, ownerRow.GetProperty("version").GetInt64());
            Assert.True(ownerRow.GetProperty("hasAccessKey").GetBoolean());
        }

        var payload = new { telegramUserId = "501", displayName = "مدیر آزمایشی", role = "manager", managerCustomers = new[] { "12" } };
        // Missing approval: existing challenge response with the exact operation label, no state change.
        using (var missing = await CMApprovalRequest(owner, "/api/staff", StaffBody(payload)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var json = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal("ایجاد کاربر پنل", json.GetProperty("approval").GetProperty("action").GetString());
        }
        Assert.Empty(pilot.Snapshot().StaffDirectory!);

        var started = await approver.Start(HttpMethod.Post, "/api/staff", payload);
        using (var pending = await approver.Send(HttpMethod.Post, "/api/staff", payload, started.Id))
            Assert.Equal(HttpStatusCode.Forbidden, pending.StatusCode);
        await approver.Confirm(started);
        using (var wrongBody = await approver.Send(HttpMethod.Post, "/api/staff", payload with { displayName = "دیگر" }, started.Id))
            Assert.Equal(HttpStatusCode.Forbidden, wrongBody.StatusCode);
        using (var created = await approver.Send(HttpMethod.Post, "/api/staff", payload, started.Id))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var view = await created.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("501", view.GetProperty("telegramUserId").GetString());
            Assert.Equal("مدیر آزمایشی", view.GetProperty("displayName").GetString());
            Assert.Equal(3, view.GetProperty("role").GetInt32());
            Assert.Equal("manager", view.GetProperty("roleKey").GetString());
            Assert.True(view.GetProperty("active").GetBoolean());
            Assert.Equal("directory", view.GetProperty("source").GetString());
            Assert.False(view.GetProperty("hasAccessKey").GetBoolean());
            Assert.Equal(0, view.GetProperty("keyVersion").GetInt32());
            Assert.Equal(new[] { "12" }, view.GetProperty("managerCustomers").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.False(view.GetProperty("managerGlobalEmergency").GetBoolean());
            Assert.Equal(1, view.GetProperty("version").GetInt64());
        }

        var issued = await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 1 });
        var accessKey = issued.GetProperty("accessKey").GetString()!;
        Assert.Matches(HexKey, accessKey);
        Assert.Equal(1, issued.GetProperty("keyVersion").GetInt32());

        // Only the SHA-256 hash is persisted; the raw key is never stored, audited or listed.
        var hash = Sha(accessKey);
        var disk = File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json"));
        Assert.DoesNotContain(accessKey, disk, StringComparison.Ordinal);
        Assert.Contains(hash, disk, StringComparison.Ordinal);
        Assert.Equal(hash, pilot.Snapshot().StaffDirectory!.Single().TokenSha256);
        using (var list = await owner.GetAsync("/api/staff"))
        {
            var text = await list.Content.ReadAsStringAsync();
            AssertNoKeyMaterial(text, accessKey, hash, OwnerToken);
            var row = StaffItem(JsonDocument.Parse(text).RootElement, 501);
            Assert.True(row.GetProperty("hasAccessKey").GetBoolean());
            Assert.Equal(1, row.GetProperty("keyVersion").GetInt32());
            Assert.Equal("directory", row.GetProperty("source").GetString());
        }
        Assert.DoesNotContain(pilot.Snapshot().Activity.Where(x => x.Kind.StartsWith("staff_", StringComparison.Ordinal)),
            x => x.Outcome.Contains(accessKey, StringComparison.Ordinal) || x.Outcome.Contains(hash, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "staff_created" && x.Outcome == "actor=101;target=501;role=manager");
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "staff_key_issued" && x.Outcome == "actor=101;target=501;keyVersion=1");

        using var manager = StaffClient(host, accessKey);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/dashboard?customer=12")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/dashboard?customer=21")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/manager-reports")).StatusCode);
        using (var state = await manager.GetAsync("/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, state.StatusCode);
            Assert.Equal("manager", (await state.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/staff", payload)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/customers")).StatusCode);
        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
    }

    // E2E-C11B-2: create every assignable role; duplicates (directory/config) 409; customer or
    // representative identity collision rejected; owner/unknown role 400; Manager without scope 400;
    // invalid display name / telegram id rejected.
    [Fact]
    public async Task C11B_CreateRolesValidationDuplicatesAndIdentityCollisions()
    {
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        using (var op = await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "502", displayName = "اپراتور آزمایشی", role = "operator" }))
        {
            Assert.Equal(HttpStatusCode.OK, op.StatusCode);
            var view = await op.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, view.GetProperty("role").GetInt32());
            Assert.Equal("operator", view.GetProperty("roleKey").GetString());
            Assert.Empty(view.GetProperty("managerCustomers").EnumerateArray());
        }
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "503", displayName = "حساب‌دار آزمایشی", role = "accountant" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "504", displayName = "پشتیبان آزمایشی", role = "support" })).StatusCode);

        // Duplicate TelegramUserId across directory and config.
        using (var duplicate = await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "502", displayName = "تکراری", role = "operator" }))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using (var configDuplicate = await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "101", displayName = "تکراری", role = "operator" }))
            Assert.Equal(HttpStatusCode.Conflict, configDuplicate.StatusCode);
        // Owner or unknown role, missing scope, invalid display name and telegram id.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "505", displayName = "مالک دوم", role = "owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "505", displayName = "نامعتبر", role = "boss" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "505", displayName = "بدون نقش" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "506", displayName = "مدیر بدون دامنه", role = "manager" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "506", displayName = "مدیر بدون دامنه", role = "manager", managerCustomers = new[] { " " } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "505", displayName = "   ", role = "operator" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "505", displayName = new string('x', 101), role = "operator" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "0", displayName = "صفر", role = "operator" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "-5", displayName = "منفی", role = "operator" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "abc", displayName = "غیرعدد", role = "operator" })).StatusCode);

        // Customer identity collision: a profile owning Telegram id 701 cannot become a panel user.
        using (var customer = await owner.PostAsJsonAsync("/api/customers", new
        {
            kimiaCode = "7001", type = "Individual", firstName = "نام", lastName = "خانوادگی", mobile = "09123456789",
            telegramUserId = "701", key = Guid.NewGuid()
        }))
            Assert.Equal(HttpStatusCode.OK, customer.StatusCode);
        using (var collision = await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "701", displayName = "برخورد مشتری", role = "operator" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
            Assert.Contains("مشتری یا نماینده", (await collision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        // Representative identity collision: representative Telegram id 702 cannot become a panel user.
        var profileId = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;
        using (var rep = await owner.PostAsJsonAsync($"/api/customers/{profileId}/representatives",
            new { fullName = "نماینده آزمایشی", mobile = "09123456789", telegramUserId = "702", groups = new[] { "-1201" } }))
            Assert.Equal(HttpStatusCode.OK, rep.StatusCode);
        using (var collision = await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "702", displayName = "برخورد نماینده", role = "operator" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
            Assert.Contains("مشتری یا نماینده", (await collision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        // No directory entries were created for rejected requests.
        var directory = pilot.Snapshot().StaffDirectory!;
        Assert.Equal([502L, 503L, 504L], directory.Select(x => x.TelegramUserId).Order().ToArray());
        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    // E2E-C11B-3: edit role/scope/display name takes effect on the next request without restart;
    // stale expectedVersion 409; deactivate → key 401; reactivate stays keyless; new key works;
    // legacy config actor edited/deactivated via panel loses its config token immediately; untouched
    // legacy config actors keep working; Owner role/active changes rejected.
    [Fact]
    public async Task C11B_EditDeactivateReactivateAndLegacyConfigSupersede()
    {
        using var sandbox = new Sandbox(additionalStaff: [StaffLegacyOperator, StaffLegacyAccountant, StaffLegacySupport]);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new StaffApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();

        using (var configOperator = StaffClient(host, new string('f', 64)))
            Assert.Equal("operator", (await configOperator.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        using (var configAccountant = StaffClient(host, new string('g', 64)))
            Assert.Equal("accountant", (await configAccountant.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        using (var configSupport = StaffClient(host, new string('h', 64)))
            Assert.Equal("support", (await configSupport.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());

        await approver.Ok(HttpMethod.Post, "/api/staff", new { telegramUserId = "601", displayName = "اپراتور یک", role = "operator" });
        var key = (await approver.Ok(HttpMethod.Post, "/api/staff/601/access-key/issue", new { expectedVersion = 1 })).GetProperty("accessKey").GetString()!;
        using var actor = StaffClient(host, key);
        Assert.Equal("operator", (await actor.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await actor.GetAsync("/api/review/queue")).StatusCode);

        // PUT through the existing Telegram approval challenge; immediate effect without restart.
        var edited = await approver.Ok(HttpMethod.Put, "/api/staff/601",
            new { displayName = "مدیر یک", role = "manager", managerCustomers = new[] { "12" }, expectedVersion = 2 });
        Assert.Equal(3, edited.GetProperty("version").GetInt64());
        Assert.Equal("مدیر یک", edited.GetProperty("displayName").GetString());
        Assert.Equal("manager", edited.GetProperty("roleKey").GetString());
        Assert.Equal(new[] { "12" }, edited.GetProperty("managerCustomers").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("manager", (await actor.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await actor.GetAsync("/api/manager-reports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.GetAsync("/api/dashboard?customer=12")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync("/api/dashboard?customer=21")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync("/api/review/queue")).StatusCode);
        Assert.Equal("manager", pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(key)))!.Role.ToString().ToLowerInvariant());

        var demoted = await approver.Ok(HttpMethod.Put, "/api/staff/601", new { role = "support", expectedVersion = 3 });
        Assert.Equal("support", demoted.GetProperty("roleKey").GetString());
        Assert.Empty(demoted.GetProperty("managerCustomers").EnumerateArray());
        Assert.Equal("support", (await actor.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync("/api/dashboard")).StatusCode);

        // Stale expectedVersion 409 with the contract message; nothing changes.
        var (staleStatus, staleText) = await approver.Status(HttpMethod.Put, "/api/staff/601", new { displayName = "کهنه", expectedVersion = 3 });
        Assert.Equal(HttpStatusCode.Conflict, staleStatus);
        Assert.Contains("اطلاعات کاربر تغییر کرده است؛ فهرست را تازه کنید.", staleText);
        Assert.Equal("مدیر یک", pilot.Snapshot().StaffDirectory!.Single(x => x.TelegramUserId == 601).DisplayName);

        var deactivated = await approver.Ok(HttpMethod.Post, "/api/staff/601/deactivate", new { expectedVersion = 4 });
        Assert.False(deactivated.GetProperty("active").GetBoolean());
        Assert.False(deactivated.GetProperty("hasAccessKey").GetBoolean());
        Assert.Equal(JsonValueKind.String, deactivated.GetProperty("keyRevokedAt").ValueKind);
        Assert.Equal(5, deactivated.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Unauthorized, (await actor.GetAsync("/api/state")).StatusCode);
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "staff_deactivated" && x.Outcome == "actor=101;target=601");
        Assert.Contains(pilot.Snapshot().Activity, x => x.Kind == "staff_key_revoked" && x.Outcome == "actor=101;target=601;keyVersion=1");

        var reactivated = await approver.Ok(HttpMethod.Post, "/api/staff/601/reactivate", new { expectedVersion = 5 });
        Assert.True(reactivated.GetProperty("active").GetBoolean());
        Assert.False(reactivated.GetProperty("hasAccessKey").GetBoolean());
        Assert.Equal(6, reactivated.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.Unauthorized, (await actor.GetAsync("/api/state")).StatusCode);
        var newKey = (await approver.Ok(HttpMethod.Post, "/api/staff/601/access-key/issue", new { expectedVersion = 6 })).GetProperty("accessKey").GetString()!;
        using var reactivatedClient = StaffClient(host, newKey);
        Assert.Equal(HttpStatusCode.OK, (await reactivatedClient.GetAsync("/api/state")).StatusCode);

        // Legacy config actor deactivated from the panel: its config token fails closed immediately.
        var legacyList = await owner.GetFromJsonAsync<JsonElement>("/api/staff");
        var legacyRow = StaffItem(legacyList, StaffLegacyOperator.TelegramId);
        Assert.Equal("legacy-config", legacyRow.GetProperty("source").GetString());
        Assert.Equal(0, legacyRow.GetProperty("version").GetInt64());
        var legacyDeactivated = await approver.Ok(HttpMethod.Post, $"/api/staff/{StaffLegacyOperator.TelegramId}/deactivate", new { expectedVersion = 0 });
        Assert.Equal("directory", legacyDeactivated.GetProperty("source").GetString());
        Assert.False(legacyDeactivated.GetProperty("active").GetBoolean());
        Assert.Equal(1, legacyDeactivated.GetProperty("version").GetInt64());
        using (var legacy = StaffClient(host, new string('f', 64)))
            Assert.Equal(HttpStatusCode.Unauthorized, (await legacy.GetAsync("/api/state")).StatusCode);
        var legacyReactivated = await approver.Ok(HttpMethod.Post, $"/api/staff/{StaffLegacyOperator.TelegramId}/reactivate", new { expectedVersion = 1 });
        Assert.True(legacyReactivated.GetProperty("active").GetBoolean());
        Assert.False(legacyReactivated.GetProperty("hasAccessKey").GetBoolean());
        using (var legacy = StaffClient(host, new string('f', 64)))
            Assert.Equal(HttpStatusCode.Unauthorized, (await legacy.GetAsync("/api/state")).StatusCode);
        var legacyKey = (await approver.Ok(HttpMethod.Post, $"/api/staff/{StaffLegacyOperator.TelegramId}/access-key/issue", new { expectedVersion = 2 })).GetProperty("accessKey").GetString()!;
        using (var legacy = StaffClient(host, legacyKey))
            Assert.Equal("operator", (await legacy.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());

        // Editing a legacy-config-only actor creates its directory entry keyless; config token dies.
        var legacyEdited = await approver.Ok(HttpMethod.Put, $"/api/staff/{StaffLegacyAccountant.TelegramId}",
            new { displayName = "حساب‌دار ویرایش‌شده", expectedVersion = 0 });
        Assert.Equal("directory", legacyEdited.GetProperty("source").GetString());
        Assert.Equal("حساب‌دار ویرایش‌شده", legacyEdited.GetProperty("displayName").GetString());
        Assert.Equal("accountant", legacyEdited.GetProperty("roleKey").GetString());
        Assert.False(legacyEdited.GetProperty("hasAccessKey").GetBoolean());
        using (var legacy = StaffClient(host, new string('g', 64)))
            Assert.Equal(HttpStatusCode.Unauthorized, (await legacy.GetAsync("/api/state")).StatusCode);

        // Untouched legacy config actor and the configured Owner keep working.
        using (var untouched = StaffClient(host, new string('h', 64)))
            Assert.Equal("support", (await untouched.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/staff")).StatusCode);

        // Owner protections.
        var (ownerEditStatus, ownerEditText) = await approver.Status(HttpMethod.Put, "/api/staff/101", new { role = "operator", expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, ownerEditStatus);
        Assert.Contains("حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست.", ownerEditText);
        var (ownerDeactivateStatus, ownerDeactivateText) = await approver.Status(HttpMethod.Post, "/api/staff/101/deactivate", new { expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, ownerDeactivateStatus);
        Assert.Contains("حساب مالک قابل تغییر نقش یا غیرفعال‌سازی نیست.", ownerDeactivateText);
        var (ownerRevokeStatus, ownerRevokeText) = await approver.Status(HttpMethod.Post, "/api/staff/101/access-key/revoke", new { expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, ownerRevokeStatus);
        Assert.Contains("برای تغییر کلید مالک، کلید جدید صادر کنید.", ownerRevokeText);
        Assert.NotNull(pilot.Snapshot().Owner);
    }

    // E2E-C11B-4: access-key issue returns a 64-char lowercase hex key once and persists only the
    // SHA-256 hash; rotation invalidates the old key; revoke → 401; Owner key rotation is the only
    // Owner key change (old key 401, new key works, IsOwner stays true, state.Owner unchanged);
    // Owner revoke and issue on an inactive account are rejected.
    [Fact]
    public async Task C11B_AccessKeyHashOnlyRotationRevokeAndOwnerRotation()
    {
        using var sandbox = new Sandbox();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "601", displayName = "اپراتور کلید", role = "operator" });
        var first = await owner.PostAsJsonAsync("/api/staff/601/access-key/issue", new { expectedVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstJson = await first.Content.ReadFromJsonAsync<JsonElement>();
        var key1 = firstJson.GetProperty("accessKey").GetString()!;
        Assert.Matches(HexKey, key1);
        Assert.Equal(1, firstJson.GetProperty("keyVersion").GetInt32());
        Assert.Equal(clock.Now, firstJson.GetProperty("issuedAt").GetDateTimeOffset());
        Assert.Equal(Sha(key1), pilot.Snapshot().StaffDirectory!.Single(x => x.TelegramUserId == 601).TokenSha256);
        using (var client = StaffClient(host, key1))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/state")).StatusCode);

        // Rotation replaces the key immediately.
        var rotated = await (await owner.PostAsJsonAsync("/api/staff/601/access-key/issue", new { expectedVersion = 2 })).Content.ReadFromJsonAsync<JsonElement>();
        var key2 = rotated.GetProperty("accessKey").GetString()!;
        Assert.Matches(HexKey, key2);
        Assert.NotEqual(key1, key2);
        Assert.Equal(2, rotated.GetProperty("keyVersion").GetInt32());
        using (var stale = StaffClient(host, key1))
            Assert.Equal(HttpStatusCode.Unauthorized, (await stale.GetAsync("/api/state")).StatusCode);
        using (var current = StaffClient(host, key2))
            Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/api/state")).StatusCode);

        // Revoke → 401; revoking an already keyless account is rejected without duplicate audit.
        var revoked = await owner.PostAsJsonAsync("/api/staff/601/access-key/revoke", new { expectedVersion = 3 });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var revokedView = await revoked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(revokedView.GetProperty("hasAccessKey").GetBoolean());
        Assert.Equal(JsonValueKind.String, revokedView.GetProperty("keyRevokedAt").ValueKind);
        Assert.Equal(4, revokedView.GetProperty("version").GetInt64());
        using (var cut = StaffClient(host, key2))
            Assert.Equal(HttpStatusCode.Unauthorized, (await cut.GetAsync("/api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff/601/access-key/revoke", new { expectedVersion = 4 })).StatusCode);
        Assert.Single(pilot.Snapshot().Activity, x => x.Kind == "staff_key_revoked" && x.Outcome.StartsWith("actor=101;target=601;", StringComparison.Ordinal));

        // Deactivate then reject key issue for the inactive account.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff/601/deactivate", new { expectedVersion = 4 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff/601/access-key/issue", new { expectedVersion = 5 })).StatusCode);

        // Owner key rotation via issue; state.Owner unchanged and IsOwner still true.
        var ownerIssued = await owner.PostAsJsonAsync("/api/staff/101/access-key/issue", new { expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, ownerIssued.StatusCode);
        var ownerKey = (await ownerIssued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
        Assert.Matches(HexKey, ownerKey);
        using (var oldOwner = StaffClient(host, OwnerToken))
            Assert.Equal(HttpStatusCode.Unauthorized, (await oldOwner.GetAsync("/api/staff")).StatusCode);
        using var rotatedOwner = StaffClient(host, ownerKey);
        Assert.Equal(HttpStatusCode.OK, (await rotatedOwner.GetAsync("/api/staff")).StatusCode);
        var state = await rotatedOwner.GetFromJsonAsync<JsonElement>("/api/state");
        Assert.Equal(101, state.GetProperty("state").GetProperty("owner").GetInt64());
        Assert.Equal(101, pilot.Snapshot().Owner);
        var ownerEntry = pilot.Snapshot().StaffDirectory!.Single(x => x.TelegramUserId == 101);
        Assert.Equal(StaffRole.Owner, ownerEntry.Role);
        Assert.True(ownerEntry.Active);
        Assert.Equal(1, ownerEntry.KeyVersion);
        Assert.Equal(1, ownerEntry.Version);
        // Owner revoke rejected; second rotation replaces the owner key.
        Assert.Equal(HttpStatusCode.BadRequest, (await rotatedOwner.PostAsJsonAsync("/api/staff/101/access-key/revoke", new { expectedVersion = 1 })).StatusCode);
        var ownerKey2 = (await (await rotatedOwner.PostAsJsonAsync("/api/staff/101/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
        using (var oldRotated = StaffClient(host, ownerKey))
            Assert.Equal(HttpStatusCode.Unauthorized, (await oldRotated.GetAsync("/api/staff")).StatusCode);
        using var finalOwner = StaffClient(host, ownerKey2);
        Assert.Equal(HttpStatusCode.OK, (await finalOwner.GetAsync("/api/staff")).StatusCode);

        // No raw key or hash is exposed in API responses, persisted JSON or audit outcomes.
        var disk = File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json"));
        foreach (var secret in new[] { key1, key2, ownerKey, ownerKey2 })
        {
            Assert.DoesNotContain(secret, disk, StringComparison.Ordinal);
            Assert.DoesNotContain(pilot.Snapshot().Activity, x => x.Outcome.Contains(secret, StringComparison.Ordinal));
        }
        var listText = await (await finalOwner.GetAsync("/api/staff")).Content.ReadAsStringAsync();
        AssertNoKeyMaterial(listText, key1, key2, ownerKey, ownerKey2, OwnerToken);
        var item = StaffItem(JsonDocument.Parse(listText).RootElement, 101);
        var names = item.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "active", "createdAt", "displayName", "hasAccessKey", "keyIssuedAt", "keyRevokedAt", "keyVersion",
            "managerCustomers", "managerGlobalEmergency", "role", "roleKey", "source", "telegramUserId", "updatedAt", "version" }, names);
        // Deferred authentication redesign scope is absent: no password/session/recovery/passkey routes.
        Assert.Equal(HttpStatusCode.NotFound, (await finalOwner.PostAsJsonAsync("/api/staff/601/password", new { password = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await finalOwner.PostAsJsonAsync("/api/sessions", new { })).StatusCode);
    }

    // E2E-C11B-5: every non-owner role 403 on all staff routes; missing/wrong/replayed approval 403 with
    // no state change; audit rows carry actor+target and never a raw key/hash; GET /api/staff exposes
    // no TokenSha256.
    [Fact]
    public async Task C11B_AuthorizationApprovalReplayAuditAndNoSecretExposure()
    {
        var managerPolicy = new ManagerPolicySettings(Scopes: new() { [StaffConfigManager.TelegramId] = new(["12"]) });
        using (var sandbox = new Sandbox(additionalStaff: [StaffConfigOperator, StaffConfigAccountant, StaffConfigManager, StaffConfigSupport], managerPolicy: managerPolicy))
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true))
        {
            var clients = new[]
            {
                StaffClient(host, new string('b', 64)), StaffClient(host, new string('c', 64)),
                StaffClient(host, new string('d', 64)), StaffClient(host, new string('e', 64))
            };
            try
            {
                foreach (var client in clients)
                {
                    Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/staff")).StatusCode);
                    Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/staff", new { telegramUserId = "601", displayName = "x", role = "operator" })).StatusCode);
                    Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/staff/102", new { displayName = "x", expectedVersion = 0 })).StatusCode);
                    foreach (var action in new[] { "deactivate", "reactivate", "access-key/issue", "access-key/revoke" })
                        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/staff/102/{action}", new { expectedVersion = 0 })).StatusCode);
                }
                var pilot = host.Services.GetRequiredService<Pilot>();
                Assert.Empty(pilot.Snapshot().StaffDirectory!);
            }
            finally { foreach (var client in clients) client.Dispose(); }
        }

        using var realSandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var realHost = realSandbox.Host(telegram, new FakeModel(), approve: false);
        using var owner = Client(realHost);
        var approver = new StaffApprover(owner, telegram);
        var state = realHost.Services.GetRequiredService<Pilot>();
        var create = new { telegramUserId = "601", displayName = "اپراتور تأیید", role = "operator" };

        // Missing approval → 403 challenge, no state change.
        using (var missing = await CMApprovalRequest(owner, "/api/staff", StaffBody(create)))
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        // Confirmed but replayed with a different body → 403, no state change; consumed only once.
        var challenge = await approver.Start(HttpMethod.Post, "/api/staff", create);
        await approver.Confirm(challenge);
        using (var altered = await approver.Send(HttpMethod.Post, "/api/staff", create with { displayName = "دیگر" }, challenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, altered.StatusCode);
        Assert.Empty(state.Snapshot().StaffDirectory!);
        using (var accepted = await approver.Send(HttpMethod.Post, "/api/staff", create, challenge.Id))
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using (var replay = await approver.Send(HttpMethod.Post, "/api/staff", create with { telegramUserId = "602", displayName = "تکرار", role = "operator" }, challenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        Assert.Single(state.Snapshot().StaffDirectory!, x => x.TelegramUserId == 601);
        Assert.DoesNotContain(state.Snapshot().StaffDirectory!, x => x.TelegramUserId == 602);

        // Cancelled challenge cannot be used.
        var cancelled = await approver.Start(HttpMethod.Post, "/api/staff", new { telegramUserId = "603", displayName = "لغو", role = "operator" });
        await approver.Confirm(cancelled);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/approvals/{cancelled.Id}/cancel", null)).StatusCode);
        using (var afterCancel = await approver.Send(HttpMethod.Post, "/api/staff", new { telegramUserId = "603", displayName = "لغو", role = "operator" }, cancelled.Id))
            Assert.Equal(HttpStatusCode.Forbidden, afterCancel.StatusCode);
        Assert.Single(state.Snapshot().StaffDirectory!);

        // Full lifecycle through real approvals: update, issue, revoke, deactivate, reactivate.
        await approver.Ok(HttpMethod.Put, "/api/staff/601", new { displayName = "اپراتور ویرایش", expectedVersion = 1 });
        var issued = await approver.Ok(HttpMethod.Post, "/api/staff/601/access-key/issue", new { expectedVersion = 2 });
        var key = issued.GetProperty("accessKey").GetString()!;
        await approver.Ok(HttpMethod.Post, "/api/staff/601/access-key/revoke", new { expectedVersion = 3 });
        await approver.Ok(HttpMethod.Post, "/api/staff/601/deactivate", new { expectedVersion = 4 });
        await approver.Ok(HttpMethod.Post, "/api/staff/601/reactivate", new { expectedVersion = 5 });
        var kinds = state.Snapshot().Activity.Where(x => x.Kind.StartsWith("staff_", StringComparison.Ordinal)).ToArray();
        foreach (var kind in new[] { "staff_created", "staff_updated", "staff_key_issued", "staff_key_revoked", "staff_deactivated", "staff_reactivated" })
            Assert.Contains(kinds, x => x.Kind == kind && x.Outcome.Contains("actor=101;target=601", StringComparison.Ordinal));
        var hash = Sha(key);
        Assert.All(kinds, row =>
        {
            Assert.DoesNotContain(key, row.Outcome, StringComparison.Ordinal);
            Assert.DoesNotContain(hash, row.Outcome, StringComparison.OrdinalIgnoreCase);
            Assert.False(Regex.IsMatch(row.Outcome, "[0-9a-fA-F]{64}"), $"audit outcome exposes a 64-hex value: {row.Kind}");
        });
        using var list = await owner.GetAsync("/api/staff");
        var text = await list.Content.ReadAsStringAsync();
        AssertNoKeyMaterial(text, key, hash, OwnerToken);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passkey", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recovery", text, StringComparison.OrdinalIgnoreCase);
    }

    // E2E-C11B-6: schema 18→19 upgrade + restart on disposable PostgreSQL preserves rows, directory
    // entries, keys and deactivations; staging import preserves StaffDirectory; JSON state without
    // staffDirectory (v18) loads as empty; invalid persisted directory fails closed.
    [StageFact]
    public async Task C11B_Schema19UpgradeRestartAndStagingPreserveDirectory()
    {
        using var sandbox = new Sandbox(additionalStaff: [StaffLegacyOperator]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        string managerKey, operatorKey;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(host))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "501", displayName = "مدیر ذخیره", role = "manager", managerCustomers = new[] { "12" } })).StatusCode);
            managerKey = (await (await owner.PostAsJsonAsync("/api/staff/501/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "502", displayName = "اپراتور غیرفعال", role = "operator" })).StatusCode);
            operatorKey = (await (await owner.PostAsJsonAsync("/api/staff/502/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff/502/deactivate", new { expectedVersion = 2 })).StatusCode);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"staffDirectory\"", projection);
            Assert.Contains("\"telegramUserId\":501", projection);
            Assert.Contains("\"telegramUserId\":502", projection);
            Assert.DoesNotContain(managerKey, projection, StringComparison.Ordinal);
            Assert.DoesNotContain(operatorKey, projection, StringComparison.Ordinal);
            Assert.DoesNotContain(db.Audit.AsNoTracking().ToList(), row => row.Evidence.Contains(managerKey, StringComparison.Ordinal) || row.Evidence.Contains(operatorKey, StringComparison.Ordinal));
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Equal(2, db.Customers.Count());
            Assert.Equal(2, db.Channels.Count());
        }
        // Simulate a pre-upgrade v18 checkpoint: restart must upgrade to 19 and keep the directory.
        using (var db = new StoreDb(database.Connection))
            db.Database.ExecuteSqlRaw("UPDATE goldsettle.\"Checkpoints\" SET \"SchemaVersion\" = 18");
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        {
            using (var manager = StaffClient(restarted, managerKey))
            {
                Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/dashboard?customer=12")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/dashboard?customer=21")).StatusCode);
            }
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
                Assert.Equal(2, db.Customers.Count());
                Assert.Equal(2, db.Channels.Count());
            }
            using (var inactive = StaffClient(restarted, operatorKey))
                Assert.Equal(HttpStatusCode.Unauthorized, (await inactive.GetAsync("/api/state")).StatusCode);
            using (var legacy = StaffClient(restarted, new string('f', 64)))
                Assert.Equal("operator", (await legacy.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
            using var owner = StaffClient(restarted, OwnerToken);
            var list = await owner.GetFromJsonAsync<JsonElement>("/api/staff");
            var managerRow = StaffItem(list, 501);
            Assert.Equal("directory", managerRow.GetProperty("source").GetString());
            Assert.True(managerRow.GetProperty("hasAccessKey").GetBoolean());
            var inactiveRow = StaffItem(list, 502);
            Assert.False(inactiveRow.GetProperty("active").GetBoolean());
            Assert.False(inactiveRow.GetProperty("hasAccessKey").GetBoolean());
            Assert.Equal(JsonValueKind.String, inactiveRow.GetProperty("keyRevokedAt").ValueKind);
            Assert.Equal("legacy-config", StaffItem(list, StaffLegacyOperator.TelegramId).GetProperty("source").GetString());
        }

        // Staging import/round-trip preserves StaffDirectory and directory keys stay valid after activation.
        using var jsonSandbox = new Sandbox();
        string stagedKey;
        using (var host = jsonSandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(host))
        {
            Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "601", displayName = "اپراتور مرحله", role = "operator" })).StatusCode);
            stagedKey = (await (await owner.PostAsJsonAsync("/api/staff/601/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
        }
        var snapshot = Path.Combine(jsonSandbox.DataPath, "store.json");
        using var staged = new StageTests.StageSandbox();
        LegacyStage.Import(staged.Connection, snapshot);
        using (var db = new StoreDb(staged.Connection))
        {
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"staffDirectory\"", projection);
            Assert.Contains("\"telegramUserId\":601", projection);
            Assert.Contains(Sha(stagedKey), projection, StringComparison.Ordinal);
            Assert.DoesNotContain(stagedKey, projection, StringComparison.Ordinal);
        }
        var loaded = PilotSettings.Load(AppContext.BaseDirectory) with { StoreConnection = staged.Connection, ActivateStagedStore = true };
        using (var activatedPilot = new Pilot(loaded, clock))
        {
            var actor = activatedPilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(stagedKey)));
            Assert.NotNull(actor);
            Assert.Equal((601L, StaffRole.Operator), (actor!.TelegramId, actor.Role));
            Assert.NotNull(activatedPilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(OwnerToken))));
            Assert.Equal(601, activatedPilot.Snapshot().StaffDirectory!.Single(x => x.TelegramUserId == 601).TelegramUserId);
        }
        // JSON state written before C11B (no staffDirectory property) loads with an empty directory.
        using var legacySandbox = new Sandbox();
        var legacyPath = Path.Combine(legacySandbox.DataPath, "store.json");
        var legacyNode = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(legacyPath))!.AsObject();
        Assert.True(legacyNode.Remove("staffDirectory"));
        File.WriteAllText(legacyPath, legacyNode.ToJsonString());
        using (var upgraded = new Pilot(PilotSettings.Load(AppContext.BaseDirectory)))
            Assert.Empty(upgraded.Snapshot().StaffDirectory!);
    }

    // E2E-C11B-7: effective staff = directory ∪ legacy config. Config staff auth/authorization and
    // config Manager scopes stay green; directory Manager scope drives ManagerPolicies/ManagerReports/
    // dashboard and follows live scope edits; directory Operator enters reviewStaff enumerations;
    // identity-separation guards recognize active and inactive directory staff; no financial rows.
    [Fact]
    public async Task C11B_EffectiveStaffRegressionConfigAndDirectoryScopes()
    {
        var managerPolicy = new ManagerPolicySettings(Scopes: new() { [StaffConfigManager.TelegramId] = new(["12"]) });
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T18:20:00+03:30") };
        using var sandbox = new Sandbox(additionalStaff: [StaffConfigOperator, StaffConfigAccountant, StaffConfigManager, StaffConfigSupport],
            reviewPolicy: new(true, 600, new() { [Owner] = 8 }), managerPolicy: managerPolicy);
        using (var seed = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
            SeedReview(seed, Group12, 801, "17:30", null);
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Existing config staff keep authenticating and stay scoped as before.
        using (var op = StaffClient(host, new string('b', 64)))
            Assert.Equal("operator", (await op.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        using (var acc = StaffClient(host, new string('c', 64)))
            Assert.Equal("accountant", (await acc.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        using (var mgr = StaffClient(host, new string('d', 64)))
        {
            Assert.Equal("manager", (await mgr.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
            Assert.Equal(HttpStatusCode.OK, (await mgr.GetAsync("/api/manager-reports")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await mgr.GetAsync("/api/dashboard?customer=12")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await mgr.GetAsync("/api/dashboard?customer=21")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await mgr.GetAsync("/api/policies?customer=12&due=2026-01-15")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await mgr.GetAsync("/api/policies?customer=21&due=2026-01-15")).StatusCode);
        }
        using (var support = StaffClient(host, new string('e', 64)))
        {
            var supportState = await support.GetFromJsonAsync<JsonElement>("/api/state");
            Assert.Equal("support", supportState.GetProperty("role").GetString());
            Assert.False(supportState.TryGetProperty("state", out _));
        }

        // Directory Manager scope ["21"] drives reports, policies and dashboard without restart.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "701", displayName = "مدیر دایرکتوری", role = "manager", managerCustomers = new[] { "21" } })).StatusCode);
        var managerKey = (await (await owner.PostAsJsonAsync("/api/staff/701/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
        using var directoryManager = StaffClient(host, managerKey);
        Assert.Equal(HttpStatusCode.OK, (await directoryManager.GetAsync("/api/manager-reports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await directoryManager.GetAsync("/api/dashboard?customer=21")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await directoryManager.GetAsync("/api/dashboard?customer=12")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await directoryManager.GetAsync("/api/policies?customer=21&due=2026-01-15")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await directoryManager.GetAsync("/api/policies?customer=12&due=2026-01-15")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/staff/701", new { managerCustomers = new[] { "12" }, expectedVersion = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await directoryManager.GetAsync("/api/dashboard?customer=12")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await directoryManager.GetAsync("/api/dashboard?customer=21")).StatusCode);

        // Directory Operator 702 enters effective review staff once it holds a key and a group role.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { telegramUserId = "702", displayName = "اپراتور دایرکتوری", role = "operator" })).StatusCode);
        var operatorKey = (await (await owner.PostAsJsonAsync("/api/staff/702/access-key/issue", new { expectedVersion = 1 })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessKey").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/allow", new { chatId = "-1201", userId = "702", role = 1 })).StatusCode);
        using var directoryOperator = StaffClient(host, operatorKey);
        var queueResponse = await directoryOperator.GetAsync("/api/review/queue");
        Assert.Equal(HttpStatusCode.OK, queueResponse.StatusCode);
        var queue = await queueResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(queue.EnumerateArray(), item => item.GetProperty("group").GetString() == "-1201");

        // Identity separation: directory staff (active then inactive) can never become a customer,
        // representative or customer sender.
        foreach (var active in new[] { true, false })
        {
            if (!active) Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff/702/deactivate", new { expectedVersion = 2 })).StatusCode);
            using (var customer = await owner.PostAsJsonAsync("/api/customers", new
            {
                kimiaCode = active ? "7101" : "7102", type = "Individual", firstName = "نام", lastName = "خانوادگی",
                mobile = "09123456789", telegramUserId = "702", key = Guid.NewGuid()
            }))
                Assert.Equal(HttpStatusCode.BadRequest, customer.StatusCode);
            var profileId = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;
            using (var rep = await owner.PostAsJsonAsync($"/api/customers/{profileId}/representatives",
                new { fullName = "نماینده", mobile = "09123456789", telegramUserId = "702", groups = new[] { "-1201" } }))
                Assert.Equal(HttpStatusCode.BadRequest, rep.StatusCode);
            using (var sender = await owner.PostAsJsonAsync("/api/customer-sender", new { chatId = "-1201", userId = "702", enabled = true }))
                Assert.Equal(HttpStatusCode.BadRequest, sender.StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await directoryOperator.GetAsync("/api/state")).StatusCode);

        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Empty(pilot.Snapshot().PaymentShares);
    }

    // C11B persisted-directory fail-closed validation (load never silently drops invalid state).
    [Fact]
    public void C11B_InvalidPersistedDirectoryFailsClosed()
    {
        using var sandbox = new Sandbox();
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var original = File.ReadAllText(path);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var state = JsonSerializer.Deserialize<PilotState>(original, options)!;
        var now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");
        StaffDirectoryEntry Entry(long id = 501, StaffRole role = StaffRole.Operator, string? hash = null, string name = "مجاز",
            string[]? customers = null, bool emergency = false, int keyVersion = 0, long version = 1) =>
            new(Guid.NewGuid(), id, name, role, true, hash, keyVersion, hash is null ? null : now, hash is null ? null : 101,
                null, null, customers, emergency, version, now, 101, now, 101);

        void Fails(params StaffDirectoryEntry[] entries)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(state with { StaffDirectory = [.. entries] }, options));
            Assert.Throws<PilotException>(() => new Pilot(PilotSettings.Load(AppContext.BaseDirectory)));
        }

        // Valid baseline loads.
        File.WriteAllText(path, JsonSerializer.Serialize(state with { StaffDirectory = [Entry(role: StaffRole.Manager, customers: ["12"])] }, options));
        using (var valid = new Pilot(PilotSettings.Load(AppContext.BaseDirectory)))
            Assert.Single(valid.Snapshot().StaffDirectory!);

        Fails(Entry(), Entry(501, name: "تکراری"));                                            // duplicate Telegram id
        Fails(Entry(hash: new string('A', 64), keyVersion: 1));                               // uppercase/invalid hash format
        Fails(Entry(hash: "abc", keyVersion: 1));                                             // short hash
        Fails(Entry(role: StaffRole.Manager));                                                // Manager without scope
        Fails(Entry(role: StaffRole.Owner));                                                  // Owner is not the configured Owner
        Fails(Entry(name: " نام"));                                                           // untrimmed display name
        Fails(Entry(name: new string('x', 101)));                                             // display name too long
        Fails(Entry(role: StaffRole.Operator, customers: new[] { "12" }));                     // non-Manager with scope
        Fails(Entry(role: StaffRole.Operator, emergency: true));                              // non-Manager global emergency
        Fails(Entry(role: StaffRole.Manager, customers: new[] { "12", "12" }));               // duplicate scope codes
        Fails(Entry(role: StaffRole.Manager, customers: new[] { " " }));                      // blank scope code
        Fails(Entry(hash: Sha(OwnerToken), keyVersion: 1));                                   // collides with config key hash
        Fails(Entry(id: 101, role: StaffRole.Manager, customers: new[] { "12" }));            // supersedes Owner with non-owner role
        File.WriteAllText(path, original);
    }

    // C11J (A05, Q-37) E2E-C11J-1: a deactivated, role-changed or key-rotated manager actor fails
    // closed everywhere — ManagerScopeFor returns null (an inactive directory entry still supersedes
    // legacy config scope), IsCurrentActor is false, Preview/Confirm throw ScopeDenied with no state
    // change, the sensitive-mutation wrappers reject the stale actor before mutate() and fresh HTTP
    // requests return 401. Synthetic data only; real host/API + disposable PostgreSQL ([StageFact]);
    // no financial effect.
    [StageFact]
    public async Task C11J_StaleManagerActorAfterDeactivationFailsClosed()
    {
        using var sandbox = new Sandbox(managerPolicy: new ManagerPolicySettings(PreviewSeconds: 20));
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new StaffApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var rule = new PolicyDraft(new("12", PolicyDay), PolicyAction.StopAllocation, clock.Now, clock.Now.AddHours(1));

        await approver.Ok(HttpMethod.Post, "/api/staff", new { telegramUserId = "501", displayName = "مدیر یک", role = "manager", managerCustomers = new[] { "12" } });
        var key = (await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 1 })).GetProperty("accessKey").GetString()!;
        var stale = pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(key)))!;
        Assert.True(pilot.IsCurrentActor(stale));
        Assert.Equal(new[] { "12" }, pilot.ManagerScopeFor(501)!.Customers);
        using var manager = StaffClient(host, key);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/dashboard?customer=12")).StatusCode);

        // In-flight preview issued while the actor was current, then the manager is deactivated.
        var preview = pilot.PreviewPolicy(stale, rule);
        var deactivated = await approver.Ok(HttpMethod.Post, "/api/staff/501/deactivate", new { expectedVersion = 2 });
        Assert.False(deactivated.GetProperty("active").GetBoolean());
        Assert.Null(pilot.ManagerScopeFor(501));
        Assert.False(pilot.IsCurrentActor(stale));
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(stale, rule));
        Assert.Throws<ScopeDenied>(() => pilot.ConfirmPolicy(stale, preview.Preview));
        Assert.Empty(pilot.Snapshot().Policies);
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/api/dashboard?customer=12")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/api/manager-reports")).StatusCode);

        // Sensitive-mutation wrappers revalidate the captured actor under lock(gate) before mutate();
        // missing actor identity fails closed as well.
        var mutated = false;
        var staleContext = new DefaultHttpContext();
        staleContext.Items[typeof(StaffAccount)] = stale;
        Assert.Throws<ScopeDenied>(() => pilot.WithPanelApproval(staleContext, () => { mutated = true; }));
        Assert.Throws<ScopeDenied>(() => pilot.WithCustomerApproval(staleContext, Guid.NewGuid(), () => { mutated = true; return true; }));
        var anonymous = new DefaultHttpContext();
        Assert.Throws<ScopeDenied>(() => pilot.WithPanelApproval(anonymous, () => { mutated = true; }));
        Assert.Throws<ScopeDenied>(() => pilot.WithCustomerApproval(anonymous, Guid.NewGuid(), () => { mutated = true; return true; }));
        Assert.False(mutated);
        Assert.Empty(pilot.Snapshot().Policies);
        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);

        // Role change: the captured Manager actor is stale even though the entry is active again.
        await approver.Ok(HttpMethod.Post, "/api/staff/501/reactivate", new { expectedVersion = 3 });
        var key2 = (await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 4 })).GetProperty("accessKey").GetString()!;
        var active = pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(key2)))!;
        Assert.True(pilot.IsCurrentActor(active));
        Assert.NotNull(pilot.ManagerScopeFor(501));
        var preview2 = pilot.PreviewPolicy(active, rule);
        var demoted = await approver.Ok(HttpMethod.Put, "/api/staff/501", new { role = "support", expectedVersion = 5 });
        Assert.Equal("support", demoted.GetProperty("roleKey").GetString());
        Assert.Null(pilot.ManagerScopeFor(501));
        Assert.False(pilot.IsCurrentActor(active));
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(active, rule));
        Assert.Throws<ScopeDenied>(() => pilot.ConfirmPolicy(active, preview2.Preview));
        Assert.Empty(pilot.Snapshot().Policies);
        var demotedContext = new DefaultHttpContext();
        demotedContext.Items[typeof(StaffAccount)] = active;
        Assert.Throws<ScopeDenied>(() => pilot.WithPanelApproval(demotedContext, () => { mutated = true; }));
        Assert.Throws<ScopeDenied>(() => pilot.WithCustomerApproval(demotedContext, Guid.NewGuid(), () => { mutated = true; return true; }));
        Assert.False(mutated);
        using var support = StaffClient(host, key2);
        Assert.Equal("support", (await support.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.True(pilot.IsCurrentActor(pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(key2)))!));
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/manager-reports")).StatusCode);

        // Key rotation: the previously captured actor is stale while the entry remains an active Manager.
        await approver.Ok(HttpMethod.Put, "/api/staff/501", new { role = "manager", managerCustomers = new[] { "12" }, expectedVersion = 6 });
        var managerKey = (await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 7 })).GetProperty("accessKey").GetString()!;
        var beforeRotation = pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(managerKey)))!;
        Assert.True(pilot.IsCurrentActor(beforeRotation));
        var rotatedKey = (await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 8 })).GetProperty("accessKey").GetString()!;
        Assert.False(pilot.IsCurrentActor(beforeRotation));
        Assert.Equal(new[] { "12" }, pilot.ManagerScopeFor(501)!.Customers);
        var rotationContext = new DefaultHttpContext();
        rotationContext.Items[typeof(StaffAccount)] = beforeRotation;
        Assert.Throws<ScopeDenied>(() => pilot.WithPanelApproval(rotationContext, () => { mutated = true; }));
        Assert.Throws<ScopeDenied>(() => pilot.WithCustomerApproval(rotationContext, Guid.NewGuid(), () => { mutated = true; return true; }));
        Assert.False(mutated);
        using var rotated = StaffClient(host, rotatedKey);
        Assert.Equal(HttpStatusCode.OK, (await rotated.GetAsync("/api/state")).StatusCode);
        using var oldKeyClient = StaffClient(host, managerKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldKeyClient.GetAsync("/api/state")).StatusCode);
        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    // C11J (A05, Q-37) E2E-C11J-2: active manager and active operator/accountant flows are unchanged
    // for directory and legacy config accounts; an inactive directory entry supersedes the legacy
    // config Manager scope (no fallback to managerSettings.Scopes) and its config token fails closed.
    // Synthetic data only; real host/API + disposable PostgreSQL ([StageFact]).
    [StageFact]
    public async Task C11J_ActiveManagerAndLegacyConfigFlowsUnchanged()
    {
        var managerPolicy = new ManagerPolicySettings(20, 60, 2, new() { [StaffConfigManager.TelegramId] = new(["12"]) });
        using var sandbox = new Sandbox(additionalStaff: [StaffConfigOperator, StaffConfigAccountant, StaffConfigManager, StaffConfigSupport], managerPolicy: managerPolicy);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var approver = new StaffApprover(owner, telegram);
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Legacy config accounts are current actors; a wrong role, wrong hash or unknown id is not.
        Assert.True(pilot.IsCurrentActor(StaffConfigManager));
        Assert.True(pilot.IsCurrentActor(StaffConfigOperator));
        Assert.True(pilot.IsCurrentActor(StaffConfigAccountant));
        Assert.True(pilot.IsCurrentActor(StaffConfigSupport));
        Assert.False(pilot.IsCurrentActor(Account(StaffConfigManager.TelegramId, StaffRole.Operator, new string('d', 64))));
        Assert.False(pilot.IsCurrentActor(Account(StaffConfigManager.TelegramId, StaffRole.Manager, new string('e', 64))));
        Assert.False(pilot.IsCurrentActor(Account(999, StaffRole.Manager, new string('d', 64))));
        Assert.Equal(new[] { "12" }, pilot.ManagerScopeFor(StaffConfigManager.TelegramId)!.Customers);

        // Existing config staff HTTP flows unchanged.
        using (var op = StaffClient(host, new string('b', 64)))
        {
            Assert.Equal("operator", (await op.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
            Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/review/queue")).StatusCode);
        }
        using (var acc = StaffClient(host, new string('c', 64)))
            Assert.Equal("accountant", (await acc.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        using (var mgr = StaffClient(host, new string('d', 64)))
        {
            Assert.Equal("manager", (await mgr.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
            Assert.Equal(HttpStatusCode.OK, (await mgr.GetAsync("/api/dashboard?customer=12")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await mgr.GetAsync("/api/dashboard?customer=21")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await mgr.GetAsync("/api/policies?customer=12&due=2026-01-15")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await mgr.GetAsync("/api/policies?customer=21&due=2026-01-15")).StatusCode);
        }
        using (var supportClient = StaffClient(host, new string('e', 64)))
            Assert.Equal("support", (await supportClient.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());

        // Legacy config Manager policy preview/confirm stays unchanged.
        var legacyRule = new PolicyDraft(new("12", PolicyDay), PolicyAction.StopPosting, clock.Now, clock.Now.AddHours(1));
        var legacyPreview = pilot.PreviewPolicy(StaffConfigManager, legacyRule);
        Assert.Equal(1L, pilot.ConfirmPolicy(StaffConfigManager, legacyPreview.Preview).Version);

        // Active directory Manager: current actor, scope from directory, policy flow and active wrappers work.
        await approver.Ok(HttpMethod.Post, "/api/staff", new { telegramUserId = "501", displayName = "مدیر دایرکتوری", role = "manager", managerCustomers = new[] { "12" } });
        var managerKey = (await approver.Ok(HttpMethod.Post, "/api/staff/501/access-key/issue", new { expectedVersion = 1 })).GetProperty("accessKey").GetString()!;
        var current = pilot.AuthenticatePanel(SHA256.HashData(Encoding.UTF8.GetBytes(managerKey)))!;
        Assert.True(pilot.IsCurrentActor(current));
        Assert.Equal(new[] { "12" }, pilot.ManagerScopeFor(501)!.Customers);
        using (var directoryManager = StaffClient(host, managerKey))
        {
            Assert.Equal("manager", (await directoryManager.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
            Assert.Equal(HttpStatusCode.OK, (await directoryManager.GetAsync("/api/dashboard?customer=12")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await directoryManager.GetAsync("/api/dashboard?customer=21")).StatusCode);
        }
        var rule = new PolicyDraft(new("12", PolicyDay), PolicyAction.StopAllocation, clock.Now, clock.Now.AddHours(1));
        var preview = pilot.PreviewPolicy(current, rule);
        Assert.Equal(2L, pilot.ConfirmPolicy(current, preview.Preview).Version);
        var activeContext = new DefaultHttpContext();
        activeContext.Items[typeof(StaffAccount)] = current;
        Assert.Equal(42, pilot.WithPanelApproval(activeContext, () => 42));
        Assert.Equal(43, pilot.WithCustomerApproval(activeContext, Guid.NewGuid(), () => 43));
        var legacyContext = new DefaultHttpContext();
        legacyContext.Items[typeof(StaffAccount)] = StaffConfigOperator;
        Assert.Equal(44, pilot.WithPanelApproval(legacyContext, () => 44));
        Assert.Equal(45, pilot.WithCustomerApproval(legacyContext, Guid.NewGuid(), () => 45));

        // Active directory operator/accountant flows unchanged.
        await approver.Ok(HttpMethod.Post, "/api/staff", new { telegramUserId = "502", displayName = "اپراتور دایرکتوری", role = "operator" });
        var operatorKey = (await approver.Ok(HttpMethod.Post, "/api/staff/502/access-key/issue", new { expectedVersion = 1 })).GetProperty("accessKey").GetString()!;
        using (var directoryOperator = StaffClient(host, operatorKey))
            Assert.Equal("operator", (await directoryOperator.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        await approver.Ok(HttpMethod.Post, "/api/staff", new { telegramUserId = "503", displayName = "حساب‌دار دایرکتوری", role = "accountant" });
        var accountantKey = (await approver.Ok(HttpMethod.Post, "/api/staff/503/access-key/issue", new { expectedVersion = 1 })).GetProperty("accessKey").GetString()!;
        using (var directoryAccountant = StaffClient(host, accountantKey))
            Assert.Equal("accountant", (await directoryAccountant.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());

        // Deactivating the legacy config Manager creates an inactive directory entry that supersedes
        // the configured scope: no fallback to managerSettings.Scopes and the config token fails closed.
        var legacyDeactivated = await approver.Ok(HttpMethod.Post, $"/api/staff/{StaffConfigManager.TelegramId}/deactivate", new { expectedVersion = 0 });
        Assert.False(legacyDeactivated.GetProperty("active").GetBoolean());
        Assert.Null(pilot.ManagerScopeFor(StaffConfigManager.TelegramId));
        Assert.False(pilot.IsCurrentActor(StaffConfigManager));
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(StaffConfigManager, legacyRule));
        using (var legacy = StaffClient(host, new string('d', 64)))
            Assert.Equal(HttpStatusCode.Unauthorized, (await legacy.GetAsync("/api/state")).StatusCode);
        Assert.True(pilot.IsCurrentActor(StaffConfigOperator));
        Assert.True(pilot.IsCurrentActor(StaffConfigAccountant));
        Assert.True(pilot.IsCurrentActor(StaffConfigSupport));
        using (var op = StaffClient(host, new string('b', 64)))
            Assert.Equal("operator", (await op.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("role").GetString());
        Assert.Empty(pilot.Snapshot().Orders);
        Assert.Empty(pilot.Snapshot().Entries);
    }
}
