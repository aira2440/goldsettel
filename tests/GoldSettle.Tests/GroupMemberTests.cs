using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// C10A — additive member observation model (schema 15), chat_member/my_chat_member intake,
// sender observation, /member enrollment fallback and legacy bootstrap. Synthetic data only.
public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions MemberJson = new(JsonSerializerDefaults.Web);

    private static object MemberChatUpdate(long update, long chat, long userId, string status, bool isBot = false, bool fromBot = false) =>
        new
        {
            update_id = update,
            chat_member = MemberChatPayload(chat, userId, status, isBot, fromBot)
        };

    private static object MemberMyChatUpdate(long update, long chat, long userId, string status) =>
        new
        {
            update_id = update,
            my_chat_member = MemberChatPayload(chat, userId, status, false, false)
        };

    private static object MemberChatPayload(long chat, long userId, string status, bool isBot, bool fromBot) =>
        new
        {
            chat = new { id = chat, type = "supergroup", title = "Synthetic" },
            from = new { id = fromBot ? 999 : userId, is_bot = fromBot, first_name = "Synthetic", last_name = "Actor", username = "synthetic_actor" },
            date = Sent,
            old_chat_member = new
            {
                user = new { id = userId, is_bot = isBot, first_name = "Synthetic", last_name = "Member", username = "synthetic_member" },
                status = status is "left" or "kicked" ? "member" : "left"
            },
            new_chat_member = new
            {
                user = new { id = userId, is_bot = isBot, first_name = "Synthetic", last_name = "Member", username = "synthetic_member" },
                status
            }
        };

    // C11H (Q-39): Telegram restricted payloads with explicit, omitted or malformed is_member values.
    private static Dictionary<string, object?> MemberRestrictedPayload(long chat, long userId, bool includeIsMember, object? isMember,
        bool isBot = false, bool fromBot = false)
    {
        var member = new Dictionary<string, object?>
        {
            ["user"] = new { id = userId, is_bot = isBot, first_name = "Synthetic", last_name = "Member", username = "synthetic_member" },
            ["status"] = "restricted"
        };
        if (includeIsMember) member["is_member"] = isMember;
        return new Dictionary<string, object?>
        {
            ["chat"] = new { id = chat, type = "supergroup", title = "Synthetic" },
            ["from"] = new { id = fromBot ? 999 : userId, is_bot = fromBot, first_name = "Synthetic", last_name = "Actor", username = "synthetic_actor" },
            ["date"] = Sent,
            ["old_chat_member"] = new
            {
                user = new { id = userId, is_bot = isBot, first_name = "Synthetic", last_name = "Member", username = "synthetic_member" },
                status = "member"
            },
            ["new_chat_member"] = member
        };
    }

    private static object MemberRestrictedChatUpdate(long update, long chat, long userId, bool includeIsMember = true, object? isMember = null) =>
        new Dictionary<string, object?> { ["update_id"] = update, ["chat_member"] = MemberRestrictedPayload(chat, userId, includeIsMember, isMember) };

    private static object MemberRestrictedMyChatUpdate(long update, long chat, long userId, bool includeIsMember = true, object? isMember = null) =>
        new Dictionary<string, object?> { ["update_id"] = update, ["my_chat_member"] = MemberRestrictedPayload(chat, userId, includeIsMember, isMember) };

    private static Dictionary<string, object?> MemberPrivateUpdate(long update, long user, string text,
        bool forwarded = false, bool viaBot = false, bool edited = false)
    {
        var message = new Dictionary<string, object?>
        {
            ["message_id"] = 600 + update,
            ["date"] = Sent,
            ["text"] = text,
            ["from"] = new { id = user, is_bot = false, first_name = "Synthetic", last_name = "Enrol", username = "synthetic_enrol" },
            ["chat"] = new { id = user, type = "private" }
        };
        if (forwarded) message["forward_origin"] = new { type = "user", date = Sent, sender_user = new { id = 500 } };
        if (viaBot) message["via_bot"] = new { id = 999, is_bot = true, first_name = "SyntheticBot" };
        return new Dictionary<string, object?> { ["update_id"] = update, [edited ? "edited_message" : "message"] = message };
    }

    private static async Task WaitForMember(Func<bool> condition, string what)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            Assert.False(deadline.IsCancellationRequested, "Timed out waiting for " + what);
            await Task.Delay(50);
        }
    }

    // E2E-C10A-1: chat_member/my_chat_member join then leave flags without revoking any access.
    [Fact]
    public async Task TMEM_ChatMemberJoinLeaveObservesFlagsWithoutRevokingAccess()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox([op]);
        var telegram = new FakeTelegram();
        using (var host = sandbox.Host(telegram, new FakeModel()))
        using (var client = Client(host))
        {
            var service = host.Services.GetRequiredService<Pilot>();
            service.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            telegram.Enqueue(MemberChatUpdate(1, Group21, 777001, "member"));
            telegram.Enqueue(MemberMyChatUpdate(2, Group21, 777002, "member"));
            await WaitForMember(() => service.TelegramOffset >= 3, "member join updates");
            var joined = service.Snapshot();
            var joinedMember = Assert.Single(joined.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001);
            Assert.Equal("present", joinedMember.Status);
            Assert.Equal("chat_member", joinedMember.Source);
            Assert.NotNull(joinedMember.JoinedAt);
            Assert.Null(joinedMember.LeftAt);
            Assert.Null(joinedMember.FlaggedAt);
            Assert.Equal("Synthetic", joinedMember.FirstName);
            Assert.Equal("Member", joinedMember.LastName);
            Assert.Equal("synthetic_member", joinedMember.Username);
            Assert.Single(joined.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "joined");
            Assert.Contains(joined.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777002 &&
                x.Status == "present" && x.Source == "chat_member");
            Assert.Equal(StaffRole.Operator, Assert.Single(joined.Groups, x => x.ChatId == Group21).Roles![op.TelegramId]);

            telegram.Enqueue(MemberChatUpdate(3, Group21, 777001, "left"));
            telegram.Enqueue(MemberChatUpdate(4, Group21, op.TelegramId, "left"));
            await WaitForMember(() => service.TelegramOffset >= 5, "member leave updates");
            var left = service.Snapshot();
            var leftMember = Assert.Single(left.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001);
            Assert.Equal("left", leftMember.Status);
            Assert.NotNull(leftMember.LeftAt);
            Assert.NotNull(leftMember.FlaggedAt);
            Assert.Single(left.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "left");
            Assert.Contains(left.Activity, x => x.Kind == "group_member" && x.Chat == Group21 && x.Outcome == "user=777001;kind=left");
            var group = Assert.Single(left.Groups, x => x.ChatId == Group21);
            Assert.Equal(StaffRole.Operator, group.Roles![op.TelegramId]);
            Assert.Contains(op.TelegramId, group.Members);
            Assert.Equal("staff", service.SenderDisposition(Group21, op.TelegramId));
            Assert.Equal("left", Assert.Single(left.GroupMembers, x => x.ChatId == Group21 && x.UserId == op.TelegramId).Status);
            Assert.Single(left.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == op.TelegramId && x.Kind == "left");
            Assert.Equal(1, left.Groups.Count(x => x.ChatId == Group21 && x.Members.Contains(op.TelegramId)));
        }

        // Restart must keep the leave flags and must not auto-revoke the staff role.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel()))
        {
            var service = restarted.Services.GetRequiredService<Pilot>();
            var state = service.Snapshot();
            var persisted = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001);
            Assert.Equal("left", persisted.Status);
            Assert.NotNull(persisted.FlaggedAt);
            Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "left");
            Assert.Equal("left", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == op.TelegramId).Status);
            var group = Assert.Single(state.Groups, x => x.ChatId == Group21);
            Assert.Equal(StaffRole.Operator, group.Roles![op.TelegramId]);
            Assert.Contains(op.TelegramId, group.Members);
            Assert.Equal("staff", service.SenderDisposition(Group21, op.TelegramId));
        }
    }

    // E2E-C10A-2: an unauthorized message sender is observed but gains no role or sender access.
    [Fact]
    public async Task TMEM_SenderObservationDoesNotGrantRoleOrSenderAccess()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        var service = host.Services.GetRequiredService<Pilot>();
        telegram.Enqueue(Update(1, Group21, 111, "synthetic unauthorized", sender: 777010));
        telegram.Enqueue(Update(2, Group21, 112, "synthetic authorized first", sender: CustomerSender));
        telegram.Enqueue(Update(3, Group21, 113, "synthetic authorized second", sender: CustomerSender));
        await WaitForMember(() => service.TelegramOffset >= 4, "group messages");
        var state = service.Snapshot();
        var outsider = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777010);
        Assert.Equal("message", outsider.Source);
        Assert.Equal("present", outsider.Status);
        Assert.Equal(1, outsider.MessageCount);
        Assert.Equal("quarantined", service.SenderDisposition(Group21, 777010));
        var group = Assert.Single(state.Groups, x => x.ChatId == Group21);
        Assert.DoesNotContain(777010, group.Members);
        Assert.False(group.Roles?.ContainsKey(777010) ?? false);
        Assert.DoesNotContain(state.Representatives, x => x.TelegramUserId == 777010);
        Assert.DoesNotContain(state.Messages, x => x.Sender == 777010);
        var authorized = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == CustomerSender);
        Assert.Equal("legacy_grant", authorized.Source);
        Assert.Equal("present", authorized.Status);
        Assert.Equal(2, authorized.MessageCount);
        Assert.Contains(state.Messages, x => x.Sender == CustomerSender && x.ChatId == Group21 && x.MessageId == 112);
        Assert.Contains(state.Messages, x => x.Sender == CustomerSender && x.ChatId == Group21 && x.MessageId == 113);
    }

    // E2E-C10A-3: member updates for unconnected chats, bots, bot actors or unknown statuses are ignored.
    [Fact]
    public async Task TMEM_UnconnectedChatAndBotSenderIgnored()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        var service = host.Services.GetRequiredService<Pilot>();
        telegram.Enqueue(MemberChatUpdate(1, -999999, 777020, "member"));
        telegram.Enqueue(MemberChatUpdate(2, Group12, 999, "member", isBot: true));
        telegram.Enqueue(MemberChatUpdate(3, Group12, 777021, "member", fromBot: true));
        telegram.Enqueue(MemberChatUpdate(4, Group12, 777022, "unexpected_status"));
        await WaitForMember(() => service.TelegramOffset >= 5, "ignored member updates");
        var state = service.Snapshot();
        Assert.DoesNotContain(state.GroupMembers, x => x.ChatId == -999999);
        Assert.DoesNotContain(state.GroupMembers, x => x.UserId is 999 or 777021 or 777022);
        Assert.Empty(state.GroupMemberEvents);
        Assert.All(state.TelegramEnvelopes, x => Assert.Equal("member-update", x.Disposition));
    }

    // E2E-C10A-4: /member enrollment is one-use, five-minute, guarded against edits/forwards and grants nothing.
    [Fact]
    public async Task TMEM_EnrollmentChallengeOneUseAndGrantsNothing()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox([op]);
        var clock = new TestClock();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var service = host.Services.GetRequiredService<Pilot>();
        var before = service.Snapshot();
        Assert.Throws<ScopeDenied>(() => service.StartMemberEnrollment(op, Group12));
        Assert.Throws<PilotException>(() => service.StartMemberEnrollment(OwnerAccount, -999999));

        var enrollment = service.StartMemberEnrollment(OwnerAccount, Group12);
        Assert.Equal(32, enrollment.Code.Length);
        Assert.Equal("/member " + enrollment.Code, enrollment.Command);
        Assert.Equal(clock.Now.AddMinutes(5), enrollment.Expires);
        telegram.Enqueue(MemberPrivateUpdate(1, 888001, "/member " + enrollment.Code));
        await WaitForMember(() => service.TelegramOffset >= 2, "first enrollment");
        var enrolled = Assert.Single(service.Snapshot().GroupMembers, x => x.ChatId == Group12 && x.UserId == 888001);
        Assert.Equal("enrollment", enrolled.Source);
        Assert.Equal("present", enrolled.Status);
        Assert.Equal(0, enrolled.MessageCount);
        Assert.Contains(telegram.Sent, x => x.GetProperty("chat_id").GetInt64() == 888001 &&
            x.GetProperty("text").GetString() == "عضویت شما برای بررسی مالک ثبت شد.");
        Assert.Equal("quarantined", service.SenderDisposition(Group12, 888001));
        var afterEnroll = service.Snapshot();
        Assert.Equal(before.Groups.Single(x => x.ChatId == Group12).Members, afterEnroll.Groups.Single(x => x.ChatId == Group12).Members);
        Assert.Equal(before.Groups.Single(x => x.ChatId == Group12).Roles?.Count ?? 0, afterEnroll.Groups.Single(x => x.ChatId == Group12).Roles?.Count ?? 0);
        Assert.Equal(before.Representatives.Count, afterEnroll.Representatives.Count);
        Assert.Equal(before.CustomerProfiles.Count, afterEnroll.CustomerProfiles.Count);

        // Same code is consumed and grants nothing to a second user.
        telegram.Enqueue(MemberPrivateUpdate(2, 888002, "/member " + enrollment.Code));
        await WaitForMember(() => service.TelegramOffset >= 3, "reused enrollment");
        Assert.DoesNotContain(service.Snapshot().GroupMembers, x => x.ChatId == Group12 && x.UserId == 888002);
        Assert.Single(telegram.Sent, x => x.GetProperty("text").GetString() == "عضویت شما برای بررسی مالک ثبت شد.");

        // Expired code is rejected.
        var expired = service.StartMemberEnrollment(OwnerAccount, Group12);
        clock.Now += TimeSpan.FromMinutes(5);
        telegram.Enqueue(MemberPrivateUpdate(3, 888003, "/member " + expired.Code));
        await WaitForMember(() => service.TelegramOffset >= 4, "expired enrollment");
        Assert.DoesNotContain(service.Snapshot().GroupMembers, x => x.ChatId == Group12 && x.UserId == 888003);

        // Forwarded, edited and via-bot attempts are ignored and do not consume the code.
        var guarded = service.StartMemberEnrollment(OwnerAccount, Group12);
        telegram.Enqueue(MemberPrivateUpdate(4, 888004, "/member " + guarded.Code, forwarded: true));
        telegram.Enqueue(MemberPrivateUpdate(5, 888005, "/member " + guarded.Code, edited: true));
        telegram.Enqueue(MemberPrivateUpdate(6, 888006, "/member " + guarded.Code, viaBot: true));
        await WaitForMember(() => service.TelegramOffset >= 7, "guarded enrollment attempts");
        var guardedState = service.Snapshot();
        Assert.DoesNotContain(guardedState.GroupMembers, x => x.ChatId == Group12 && x.UserId is 888004 or 888005 or 888006);
        Assert.Equal(1, telegram.Sent.Count(x => x.GetProperty("text").GetString() == "عضویت شما برای بررسی مالک ثبت شد."));

        telegram.Enqueue(MemberPrivateUpdate(7, 888004, "/member " + guarded.Code));
        await WaitForMember(() => service.TelegramOffset >= 8, "guarded enrollment success");
        Assert.Contains(service.Snapshot().GroupMembers, x => x.ChatId == Group12 && x.UserId == 888004 && x.Source == "enrollment");
        Assert.Equal(2, telegram.Sent.Count(x => x.GetProperty("text").GetString() == "عضویت شما برای بررسی مالک ثبت شد."));
        var final = service.Snapshot();
        Assert.Equal(before.Groups.Single(x => x.ChatId == Group12).Members, final.Groups.Single(x => x.ChatId == Group12).Members);
        Assert.Equal(before.Groups.Single(x => x.ChatId == Group12).Roles?.Count ?? 0, final.Groups.Single(x => x.ChatId == Group12).Roles?.Count ?? 0);
        Assert.Equal(before.Representatives.Count, final.Representatives.Count);
        Assert.Equal(before.CustomerProfiles.Count, final.CustomerProfiles.Count);
    }

    // Capture-boundary contract: observation + envelope commit once; a failed save rolls back state and keeps codes usable.
    [Fact]
    public void TMEM_CaptureBoundaryCommitsObservationWithEnvelopeAndRollsBack()
    {
        using var sandbox = new Sandbox();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] };
        using var pilot = new Pilot(settings);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(MemberChatUpdate(10, Group12, 777030, "member")));
        var chatMember = document.RootElement.GetProperty("chat_member").Clone();
        var temp = Path.Combine(sandbox.DataPath, "store.json.tmp");
        Directory.CreateDirectory(temp);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => pilot.CaptureTelegram(10, "synthetic member update", () =>
        {
            pilot.RecordChatMember(chatMember);
            return ("member-update", null);
        }));
        Assert.DoesNotContain(pilot.Snapshot().GroupMembers, x => x.UserId == 777030);
        Assert.Empty(pilot.Snapshot().GroupMemberEvents);
        Assert.Empty(pilot.Snapshot().TelegramEnvelopes);
        Assert.Equal(0, pilot.TelegramOffset);
        Directory.Delete(temp);

        Assert.Null(pilot.CaptureTelegram(10, "synthetic member update", () =>
        {
            pilot.RecordChatMember(chatMember);
            return ("member-update", null);
        }));
        var saved = pilot.Snapshot();
        Assert.Single(saved.GroupMembers, x => x.ChatId == Group12 && x.UserId == 777030 && x.Source == "chat_member");
        Assert.Single(saved.GroupMemberEvents, x => x.ChatId == Group12 && x.UserId == 777030 && x.Kind == "joined");
        Assert.Single(saved.TelegramEnvelopes);

        var enrollment = pilot.StartMemberEnrollment(OwnerAccount, Group12);
        Directory.CreateDirectory(temp);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => pilot.CaptureTelegram(11, "synthetic enrollment", () =>
        {
            Assert.True(pilot.EnrollMember(888030, enrollment.Code, "Synthetic", "Enrol", "synthetic_enrol"));
            return ("command", "ok");
        }));
        Assert.DoesNotContain(pilot.Snapshot().GroupMembers, x => x.UserId == 888030);
        Assert.Equal(11, pilot.TelegramOffset);
        Directory.Delete(temp);
        Assert.Equal("ok", pilot.CaptureTelegram(11, "synthetic enrollment", () =>
        {
            Assert.True(pilot.EnrollMember(888030, enrollment.Code, "Synthetic", "Enrol", "synthetic_enrol"));
            return ("command", "ok");
        }));
        Assert.Contains(pilot.Snapshot().GroupMembers, x => x.ChatId == Group12 && x.UserId == 888030 && x.Source == "enrollment");
        Assert.Equal(2, pilot.Snapshot().TelegramEnvelopes.Count);
    }

    // E2E-C10A-5 (JSON): a v14 state without the new projection properties upgrades, keeps rows and bootstraps idempotently.
    [Fact]
    public void TMEM_V14UpgradeAddsObservationsAndKeepsData()
    {
        var root = Path.Combine(Path.GetTempPath(), "goldsettle-c10a-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "store");
        Directory.CreateDirectory(data);
        try
        {
            var now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");
            var clock = new TestClock { Now = now };
            var profile = new CustomerProfile(Guid.NewGuid(), "12", "Individual", "Synthetic", "Customer", null, "Synthetic Customer",
                null, 555, "synthetic_customer", "ACTIVE", "unavailable", false, now, 101, now, 101, 3);
            var representative = new CustomerRepresentative(Guid.NewGuid(), profile.Id, "Synthetic Rep", null, 556,
                [new RepresentativeMembership(-1201, 1)], "GRANTED", now, 101, now, 101, null, null, 1);
            var state = new PilotState { Owner = 101, Bot = 700, Offset = 5 };
            state.Bindings.Add(new(-1201, "12", 1, 101, now));
            state.Groups.Add(new("12", -1201, "Synthetic", [101, 201, 556], new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
            state.CustomerProfiles.Add(profile);
            state.Representatives.Add(representative);
            state.Messages.Add(new(1, -1201, 41, 201, "12", "text", "synthetic", now, "live", "received"));
            state.Activity.Add(new(now, "receive", -1201, 41, "synthetic"));
            var node = JsonNode.Parse(JsonSerializer.Serialize(state, MemberJson))!.AsObject();
            node.Remove("groupMembers");
            node.Remove("groupMemberEvents");
            File.WriteAllText(Path.Combine(data, "store.json"), node.ToJsonString());
            var settings = new PilotSettings { DataPath = data, Staff = [OwnerAccount, Account(102, StaffRole.Operator, new string('b', 64))] };
            using (var pilot = new Pilot(settings, clock))
            {
                var snapshot = pilot.Snapshot();
                Assert.Single(snapshot.Messages);
                Assert.Single(snapshot.Activity);
                var observations = snapshot.GroupMembers.Where(x => x.ChatId == -1201).ToArray();
                Assert.Equal(new long[] { 101, 102, 201, 555, 556 }, observations.Select(x => x.UserId).OrderBy(x => x).ToArray());
                Assert.All(observations, x =>
                {
                    Assert.Equal("legacy_grant", x.Source);
                    Assert.Equal("present", x.Status);
                    Assert.Equal(now, x.FirstSeen);
                    Assert.Equal(now, x.LastSeen);
                    Assert.Equal(0, x.MessageCount);
                    Assert.False(x.IsBot);
                });
                Assert.Empty(snapshot.GroupMemberEvents);
                var customerObservation = observations.Single(x => x.UserId == 555);
                Assert.Equal("Synthetic", customerObservation.FirstName);
                Assert.Equal("Customer", customerObservation.LastName);
                Assert.Equal("synthetic_customer", customerObservation.Username);
                Assert.Equal(555, snapshot.CustomerProfiles.Single(x => x.KimiaCode == "12").TelegramUserId);
                Assert.Contains(snapshot.Representatives, x => x.Id == representative.Id && x.Status == "GRANTED");
                Assert.Equal(StaffRole.Operator, snapshot.Groups.Single().Roles![102]);
                Assert.Equal(new long[] { 101, 201, 556 }, snapshot.Groups.Single().Members.ToArray());
            }
            clock.Now = now.AddHours(1);
            using (var restarted = new Pilot(settings, clock))
            {
                var snapshot = restarted.Snapshot();
                Assert.Equal(5, snapshot.GroupMembers.Count);
                Assert.All(snapshot.GroupMembers, x => Assert.Equal(now, x.FirstSeen));
                Assert.Empty(snapshot.GroupMemberEvents);
                Assert.Single(snapshot.Messages);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // E2E-C10B-1: member role assignment requires the real independent Telegram approval,
    // accepts only Operator/Accountant/null and rejects Manager/Support/Owner and non-owners.
    [StageFact]
    public async Task TMEM_RoleAssignmentRequiresRealApprovalAndAllowsOnlyOperatorOrAccountant()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var client = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;
        const long member = 777001;
        var route = $"/api/groups/{Group21}/members/{member}/role";
        const string operatorBody = """{"role":1}""";

        // Only the owner may use this route.
        using (var forbidden = await operatorClient.PostAsync(route,
            new System.Net.Http.StringContent(operatorBody, System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Real independent Telegram approval: 403 challenge -> private /approve -> exact body succeeds once.
        var prompt = await CMApprovalStart(client, route, operatorBody);
        using (var pending = await CMApprovalRequest(client, route, operatorBody, prompt.Id))
        {
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, pending.StatusCode);
            Assert.Contains("approvalPending", await pending.Content.ReadAsStringAsync());
        }
        await CMApprovalConfirm(client, telegram, prompt, ++update);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await CMApprovalRequest(client, route, """{"role":2}""", prompt.Id)).StatusCode);
        using (var ok = await CMApprovalRequest(client, route, operatorBody, prompt.Id))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, ok.StatusCode);
        }
        // Replay of the consumed approval is rejected.
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await CMApprovalRequest(client, route, operatorBody, prompt.Id)).StatusCode);
        Assert.Equal(StaffRole.Operator, pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Roles![member]);

        // Manager / Support / Owner and unknown values are rejected with 400 after approval.
        foreach (var bad in new[] { """{"role":3}""", """{"role":4}""", """{"role":0}""", """{"role":9}""" })
        {
            var challenge = await CMApprovalStart(client, route, bad);
            await CMApprovalConfirm(client, telegram, challenge, ++update);
            using var response = await CMApprovalRequest(client, route, bad, challenge.Id);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("فقط نقش اپراتور یا حسابدار", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(StaffRole.Operator, pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Roles![member]);

        // null removes the role through the same approval.
        const string removeBody = """{"role":null}""";
        var removeChallenge = await CMApprovalStart(client, route, removeBody);
        await CMApprovalConfirm(client, telegram, removeChallenge, ++update);
        using (var removed = await CMApprovalRequest(client, route, removeBody, removeChallenge.Id))
            Assert.Equal(System.Net.HttpStatusCode.OK, removed.StatusCode);
        Assert.False(pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Roles?.ContainsKey(member) ?? false);
        Assert.DoesNotContain(member, pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Members);

        // The shared Allow guard fails closed for Manager/Support/Owner as well.
        Assert.Throws<PilotException>(() => pilot.Allow(OwnerAccount, Group21, 777009, StaffRole.Manager));
        Assert.Throws<PilotException>(() => pilot.Allow(OwnerAccount, Group21, 777009, StaffRole.Support));
        Assert.Throws<PilotException>(() => pilot.Allow(OwnerAccount, Group21, 777009, StaffRole.Owner));
        Assert.Throws<PilotException>(() => pilot.AssignMemberRole(OwnerAccount, Group21, 777009, StaffRole.Manager));
        Assert.False(pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Roles?.ContainsKey(777009) ?? false);
    }

    // E2E-C10B-2: member sender access uses the same real independent approval and existing sender rules.
    [StageFact]
    public async Task TMEM_SenderAccessUsesRealApprovalAndExistingSenderRules()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var client = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 100;
        const long member = 777201;
        telegram.Enqueue(MemberChatUpdate(1, Group21, member, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 2, "sender-access member observation");
        var route = $"/api/groups/{Group21}/members/{member}/sender-access";
        const string enableBody = """{"enabled":true}""";
        using (var forbidden = await operatorClient.PostAsync(route,
            new System.Net.Http.StringContent(enableBody, System.Text.Encoding.UTF8, "application/json")))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);

        var prompt = await CMApprovalStart(client, route, enableBody);
        await CMApprovalConfirm(client, telegram, prompt, ++update);
        using (var ok = await CMApprovalRequest(client, route, enableBody, prompt.Id))
            Assert.Equal(System.Net.HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("received", pilot.SenderDisposition(Group21, member));
        Assert.Contains(member, pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Members);
        Assert.Contains(pilot.Snapshot().Representatives, x => x.TelegramUserId == member && x.Status == "GRANTED");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,
            (await CMApprovalRequest(client, route, enableBody, prompt.Id)).StatusCode);
        var granted = await client.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?search={member}");
        var grantedItem = granted.GetProperty("items")[0];
        Assert.True(grantedItem.GetProperty("senderAccess").GetBoolean());
        Assert.Equal("GRANTED", grantedItem.GetProperty("representativeStatus").GetString());

        const string disableBody = """{"enabled":false}""";
        var disable = await CMApprovalStart(client, route, disableBody);
        await CMApprovalConfirm(client, telegram, disable, ++update);
        using (var revoked = await CMApprovalRequest(client, route, disableBody, disable.Id))
            Assert.Equal(System.Net.HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal("quarantined", pilot.SenderDisposition(Group21, member));
        Assert.DoesNotContain(member, pilot.Snapshot().Groups.Single(x => x.ChatId == Group21).Members);
        var revokedList = await client.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?search={member}");
        Assert.False(revokedList.GetProperty("items")[0].GetProperty("senderAccess").GetBoolean());
    }

    // E2E-C10B-3: member list scope (owner any connected group; operator only with group role;
    // accountant 403), response contract, filters, paging and observation-only note.
    [StageFact]
    public async Task TMEM_MemberEndpointsScopeOwnerAndGroupOperatorOnly()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, accountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        using var accountantClient = MemberClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        telegram.Enqueue(MemberChatUpdate(1, Group21, 777300, "member"));
        telegram.Enqueue(MemberChatUpdate(2, Group21, 777301, "left"));
        await WaitForMember(() => pilot.TelegramOffset >= 3, "member list observations");

        // Operator without a group role, accountant and foreign group are forbidden.
        using (var foreign = await operatorClient.GetAsync($"/api/groups/{Group12}/members"))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, foreign.StatusCode);
        using (var accountancy = await accountantClient.GetAsync($"/api/groups/{Group21}/members"))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, accountancy.StatusCode);
        using (var anonymous = await host.CreateClient().GetAsync($"/api/groups/{Group21}/members"))
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using (var response = await operatorClient.GetAsync($"/api/groups/{Group21}/members"))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(Group21, page.GetProperty("chatId").GetInt64());
            Assert.Equal(6, page.GetProperty("total").GetInt32()); // owner + op + accountant + customer sender + 777300 + 777301
            Assert.Contains("ثبت‌نام می‌کنند", page.GetProperty("note").GetString());
            Assert.Equal(JsonValueKind.Null, page.GetProperty("refreshedAt").ValueKind);
            var items = page.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal("present", items[0].GetProperty("status").GetString());
            Assert.Equal(777301, items[^1].GetProperty("userId").GetInt64());
            Assert.All(items[..^1], x => Assert.Equal("present", x.GetProperty("status").GetString()));
            var observed = items.Single(x => x.GetProperty("userId").GetInt64() == 777300);
            Assert.Equal("present", observed.GetProperty("status").GetString());
            Assert.Equal("chat_member", observed.GetProperty("source").GetString());
            Assert.Equal("Synthetic", observed.GetProperty("firstName").GetString());
            Assert.Equal("Member", observed.GetProperty("lastName").GetString());
            Assert.Equal("synthetic_member", observed.GetProperty("username").GetString());
            Assert.False(observed.GetProperty("isBot").GetBoolean());
            Assert.False(observed.GetProperty("senderAccess").GetBoolean());
            Assert.Equal(0, observed.GetProperty("messageCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, observed.GetProperty("role").ValueKind);
            Assert.Equal(JsonValueKind.Null, observed.GetProperty("staffRole").ValueKind);
            var opItem = items.Single(x => x.GetProperty("userId").GetInt64() == op.TelegramId);
            Assert.Equal(1, opItem.GetProperty("role").GetInt32());
            Assert.Equal(1, opItem.GetProperty("staffRole").GetInt32());
            Assert.Equal("legacy_grant", opItem.GetProperty("source").GetString());
            var left = items.Single(x => x.GetProperty("userId").GetInt64() == 777301);
            Assert.Equal("left", left.GetProperty("status").GetString());
            Assert.NotEqual(JsonValueKind.Null, left.GetProperty("flaggedAt").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, left.GetProperty("leftAt").ValueKind);
        }
        using (var search = await owner.GetAsync($"/api/groups/{Group21}/members?search=777300"))
        {
            var page = await search.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, page.GetProperty("total").GetInt32());
            Assert.Equal(777300, page.GetProperty("items")[0].GetProperty("userId").GetInt64());
        }
        using (var byHandle = await owner.GetAsync($"/api/groups/{Group21}/members?search=%40synthetic_member"))
        {
            var page = await byHandle.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, page.GetProperty("total").GetInt32());
        }
        using (var leftOnly = await owner.GetAsync($"/api/groups/{Group21}/members?status=left"))
        {
            var page = await leftOnly.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, page.GetProperty("total").GetInt32());
            Assert.Equal(777301, page.GetProperty("items")[0].GetProperty("userId").GetInt64());
        }
        using (var flaggedOnly = await owner.GetAsync($"/api/groups/{Group21}/members?status=flagged"))
        {
            var page = await flaggedOnly.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, page.GetProperty("total").GetInt32());
            Assert.Equal(777301, page.GetProperty("items")[0].GetProperty("userId").GetInt64());
        }
        using (var paged = await owner.GetAsync($"/api/groups/{Group21}/members?page=2&pageSize=2"))
        {
            var page = await paged.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(6, page.GetProperty("total").GetInt32());
            Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        }
        using (var ownerScope = await owner.GetAsync($"/api/groups/{Group12}/members"))
            Assert.Equal(System.Net.HttpStatusCode.OK, ownerScope.StatusCode);
        using (var emptyQuery = await owner.GetAsync($"/api/groups/{Group21}/members?search=&status=&page=&pageSize="))
            Assert.Equal(System.Net.HttpStatusCode.OK, emptyQuery.StatusCode);
    }

    // E2E-C10B-4: a leave flags the member and notifies the operator (no auto-revoke);
    // memberAlerts is a count only and acknowledgement clears it idempotently.
    [StageFact]
    public async Task TMEM_MemberLeaveCreatesOperatorNotificationAndAckClearsIt()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        var otherOp = Account(104, StaffRole.Operator, new string('d', 64));
        var accountant = Account(103, StaffRole.Accountant, new string('c', 64));
        using var sandbox = new Sandbox(additionalStaff: [op, otherOp, accountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        using var otherOperator = MemberClient(host, new string('d', 64));
        using var accountantClient = MemberClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);

        // The bootstrapped operator was observed present; leaving flags the member with one left event.
        telegram.Enqueue(MemberChatUpdate(1, Group21, op.TelegramId, "left"));
        await WaitForMember(() => pilot.Snapshot().GroupMemberEvents.Any(x => x.ChatId == Group21 && x.UserId == op.TelegramId && x.Kind == "left"),
            "operator leave event");
        var left = pilot.Snapshot();
        var flagged = left.GroupMembers.Single(x => x.ChatId == Group21 && x.UserId == op.TelegramId);
        Assert.Equal("left", flagged.Status);
        Assert.NotNull(flagged.FlaggedAt);
        Assert.Null(flagged.AcknowledgedAt);
        Assert.Equal(StaffRole.Operator, left.Groups.Single(x => x.ChatId == Group21).Roles![op.TelegramId]);
        Assert.Contains(op.TelegramId, left.Groups.Single(x => x.ChatId == Group21).Members);

        // Operator sees a count only in /api/state (no names).
        using (var stateResponse = await operatorClient.GetAsync("/api/state"))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, stateResponse.StatusCode);
            var raw = await stateResponse.Content.ReadAsStringAsync();
            var stateDocument = JsonDocument.Parse(raw).RootElement;
            Assert.Equal(1, stateDocument.GetProperty("memberAlerts").GetInt32());
            Assert.Equal("operator", stateDocument.GetProperty("role").GetString());
            Assert.DoesNotContain("Synthetic", raw);
            Assert.DoesNotContain(op.TelegramId.ToString(), raw);
        }
        Assert.Equal(1, pilot.UnacknowledgedMemberAlertCount(op));
        Assert.Equal(1, pilot.UnacknowledgedMemberAlertCount(OwnerAccount));
        var ownerState = await owner.GetFromJsonAsync<JsonElement>("/api/state");
        Assert.Equal(1, ownerState.GetProperty("memberAlerts").GetInt32());
        using (var accountantState = await accountantClient.GetAsync("/api/state"))
        {
            var accountantPayload = await accountantState.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(JsonValueKind.Null, accountantPayload.GetProperty("memberAlerts").ValueKind);
        }

        // Owner/operator event list; other staff roles are forbidden.
        using (var forbiddenEvents = await accountantClient.GetAsync("/api/member-events?unacknowledged=true"))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbiddenEvents.StatusCode);
        Guid eventId;
        using (var events = await operatorClient.GetAsync("/api/member-events?unacknowledged=true"))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, events.StatusCode);
            var payload = await events.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, payload.GetProperty("total").GetInt32());
            var item = payload.GetProperty("items")[0];
            eventId = item.GetProperty("id").GetGuid();
            Assert.Equal(Group21, item.GetProperty("chatId").GetInt64());
            Assert.Equal(op.TelegramId, item.GetProperty("userId").GetInt64());
            Assert.Equal("Synthetic Member", item.GetProperty("displayName").GetString());
            Assert.Equal("left", item.GetProperty("kind").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("acknowledgedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("acknowledgedBy").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, item.GetProperty("at").ValueKind);
            Assert.True(item.TryGetProperty("chatTitle", out _));
        }
        var flaggedPage = await operatorClient.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?status=flagged");
        Assert.Equal(1, flaggedPage.GetProperty("total").GetInt32());
        Assert.Equal(op.TelegramId, flaggedPage.GetProperty("items")[0].GetProperty("userId").GetInt64());

        // Another operator without a group role cannot acknowledge it.
        using (var outOfScope = await otherOperator.PostAsync($"/api/member-events/{eventId}/ack", null))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, outOfScope.StatusCode);

        DateTimeOffset ackedAt;
        using (var ack = await operatorClient.PostAsync($"/api/member-events/{eventId}/ack", null))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, ack.StatusCode);
            var item = await ack.Content.ReadFromJsonAsync<JsonElement>();
            ackedAt = item.GetProperty("acknowledgedAt").GetDateTimeOffset();
            Assert.Equal(op.TelegramId, item.GetProperty("acknowledgedBy").GetInt64());
        }
        // Idempotent repeat keeps the original acknowledgement.
        using (var again = await operatorClient.PostAsync($"/api/member-events/{eventId}/ack", null))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, again.StatusCode);
            var item = await again.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(ackedAt, item.GetProperty("acknowledgedAt").GetDateTimeOffset());
            Assert.Equal(op.TelegramId, item.GetProperty("acknowledgedBy").GetInt64());
        }
        var empty = await operatorClient.GetFromJsonAsync<JsonElement>("/api/member-events?unacknowledged=true");
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        var all = await operatorClient.GetFromJsonAsync<JsonElement>("/api/member-events");
        Assert.Equal(1, all.GetProperty("total").GetInt32());
        var afterState = await operatorClient.GetFromJsonAsync<JsonElement>("/api/state");
        Assert.Equal(0, afterState.GetProperty("memberAlerts").GetInt32());
        var afterAck = pilot.Snapshot();
        Assert.NotNull(afterAck.GroupMembers.Single(x => x.ChatId == Group21 && x.UserId == op.TelegramId).AcknowledgedAt);
        Assert.Equal(StaffRole.Operator, afterAck.Groups.Single(x => x.ChatId == Group21).Roles![op.TelegramId]);
        var flaggedEmpty = await operatorClient.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?status=flagged");
        Assert.Equal(0, flaggedEmpty.GetProperty("total").GetInt32());
        Assert.Equal(0, pilot.UnacknowledgedMemberAlertCount(op));
    }

    // E2E-C10B-5: customer link bumps the customer version through existing edit rules;
    // representative registration creates PENDING only and grants nothing.
    [StageFact]
    public async Task TMEM_CustomerLinkAndRepresentativeRegistrationUseExistingProfiles()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        const long member = 777500;
        const long representativeMember = 777501;

        var created = await CMRead(await owner.PostAsJsonAsync("/api/customers",
            new CustomerDraft("0012", "Individual", "نام آزمایشی", "نمونه", null, null, "۰۹۱۲۳۴۵۶۷۸۹", null, null, Key: Guid.NewGuid())));
        var customerId = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("telegramUserId").ValueKind);
        var profileCount = pilot.Snapshot().CustomerProfiles.Count;

        telegram.Enqueue(MemberChatUpdate(1, Group12, member, "member"));
        telegram.Enqueue(MemberChatUpdate(2, Group12, representativeMember, "member"));
        await WaitForMember(() => pilot.TelegramOffset >= 3, "customer-link member observations");

        var route = $"/api/groups/{Group12}/members/{member}/customer-link";
        using (var forbidden = await operatorClient.PostAsJsonAsync(route, new { customerId, expectedVersion = 1 }))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var stale = await owner.PostAsJsonAsync(route, new { customerId, expectedVersion = 1L }))
            Assert.Equal(System.Net.HttpStatusCode.OK, stale.StatusCode);
        using (var again = await owner.PostAsJsonAsync(route, new { customerId, expectedVersion = 1L }))
            Assert.Equal(System.Net.HttpStatusCode.Conflict, again.StatusCode);
        using (var missingVersion = await owner.PostAsJsonAsync(route, new { customerId }))
            Assert.Equal(System.Net.HttpStatusCode.Conflict, missingVersion.StatusCode);
        var connected = await owner.GetFromJsonAsync<JsonElement>($"/api/customers/{customerId}");
        {
            Assert.Equal(2, connected.GetProperty("version").GetInt64());
            Assert.Equal(member.ToString(), connected.GetProperty("telegramUserId").GetString());
            Assert.Equal("نام آزمایشی", connected.GetProperty("firstName").GetString());
            Assert.Equal("نمونه", connected.GetProperty("lastName").GetString());
            Assert.Equal("+989123456789", connected.GetProperty("mobile").GetString());
            Assert.Equal(JsonValueKind.Null, connected.GetProperty("telegramUsername").ValueKind);
        }
        Assert.Equal(profileCount, pilot.Snapshot().CustomerProfiles.Count);

        // C11I/Q-38: the customer-linked member cannot also become a representative — the proposed
        // final identity state (customer profile + representative) is a new prohibited conflict and
        // is rejected fail-closed with the existing conflict message; nothing is created.
        using (var conflictRep = await owner.PostAsJsonAsync($"/api/groups/{Group12}/members/{member}/representative",
            new { fullName = "Synthetic Rep", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = member.ToString() }))
        {
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, conflictRep.StatusCode);
            Assert.Equal("تعارض هویت؛ ابتدا یکی از هویت‌ها را رفع کنید.",
                (await conflictRep.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        Assert.DoesNotContain(pilot.Snapshot().Representatives, x => x.TelegramUserId == member);
        var customerListed = await owner.GetFromJsonAsync<JsonElement>($"/api/groups/{Group12}/members?search={member}");
        var customerItem = customerListed.GetProperty("items")[0];
        Assert.Equal(customerId, customerItem.GetProperty("customerId").GetGuid());
        Assert.Equal("0012", customerItem.GetProperty("customerCode").GetString());
        Assert.Equal("customer", customerItem.GetProperty("memberType").GetString());
        Assert.False(customerItem.GetProperty("conflict").GetBoolean());
        Assert.Equal(JsonValueKind.Null, customerItem.GetProperty("representativeStatus").ValueKind);

        // Representative registration (distinct synthetic member) still creates PENDING only and grants nothing.
        var repRoute = $"/api/groups/{Group12}/members/{representativeMember}/representative";
        using (var repForbidden = await operatorClient.PostAsJsonAsync(repRoute,
            new { fullName = "Synthetic Rep", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = representativeMember.ToString() }))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, repForbidden.StatusCode);
        using (var repResponse = await owner.PostAsJsonAsync(repRoute,
            new { fullName = "Synthetic Rep", mobile = "۰۹۱۲۳۴۵۶۷۸۹", telegramUserId = representativeMember.ToString() }))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, repResponse.StatusCode);
            var rep = await repResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PENDING", rep.GetProperty("status").GetString());
            Assert.Equal(representativeMember.ToString(), rep.GetProperty("telegramUserId").GetString());
            Assert.Equal("Synthetic Rep", rep.GetProperty("fullName").GetString());
            Assert.Equal(new[] { "-1201" }, rep.GetProperty("groups").EnumerateArray().Select(x => x.GetString()!).ToArray());
            Assert.Equal(1, rep.GetProperty("memberships")[0].GetProperty("bindingVersion").GetInt32());
            Assert.Equal(1, rep.GetProperty("version").GetInt64());
            var repId = rep.GetProperty("id").GetGuid();
            var boundProfileId = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12").Id;
            Assert.Equal(boundProfileId, rep.GetProperty("customerId").GetGuid());
            var listed = await owner.GetFromJsonAsync<JsonElement>($"/api/groups/{Group12}/members?search={representativeMember}");
            var listedItem = listed.GetProperty("items")[0];
            Assert.Equal("representative", listedItem.GetProperty("memberType").GetString());
            Assert.Equal(JsonValueKind.Null, listedItem.GetProperty("customerId").ValueKind);
            Assert.Equal("PENDING", listedItem.GetProperty("representativeStatus").GetString());
            Assert.False(listedItem.GetProperty("senderAccess").GetBoolean());
            var snapshot = pilot.Snapshot();
            Assert.Contains(snapshot.Representatives, x => x.Id == repId && x.Status == "PENDING");
            Assert.DoesNotContain(snapshot.Representatives, x => x.TelegramUserId == representativeMember && x.Status == "GRANTED");
            Assert.Equal("quarantined", pilot.SenderDisposition(Group12, representativeMember));
            Assert.DoesNotContain(representativeMember, snapshot.Groups.Single(x => x.ChatId == Group12).Members);
            // Grant still requires the existing independent approval and changes nothing without it.
            using var grant = await owner.PostAsJsonAsync($"/api/customers/{boundProfileId}/representatives/{repId}/grant",
                new { expectedVersion = 1 });
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, grant.StatusCode);
            Assert.Contains("approvalRequired", await grant.Content.ReadAsStringAsync());
            Assert.Contains(pilot.Snapshot().Representatives, x => x.Id == repId && x.Status == "PENDING");
        }
        // Enrollment fallback starts an owner-only one-use code; it grants nothing.
        using (var enrollment = await owner.PostAsync($"/api/groups/{Group12}/member-enrollment", null))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, enrollment.StatusCode);
            var prompt = await enrollment.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(32, prompt.GetProperty("code").GetString()!.Length);
            Assert.Equal("/member " + prompt.GetProperty("code").GetString(), prompt.GetProperty("command").GetString());
            Assert.True(prompt.GetProperty("expires").GetDateTimeOffset() > clock.Now);
        }
        using (var enrollmentForbidden = await operatorClient.PostAsync($"/api/groups/{Group12}/member-enrollment", null))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, enrollmentForbidden.StatusCode);
    }

    // E2E-C10B-6: refresh merges synthetic Telegram admins as observations and
    // Telegram failure returns a safe 400 (never 500).
    [StageFact]
    public async Task TMEM_RefreshMergesAdminsFromFakeTelegramAndTelegramFailureIsSafe()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram
        {
            Admins =
            [
                new
                {
                    user = new { id = 777600, is_bot = false, first_name = "Synthetic", last_name = "Admin", username = "synthetic_admin" },
                    status = "administrator"
                },
                new
                {
                    user = new { id = 999, is_bot = true, first_name = "SyntheticBot" },
                    status = "administrator"
                }
            ]
        };
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var operatorClient = MemberClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        using (var forbidden = await operatorClient.PostAsync($"/api/groups/{Group12}/members/refresh", null))
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var response = await owner.PostAsync($"/api/groups/{Group12}/members/refresh", null))
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(Group12, page.GetProperty("chatId").GetInt64());
            Assert.NotEqual(JsonValueKind.Null, page.GetProperty("refreshedAt").ValueKind);
            var admin = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("userId").GetInt64() == 777600);
            Assert.Equal("admin", admin.GetProperty("source").GetString());
            Assert.Equal("present", admin.GetProperty("status").GetString());
            Assert.Equal("Synthetic", admin.GetProperty("firstName").GetString());
            Assert.Equal("Admin", admin.GetProperty("lastName").GetString());
            Assert.Equal("synthetic_admin", admin.GetProperty("username").GetString());
            Assert.Equal(JsonValueKind.Null, admin.GetProperty("role").ValueKind);
            Assert.Equal(JsonValueKind.Null, admin.GetProperty("staffRole").ValueKind);
        }
        var request = Assert.Single(telegram.AdminRequests);
        Assert.Equal(Group12, request.GetProperty("chat_id").GetInt64());
        var snapshot = pilot.Snapshot();
        var observation = Assert.Single(snapshot.GroupMembers, x => x.ChatId == Group12 && x.UserId == 777600);
        Assert.Equal("admin", observation.Source);
        Assert.Equal("present", observation.Status);
        Assert.DoesNotContain(snapshot.GroupMembers, x => x.ChatId == Group12 && x.UserId == 999 && x.IsBot);
        Assert.Equal(clock.Now, observation.LastSeen);

        // Telegram failure is a safe 400 with no state change.
        telegram.AdminFailure = true;
        var before = snapshot.GroupMembers.Count;
        using (var failed = await owner.PostAsync($"/api/groups/{Group12}/members/refresh", null))
        {
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, failed.StatusCode);
            Assert.Contains("تلگرام", await failed.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, pilot.Snapshot().GroupMembers.Count);
    }

    // Refresh also re-scans sealed envelopes captured before the observation model and adds
    // only missing message senders without touching existing observations.
    [Fact]
    public async Task TMEM_RefreshRescansStoredEnvelopesForMissingSenders()
    {
        using var sandbox = new Sandbox();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), options)!;
        const long legacySender = 777610;
        var raw = JsonSerializer.Serialize(new
        {
            update_id = 50,
            message = new
            {
                message_id = 900,
                date = Sent,
                text = "synthetic legacy sender",
                from = new { id = legacySender, is_bot = false, first_name = "Synthetic", last_name = "Legacy", username = "synthetic_legacy" },
                chat = new { id = Group12, type = "supergroup", title = "Synthetic" }
            }
        });
        var sealedEnvelope = new Originals(sandbox.DataPath).Seal(System.Text.Encoding.UTF8.GetBytes(raw));
        state.TelegramEnvelopes.Add(new TelegramEnvelope(StoreUnits.Id(50), DateTimeOffset.FromUnixTimeSeconds(Sent),
            Convert.ToBase64String(sealedEnvelope), "received"));
        File.WriteAllText(path, JsonSerializer.Serialize(state, options));

        var telegram = new FakeTelegram { StopPolling = true };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false,
            clock: new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) });
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        Assert.DoesNotContain(pilot.Snapshot().GroupMembers, x => x.UserId == legacySender);

        using var response = await owner.PostAsync($"/api/groups/{Group12}/members/refresh", null);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("userId").GetInt64() == legacySender);
        Assert.Equal("message", item.GetProperty("source").GetString());
        Assert.Equal("present", item.GetProperty("status").GetString());
        Assert.Equal(1, item.GetProperty("messageCount").GetInt32());
        Assert.Equal("Synthetic", item.GetProperty("firstName").GetString());
        Assert.Equal("Legacy", item.GetProperty("lastName").GetString());
        Assert.DoesNotContain(pilot.Snapshot().GroupMemberEvents, x => x.UserId == legacySender);
    }

    // E2E-C10A-5 (PostgreSQL): schema 14 → current (16; D01A bumped 15 → 16) upgrade and restart keep all rows and observations.
    [StageFact]
    public void TMEM_V14PostgresUpgradeAndRestartKeepRows()
    {
        using var database = new StageTests.StageSandbox();
        var snapshotPath = database.Snapshot();
        LegacyStage.Import(database.Connection, snapshotPath);
        using (var schema = new StoreDb(database.Connection))
        {
            schema.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 14,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'groupMembers' - 'groupMemberEvents')::text;
                """);
            Assert.Equal(14, schema.Checkpoints.Single().SchemaVersion);
        }
        var settings = new PilotSettings { DataPath = database.Root, StoreConnection = database.Connection, Staff = [OwnerAccount] };
        DateTimeOffset firstSeen;
        using (var pilot = new Pilot(settings with { ActivateStagedStore = true }))
        {
            var state = pilot.Snapshot();
            Assert.Equal(4, state.Messages.Count);
            Assert.Single(state.Orders);
            Assert.Single(state.Entries);
            var observation = Assert.Single(state.GroupMembers);
            Assert.Equal((-1201L, 101L, "legacy_grant", "present"), (observation.ChatId, observation.UserId, observation.Source, observation.Status));
            firstSeen = observation.FirstSeen;
            Assert.Empty(state.GroupMemberEvents);
        }
        using (var schema = new StoreDb(database.Connection))
        {
            Assert.Equal(21, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(21, schema.Checkpoints.Single().SchemaVersion);
            Assert.Contains("legacy_grant", schema.Checkpoints.Single().SecurityProjection!);
            Assert.Equal(4, schema.Inbox.Count());
            Assert.Single(schema.Orders);
            Assert.Single(schema.Entries);
            Assert.Single(schema.Attachments);
            Assert.Single(schema.Jobs);
            Assert.Equal(2, schema.Audit.Count());
        }
        using (var restarted = new Pilot(settings))
        {
            var state = restarted.Snapshot();
            Assert.Equal(4, state.Messages.Count);
            Assert.Single(state.Orders);
            Assert.Single(state.Entries);
            var observation = Assert.Single(state.GroupMembers);
            Assert.Equal(firstSeen, observation.FirstSeen);
            Assert.Empty(state.GroupMemberEvents);
        }
    }

    // E2E-C11H-1 + E2E-C11H-2 (JSON host + real Telegram provider path): restricted membership follows
    // Telegram is_member. Boolean true -> present / CurrentlyMember; false -> left + flag + one left
    // event / not currently member; missing or malformed -> conservative left (never present, Q-39).
    // Non-restricted status mappings and roles/members/staff/representatives/profiles are unchanged.
    [Fact]
    public async Task TMEM_RestrictedChatMemberRespectsIsMember()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox([op]);
        var telegram = new FakeTelegram();
        using (var host = sandbox.Host(telegram, new FakeModel()))
        {
            var service = host.Services.GetRequiredService<Pilot>();
            service.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            var baseline = service.Snapshot();
            var rolesBefore = baseline.Groups.Single(x => x.ChatId == Group21).Roles!.OrderBy(x => x.Key).ToArray();
            var membersBefore = baseline.Groups.Single(x => x.ChatId == Group21).Members.ToArray();
            var repsBefore = baseline.Representatives.Select(x => (x.Id, x.Status, x.TelegramUserId)).ToArray();
            var profilesBefore = baseline.CustomerProfiles.Select(x => (x.Id, x.TelegramUserId, x.Version)).ToArray();

            // restricted + is_member=false for a present member -> left + flag + one left event.
            telegram.Enqueue(MemberChatUpdate(1, Group21, 777001, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(2, Group21, 777001, isMember: false));
            await WaitForMember(() => service.TelegramOffset >= 3, "restricted leave");
            var left = service.Snapshot();
            var leftMember = Assert.Single(left.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001);
            Assert.Equal("left", leftMember.Status);
            Assert.Equal("chat_member", leftMember.Source);
            Assert.NotNull(leftMember.LeftAt);
            Assert.NotNull(leftMember.FlaggedAt);
            Assert.Null(leftMember.AcknowledgedAt);
            Assert.Single(left.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "left");
            Assert.Single(left.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "joined");
            Assert.Contains(left.Activity, x => x.Kind == "group_member" && x.Chat == Group21 && x.Outcome == "user=777001;kind=left");
            Assert.Equal("quarantined", service.SenderDisposition(Group21, 777001));

            // restricted + is_member=true -> present (joined semantics from left).
            telegram.Enqueue(MemberRestrictedChatUpdate(3, Group21, 777001, isMember: true));
            await WaitForMember(() => service.TelegramOffset >= 4, "restricted rejoin");
            var rejoined = Assert.Single(service.Snapshot().GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001);
            Assert.Equal("present", rejoined.Status);
            Assert.Null(rejoined.LeftAt);
            Assert.Null(rejoined.FlaggedAt);
            Assert.Equal(2, service.Snapshot().GroupMemberEvents.Count(x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "joined"));
            Assert.Single(service.Snapshot().GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777001 && x.Kind == "left");

            // restricted + is_member=true for a new member -> present.
            telegram.Enqueue(MemberRestrictedChatUpdate(4, Group21, 777007, isMember: true));
            // restricted missing or malformed is_member for present members -> conservative left.
            telegram.Enqueue(MemberChatUpdate(5, Group21, 777002, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(6, Group21, 777002, includeIsMember: false));
            telegram.Enqueue(MemberChatUpdate(7, Group21, 777003, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(8, Group21, 777003, isMember: "true"));
            telegram.Enqueue(MemberChatUpdate(9, Group21, 777004, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(10, Group21, 777004, isMember: 1));
            telegram.Enqueue(MemberChatUpdate(11, Group21, 777005, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(12, Group21, 777005, isMember: null));
            telegram.Enqueue(MemberChatUpdate(13, Group21, 777006, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(14, Group21, 777006, isMember: new[] { true }));
            // restricted with missing is_member as the very first observation -> left, never present.
            telegram.Enqueue(MemberRestrictedChatUpdate(15, Group21, 777008, includeIsMember: false));
            // Other statuses keep their existing mappings.
            telegram.Enqueue(MemberChatUpdate(16, Group21, 777009, "administrator"));
            telegram.Enqueue(MemberChatUpdate(17, Group21, 777010, "creator"));
            telegram.Enqueue(MemberChatUpdate(18, Group21, 777011, "kicked"));
            telegram.Enqueue(MemberChatUpdate(19, Group21, 777012, "left"));
            await WaitForMember(() => service.TelegramOffset >= 20, "restricted conservative cases");
            var state = service.Snapshot();
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777007).Status);
            Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777007 && x.Kind == "joined");
            foreach (var member in new long[] { 777002, 777003, 777004, 777005, 777006 })
            {
                var observed = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == member);
                Assert.Equal("left", observed.Status);
                Assert.NotNull(observed.LeftAt);
                Assert.NotNull(observed.FlaggedAt);
                Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == member && x.Kind == "left");
                Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == member && x.Kind == "joined");
                Assert.Contains(state.Activity, x => x.Kind == "group_member" && x.Chat == Group21 && x.Outcome == $"user={member};kind=left");
            }
            var freshLeft = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777008);
            Assert.Equal("left", freshLeft.Status);
            Assert.NotNull(freshLeft.LeftAt);
            Assert.NotNull(freshLeft.FlaggedAt);
            Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777008 && x.Kind == "left");
            Assert.DoesNotContain(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777008 && x.Kind == "joined");
            foreach (var present in new long[] { 777009, 777010 })
                Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == present).Status);
            foreach (var leftId in new long[] { 777011, 777012 })
                Assert.Equal("left", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == leftId).Status);

            // restricted leave of a role holder flags only the observation; it never revokes access.
            telegram.Enqueue(MemberRestrictedChatUpdate(20, Group21, op.TelegramId, isMember: false));
            await WaitForMember(() => service.TelegramOffset >= 21, "restricted role holder leave");
            var afterOp = service.Snapshot();
            Assert.Equal("left", Assert.Single(afterOp.GroupMembers, x => x.ChatId == Group21 && x.UserId == op.TelegramId).Status);
            Assert.Equal(StaffRole.Operator, afterOp.Groups.Single(x => x.ChatId == Group21).Roles![op.TelegramId]);
            Assert.Contains(op.TelegramId, afterOp.Groups.Single(x => x.ChatId == Group21).Members);
            Assert.Equal("staff", service.SenderDisposition(Group21, op.TelegramId));
            Assert.Equal(rolesBefore, afterOp.Groups.Single(x => x.ChatId == Group21).Roles!.OrderBy(x => x.Key).ToArray());
            Assert.Equal(membersBefore, afterOp.Groups.Single(x => x.ChatId == Group21).Members.ToArray());
            Assert.Equal(repsBefore, afterOp.Representatives.Select(x => (x.Id, x.Status, x.TelegramUserId)).ToArray());
            Assert.Equal(profilesBefore, afterOp.CustomerProfiles.Select(x => (x.Id, x.TelegramUserId, x.Version)).ToArray());

            // E2E-C11H-2: my_chat_member restricted CurrentlyMember is true only for boolean true is_member.
            telegram.Enqueue(MemberRestrictedMyChatUpdate(21, -5110, 999, isMember: true));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(22, -5110, 999, isMember: false));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(23, -5111, 999, isMember: false));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(24, -5111, 999, isMember: true));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(25, -5112, 999, includeIsMember: false));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(26, -5113, 999, isMember: "true"));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(27, -5114, 999, isMember: 1));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(28, -5115, 999, isMember: null));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(29, -5116, 999, isMember: new[] { true }));
            telegram.Enqueue(MemberMyChatUpdate(30, -5117, 999, "administrator"));
            telegram.Enqueue(MemberMyChatUpdate(31, -5118, 999, "kicked"));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(32, -5119, 999, includeIsMember: false));
            await WaitForMember(() => service.TelegramOffset >= 33, "my_chat_member restricted observations");
            var chats = service.Snapshot();
            Assert.False(Assert.Single(chats.ObservedChats, x => x.ChatId == -5110).CurrentlyMember);
            Assert.True(Assert.Single(chats.ObservedChats, x => x.ChatId == -5111).CurrentlyMember);
            foreach (var chat in new long[] { -5112, -5113, -5114, -5115, -5116, -5119 })
                Assert.False(Assert.Single(chats.ObservedChats, x => x.ChatId == chat).CurrentlyMember);
            Assert.True(Assert.Single(chats.ObservedChats, x => x.ChatId == -5117).CurrentlyMember);
            Assert.False(Assert.Single(chats.ObservedChats, x => x.ChatId == -5118).CurrentlyMember);
            Assert.Contains(chats.Activity, x => x.Kind == "chat_observed" && x.Chat == -5110 && x.Outcome == "source=my_chat_member;member=true");
            Assert.Contains(chats.Activity, x => x.Kind == "chat_observed" && x.Chat == -5119 && x.Outcome == "source=my_chat_member;member=false");
            Assert.DoesNotContain(chats.GroupMembers, x => x.ChatId is <= -5110 and >= -5119);
        }

        // Restart keeps restricted leave flags, events and observed-chat membership.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel()))
        {
            var service = restarted.Services.GetRequiredService<Pilot>();
            var state = service.Snapshot();
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777001).Status);
            Assert.Equal("left", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777002).Status);
            Assert.NotNull(Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777002).FlaggedAt);
            Assert.Equal("left", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777008).Status);
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5110).CurrentlyMember);
            Assert.True(Assert.Single(state.ObservedChats, x => x.ChatId == -5111).CurrentlyMember);
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5119).CurrentlyMember);
            Assert.Equal(StaffRole.Operator, state.Groups.Single(x => x.ChatId == Group21).Roles![op.TelegramId]);
        }
    }

    // E2E-C11H-1 + E2E-C11H-2 (real host/API + disposable PostgreSQL): restricted is_member semantics
    // hold through the real Telegram provider path, are visible through the members API and survive restart.
    [StageFact]
    public async Task TMEM_RestrictedMembershipThroughHostAndPostgres()
    {
        var op = Account(102, StaffRole.Operator, new string('b', 64));
        using var sandbox = new Sandbox(additionalStaff: [op]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using (var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            telegram.Enqueue(MemberChatUpdate(1, Group21, 777101, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(2, Group21, 777101, isMember: false));
            telegram.Enqueue(MemberRestrictedChatUpdate(3, Group21, 777101, isMember: true));
            telegram.Enqueue(MemberChatUpdate(4, Group21, 777102, "member"));
            telegram.Enqueue(MemberRestrictedChatUpdate(5, Group21, 777102, includeIsMember: false));
            telegram.Enqueue(MemberRestrictedChatUpdate(6, Group21, 777103, isMember: true));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(7, -5120, 999, isMember: false));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(8, -5121, 999, isMember: true));
            telegram.Enqueue(MemberRestrictedMyChatUpdate(9, -5122, 999, includeIsMember: false));
            await WaitForMember(() => pilot.TelegramOffset >= 10, "restricted PostgreSQL updates");
            var state = pilot.Snapshot();
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777101).Status);
            var flagged = Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777102);
            Assert.Equal("left", flagged.Status);
            Assert.NotNull(flagged.LeftAt);
            Assert.NotNull(flagged.FlaggedAt);
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777103).Status);
            Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777102 && x.Kind == "left");
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5120).CurrentlyMember);
            Assert.True(Assert.Single(state.ObservedChats, x => x.ChatId == -5121).CurrentlyMember);
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5122).CurrentlyMember);
            Assert.Equal(StaffRole.Operator, state.Groups.Single(x => x.ChatId == Group21).Roles![op.TelegramId]);
            Assert.Contains(op.TelegramId, state.Groups.Single(x => x.ChatId == Group21).Members);

            var page = await owner.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?search=777102");
            var item = Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.Equal("left", item.GetProperty("status").GetString());
            Assert.NotEqual(JsonValueKind.Null, item.GetProperty("flaggedAt").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, item.GetProperty("leftAt").ValueKind);
            var presentPage = await owner.GetFromJsonAsync<JsonElement>($"/api/groups/{Group21}/members?search=777103");
            Assert.Equal("present", Assert.Single(presentPage.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        }

        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777101).Status);
            Assert.Equal("left", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777102).Status);
            Assert.NotNull(Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777102).FlaggedAt);
            Assert.Single(state.GroupMemberEvents, x => x.ChatId == Group21 && x.UserId == 777102 && x.Kind == "left");
            Assert.Equal("present", Assert.Single(state.GroupMembers, x => x.ChatId == Group21 && x.UserId == 777103).Status);
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5120).CurrentlyMember);
            Assert.True(Assert.Single(state.ObservedChats, x => x.ChatId == -5121).CurrentlyMember);
            Assert.False(Assert.Single(state.ObservedChats, x => x.ChatId == -5122).CurrentlyMember);
            using var schema = new StoreDb(database.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, schema.Checkpoints.Single().SchemaVersion);
            Assert.Equal(21, RuntimeStore.CurrentSchemaVersion);
        }
    }

    private static HttpClient MemberClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }
}
