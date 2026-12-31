using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

// C11C — passive chat discovery and panel group binding/inventory (Q-30 + revised Q-36).
// Synthetic data only; real host/API + disposable PostgreSQL where marked [StageFact].
public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions C11CJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset C11CNow = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");
    private const string C11CNotObserved = "گروه در فهرست شناسایی‌شده‌های فعال نیست؛ ابتدا ربات را به گروه اضافه کنید.";
    private const string C11CActiveGroup = "این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.";

    private static object C11CMyChatUpdate(long update, long chat, string status, string title = "Synthetic", string type = "supergroup") =>
        new
        {
            update_id = update,
            my_chat_member = new
            {
                chat = new { id = chat, type, title },
                from = new { id = 999, is_bot = true, first_name = "SyntheticBot" },
                date = Sent,
                old_chat_member = new { user = new { id = 999, is_bot = true, first_name = "SyntheticBot" }, status = status is "left" or "kicked" ? "member" : "left" },
                new_chat_member = new { user = new { id = 999, is_bot = true, first_name = "SyntheticBot" }, status }
            }
        };

    private static async Task WaitForObserved(Pilot pilot, Func<ObservedChat, bool> predicate, string what)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!pilot.Snapshot().ObservedChats.Any(predicate))
        {
            Assert.False(deadline.IsCancellationRequested, "Timed out waiting for " + what);
            await Task.Delay(50);
        }
    }

    private static async Task<JsonElement> C11CInventory(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/groups/inventory");

    private static string C11CBody(object payload) => JsonSerializer.Serialize(payload, C11CJson);

    private static async Task<Guid> C11CCreateCustomer(HttpClient owner, string code)
    {
        using var created = await owner.PostAsJsonAsync("/api/customers", CMDraft(code, key: Guid.NewGuid()));
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    // E2E-C11C-1 + E2E-C11C-6 (private chat ignored, operator 403, audit rows, inventory): passive
    // observation of group/supergroup chats only, inventory discovery listing, no message/sender rows.
    [Fact]
    public async Task C11C_PassiveChatObservationAndInventory()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11CNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        op.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        // my_chat_member add on an unconnected group records the chat with CurrentlyMember=true.
        telegram.Enqueue(MemberMyChatUpdate(1, -5001, 999, "member"));
        await WaitForObserved(pilot, x => x.ChatId == -5001, "my_chat_member add");
        var added = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5001);
        Assert.Equal("Synthetic", added.Title);
        Assert.Equal("supergroup", added.Type);
        Assert.Equal("my_chat_member", added.Source);
        Assert.True(added.CurrentlyMember);
        Assert.Equal(C11CNow, added.FirstSeen);
        Assert.Equal(C11CNow, added.LastSeen);
        Assert.Single(pilot.Snapshot().Activity, a => a.Kind == "chat_observed" && a.Chat == -5001 && a.Outcome == "source=my_chat_member;member=true");

        // Leave records CurrentlyMember=false, preserves FirstSeen and never floods chat_observed.
        clock.Now = C11CNow.AddMinutes(1);
        telegram.Enqueue(MemberMyChatUpdate(2, -5001, 999, "left"));
        await WaitForObserved(pilot, x => x.ChatId == -5001 && !x.CurrentlyMember, "my_chat_member left");
        var left = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5001);
        Assert.Equal(C11CNow, left.FirstSeen);
        Assert.Equal(C11CNow.AddMinutes(1), left.LastSeen);
        Assert.Single(pilot.Snapshot().Activity, a => a.Kind == "chat_observed" && a.Chat == -5001);

        // Control characters are stripped and the title is capped at 250 characters.
        var rawTitle = "  Bad\u0007Group\nName  " + new string('x', 300);
        telegram.Enqueue(C11CMyChatUpdate(3, -5009, "member", rawTitle));
        await WaitForObserved(pilot, x => x.ChatId == -5009, "sanitized title");
        var sanitized = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5009).Title!;
        Assert.Equal(250, sanitized.Length);
        Assert.Equal(("BadGroupName  " + new string('x', 300))[..250], sanitized);
        Assert.DoesNotContain('\u0007', sanitized);

        // A plain group message in an unconnected group records chat-only state (CurrentlyMember=true)
        // and persists no message or sender rows.
        telegram.Enqueue(Update(4, -5002, 920, "hello unconnected group", "supergroup", sender: 301));
        await WaitForObserved(pilot, x => x.ChatId == -5002, "group message observation");
        var messageObserved = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5002);
        Assert.True(messageObserved.CurrentlyMember);
        Assert.Equal("group_message", messageObserved.Source);
        Assert.Equal("Synthetic", messageObserved.Title);
        var afterMessage = pilot.Snapshot();
        Assert.DoesNotContain(afterMessage.Messages, m => m.ChatId == -5002);
        Assert.DoesNotContain(afterMessage.GroupMembers, m => m.ChatId == -5002);
        Assert.DoesNotContain(afterMessage.Activity, a => a.Kind == "group_member" && a.Chat == -5002);

        // chat_member update records the chat (membership not asserted by a member update).
        telegram.Enqueue(MemberChatUpdate(5, -5003, 777001, "member"));
        await WaitForObserved(pilot, x => x.ChatId == -5003, "chat_member observation");
        var memberObserved = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5003);
        Assert.Equal("chat_member", memberObserved.Source);
        Assert.False(memberObserved.CurrentlyMember);
        Assert.DoesNotContain(pilot.Snapshot().GroupMembers, m => m.ChatId == -5003);

        // Private chats and channels are never observed.
        telegram.Enqueue(MemberPrivateUpdate(6, 555, "private hello"));
        telegram.Enqueue(MemberChatUpdate(7, 556, 777002, "member"));
        telegram.Enqueue(Update(8, -5004, 921, "channel post", "channel", sender: 302));
        await WaitForMember(() => pilot.TelegramOffset >= 9, "private and channel updates processed");
        Assert.DoesNotContain(pilot.Snapshot().ObservedChats, x => x.ChatId >= 0);
        Assert.DoesNotContain(pilot.Snapshot().ObservedChats, x => x.ChatId == 555 || x.ChatId == 556 || x.ChatId == -5004);

        // Operator (non-owner) receives 403 on the inventory route.
        using (var forbidden = await op.GetAsync("/api/groups/inventory"))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Waiting for bot identity (getMe) then reading inventory as the Owner.
        await WaitForMember(() => host.Services.GetRequiredService<Telegram>().Username == "synthetic_bot", "bot username");
        var inventory = await C11CInventory(owner);
        Assert.Equal("synthetic_bot", inventory.GetProperty("botUsername").GetString());
        Assert.Equal("https://t.me/synthetic_bot?startgroup=true", inventory.GetProperty("addToGroupUrl").GetString());

        var connected = inventory.GetProperty("connected").EnumerateArray().ToArray();
        Assert.Equal(2, connected.Length);
        Assert.Equal(new[] { "12", "21" }, connected.Select(c => c.GetProperty("customerCode").GetString()).OrderBy(x => x).ToArray());
        Assert.Equal(connected.Length, connected.Select(c => c.GetProperty("customerCode").GetString()).Distinct().Count());
        foreach (var item in connected)
        {
            var chatId = long.Parse(item.GetProperty("chatId").GetString()!);
            Assert.Equal(1, item.GetProperty("bindingVersion").GetInt32());
            Assert.Equal("101", item.GetProperty("boundBy").GetString());
            Assert.NotEqual(JsonValueKind.Null, item.GetProperty("boundAt").ValueKind);
            Assert.Equal(pilot.Snapshot().GroupMembers.Count(m => m.ChatId == chatId), item.GetProperty("observedMembers").GetInt32());
        }

        var discovered = inventory.GetProperty("discovered").EnumerateArray().ToArray();
        var discoveredIds = discovered.Select(d => d.GetProperty("chatId").GetString()).ToArray();
        Assert.Contains("-5001", discoveredIds);
        Assert.Contains("-5002", discoveredIds);
        Assert.Contains("-5003", discoveredIds);
        Assert.Contains("-5009", discoveredIds);
        Assert.DoesNotContain("-1201", discoveredIds);
        Assert.DoesNotContain("-2101", discoveredIds);
        Assert.All(discovered, d => Assert.StartsWith("-", d.GetProperty("chatId").GetString()));
        // Currently-member chats sort first, then by LastSeen descending.
        var memberFlags = discovered.Select(d => d.GetProperty("currentlyMember").GetBoolean()).ToArray();
        Assert.Equal(memberFlags.OrderByDescending(x => x).ToArray(), memberFlags);
        var lastSeen = discovered.Select(d => d.GetProperty("lastSeen").GetDateTimeOffset()).ToArray();
        Assert.Equal(lastSeen.OrderByDescending(x => x).ToArray(), lastSeen);
        var item5002 = discovered.Single(d => d.GetProperty("chatId").GetString() == "-5002");
        Assert.True(item5002.GetProperty("currentlyMember").GetBoolean());
        Assert.Equal("group_message", item5002.GetProperty("source").GetString());
        Assert.Equal("Synthetic", item5002.GetProperty("title").GetString());
        Assert.Equal("supergroup", item5002.GetProperty("type").GetString());

        Assert.Empty(inventory.GetProperty("conflicts").EnumerateArray());
        Assert.Empty(inventory.GetProperty("pendingChallenges").EnumerateArray());
        // Inventory never exposes legacy link codes or secrets.
        Assert.DoesNotContain("\"code\"", inventory.GetRawText());
    }

    // E2E-C11C-2/3/4: panel binding through the existing Telegram-based independent approval channel,
    // single-active enforcement, validation rejections, disconnect via /api/binding/revoke (archive) and
    // binding a different group to the same customer afterwards; no financial effect.
    [Fact]
    public async Task C11C_PanelBindingApprovalSingleActiveAndRevoke()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11CNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        var customer31 = await C11CCreateCustomer(owner, "0031");
        var customer32 = await C11CCreateCustomer(owner, "0032");
        var customer33 = await C11CCreateCustomer(owner, "0033");
        var profile33 = pilot.Snapshot().CustomerProfiles.Single(x => x.Id == customer33);
        pilot.ChangeCustomerStatus(OwnerAccount, customer33, new("INACTIVE", profile33.Version, "آزمون مصنوعی"));

        long update = 0;
        telegram.Enqueue(MemberMyChatUpdate(++update, -5001, 999, "member"));
        telegram.Enqueue(MemberMyChatUpdate(++update, -5004, 999, "member"));
        telegram.Enqueue(MemberMyChatUpdate(++update, -5006, 999, "member"));
        telegram.Enqueue(MemberMyChatUpdate(++update, -5006, 999, "left"));
        telegram.Enqueue(Update(++update, -5005, 930, "hello from unconnected group", "supergroup", sender: 301));
        await WaitForObserved(pilot, x => x.ChatId == -5001 && x.CurrentlyMember, "observed -5001");
        await WaitForObserved(pilot, x => x.ChatId == -5004 && x.CurrentlyMember, "observed -5004");
        await WaitForObserved(pilot, x => x.ChatId == -5006 && !x.CurrentlyMember, "observed left -5006");
        await WaitForObserved(pilot, x => x.ChatId == -5005 && x.CurrentlyMember, "observed -5005");

        async Task<HttpResponseMessage> Approved(string path, object payload)
        {
            var body = C11CBody(payload);
            var challenge = await CMApprovalStart(owner, path, body);
            await CMApprovalConfirm(owner, telegram, challenge, ++update);
            return await CMApprovalRequest(owner, path, body, challenge.Id);
        }

        // Bind -5001 to active customer 0031 via the real Telegram approval channel.
        using (var bound = await Approved("/api/groups/-5001/binding", new { customerId = customer31 }))
        {
            Assert.Equal(HttpStatusCode.OK, bound.StatusCode);
            var body = await bound.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("-5001", body.GetProperty("chatId").GetString());
            Assert.Equal("0031", body.GetProperty("customerCode").GetString());
            Assert.Equal("bound", body.GetProperty("state").GetString());
            Assert.Equal("Synthetic", body.GetProperty("connected").GetProperty("title").GetString());
        }
        var afterBind = pilot.Snapshot();
        var binding = Assert.Single(afterBind.Bindings, b => b.ChatId == -5001 && b.RevokedAt is null);
        Assert.Equal("0031", binding.Customer);
        Assert.Equal(1, binding.Version);
        Assert.Equal(Owner, binding.Actor);
        var group = Assert.Single(afterBind.Groups, g => g.ChatId == -5001);
        Assert.Equal("0031", group.Customer);
        Assert.Equal("Synthetic", group.Title);
        Assert.Empty(group.Members);
        Assert.Contains(afterBind.Activity, a => a.Kind == "group_link" && a.Chat == -5001 && a.Outcome == "actor=101;version=1;source=panel");
        Assert.DoesNotContain(afterBind.GroupMembers, m => m.ChatId == -5001);
        Assert.DoesNotContain(afterBind.Activity, a => a.Kind == "group_member" && a.Chat == -5001);

        var inventory = await C11CInventory(owner);
        var connected31 = Assert.Single(inventory.GetProperty("connected").EnumerateArray(), c => c.GetProperty("customerCode").GetString() == "0031");
        Assert.Equal("-5001", connected31.GetProperty("chatId").GetString());
        Assert.Equal("Synthetic", connected31.GetProperty("title").GetString());
        Assert.DoesNotContain(inventory.GetProperty("discovered").EnumerateArray(), d => d.GetProperty("chatId").GetString() == "-5001");

        // Idempotent repeat for the same customer returns the existing binding and creates nothing new.
        using (var again = await Approved("/api/groups/-5001/binding", new { customerId = customer31 }))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var body = await again.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("bound", body.GetProperty("state").GetString());
            Assert.Equal(1, body.GetProperty("connected").GetProperty("bindingVersion").GetInt32());
        }
        var afterRepeat = pilot.Snapshot();
        Assert.Single(afterRepeat.Bindings, b => b.ChatId == -5001 && b.RevokedAt is null);
        Assert.Single(afterRepeat.Bindings, b => b.ChatId == -5001);
        Assert.Single(afterRepeat.Activity, a => a.Kind == "group_link" && a.Chat == -5001);

        // A second group for the same customer is rejected; the first binding/group stay unchanged.
        using (var second = await Approved("/api/groups/-5004/binding", new { customerId = customer31 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
            Assert.Equal(C11CActiveGroup, (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        var afterSecond = pilot.Snapshot();
        Assert.DoesNotContain(afterSecond.Bindings, b => b.ChatId == -5004);
        Assert.DoesNotContain(afterSecond.Groups, g => g.ChatId == -5004);
        Assert.Single(afterSecond.Bindings, b => b.Customer == "0031" && b.RevokedAt is null && b.ChatId == -5001);
        Assert.Single(afterSecond.Groups, g => g.Customer == "0031" && g.ChatId == -5001);
        Assert.Contains(afterSecond.ObservedChats, x => x.ChatId == -5004 && x.CurrentlyMember);

        // Binding an already-connected chat to a second customer is rejected with the existing message.
        using (var other = await Approved("/api/groups/-5001/binding", new { customerCode = "0032" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
            Assert.Equal("این گروه قبلاً به مشتری دیگری متصل شده است.", (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        // Bot left the chat -> binding rejected before any state change.
        using (var left = await Approved("/api/groups/-5006/binding", new { customerId = customer32 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, left.StatusCode);
            Assert.Equal(C11CNotObserved, (await left.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        // Unknown chat that was never observed is rejected the same way.
        using (var unknown = await Approved("/api/groups/-5999/binding", new { customerId = customer32 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            Assert.Equal(C11CNotObserved, (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        // Unknown customer id -> 403; unknown customer code -> 400; inactive customer -> 400.
        using (var unknownId = await Approved("/api/groups/-5005/binding", new { customerId = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, unknownId.StatusCode);
        using (var unknownCode = await Approved("/api/groups/-5005/binding", new { customerCode = "9999" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownCode.StatusCode);
            Assert.Equal("مشتری موردنظر یافت نشد.", (await unknownCode.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        using (var inactive = await Approved("/api/groups/-5005/binding", new { customerId = customer33 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, inactive.StatusCode);
            Assert.Equal("مشتری غیرفعال است.", (await inactive.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        // Positive chat id -> 400; AppAccount channel id -> 403.
        using (var positive = await Approved("/api/groups/123/binding", new { customerId = customer32 }))
            Assert.Equal(HttpStatusCode.BadRequest, positive.StatusCode);
        using (var channel = await Approved($"/api/groups/{long.MaxValue / 2}/binding", new { customerId = customer32 }))
            Assert.Equal(HttpStatusCode.Forbidden, channel.StatusCode);
        var afterRejections = pilot.Snapshot();
        Assert.DoesNotContain(afterRejections.Bindings, b => b.ChatId == -5005 || b.ChatId == -5006 || b.ChatId == 123);
        Assert.DoesNotContain(afterRejections.Groups, g => g.Customer == "0032" || g.Customer == "0033");

        // Disconnect via the existing /api/binding/revoke (independent Telegram approval): binding revoked,
        // group archived with Reason=revoke, chat returns to discovered with CurrentlyMember=true.
        using (var revoked = await Approved("/api/binding/revoke", new { chatId = -5001 }))
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var afterRevoke = pilot.Snapshot();
        Assert.NotNull(Assert.Single(afterRevoke.Bindings, b => b.ChatId == -5001 && b.Customer == "0031").RevokedAt);
        Assert.DoesNotContain(afterRevoke.Bindings, b => b.ChatId == -5001 && b.RevokedAt is null);
        Assert.DoesNotContain(afterRevoke.Groups, g => g.ChatId == -5001);
        var archived = Assert.Single(afterRevoke.ArchivedGroups, a => a.Group.ChatId == -5001);
        Assert.Equal("revoke", archived.Reason);
        Assert.Equal("0031", archived.Group.Customer);
        Assert.Equal("Synthetic", archived.Group.Title);
        Assert.Contains(afterRevoke.Activity, a => a.Kind == "group_revoke" && a.Chat == -5001);
        Assert.Contains(afterRevoke.Activity, a => a.Kind == "group_archived" && a.Chat == -5001);
        Assert.Contains(afterRevoke.ObservedChats, x => x.ChatId == -5001 && x.CurrentlyMember);
        Assert.DoesNotContain(telegram.Sent, m => m.TryGetProperty("chat_id", out var chat) && chat.ValueKind == JsonValueKind.Number && chat.GetInt64() == -5001);
        var inventoryAfterRevoke = await C11CInventory(owner);
        Assert.DoesNotContain(inventoryAfterRevoke.GetProperty("connected").EnumerateArray(), c => c.GetProperty("customerCode").GetString() == "0031");
        var discoveredAfterRevoke = Assert.Single(inventoryAfterRevoke.GetProperty("discovered").EnumerateArray(), d => d.GetProperty("chatId").GetString() == "-5001");
        Assert.True(discoveredAfterRevoke.GetProperty("currentlyMember").GetBoolean());

        // The freed customer slot may now bind a different group (-5005, observed via a group message).
        using (var rebound = await Approved("/api/groups/-5005/binding", new { customerCode = "0031" }))
        {
            Assert.Equal(HttpStatusCode.OK, rebound.StatusCode);
            var body = await rebound.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("0031", body.GetProperty("customerCode").GetString());
            Assert.Equal("bound", body.GetProperty("state").GetString());
        }
        var afterRebind = pilot.Snapshot();
        Assert.Single(afterRebind.Bindings, b => b.Customer == "0031" && b.RevokedAt is null && b.ChatId == -5005);
        Assert.Single(afterRebind.Groups, g => g.Customer == "0031" && g.ChatId == -5005);
        // A second group for the customer is still rejected after the rebind.
        using (var secondAfterRebind = await Approved("/api/groups/-5004/binding", new { customerCode = "0031" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, secondAfterRebind.StatusCode);
            Assert.Equal(C11CActiveGroup, (await secondAfterRebind.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        // No financial effect: no orders, entries or postings were created by discovery/binding/revoke.
        var financial = pilot.Snapshot();
        Assert.Empty(financial.Orders);
        Assert.Empty(financial.Entries);
        Assert.Empty(financial.Postings);
    }

    // E2E-C11C-3 (conflict) + E2E-C11C-6: a customer with an unresolved legacy conflict cannot be bound
    // (409 with conflict payload, no state change); inventory conflicts match GET /api/groups/conflicts.
    [Fact]
    public async Task C11C_ConflictBlocksPanelBindingAndInventoryMatchesConflicts()
    {
        using var sandbox = new Sandbox();
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var seeded = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), C11CJson)!;
        seeded.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, C11CNow.AddMinutes(1)));
        seeded.Groups.Add(new Group("12", -1202, "Second Group", [Owner, CustomerSender]));
        var index21 = seeded.Bindings.FindIndex(x => x.ChatId == Group21 && x.Customer == "21");
        seeded.Bindings[index21] = seeded.Bindings[index21] with { RevokedAt = C11CNow.AddMinutes(2) };
        File.WriteAllText(path, JsonSerializer.Serialize(seeded, C11CJson));

        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11CNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        telegram.Enqueue(C11CMyChatUpdate(1, -5010, "member"));
        await WaitForObserved(pilot, x => x.ChatId == -5010 && x.CurrentlyMember, "observed -5010");
        var conflicted12 = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;

        using (var response = await owner.PostAsJsonAsync("/api/groups/-5010/binding", new { customerId = conflicted12 }))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("برای این مشتری تعارض اتصال گروه حل‌نشده وجود دارد؛ ابتدا تعارض را رفع کنید.", body.GetProperty("error").GetString());
            var conflict = body.GetProperty("conflict");
            Assert.Equal("12", conflict.GetProperty("customerCode").GetString());
            Assert.True(conflict.GetProperty("blocksNewBinding").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(conflict.GetProperty("conflictVersion").GetString()));
        }
        var after = pilot.Snapshot();
        Assert.DoesNotContain(after.Bindings, b => b.ChatId == -5010);
        Assert.DoesNotContain(after.Groups, g => g.ChatId == -5010);
        Assert.DoesNotContain(after.Activity, a => a.Kind == "group_link" && a.Chat == -5010);

        var inventory = await C11CInventory(owner);
        var conflicts = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
        Assert.Equal(conflicts.GetProperty("conflicts").GetRawText(), inventory.GetProperty("conflicts").GetRawText());
        Assert.NotEmpty(conflicts.GetProperty("conflicts").EnumerateArray());
    }

    // E2E-C11C-5: legacy /api/link, /bind, /discover and confirm discovery keep working subject to the
    // single-active rule; inventory pendingChallenges reflects legacy discoveries; discovery/binding
    // grants no member access; legacy-bound chats appear in inventory and return to discovered on revoke.
    [Fact]
    public async Task C11C_LegacyFlowsRemainSubjectToSingleActiveRule()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = C11CNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // Legacy discovery flow stays unchanged: start -> inventory pending challenge -> /discover in group -> confirm.
        var customer36 = await C11CCreateCustomer(owner, "0036");
        var customerPath = "/api/customers/" + customer36;
        using var started = await owner.PostAsJsonAsync(customerPath + "/groups/discovery", new { });
        started.EnsureSuccessStatusCode();
        var discovery = await started.Content.ReadFromJsonAsync<JsonElement>();
        var discoveryId = discovery.GetProperty("id").GetGuid();
        var command = discovery.GetProperty("command").GetString()!;
        var pending = await C11CInventory(owner);
        var pending36 = Assert.Single(pending.GetProperty("pendingChallenges").EnumerateArray(), p => p.GetProperty("discoveryId").GetGuid() == discoveryId);
        Assert.Equal("0036", pending36.GetProperty("customerCode").GetString());
        Assert.Equal("pending", pending36.GetProperty("state").GetString());
        Assert.False(pending36.GetProperty("canConfirm").GetBoolean());
        Assert.Equal(JsonValueKind.Null, pending36.GetProperty("maskedChatId").ValueKind);

        telegram.Enqueue(Update(++update, -5201, 9001, command, sender: Owner));
        await Until(owner, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a =>
            a.GetProperty("kind").GetString() == "group_discovery" && a.TryGetProperty("chat", out var chat) && chat.ValueKind == JsonValueKind.Number && chat.GetInt64() == -5201));
        await WaitForObserved(pilot, x => x.ChatId == -5201, "observed -5201");
        Assert.Equal("observed", (await owner.GetFromJsonAsync<JsonElement>(customerPath + "/groups/discovery/" + discoveryId)).GetProperty("state").GetString());
        var pendingObserved = await C11CInventory(owner);
        var observed36 = Assert.Single(pendingObserved.GetProperty("pendingChallenges").EnumerateArray(), p => p.GetProperty("discoveryId").GetGuid() == discoveryId);
        Assert.Equal("observed", observed36.GetProperty("state").GetString());
        Assert.True(observed36.GetProperty("canConfirm").GetBoolean());
        Assert.Equal("Synthetic", observed36.GetProperty("title").GetString());
        Assert.StartsWith("−••••", observed36.GetProperty("maskedChatId").GetString());
        Assert.EndsWith("5201", observed36.GetProperty("maskedChatId").GetString());
        var observed5201 = pilot.Snapshot().ObservedChats.Single(x => x.ChatId == -5201);
        Assert.True(observed5201.CurrentlyMember);
        Assert.Equal("group_message", observed5201.Source);

        using (var confirmed = await owner.PostAsJsonAsync(customerPath + "/groups/discovery/" + discoveryId + "/confirm", new { }))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            Assert.Equal("confirmed", (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        }
        var afterConfirm = pilot.Snapshot();
        var binding36 = Assert.Single(afterConfirm.Bindings, b => b.ChatId == -5201 && b.RevokedAt is null);
        Assert.Equal("0036", binding36.Customer);
        Assert.Equal("Synthetic", Assert.Single(afterConfirm.Groups, g => g.ChatId == -5201).Title);
        Assert.DoesNotContain(afterConfirm.GroupMembers, m => m.ChatId == -5201);
        var inventoryAfterConfirm = await C11CInventory(owner);
        Assert.DoesNotContain(inventoryAfterConfirm.GetProperty("pendingChallenges").EnumerateArray(), p => p.GetProperty("discoveryId").GetGuid() == discoveryId);
        Assert.Contains(inventoryAfterConfirm.GetProperty("connected").EnumerateArray(), c => c.GetProperty("customerCode").GetString() == "0036"
            && c.GetProperty("chatId").GetString() == "-5201");

        // Legacy link code + private /bind keeps working; the bound chat is seeded in inventory with legacy source.
        var customer37 = await C11CCreateCustomer(owner, "0037");
        using (var linked = await owner.PostAsJsonAsync("/api/customers/" + customer37 + "/groups/link", new { chatId = "-5202" }))
        {
            linked.EnsureSuccessStatusCode();
            var code = (await linked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
            telegram.Enqueue(Update(++update, Owner, 9002, "/bind " + code, "private", Owner));
            await Until(owner, s => s.GetProperty("state").GetProperty("groups").EnumerateArray().Any(g =>
                g.GetProperty("customer").GetString() == "0037" && g.GetProperty("chatId").GetInt64() == -5202));
        }
        var afterLegacyBind = pilot.Snapshot();
        Assert.Single(afterLegacyBind.Bindings, b => b.ChatId == -5202 && b.Customer == "0037" && b.RevokedAt is null);
        var legacyObserved = Assert.Single(afterLegacyBind.ObservedChats, x => x.ChatId == -5202);
        Assert.Equal("legacy", legacyObserved.Source);
        Assert.True(legacyObserved.CurrentlyMember);
        Assert.Equal("group", legacyObserved.Type);
        Assert.DoesNotContain(afterLegacyBind.GroupMembers, m => m.ChatId == -5202);

        // Single-active rule applies to the legacy link path and the /api/link route.
        using (var linkForBound37 = await owner.PostAsJsonAsync("/api/link", new { customer = "0037", chatId = "-5203" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, linkForBound37.StatusCode);
            Assert.Equal(C11CActiveGroup, (await linkForBound37.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        using (var linkForBound12 = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-5204" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, linkForBound12.StatusCode);
            Assert.Equal(C11CActiveGroup, (await linkForBound12.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        // Revoking the legacy binding returns the seeded chat to discovered with the bot still present.
        using (var revoked = await owner.PostAsJsonAsync("/api/binding/revoke", new { chatId = -5202 }))
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var inventoryAfterLegacyRevoke = await C11CInventory(owner);
        var discovered5202 = Assert.Single(inventoryAfterLegacyRevoke.GetProperty("discovered").EnumerateArray(), d => d.GetProperty("chatId").GetString() == "-5202");
        Assert.True(discovered5202.GetProperty("currentlyMember").GetBoolean());
        Assert.Equal("legacy", discovered5202.GetProperty("source").GetString());
        Assert.Single(pilot.Snapshot().ArchivedGroups, a => a.Group.ChatId == -5202 && a.Reason == "revoke");
    }

    // E2E-C11C-6: schema 20 -> 21 upgrade/restart preserves state for JSON and PostgreSQL stores; a
    // pre-21 projection without observedChats loads with an empty list and is re-encoded at schema 21.
    [StageFact]
    public async Task C11C_SchemaUpgrade20To21PreservesStateJsonAndPostgres()
    {
        // JSON store: legacy store.json without observedChats loads with an empty list; new observations persist.
        using (var sandbox = new Sandbox())
        {
            var path = Path.Combine(sandbox.DataPath, "store.json");
            var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            node.Remove("observedChats");
            File.WriteAllText(path, node.ToJsonString(C11CJson));
            var clock = new TestClock { Now = C11CNow };
            var telegram = new FakeTelegram();
            using (var host = sandbox.Host(telegram, new FakeModel(), approve: true, clock: clock))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();
                var loaded = pilot.Snapshot();
                // The pre-21 state loads with no stored observations; startup bootstrap seeds a silent
                // legacy-source observation for each active binding so connected chats stay covered.
                Assert.Equal(new[] { -2101L, -1201L }, loaded.ObservedChats.Select(x => x.ChatId).OrderBy(x => x).ToArray());
                Assert.All(loaded.ObservedChats, x => Assert.Equal("legacy", x.Source));
                Assert.Equal(2, loaded.Groups.Count);
                Assert.Equal(2, loaded.Bindings.Count);
                telegram.Enqueue(C11CMyChatUpdate(1, -5301, "member", "Persisted Group"));
                await WaitForObserved(pilot, x => x.ChatId == -5301, "json observed chat");
            }
            Assert.Contains("\"observedChats\"", File.ReadAllText(path));
            using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
            {
                var restartedState = restarted.Services.GetRequiredService<Pilot>().Snapshot();
                var persisted = Assert.Single(restartedState.ObservedChats, x => x.ChatId == -5301);
                Assert.Equal("Persisted Group", persisted.Title);
                Assert.Equal("my_chat_member", persisted.Source);
                Assert.True(persisted.CurrentlyMember);
                Assert.Equal(2, restartedState.Groups.Count);
                Assert.Equal(2, restartedState.Bindings.Count);
            }
        }

        // PostgreSQL store: schema 21 projection carries observedChats; a schema-20 projection without the
        // field upgrades on startup; startup bootstrap seeds legacy-source observed chats for active bindings and preserves all rows.
        using var pgSandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        pgSandbox.Activate(database.Connection);
        var pgClock = new TestClock { Now = C11CNow };
        using (var host = pgSandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: pgClock, backgroundWorkers: false))
        {
            Assert.Equal(22, RuntimeStore.CurrentSchemaVersion);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(22, db.Checkpoints.Single().SchemaVersion);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"observedChats\"", projection);
            Assert.Contains("\"archivedGroups\"", projection);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(2, db.Customers.Count());
        }
        using (var db = new StoreDb(database.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 20,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'observedChats')::text;
                """);
        using (var serverless = pgSandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: pgClock, backgroundWorkers: false))
        {
            var state = serverless.Services.GetRequiredService<Pilot>().Snapshot();
            Assert.Equal(new[] { -2101L, -1201L }, state.ObservedChats.Select(x => x.ChatId).OrderBy(x => x).ToArray());
            Assert.All(state.ObservedChats, x => Assert.Equal("legacy", x.Source));
            Assert.Equal(2, state.Groups.Count);
            Assert.Equal(2, state.Bindings.Count);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(22, db.Checkpoints.Single().SchemaVersion);
            Assert.Contains("\"observedChats\"", db.Checkpoints.Single().SecurityProjection!);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(2, db.Customers.Count());
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
        }
        var pgWorkerTelegram = new FakeTelegram();
        using (var workerHost = pgSandbox.Host(pgWorkerTelegram, new FakeModel(), approve: true, clock: pgClock))
        {
            var pilot = workerHost.Services.GetRequiredService<Pilot>();
            pgWorkerTelegram.Enqueue(MemberMyChatUpdate(1, -5302, 999, "member"));
            await WaitForObserved(pilot, x => x.ChatId == -5302, "postgres observed chat");
        }
        using (var restarted = pgSandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: pgClock, backgroundWorkers: false))
        {
            var persisted = Assert.Single(restarted.Services.GetRequiredService<Pilot>().Snapshot().ObservedChats, x => x.ChatId == -5302);
            Assert.Equal("my_chat_member", persisted.Source);
            Assert.True(persisted.CurrentlyMember);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(22, db.Checkpoints.Single().SchemaVersion);
            var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, C11CJson)!;
            var row = Assert.Single(projection.ObservedChats!, x => x.ChatId == -5302);
            Assert.Equal("my_chat_member", row.Source);
            Assert.True(row.CurrentlyMember);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(2, db.Customers.Count());
        }
    }
}
