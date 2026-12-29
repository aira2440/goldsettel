using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

public sealed partial class BaselineTests(ITestOutputHelper output)
{
    internal static readonly string OwnerToken = new('a', 64);
    internal static readonly StaffAccount OwnerAccount = Account(101, StaffRole.Owner, OwnerToken);
    internal static StaffAccount Account(long id, StaffRole role, string token) =>
        new(id, role, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))));
    internal sealed class ApproveFixture : ISensitiveApproval
    {
        public bool IsApproved(Microsoft.AspNetCore.Http.HttpContext context, StaffAccount account) => true;
    }

    private const long Owner = 101, CustomerSender = 201, Group12 = -1201, Group21 = -2101;
    private const string Day = "2026-01-15";
    private static readonly long Sent = DateTimeOffset.Parse(Day + "T17:55:00+03:30").ToUnixTimeSeconds();

    [Fact]
    public async Task DelayedModelDoesNotBlockPollingOrOwnerStatus()
    {
        using var sandbox = new Sandbox();
        var model = new FakeModel(delayFirst: true);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, model);
        using var client = Client(host);
        telegram.Enqueue(Update(1, Group12, 41, "حساب آزمایشی DEMO-4821"));
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var before = await State(client);
        Assert.Equal("received", Row(before, 41).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, Row(before, 41).GetProperty("intent").ValueKind);
        telegram.Enqueue(Update(2, Group21, 42, "پیام آزمایشی دوم"));
        telegram.Enqueue(Update(3, Owner, 43, "/status", "private"));
        var pending = await Until(client, s => Rows(s).Length == 2 && telegram.Sent.Any(x =>
            x.GetProperty("chat_id").GetInt64() == Owner && x.GetProperty("text").GetString()!.Contains("در صف تحلیل: 2")));
        Assert.False(model.Finished.Task.IsCompleted);
        Assert.Equal(2, pending.GetProperty("receive").GetProperty("pending").GetInt32());
        Assert.Empty(pending.GetProperty("state").GetProperty("orders").EnumerateArray());
        var disk = JsonDocument.Parse(File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json")));
        Assert.Equal(2, disk.RootElement.GetProperty("messages").GetArrayLength());
        output.WriteLine("received/persisted while model pending: " + pending.GetRawText());
        // The fake holds the actual HTTP request for 120 seconds without contacting Ollama.
        // Confirm both messages and status were handled before releasing the classifier.
        await model.Finished.Task.WaitAsync(TimeSpan.FromSeconds(135));
        var classified = await Until(client, s => Rows(s).Length == 2 && Rows(s).All(r =>
            r.GetProperty("status").GetString() == "review"));
        var account = Row(classified, 41);
        Assert.Equal("account", account.GetProperty("intent").GetString());
        Assert.Contains("مبلغ", account.GetProperty("hint").GetString());
        Assert.False(account.TryGetProperty("amount", out _));
        Assert.False(account.TryGetProperty("amountToman", out _));
        Assert.Empty(classified.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(classified.GetProperty("state").GetProperty("orders").EnumerateArray());
        output.WriteLine("classified, fieldsComplete=false (amount missing): " + classified.GetRawText());
    }

    [StageFact]
    public async Task S05ApiAndWorkerPreserveAmountsAndRecoverImportedQueue()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox();
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        using (var pilot = new Pilot(new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] }))
        {
            pilot.AddOfflineSample();
            LegacyOrderFixture.Add(pilot, new(1, "12", "21", Day, 800_000_000, 0, "DEMO-4821", 1, null, null));
        }
        // Seed a recorded legacy posting to verify S05 migration without invoking the removed posting path.
        var legacy = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), json)!;
        legacy.Orders[0] = legacy.Orders[0] with { Paid = 300_000_000 };
        legacy.Messages[1] = legacy.Messages[1] with { Status = "booked", OrderId = 1 };
        legacy.Entries.Add(new(2, 1, "TESTBANK", "MOCK", "00041", Day, 300_000_000, "DEMO-4821",
            "M-00002-D", "M-00002-C", "21", "12"));
        File.WriteAllText(path, JsonSerializer.Serialize(legacy, json));
        JsonElement old;
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel()))
        using (var client = Client(host)) old = await State(client);
        using (var pilot = new Pilot(new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] }))
            pilot.AddIncoming(Group12, 72, Owner, "text", "synthetic pending", DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null);
        sandbox.Activate(db.Connection);
        var telegram = new FakeTelegram();
        using (var host = sandbox.Host(telegram, new FakeModel()))
        using (var client = Client(host))
        {
            var state = await Until(client, s => s.GetProperty("receive").GetProperty("pending").GetInt32() == 0 && Row(s, 72).GetProperty("status").GetString() == "review");
            Assert.True(Row(state, 72).GetProperty("quarantined").GetBoolean());
            Assert.Empty(telegram.Sent);
            Assert.Equal(old.GetProperty("state").GetProperty("orders")[0].GetProperty("amount").GetInt64(), state.GetProperty("state").GetProperty("orders")[0].GetProperty("amount").GetInt64());
            Assert.Equal(300_000_000L, state.GetProperty("state").GetProperty("entries")[0].GetProperty("amount").GetInt64());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/question", new { messageId = 4, text = "synthetic" })).StatusCode);
            var fixtures = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_UI_FIXTURE");
            if (!string.IsNullOrEmpty(fixtures)) { Directory.CreateDirectory(fixtures); File.WriteAllText(Path.Combine(fixtures, "old.json"), old.GetRawText()); File.WriteAllText(Path.Combine(fixtures, "new.json"), state.GetRawText()); }
            telegram.Enqueue(Update(1, Group12, 73, "synthetic new"));
            await Until(client, s => Rows(s).Any(x => x.GetProperty("messageId").GetInt64()==73 && x.GetProperty("status").GetString()=="review"));
            Assert.Empty(telegram.Sent);
        }
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel()))
        using (var client = Client(host))
        {
            var state = await State(client);
            Assert.Equal(5, Rows(state).Length);
            Assert.Equal(1, Assert.Single(Row(state, 73).GetProperty("proposals").EnumerateArray()).GetProperty("version").GetInt32());
            Assert.Equal(0, state.GetProperty("receive").GetProperty("pending").GetInt32());
        }
    }

    [Fact]
    public async Task ReplayAfterRestartAndManualAnalysisAndReply()
    {
        using var sandbox = new Sandbox();
        var update = Update(1, Group12, 51, "حساب آزمایشی بدون مبلغ");
        var firstTelegram = new FakeTelegram();
        using (var host = sandbox.Host(firstTelegram, new FakeModel()))
        using (var client = Client(host))
        {
            firstTelegram.Enqueue(update);
            await Until(client, s => Rows(s).Length == 1 && Row(s, 51).GetProperty("status").GetString() == "review");
        }
        var telegram = new FakeTelegram();
        using var restarted = sandbox.Host(telegram, new FakeModel());
        using var next = Client(restarted);
        telegram.Enqueue(update); // Deliberately replay even if the offset requests the next update.
        telegram.Enqueue(Update(2, Owner, 52, "/status", "private"));
        var state = await Until(next, s => telegram.Sent.Any(x => x.GetProperty("chat_id").GetInt64() == Owner));
        Assert.Single(Rows(state));
        Assert.Equal(0, state.GetProperty("receive").GetProperty("pending").GetInt32());
        Assert.Contains(telegram.Offsets, x => x >= 2);
        var id = Row(state, 51).GetProperty("id").GetInt32();
        using var analyse = await next.PostAsJsonAsync($"/api/message/{id}/analyse", new { });
        Assert.Equal(HttpStatusCode.OK, analyse.StatusCode);
        var analysed = await State(next);
        Assert.Equal("account", Row(analysed, 51).GetProperty("intent").GetString());
        output.WriteLine("manual analyse HTTP 200: " + Row(analysed, 51).GetRawText());

        telegram.StopPolling = true;
        await Until(next, s => s.GetProperty("receive").GetProperty("error").ValueKind == JsonValueKind.String);
        using var reply = await next.PostAsJsonAsync("/api/question", new { messageId = id, text = "مبلغ آزمایشی را تأیید کنید" });
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var sent = Assert.Single(telegram.Sent.Where(x => x.GetProperty("chat_id").GetInt64() == Group12));
        Assert.Equal(51, sent.GetProperty("reply_parameters").GetProperty("message_id").GetInt64());
        var health = await State(next);
        Assert.Contains("409", health.GetProperty("receive").GetProperty("error").GetString());
        Assert.Contains(health.GetProperty("state").GetProperty("activity").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "question" && x.GetProperty("chat").GetInt64() == Group12);
        Assert.Empty(health.GetProperty("state").GetProperty("orders").EnumerateArray());
        output.WriteLine("polling stopped, reply HTTP 200: " + sent.GetRawText() + "\n" + health.GetRawText());
    }

    [Fact]
    public async Task OfflineManualReviewCannotBypassS10Guard()
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 2 }));
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        (await client.PostAsJsonAsync("/api/demo", new { })).EnsureSuccessStatusCode();
        var rows = Rows(await State(client));
        (await client.PostAsJsonAsync("/api/order", new
        {
            messageId = rows[0].GetProperty("id").GetInt32(), day = Day, amountToman = 800_000_000L, destination = "DEMO-4821"
        })).EnsureSuccessStatusCode();
        var first = new { messageId = rows[1].GetProperty("id").GetInt32(), orderId = 1, amountToman = 300_000_000L,
            destination = "DEMO-4821", bank = "TESTBANK", method = "MOCK", reference = "00041", paymentDay = Day, paymentTime = "17:30" };
        using var denied = await client.PostAsJsonAsync("/api/review", first);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        var final = await State(client);
        Assert.Empty(final.GetProperty("state").GetProperty("orders").EnumerateArray());
        Assert.Empty(final.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(telegram.Sent);
    }

    [Fact]
    public async Task S02ReceiveDiagnosticsRecoveryAndAuthorization()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(invalid: true));
        using var client = Client(host);
        var idle = await Until(client, s => s.GetProperty("receive").GetProperty("lastPoll").ValueKind == JsonValueKind.String);
        var health = idle.GetProperty("receive");
        Assert.Equal("healthy", health.GetProperty("readerState").GetString());
        Assert.Equal(0, health.GetProperty("backlogCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("receivedAt").ValueKind);
        telegram.StopPolling = true;
        await Until(client, s => s.GetProperty("receive").GetProperty("error").ValueKind == JsonValueKind.String);
        telegram.StopPolling = false;
        telegram.NetworkLoss = true;
        var lost = await Until(client, s => s.GetProperty("receive").GetProperty("error").ToString().Contains("شبکه"));
        Assert.DoesNotContain("SECRET", lost.GetRawText());
        // Deliberately reverse update order to verify that the permitted earlier message is not skipped.
        telegram.Enqueue(Update(2, Group21, 72, "غیرمجاز", sender: 444));
        telegram.Enqueue(Update(1, Group12, 71, "بدون مبلغ"));
        telegram.Enqueue(Update(3, 444, 73, "/status", "private", sender: 444));
        telegram.Enqueue(Update(4, Group21, 74, "/status"));
        telegram.Enqueue(Update(5, Owner, 75, "/status", "private"));
        telegram.NetworkLoss = false;
        var recovered = await Until(client, s => Rows(s).Length == 1 &&
            Row(s, 71).GetProperty("status").GetString() == "review" && telegram.Sent.Count == 2);
        health = recovered.GetProperty("receive");
        Assert.Equal("healthy", health.GetProperty("readerState").GetString());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("lastSafeError").ValueKind);
        foreach (var key in new[] { "receivedAt", "persistedAt", "lastAnalysisAt" })
            Assert.Equal(JsonValueKind.String, health.GetProperty(key).ValueKind);
        Assert.Equal("unclear", Row(recovered, 71).GetProperty("intent").GetString());
        Assert.False(Row(recovered, 71).TryGetProperty("amount", out _));
        Assert.Empty(recovered.GetProperty("state").GetProperty("orders").EnumerateArray());
        Assert.Empty(recovered.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Contains("اپراتور ثبت نشده", telegram.Sent.Single(x => x.GetProperty("chat_id").GetInt64() == 444).GetProperty("text").GetString());
        Assert.Contains("در صف تحلیل", telegram.Sent.Single(x => x.GetProperty("chat_id").GetInt64() == Owner).GetProperty("text").GetString());
        Assert.DoesNotContain(telegram.Sent, x => x.GetProperty("chat_id").GetInt64() < 0);
    }

    [Fact]
    public void S02SaveBeforeAckReplayAndWriteFailure()
    {
        using var sandbox = new Sandbox();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] };
        var pilot = new Pilot(settings);
        pilot.AddIncoming(Group12, 81, Owner, "text", "test", DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null);
        // Stop at the precise boundary after storing the message but before acknowledging the update.
        pilot.Dispose();
        pilot = new Pilot(settings);
        Assert.Equal(0, pilot.TelegramOffset);
        Assert.Null(pilot.AddIncoming(Group12, 81, Owner, "text", "test", DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null));
        Assert.Single(pilot.Snapshot().Messages);
        Assert.Equal(1, pilot.TelegramQueueCount);
        var temp = Path.Combine(sandbox.DataPath, "store.json.tmp");
        Directory.CreateDirectory(temp);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => pilot.UpdateOffset(2));
        Assert.Equal(0, pilot.TelegramOffset);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => pilot.AddIncoming(Group21, 82, Owner, "text", "test", DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null));
        Assert.Single(pilot.Snapshot().Messages);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => pilot.Analyse(1, "unclear", "test", null, null, null));
        Assert.Equal("received", pilot.Snapshot().Messages[0].Status);
        Assert.Equal(1, pilot.TelegramQueueCount);
        Directory.Delete(temp);
        Assert.NotNull(pilot.AddIncoming(Group21, 82, Owner, "text", "test", DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null));
        pilot.UpdateOffset(3);
        pilot.Dispose();
        pilot = new Pilot(settings);
        Assert.Equal(3, pilot.TelegramOffset);
        Assert.Equal(2, pilot.TelegramQueueCount);
        Assert.Equal(2, pilot.Snapshot().Messages.Count);
        pilot.Dispose();
    }

    [Fact]
    public async Task S02SlowOcrDoesNotBlockAnotherGroup()
    {
        using var sandbox = new Sandbox();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), async (file, ct) =>
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, file);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return null;
        });
        using var client = Client(host);
        telegram.Enqueue(new { update_id = 1, message = new { message_id = 91, date = Sent,
            from = new { id = CustomerSender, is_bot = false }, chat = new { id = Group12, type = "supergroup" },
            photo = new[] { new { file_id = "synthetic-photo" } } } });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        telegram.Enqueue(Update(2, Group21, 92, "پیام آزمایشی"));
        var pending = await Until(client, s => Rows(s).Length == 2 && Row(s, 92).GetProperty("status").GetString() != "received");
        Assert.Equal(1, pending.GetProperty("receive").GetProperty("backlogCount").GetInt32());
        Assert.Equal("healthy", pending.GetProperty("receive").GetProperty("readerState").GetString());
        release.TrySetResult();
        var done = await Until(client, s => s.GetProperty("receive").GetProperty("backlogCount").GetInt32() == 0);
        Assert.Equal("review", Row(done, 91).GetProperty("status").GetString());
        Assert.Empty(done.GetProperty("state").GetProperty("entries").EnumerateArray());
    }

    [Fact]
    public async Task S02WebhookAndUnauthorizedStartupRemainVisibleWithoutDeletingUpdates()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram { Webhook = true };
        using (var host = sandbox.Host(telegram, new FakeModel()))
        using (var client = Client(host))
        {
            var state = await Until(client, s => s.GetProperty("receive").GetProperty("error").ValueKind == JsonValueKind.String);
            Assert.Contains("Webhook", state.GetProperty("receive").GetProperty("lastSafeError").GetString());
            Assert.DoesNotContain("SECRET", state.GetRawText());
            Assert.Empty(telegram.Offsets);
        }
        telegram = new FakeTelegram { Unauthorized = true };
        using var next = sandbox.Host(telegram, new FakeModel());
        using var second = Client(next);
        var failure = await Until(second, s => s.GetProperty("receive").GetProperty("error").ValueKind == JsonValueKind.String);
        Assert.Contains("401", failure.GetProperty("receive").GetProperty("lastSafeError").GetString());
        Assert.Empty(telegram.Offsets);
        Assert.Empty(Rows(failure));
    }

    [Fact]
    public void S02PollStalenessDependsOnTransportNotMessages()
    {
        var clock = new TestClock();
        var settings = new PilotSettings { Telegram = new("12345:" + new string('x', 30)) };
        using var http = new HttpClient(new FakeTelegram());
        var telegram = new Telegram(settings, http, clock);
        Assert.Equal("starting", telegram.ReaderState(telegram.ReceiveHealth));
        telegram.ReportReceive();
        clock.Now += TimeSpan.FromSeconds(40);
        Assert.Equal("healthy", telegram.ReaderState(telegram.ReceiveHealth));
        Assert.Null(telegram.ReceiveHealth.ReceivedAt);
        clock.Now += TimeSpan.FromSeconds(10);
        Assert.Equal("stalled", telegram.ReaderState(telegram.ReceiveHealth));
        telegram.ReportReceive();
        Assert.Equal("healthy", telegram.ReaderState(telegram.ReceiveHealth));
    }

    [Fact]
    public void S06UpgradeWithUnmappedOwnerLeavesCursorAndSnapshotUntouched()
    {
        using var sandbox = new Sandbox();
        var snapshot = Path.Combine(sandbox.DataPath, "store.json");
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(snapshot))!.AsObject();
        legacy.Remove("bindings");
        File.WriteAllText(snapshot, legacy.ToJsonString());
        var before = File.ReadAllBytes(snapshot);
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Telegram = new("12345:" + new string('x', 30)) };
        Assert.Throws<PilotException>(() => new Pilot(settings));
        Assert.Throws<PilotException>(() => new Pilot(settings with { Staff = [OwnerAccount with { TelegramId = 999 }] }));
        Assert.Equal(before, File.ReadAllBytes(snapshot));
        using var pilot = new Pilot(settings with { Staff = [OwnerAccount] });
        Assert.Equal(0, pilot.TelegramOffset);
        Assert.Equal(2, pilot.Snapshot().Bindings.Count);
    }

    [Fact]
    public async Task S06ScopesRejectForgeryAndRevocationAtFileFetch()
    {
        var operatorToken = new string('b', 64);
        var managerToken = new string('c', 64);
        var supportToken = new string('d', 64);
        var op = Account(102, StaffRole.Operator, operatorToken);
        var manager = Account(103, StaffRole.Manager, managerToken);
        var support = Account(104, StaffRole.Support, supportToken);
        using var sandbox = new Sandbox([op, manager, support]);
        using (var pilot = new Pilot(new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] }))
        {
            foreach (var chat in new[] { Group12, Group21 })
            {
                var row = pilot.AddIncoming(chat, 941, Owner, "photo", "synthetic", DateTimeOffset.UtcNow, null, null, "", null)!;
                var file = $"message-{row.Id}.jpg";
                File.WriteAllText(Path.Combine(sandbox.DataPath, file), "synthetic attachment");
                pilot.Analyse(row.Id, "receipt", "synthetic", file, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(sandbox.DataPath, file)))), null);
            }
            pilot.Allow(OwnerAccount, Group12, op.TelegramId, StaffRole.Operator);
            pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Accountant);
        }

        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        using var owner = Client(host);
        using var actor = Client(host);
        actor.DefaultRequestHeaders.Authorization = new("Bearer", operatorToken);
        Assert.Single(Rows(await State(actor)));
        Assert.Equal(HttpStatusCode.OK, (await actor.GetAsync("/api/file/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync("/api/file/2")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.PostAsJsonAsync("/api/message/2/analyse", new { })).StatusCode);
        actor.DefaultRequestHeaders.Authorization = new("Bearer", managerToken);
        actor.DefaultRequestHeaders.Add("X-Role", "Owner");
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.PostAsJsonAsync("/api/link", new { customer = "12", chatId = -7001 })).StatusCode);
        actor.DefaultRequestHeaders.Authorization = new("Bearer", supportToken);
        var supportState = await State(actor);
        Assert.False(supportState.TryGetProperty("state", out _));
        Assert.False(supportState.GetProperty("receive").TryGetProperty("backlogCount", out _));
        actor.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await actor.GetAsync("/api/state")).StatusCode);
        actor.DefaultRequestHeaders.Authorization = new("Bearer", operatorToken);

        var before = (await State(owner)).GetProperty("state");
        Assert.Equal(2, before.GetProperty("groups").GetArrayLength());
        Assert.Empty(before.GetProperty("orders").EnumerateArray());
        Assert.Empty(before.GetProperty("entries").EnumerateArray());
        Assert.Contains(before.GetProperty("activity").EnumerateArray(), x => x.GetProperty("kind").GetString() == "authorization_denied");
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/binding/revoke", new { chatId = Group12 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.GetAsync("/api/file/1")).StatusCode);
        Assert.Empty(Rows(await State(actor)));
    }

    [Fact]
    public async Task S06PrivateBindingRejectsGroupCommandAndRequiresFreshSecondFactor()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false);
        using var owner = Client(host);
        const long target = -4501;
        // C11M/Q-36 reconciliation: customer 12 already has an active group, so a fresh unbound synthetic customer is used.
        (await owner.PostAsJsonAsync("/api/customers", CMDraft("0045", key: Guid.NewGuid()))).EnsureSuccessStatusCode();
        var issued = await owner.PostAsJsonAsync("/api/link", new { customer = "0045", chatId = target });
        issued.EnsureSuccessStatusCode();
        var code = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
        telegram.Enqueue(Update(1, target, 951, "/bind " + code));
        telegram.Enqueue(Update(2, 404, 952, "/bind " + code, "private", 404));
        await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Count(x => x.GetProperty("kind").GetString() == "authorization_denied") >= 2);
        Assert.Equal(2, (await State(owner)).GetProperty("state").GetProperty("groups").GetArrayLength());
        telegram.Enqueue(Update(3, Owner, 953, "/bind " + code, "private"));
        telegram.Enqueue(Update(4, Owner, 954, "/bind " + code, "private"));
        var result = (await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Count(x => x.GetProperty("kind").GetString() == "authorization_denied") >= 3))
            .GetProperty("state");
        Assert.Equal(3, result.GetProperty("groups").GetArrayLength());
        Assert.Single(result.GetProperty("bindings").EnumerateArray(), x => x.GetProperty("chatId").GetInt64() == target);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/binding/revoke", new { chatId = target })).StatusCode);
    }

    [Fact]
    public async Task S06BindingConcurrencyExpiryRenameAndExplicitDestination()
    {
        using var sandbox = new Sandbox();
        var clock = new TestClock();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] };
        using var pilot = new Pilot(settings, clock);
        // C11M/Q-36 reconciliation: a second group for customer 12 is now forbidden, so -3301 binds a fresh customer.
        pilot.CreateCustomer(OwnerAccount, CMDraft("0031"));
        var expired = pilot.LinkCode(OwnerAccount, "0031", -3301);
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Null(pilot.BindPrivate(Owner, expired));
        var code = pilot.LinkCode(OwnerAccount, "0031", -3301);
        var claims = await Task.WhenAll(Task.Run(() => pilot.BindPrivate(Owner, code)), Task.Run(() => pilot.BindPrivate(Owner, code)));
        Assert.Single(claims.OfType<Group>());
        var first = pilot.AddIncoming(Group12, 961, Owner, "text", "first", clock.Now, null, null, "", null, title: "Same")!;
        var second = pilot.AddIncoming(Group21, 962, Owner, "text", "second", clock.Now, null, null, "", null, title: "Same")!;
        Assert.Equal(2, pilot.Snapshot().Groups.Count(group => group.Title == "Same"));
        pilot.Analyse(first.Id, "account", "fixture", null, null, null);
        pilot.Analyse(second.Id, "account", "fixture", null, null, null);
        pilot.SaveLegacyDraft(OwnerAccount, new(first.Id, "2026-01-15", 10, "DEMO-4821"));
        pilot.SaveLegacyDraft(OwnerAccount, new(second.Id, "2026-01-15", 10, "DEMO-4821", -3301));
        Assert.Empty(pilot.Snapshot().Orders);
        var payer = LegacyOrderFixture.Add(pilot, new(1, "21", "12", "2026-01-15", 10, 0, "DEMO-4821", second.Id, Group21, -3301));
        Assert.Throws<PilotException>(() => pilot.QueueInstruction(OwnerAccount, payer.Id));
        Assert.Equal("0031", pilot.AddIncoming(-3301, 963, Owner, "text", "rename", clock.Now, null, null, "", null, title: "Renamed")!.Customer);
        pilot.Revoke(OwnerAccount, -3301);
        Assert.Null(pilot.AddIncoming(-3301, 964, Owner, "text", "revoked", clock.Now, null, null, "", null));
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "0031", -3301)));
        Assert.Equal(2, pilot.AddIncoming(-3301, 964, Owner, "text", "rebound", clock.Now, null, null, "", null)!.Binding);
        Assert.Equal([1, 2], pilot.Snapshot().Bindings.Where(x => x.ChatId == -3301).Select(x => x.Version));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpClient Client(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", OwnerToken);
        return client;
    }
    private static async Task<JsonElement> State(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/state");
    private static JsonElement[] Rows(JsonElement state) => state.GetProperty("state").GetProperty("messages").EnumerateArray().ToArray();
    private static JsonElement Row(JsonElement state, long id) => Rows(state).Single(r => r.GetProperty("messageId").GetInt64() == id);
    private static async Task<JsonElement> Until(HttpClient client, Func<JsonElement, bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var state = await State(client);
            if (condition(state)) return state;
            await Task.Delay(50, deadline.Token);
        }
    }

    private static object Update(long update, long chat, long id, string text, string type = "supergroup", long? sender = null) =>
        new { update_id = update, message = new { message_id = id, date = Sent, text,
            from = new { id = sender ?? (type == "private" ? chat : CustomerSender), is_bot = false }, chat = new { id = chat, type, title = "Synthetic" } } };

    private sealed class Sandbox : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "goldsettle-s01-" + Guid.NewGuid());
        private readonly string? previousConfig = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        private PilotSettings settings;
        public string DataPath => settings.DataPath;
        public Sandbox(StaffAccount[]? additionalStaff = null, ReviewPolicy? reviewPolicy = null, bool receiveApprovals = false, ManagerPolicySettings? managerPolicy = null, bool allocationEnabled = false, bool instructionDispatchEnabled = false, SettlementDaySettings? settlementDays = null, PaymentMatchingSettings? paymentMatching = null, bool bootstrapOwner = true, bool mockPostingEnabled = false, bool appSimulationEnabled = false, Func<PilotState, AppAccount[]>? appAccounts = null)
        {
            Directory.CreateDirectory(root);
            settings = new PilotSettings
            {
                DataPath = Path.Combine(root, "store"),
                Staff = [OwnerAccount, .. additionalStaff ?? []],
                ReviewQueue = reviewPolicy ?? new(),
                PaymentMatching = paymentMatching ?? new(),
                ReceiveApprovalsEnabled = receiveApprovals,
                AllocationEnabled = allocationEnabled,
                InstructionDispatchEnabled = instructionDispatchEnabled,
                ManagerPolicy = managerPolicy ?? new(),
                SettlementDays = settlementDays ?? new(),
                MockPostingEnabled = mockPostingEnabled,
                ReceiveBanks = ReceiveBankFixture,
                Telegram = new("12345:" + new string('x', 30)),
                Ollama = new("synthetic-model", 12434, 180)
            };
            var config = Path.Combine(root, "fixture.json");
            File.WriteAllText(config, JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", config);
            if (bootstrapOwner)
            {
                using (var pilot = new Pilot(settings))
                {
                    Assert.True(pilot.TryOwn(Owner, pilot.OwnerCode!));
                    Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "12", Group12)));
                    Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "21", Group21)));
                    pilot.SetCustomerSender(OwnerAccount, Group12, CustomerSender, true);
                    pilot.SetCustomerSender(OwnerAccount, Group21, CustomerSender, true);
                }
            }
            // C11D: optional synthetic customer-app config (simulation enabled / app accounts).
            if (appSimulationEnabled || appAccounts is not null)
            {
                PilotState snapshot;
                using (var seed = new Pilot(settings)) snapshot = seed.Snapshot();
                settings = settings with
                {
                    AppSimulationEnabled = appSimulationEnabled,
                    MockPostingEnabled = mockPostingEnabled || appSimulationEnabled,
                    Telegram = appSimulationEnabled ? new() : settings.Telegram,
                    AppAccounts = appAccounts?.Invoke(snapshot) ?? []
                };
                using var validated = new Pilot(settings);
                File.WriteAllText(config, JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
        }
        public void Activate(string connection)
        {
            LegacyStage.Import(connection, Path.Combine(DataPath, "store.json"));
            settings = settings with { StoreConnection = connection, ActivateStagedStore = true };
            File.WriteAllText(Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!, JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        public WebApplicationFactory<Program> Host(FakeTelegram telegram, HttpMessageHandler model, Func<byte[], CancellationToken, Task<string?>>? ocr = null,
            bool approve = true, ILocalTranscript? transcript = null, TimeProvider? clock = null, ReceiptReader? receiptReader = null, IKimiaPosting? posting = null, bool backgroundWorkers = true) =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                // D05A2: deterministic tests drive ProcessPosting/ProcessPostingQueue directly on the host Pilot.
                if (!backgroundWorkers) services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                if (clock is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(clock);
                }
                if (receiptReader is not null)
                {
                    services.RemoveAll<ReceiptReader>();
                    services.AddSingleton(receiptReader);
                }
                if (posting is not null)
                {
                    // D01C: isolated FakeKimia posting probe for the mock trade posting adapter.
                    services.RemoveAll<IKimiaPosting>();
                    services.RemoveAll<IKimiaLookup>();
                    services.AddSingleton(posting);
                    if (posting is IKimiaLookup lookup) services.AddSingleton(lookup);
                }
                if (approve)
                {
                    services.RemoveAll<ISensitiveApproval>();
                    services.AddSingleton<ISensitiveApproval, ApproveFixture>();
                }
                services.RemoveAll<Telegram>();
                services.RemoveAll<MessageReader>();
                services.AddSingleton(new Telegram(settings, new HttpClient(telegram)));
                services.AddSingleton(new MessageReader(settings, new HttpClient(model), ocr, transcript));
            }));
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", previousConfig);
            Directory.Delete(root, true);
        }
    }

    private sealed class FakeTelegram : HttpMessageHandler
    {
        private readonly ConcurrentQueue<object> updates = new();
        private int stopped, networkLoss;
        public bool NetworkLoss { get => Volatile.Read(ref networkLoss) != 0; set => Volatile.Write(ref networkLoss, value ? 1 : 0); }
        private long sequence = 900;
        public ConcurrentQueue<JsonElement> Sent { get; } = new();
        public ConcurrentQueue<long> Offsets { get; } = new();
        public bool StopPolling { get => Volatile.Read(ref stopped) != 0; set => Volatile.Write(ref stopped, value ? 1 : 0); }
        public int FileFailures { get; set; }
        public int FileCalls;
        public bool Webhook { get; init; }
        public bool Unauthorized { get; init; }
        public Func<JsonElement, HttpResponseMessage?>? SendOutcome { get; init; }
        public List<object>? Admins { get; set; }
        public bool AdminFailure { get; set; }
        public ConcurrentQueue<JsonElement> AdminRequests { get; } = new();
        public void Enqueue(object value) => updates.Enqueue(value);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api.telegram.org", request.RequestUri!.Host);
            var method = request.RequestUri.Segments.Last();
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/synthetic.jpg"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            switch (method)
            {
                case "getFile":
                    Interlocked.Increment(ref FileCalls);
                    if (FileFailures > 0) { FileFailures--; return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable); }
                    return Result(new { file_path = "synthetic.jpg", file_size = 3 });
                case "getMe": if (Unauthorized) return new HttpResponseMessage(HttpStatusCode.Unauthorized); return Result(new { id = 999, username = "synthetic_bot", can_read_all_group_messages = true });
                case "getChatAdministrators":
                    AdminRequests.Enqueue(body);
                    if (AdminFailure) return new HttpResponseMessage(HttpStatusCode.BadRequest);
                    return Result(Admins ?? []);
                case "getWebhookInfo": return Result(new { url = Webhook ? "https://synthetic.invalid/SECRET" : "" });
                case "getUpdates":
                    Offsets.Enqueue(body.GetProperty("offset").GetInt64());
                    await Task.Delay(50, ct);
                    if (NetworkLoss) throw new HttpRequestException("SECRET simulated proxy URL");
                    if (StopPolling) return new HttpResponseMessage(HttpStatusCode.Conflict);
                    var batch = new List<object>();
                    while (updates.TryDequeue(out var item)) batch.Add(item);
                    return Result(batch);
                case "sendMessage":
                    Sent.Enqueue(body);
                    return SendOutcome?.Invoke(body) ?? Result(new
                    {
                        message_id = Interlocked.Increment(ref sequence),
                        chat = new { id = body.GetProperty("chat_id").GetInt64() }
                    });
                default: throw new InvalidOperationException("Unexpected fake Telegram operation: " + method);
            }
        }
        private static HttpResponseMessage Result(object result) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result }) };
    }

    private sealed class FakeModel(bool delayFirst = false, bool invalid = false) : HttpMessageHandler
    {
        private int calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("127.0.0.1", request.RequestUri!.Host);
            Assert.Equal("/api/chat", request.RequestUri.AbsolutePath);
            if (Interlocked.Increment(ref calls) == 1)
            {
                Started.TrySetResult();
                if (delayFirst) await Task.Delay(TimeSpan.FromSeconds(120), ct);
                Finished.TrySetResult();
            }
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            using var user = JsonDocument.Parse(body.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var text = user.RootElement.GetProperty("message").GetString()!;
            var first = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return ModelReply(invalid ? "invalid JSON" : Proposed("account", first));
        }
    }
}
