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
            Assert.Equal(16, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(16, schema.Checkpoints.Single().SchemaVersion);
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
}
