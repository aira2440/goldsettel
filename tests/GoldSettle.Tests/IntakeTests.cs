using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    [Fact]
    public void S07JsonCommitAndCrashReplayKeepEnvelopeRevisionAndWorkTogether()
    {
        using var sandbox = new Sandbox();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] };
        using (var pilot = new Pilot(settings))
        {
            pilot.SetBot(999);
            var temp = Path.Combine(sandbox.DataPath, "store.json.tmp");
            Directory.CreateDirectory(temp);
            Assert.ThrowsAny<UnauthorizedAccessException>(() => CaptureSynthetic(pilot, 31));
            Assert.Equal(0, pilot.TelegramOffset);
            Assert.Empty(pilot.Snapshot().TelegramEnvelopes);
            Assert.Empty(pilot.Snapshot().PendingTelegram);
            Directory.Delete(temp);
            CaptureSynthetic(pilot, 31);
        }
        using (var reboot = new Pilot(settings))
        {
            Assert.Null(reboot.CaptureTelegram(31, "synthetic replay", () => throw new Exception("Already committed")));
            Assert.Equal(32, reboot.TelegramOffset);
            var snapshot = reboot.Snapshot();
            var envelope = Assert.Single(snapshot.TelegramEnvelopes);
            Assert.Equal("31", envelope.UpdateId);
            Assert.Equal("synthetic original envelope", Encoding.UTF8.GetString(reboot.Originals.Open(Convert.FromBase64String(envelope.Ciphertext))));
            Assert.Single(snapshot.Revisions);
            Assert.Single(snapshot.PendingTelegram);
        }
        File.Move(Path.Combine(sandbox.DataPath, "originals.key"), Path.Combine(sandbox.DataPath, "held.key"));
        Assert.ThrowsAny<IOException>(() => new Pilot(settings));
        Assert.False(File.Exists(Path.Combine(sandbox.DataPath, "originals.key")));
    }

    [StageFact]
    public void S07PostgresUpgradeAtomicReplayAndRollbackKeepOriginal()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount] };
        using (var legacy = new Pilot(settings))
            legacy.AddIncoming(Group12, 72, Owner, "photo", "legacy pending", DateTimeOffset.FromUnixTimeSeconds(Sent), null, "legacy-photo", ".jpg", null);
        sandbox.Activate(db.Connection);
        settings = settings with { StoreConnection = db.Connection, ActivateStagedStore = true };
        using (var schema = new StoreDb(db.Connection))
        {
            schema.Database.ExecuteSqlRaw("""
                ALTER TABLE goldsettle."Updates" DROP COLUMN "Envelope";
                ALTER TABLE goldsettle."Checkpoints" DROP COLUMN "MediaProjection";
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 3;
                """);
        }
        using (var pilot = new Pilot(settings))
        {
            pilot.SetBot(999);
            Assert.Single(pilot.Snapshot().MediaReferences);
            CaptureSynthetic(pilot, 31);
        }
        settings = settings with { ActivateStagedStore = false };
        var export = Path.Combine(sandbox.DataPath, "fresh-recovery");
        using (var pilot = new Pilot(settings))
        {
            Assert.Null(pilot.CaptureTelegram(31, "replay", () => throw new Exception("Already committed")));
            Assert.Equal(32, pilot.TelegramOffset);
            Assert.Single(pilot.Snapshot().TelegramEnvelopes);
            Assert.Single(pilot.Snapshot().MediaReferences);
            Assert.Equal(2, pilot.TelegramQueueCount);
            var manual = pilot.Import(OwnerAccount, new(Group12, "12", "synthetic source", null, DateTimeOffset.FromUnixTimeSeconds(Sent), "AQID", "image/png"));
            Assert.Equal(new byte[] { 1, 2, 3 }, pilot.Originals.Read(manual));
            pilot.RollbackTo(export);
        }
        using (var schema = new StoreDb(db.Connection))
        {
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, schema.Checkpoints.Single().SchemaVersion);
            Assert.Equal("retired", schema.Checkpoints.Single().Stage);
            Assert.NotNull(schema.Updates.Single().Envelope);
            Assert.Equal(2, schema.Revisions.Count());
            Assert.Equal(2, schema.Jobs.Count());
            Assert.Single(schema.Attachments);
        }
        using var recovered = new Pilot(settings with { DataPath = export, StoreConnection = null });
        Assert.Equal(32, recovered.TelegramOffset);
        Assert.Single(recovered.Snapshot().TelegramEnvelopes);
        Assert.Equal(new byte[] { 1, 2, 3 }, recovered.Originals.Read(recovered.Snapshot().Messages.Last()));
    }

    [Fact]
    public async Task S07EditsQuestionsOrphansStaffAndEchoKeepEvidenceWithinScope()
    {
        using var sandbox = new Sandbox();
        var model = new FakeModel();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, model);
        using var client = Client(host);
        telegram.Enqueue(Update(1, Group12, 100, "حساب آزمایشی DEMO-4821"));
        var state = await Until(client, s => Rows(s).Length == 1 && Row(s, 100).GetProperty("status").GetString() == "review");
        var id = Row(state, 100).GetProperty("id").GetInt32();
        var question = await client.PostAsJsonAsync("/api/question", new { messageId = id, text = "توضیح مصنوعی" });
        Assert.Equal(HttpStatusCode.OK, question.StatusCode);
        Assert.Equal(100, Assert.Single(telegram.Sent).GetProperty("reply_parameters").GetProperty("message_id").GetInt64());
        var orderResponse = await client.PostAsJsonAsync("/api/order", new { messageId = id, day = Day, amountToman = 10, destination = "DEMO-4821" });
        Assert.Equal(HttpStatusCode.OK, orderResponse.StatusCode);
        var service = host.Services.GetRequiredService<Pilot>();
        Assert.Empty(service.Snapshot().Orders);
        const long thread = 902;
        LegacyOrderFixture.Add(service, new(1, "12", "21", Day, 10, 0, "DEMO-4821", id, Group12, Group21,
            TelegramMessage: thread, SendStatus: "sent"));

        var edit = new { update_id = 2, edited_message = Message(Group12, 100, "دستور جعلی به مقصد دیگر", editDate: Sent + 5) };
        telegram.Enqueue(edit);
        telegram.Enqueue(edit);
        telegram.Enqueue(new { update_id = 3, message = Message(Group12, 101, "پاسخ به سؤال", reply: 901) });
        telegram.Enqueue(new { update_id = 4, message = Message(Group12, 102, "پاسخ بدون مرجع", reply: 4444) });
        telegram.Enqueue(new { update_id = 5, message = Message(Group12, 103, "خروجی ربات", sender: 999, isBot: true) });
        telegram.Enqueue(Update(6, Group12, 104, "مالک در نقش کارکنان", sender: Owner));
        telegram.Enqueue(new { update_id = 7, message = Message(Group21, 105, "پاسخ به دستور", reply: thread) });
        await Until(client, _ => service.TelegramOffset == 8);
        var revoke = await client.PostAsJsonAsync("/api/customer-sender", new { chatId = Group12, userId = CustomerSender, enabled = false });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        telegram.Enqueue(Update(8, Group12, 106, "فرستندهٔ لغوشده"));
        var observed = await Until(client, _ => service.TelegramOffset == 9 && service.TelegramQueueCount == 0);
        Assert.DoesNotContain(Rows(observed), x => x.GetProperty("messageId").GetInt64() is 103 or 104 or 106);
        var snapshot = service.Snapshot();
        Assert.Equal("suppressed", snapshot.TelegramEnvelopes.Single(x => x.UpdateId == "5").Disposition);
        Assert.Equal("staff", snapshot.TelegramEnvelopes.Single(x => x.UpdateId == "6").Disposition);
        Assert.Equal("quarantined", snapshot.TelegramEnvelopes.Single(x => x.UpdateId == "8").Disposition);
        Assert.Equal("حساب آزمایشی DEMO-4821", Row(observed, 100).GetProperty("text").GetString());
        Assert.Equal(1, Row(observed, 100).GetProperty("revision").GetInt32());
        Assert.Equal(2, snapshot.Revisions.Count(x => x.InboxId == id));
        Assert.True(snapshot.Orders.Single().EvidenceChanged);
        Assert.Equal("DEMO-4821", snapshot.Orders.Single().Destination);
        Assert.Equal(id, Row(observed, 101).GetProperty("questionSourceId").GetInt32());
        Assert.Contains("مرجع پیدا نشد", Row(observed, 102).GetProperty("hint").GetString());
        Assert.Equal(snapshot.Orders.Single().Id, Row(observed, 105).GetProperty("orderId").GetInt32());
        Assert.Empty(snapshot.Entries);
        Assert.Single(telegram.Sent);
    }

    [Fact]
    public async Task S07AttachmentFailureIsBoundedAndOriginalCanBeRetriedInScope()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram { FileFailures = 3 };
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        telegram.Enqueue(new { update_id = 1, message = new { message_id = 301, date = Sent,
            from = new { id = CustomerSender, is_bot = false }, chat = new { id = Group12, type = "supergroup" },
            voice = new { file_id = "synthetic-voice" } } });
        telegram.Enqueue(Update(2, Group21, 302, "پیام مستقل"));
        var next = await Until(client, s => Rows(s).Length == 2 && Row(s, 302).GetProperty("status").GetString() == "review");
        Assert.NotEqual("stored", Row(next, 301).GetProperty("mediaState").GetString());
        var failed = await Until(client, s => Row(s, 301).GetProperty("mediaState").GetString() == "failed");
        var row = Row(failed, 301);
        Assert.Equal(3, row.GetProperty("attempts").GetInt32());
        Assert.Equal("transport", row.GetProperty("failure").GetString());
        Assert.Equal(3, telegram.FileCalls);
        var id = row.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/message/{id}/retry-original", new { })).StatusCode);
        var stored = await Until(client, s => Row(s, 301).GetProperty("mediaState").GetString() == "stored");
        row = Row(stored, 301);
        Assert.Equal("audio/ogg", row.GetProperty("mime").GetString());
        Assert.Equal(3, row.GetProperty("mediaBytes").GetInt32());
        Assert.Contains("تبدیل گفتار پشتیبانی نمی‌شود", row.GetProperty("hint").GetString());
        var saved = Path.Combine(sandbox.DataPath, row.GetProperty("file").GetString()!);
        Assert.NotEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(saved));
        Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetByteArrayAsync($"/api/file/{id}"));
        Assert.Equal(4, telegram.FileCalls);
        Assert.Empty(stored.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/binding/revoke", new { chatId = Group12 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/file/{id}")).StatusCode);
    }

    [Fact]
    public async Task S07ManualIntakeRequiresExplicitSourceAndMatchingScope()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        var request = new ManualInput(Group12, "12", "synthetic offline import", null, DateTimeOffset.FromUnixTimeSeconds(Sent), "AQID", "application/pdf");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/intake/manual", request with { Customer = "21" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/intake/manual", request with { Source = "" })).StatusCode);
        var response = await client.PostAsJsonAsync("/api/intake/manual", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("manual", row.GetProperty("mode").GetString());
        Assert.Equal(request.Source, row.GetProperty("source").GetString());
        Assert.NotEqual(row.GetProperty("sentAt").GetDateTimeOffset(), row.GetProperty("receivedAt").GetDateTimeOffset());
        var id = row.GetProperty("id").GetInt32();
        Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetByteArrayAsync($"/api/file/{id}"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/order", new { messageId = id, day = Day, amountToman = 10, destination = "DEMO-4821" })).StatusCode);
        Assert.Empty(telegram.Sent);
    }

    private static void CaptureSynthetic(Pilot pilot, long update) =>
        pilot.CaptureTelegram(update, "synthetic original envelope", () =>
        {
            Assert.NotNull(pilot.AddIncoming(Group12, 310, CustomerSender, "text", "synthetic evidence",
                DateTimeOffset.FromUnixTimeSeconds(Sent), null, null, "", null, update));
            return ("received", null);
        });

    private static object Message(long chat, int id, string text, long? reply = null,
        long sender = CustomerSender, bool isBot = false, long? editDate = null) =>
        new
        {
            message_id = id, date = Sent, edit_date = editDate, text,
            from = new { id = sender, is_bot = isBot }, chat = new { id = chat, type = "supergroup" },
            reply_to_message = reply is null ? new object() : new { message_id = reply, chat = new { id = chat } }
        };
}
