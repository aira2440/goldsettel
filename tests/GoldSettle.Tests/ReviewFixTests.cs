using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

// F01 / F-03 — read-only GET must not persist under RecoveryHeld (and must append one audit row,
// not rewrite the whole state, in relational mode). Synthetic data only; L2 evidence:
// real application host/API + disposable PostgreSQL + fake Telegram.
public sealed partial class BaselineTests
{
    private static string F01StateFingerprint(StoreDb db) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new
        {
            checkpoint = db.Checkpoints.AsNoTracking().Single(),
            inbox = db.Inbox.AsNoTracking().OrderBy(x => x.Id).ToList(),
            orders = db.Orders.AsNoTracking().OrderBy(x => x.Id).ToList(),
            entries = db.Entries.AsNoTracking().OrderBy(x => x.InboxId).ToList(),
            outbox = db.Outbox.AsNoTracking().OrderBy(x => x.BusinessKey).ToList(),
            jobs = db.Jobs.AsNoTracking().OrderBy(x => x.InboxId).ToList(),
            revisions = db.Revisions.AsNoTracking().OrderBy(x => x.InboxId).ThenBy(x => x.Revision).ToList()
        }))));

    private static JsonElement F01AuditEvidence(StoreAudit row) => JsonDocument.Parse(row.Evidence).RootElement.Clone();

    // E2E-F01-1 (JSON mode): GET /api/state and GET /api/customers answer 200 during a recovery
    // hold but leave the in-memory Activity count and store.json bytes untouched.
    [Fact]
    public async Task F01_JsonRecoveryHoldReadsDoNotPersist()
    {
        using var sandbox = new Sandbox();
        File.WriteAllText(Path.Combine(sandbox.DataPath, Pilot.RecoveryMarker), Guid.NewGuid().ToString("D"));
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        var pilot = host.Services.GetRequiredService<Pilot>();
        using var client = Client(host);
        Assert.True(pilot.RecoveryHeld);
        var storePath = Path.Combine(sandbox.DataPath, "store.json");
        var activityBefore = pilot.Snapshot().Activity.Count;
        var bytesBefore = File.ReadAllBytes(storePath);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);

        Assert.True(pilot.RecoveryHeld);
        Assert.Equal(activityBefore, pilot.Snapshot().Activity.Count);
        Assert.Equal(bytesBefore, File.ReadAllBytes(storePath));
        Assert.DoesNotContain(pilot.Snapshot().Activity, item => item.Kind.StartsWith("dossier_", StringComparison.Ordinal));
    }

    // E2E-F01-3 (JSON mode): outside a hold the read-path audit is still recorded exactly once and persisted.
    [Fact]
    public async Task F01_JsonReadAuditsOnceWithoutHold()
    {
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        var pilot = host.Services.GetRequiredService<Pilot>();
        using var client = Client(host);
        Assert.False(pilot.RecoveryHeld);
        var activityBefore = pilot.Snapshot().Activity.Count;

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);

        var after = pilot.Snapshot().Activity;
        Assert.Equal(activityBefore + 1, after.Count);
        Assert.Equal("dossier_search", after[^1].Kind);
        Assert.StartsWith("actor=101;customer=;", after[^1].Outcome);
        using var disk = JsonDocument.Parse(File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json")));
        var persisted = disk.RootElement.GetProperty("activity");
        Assert.Equal(activityBefore + 1, persisted.GetArrayLength());
        Assert.Equal("dossier_search", persisted[activityBefore].GetProperty("kind").GetString());
    }

    // E2E-F01-2 (relational mode): GET /api/customers appends exactly one Audit row via the single-row
    // append, leaves every other table/checkpoint byte-identical, and a following full Save stays aligned.
    [StageFact]
    public async Task F01_RelationalReadAppendsSingleAuditRowWithoutRewritingState()
    {
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        var pilot = host.Services.GetRequiredService<Pilot>();
        using var client = Client(host);
        Assert.False(pilot.RecoveryHeld);
        var activityBefore = pilot.Snapshot().Activity.Count;
        int auditBefore; string fingerprintBefore;
        using (var db = new StoreDb(database.Connection))
        {
            auditBefore = db.Audit.AsNoTracking().Count();
            Assert.Equal(auditBefore, activityBefore);
            fingerprintBefore = F01StateFingerprint(db);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);

        Assert.Equal(activityBefore + 1, pilot.Snapshot().Activity.Count);
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(auditBefore + 1, db.Audit.AsNoTracking().Count());
            var appended = db.Audit.AsNoTracking().OrderBy(x => x.Id).Last();
            Assert.Equal(auditBefore + 1, appended.Id);
            Assert.Equal("dossier_search", F01AuditEvidence(appended).GetProperty("kind").GetString());
            Assert.Equal(fingerprintBefore, F01StateFingerprint(db));
        }

        // The next full Save (regular write path) must still find ids aligned with the in-memory projection.
        var created = await CMRead(await client.PostAsJsonAsync("/api/customers", CMDraft("0099")));
        Assert.Equal("0099", created.GetProperty("kimiaCode").GetString());
        var activityAfterWrite = pilot.Snapshot().Activity.Count;
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(activityAfterWrite, db.Audit.AsNoTracking().Count());
            Assert.Equal(auditBefore + 1, db.Audit.AsNoTracking().Single(x => x.Id == auditBefore + 1).Id);
        }

        // A second audited read appends exactly one more row and stays aligned.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
        using (var db = new StoreDb(database.Connection))
            Assert.Equal(pilot.Snapshot().Activity.Count, db.Audit.AsNoTracking().Count());
    }

    // The card's acceptance: no DossierAudit call path reaches a write while RecoveryHeld,
    // also in relational mode (zero Audit rows appended, checkpoint and rows unchanged).
    [StageFact]
    public async Task F01_RelationalRecoveryHoldReadsDoNotWrite()
    {
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        File.WriteAllText(Path.Combine(sandbox.DataPath, Pilot.RecoveryMarker), Guid.NewGuid().ToString("D"));
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        var pilot = host.Services.GetRequiredService<Pilot>();
        using var client = Client(host);
        Assert.True(pilot.RecoveryHeld);
        var activityBefore = pilot.Snapshot().Activity.Count;
        int auditBefore; string fingerprintBefore;
        using (var db = new StoreDb(database.Connection))
        {
            auditBefore = db.Audit.AsNoTracking().Count();
            Assert.Equal(auditBefore, activityBefore);
            fingerprintBefore = F01StateFingerprint(db);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);

        Assert.True(pilot.RecoveryHeld);
        Assert.Equal(activityBefore, pilot.Snapshot().Activity.Count);
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(auditBefore, db.Audit.AsNoTracking().Count());
            Assert.Equal(fingerprintBefore, F01StateFingerprint(db));
        }
    }

    // Supporting (unit, disposable PG): AppendAudit inserts exactly one row when the expected id
    // matches the database sequence and faults closed (no row, writer unusable) on a mismatch.
    [StageFact]
    public void F01_AppendAuditFailsClosedOnIdentityMismatch()
    {
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner);
        var entry = new Activity(DateTimeOffset.Parse("2026-01-15T17:55:00+03:30"), "dossier_search", null, null,
            "actor=101;customer=;count=0", null);
        int existing;
        using (var db = new StoreDb(database.Connection)) existing = db.Audit.AsNoTracking().Count();

        Assert.Equal(existing + 1, store.AppendAudit(entry, existing + 1));
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(existing + 1, db.Audit.AsNoTracking().Count());
            var row = db.Audit.AsNoTracking().OrderBy(x => x.Id).Last();
            Assert.Equal(existing + 1, row.Id);
            Assert.Equal("dossier_search", F01AuditEvidence(row).GetProperty("kind").GetString());
        }

        Assert.Throws<IOException>(() => store.AppendAudit(entry, existing + 99));
        Assert.False(store.IsReady());
        using (var db = new StoreDb(database.Connection))
            Assert.Equal(existing + 1, db.Audit.AsNoTracking().Count());
        Assert.Throws<IOException>(() => store.AppendAudit(entry, existing + 2));
    }

    // F02 / F-04 — contiguous IDs at load/import. Synthetic state only; JSON mode boot guard.
    private static readonly JsonSerializerOptions F02Json = new(JsonSerializerDefaults.Web);

    private static Incoming F02Message(int id) => new(id, -1201, 40 + id, 101, "0012", "text", "synthetic",
        DateTimeOffset.Parse("2026-01-15T17:55:00+03:30"), "live", "received");

    private static Order F02Order(int id) => new(id, "0012", "0021", "2026-01-15", 800_000_000, 0, "DEMO-4821", id, -1201, null);

    private static PilotSettings F02Settings(string dataPath) => new() { DataPath = dataPath, Staff = [OwnerAccount] };

    // E2E-F02-1: a JSON store with message or order ids [1,3] is refused at boot with the
    // Persian reconciliation message; the contiguous [1,2] store loads unchanged (no auto-renumber).
    [Fact]
    public void F02_JsonLoadRejectsNonContiguousIdentifiers()
    {
        const string expected = "شناسه‌های پیام یا دستور پیوسته نیستند؛ پیش از ادامه داده را تطبیق دهید.";
        var root = Path.Combine(Path.GetTempPath(), "goldsettle-f02-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var storePath = Path.Combine(root, "store.json");
        var settings = F02Settings(root);
        try
        {
            foreach (var invalid in new[]
            {
                new PilotState { Messages = [F02Message(1), F02Message(3)] },
                new PilotState { Messages = [F02Message(0), F02Message(1)] },
                new PilotState { Messages = [F02Message(1), F02Message(2)], Orders = [F02Order(1), F02Order(3)] }
            })
            {
                File.WriteAllText(storePath, JsonSerializer.Serialize(invalid, F02Json));
                var error = Assert.Throws<PilotException>(() => { using var pilot = new Pilot(settings); });
                Assert.Equal(expected, error.Message);
                Assert.Equal(JsonSerializer.Serialize(invalid, F02Json), File.ReadAllText(storePath));
            }

            var valid = new PilotState { Messages = [F02Message(1), F02Message(2)], Orders = [F02Order(1)] };
            File.WriteAllText(storePath, JsonSerializer.Serialize(valid, F02Json));
            using (var pilot = new Pilot(settings))
            {
                Assert.Equal([1, 2], pilot.Snapshot().Messages.Select(x => x.Id).ToArray());
                Assert.Equal([1], pilot.Snapshot().Orders.Select(x => x.Id).ToArray());
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // E2E-F02-2: a legacy snapshot with gapped message/order ids is rejected at staging time,
    // before EnsureCreated or any insert touches the dedicated stage database.
    [StageFact]
    public void F02_LegacyImportRejectsNonContiguousIdentifiersBeforeWrites()
    {
        using var sandbox = new StageTests.StageSandbox();
        var messageGap = new PilotState { Owner = 101, Bot = 700 };
        messageGap.Messages.Add(F02Message(1));
        messageGap.Messages.Add(F02Message(3));
        var messagePath = Path.Combine(sandbox.Root, "gap-messages.json");
        File.WriteAllText(messagePath, JsonSerializer.Serialize(messageGap, F02Json));
        var messageError = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(sandbox.Connection, messagePath));
        Assert.Equal("Non-contiguous legacy identifiers; review manually.", messageError.Message);

        var orderGap = new PilotState { Owner = 101, Bot = 700 };
        orderGap.Messages.Add(F02Message(1));
        orderGap.Messages.Add(F02Message(2));
        orderGap.Orders.Add(F02Order(1));
        orderGap.Orders.Add(F02Order(3));
        var orderPath = Path.Combine(sandbox.Root, "gap-orders.json");
        File.WriteAllText(orderPath, JsonSerializer.Serialize(orderGap, F02Json));
        var orderError = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(sandbox.Connection, orderPath));
        Assert.Equal("Non-contiguous legacy identifiers; review manually.", orderError.Message);

        using var connection = new NpgsqlConnection(sandbox.Connection);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'goldsettle'", connection);
        Assert.Equal(0L, (long)command.ExecuteScalar()!);
    }

    // F03 / F-05 — unauthorized Telegram audit writes are throttled per (kind, chat, sender)
    // to one durable write per 60 s. Synthetic data only; L2 evidence: real application host/API
    // + FakeTelegram + TestClock (+ disposable PostgreSQL in the relational test).
    private static readonly DateTimeOffset F03Now = DateTimeOffset.Parse("2026-01-15T17:55:00+03:30");

    private static object F03PhotoUpdate(long update, long chat, long id, long sender) =>
        new
        {
            update_id = update,
            message = new
            {
                message_id = id, date = Sent, caption = "synthetic photo",
                photo = new[] { new { file_id = "synthetic-photo" } },
                from = new { id = sender, is_bot = false },
                chat = new { id = chat, type = "supergroup", title = "Synthetic" }
            }
        };

    // E2E-F03-1: five unauthorized group commands from the same stranger inside one minute
    // produce one authorization_denied row; another sender is unaffected; +61 s logs again.
    [Fact]
    public async Task F03_UnauthorizedCommandsThrottledPerChatSender()
    {
        using var sandbox = new Sandbox();
        var clock = new TestClock { Now = F03Now };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        int Denied() => pilot.Snapshot().Activity.Count(x => x.Kind == "authorization_denied");
        var before = Denied();

        for (var n = 0; n < 5; n++)
            telegram.Enqueue(Update(1 + n, Group12, 1101 + n, "/foo", sender: 555));
        await Until(client, _ => pilot.TelegramOffset >= 6);
        var afterFirst = pilot.Snapshot();
        Assert.Equal(before + 1, Denied());
        var denied = afterFirst.Activity.Last(x => x.Kind == "authorization_denied");
        Assert.Equal("authorization_denied", denied.Kind);
        Assert.Equal(Group12, denied.Chat);
        Assert.Equal(1101, denied.Message);
        Assert.Equal("actor=555", denied.Outcome);
        Assert.Empty(Rows(await State(client)));
        Assert.Empty(afterFirst.Orders);
        Assert.Empty(afterFirst.Entries);

        // A different sender in the same chat is not covered by the first sender's window.
        telegram.Enqueue(Update(6, Group12, 1106, "/foo", sender: 556));
        await Until(client, _ => pilot.TelegramOffset >= 7);
        Assert.Equal(before + 2, Denied());

        // After the 60-second window the same sender is recorded again.
        clock.Now += TimeSpan.FromSeconds(61);
        telegram.Enqueue(Update(7, Group12, 1107, "/foo", sender: 555));
        await Until(client, _ => pilot.TelegramOffset >= 8);
        var afterSecond = pilot.Snapshot().Activity;
        Assert.Equal(before + 3, Denied());
        var secondDenied = afterSecond.Last(x => x.Kind == "authorization_denied");
        Assert.Equal("authorization_denied", secondDenied.Kind);
        Assert.Equal(1107, secondDenied.Message);
        Assert.Equal(F03Now + TimeSpan.FromSeconds(61), secondDenied.At);
    }

    // E2E-F03-2: five quarantined photos from the same unauthorized sender within one minute
    // produce one intake_quarantine row; +61 s logs again; authorized intake is unchanged.
    [Fact]
    public async Task F03_QuarantinePhotosThrottledPerChatSender()
    {
        using var sandbox = new Sandbox();
        var clock = new TestClock { Now = F03Now };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        int Quarantined() => pilot.Snapshot().Activity.Count(x => x.Kind == "intake_quarantine");
        var before = Quarantined();

        for (var n = 0; n < 5; n++)
            telegram.Enqueue(F03PhotoUpdate(1 + n, Group21, 2101 + n, 777010));
        await Until(client, _ => pilot.TelegramOffset >= 6);
        var afterFirst = pilot.Snapshot();
        Assert.Equal(before + 1, Quarantined());
        var quarantine = afterFirst.Activity.Last(x => x.Kind == "intake_quarantine");
        Assert.Equal("intake_quarantine", quarantine.Kind);
        Assert.Equal(Group21, quarantine.Chat);
        Assert.Equal(2101, quarantine.Message);
        Assert.Equal("sender_scope", quarantine.Outcome);
        Assert.Empty(Rows(await State(client)));
        Assert.Empty(afterFirst.Messages);
        Assert.Empty(afterFirst.MediaReferences);

        clock.Now += TimeSpan.FromSeconds(61);
        telegram.Enqueue(F03PhotoUpdate(6, Group21, 2106, 777010));
        await Until(client, _ => pilot.TelegramOffset >= 7);
        var afterSecond = pilot.Snapshot();
        Assert.Equal(before + 2, Quarantined());
        var secondQuarantine = afterSecond.Activity.Last(x => x.Kind == "intake_quarantine");
        Assert.Equal("intake_quarantine", secondQuarantine.Kind);
        Assert.Equal(2106, secondQuarantine.Message);

        // Authorized senders still store every message (no throttle on authorized intake).
        telegram.Enqueue(Update(7, Group12, 1201, "synthetic authorized one"));
        telegram.Enqueue(Update(8, Group12, 1202, "synthetic authorized two"));
        await Until(client, _ => pilot.TelegramOffset >= 9 && pilot.Snapshot().Messages.Count == 2);
        var authorized = pilot.Snapshot();
        Assert.Equal([1201, 1202], authorized.Messages.Select(x => x.MessageId).ToArray());
        Assert.Equal("received", authorized.Messages[0].Status);
    }

    // E2E-F03-3: existing first-quarantine audit after an access transition is preserved — an
    // accepted authorized message resets the sender's window, so the first message after the
    // sender is revoked is recorded while an immediate repeat from that revoked sender is throttled.
    [Fact]
    public async Task F03_FirstQuarantineAfterAccessTransitionRemainsRecorded()
    {
        using var sandbox = new Sandbox();
        var clock = new TestClock { Now = F03Now };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        telegram.Enqueue(Update(1, Group12, 1301, "synthetic authorized"));
        await Until(client, _ => pilot.TelegramOffset >= 2 && pilot.TelegramQueueCount == 0 &&
            pilot.Snapshot().Messages.Any(x => x.MessageId == 1301 && x.Status == "review"));

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/customer-sender",
            new { chatId = Group12, userId = CustomerSender, enabled = false })).StatusCode);
        telegram.Enqueue(Update(2, Group12, 1302, "synthetic after revoke"));
        telegram.Enqueue(Update(3, Group12, 1303, "synthetic repeat after revoke"));
        await Until(client, _ => pilot.TelegramOffset >= 4);
        var first = pilot.Snapshot().Activity.Where(x => x.Kind == "intake_quarantine" && x.Outcome == "sender_scope").ToArray();
        Assert.Single(first);
        Assert.Equal(1302, first[0].Message);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/customer-sender",
            new { chatId = Group12, userId = CustomerSender, enabled = true })).StatusCode);
        telegram.Enqueue(Update(4, Group12, 1304, "synthetic authorized again"));
        await Until(client, _ => pilot.TelegramOffset >= 5 && pilot.TelegramQueueCount == 0 &&
            pilot.Snapshot().Messages.Any(x => x.MessageId == 1304 && x.Status == "review"));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/customer-sender",
            new { chatId = Group12, userId = CustomerSender, enabled = false })).StatusCode);
        telegram.Enqueue(Update(5, Group12, 1305, "synthetic after second revoke"));
        await Until(client, _ => pilot.TelegramOffset >= 6 &&
            pilot.Snapshot().Activity.Any(x => x.Kind == "intake_quarantine" && x.Outcome == "sender_scope" && x.Message == 1305));
        Assert.Equal(2, pilot.Snapshot().Activity.Count(x => x.Kind == "intake_quarantine" && x.Outcome == "sender_scope"));
    }

    // E2E-F03-4 (relational mode): the throttle bounds durable Audit rows in PostgreSQL too —
    // five unauthorized commands write one row; +61 s writes the second.
    [StageFact]
    public async Task F03_RelationalUnauthorizedCommandWritesOneAuditRowPerWindow()
    {
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = F03Now };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        int DeniedAuditRows()
        {
            using var db = new StoreDb(database.Connection);
            return db.Audit.AsNoTracking().ToList()
                .Count(row => F01AuditEvidence(row).GetProperty("kind").GetString() == "authorization_denied");
        }

        // First unauthorized message from this stranger establishes the member observation and
        // the first denial row; record the baseline after that.
        telegram.Enqueue(Update(1, Group12, 1401, "/foo", sender: 555));
        await Until(client, _ => pilot.TelegramOffset >= 2);
        var before = DeniedAuditRows();
        Assert.Equal(before, pilot.Snapshot().Activity.Count(x => x.Kind == "authorization_denied"));

        for (var n = 0; n < 5; n++)
            telegram.Enqueue(Update(2 + n, Group12, 1402 + n, "/foo", sender: 555));
        await Until(client, _ => pilot.TelegramOffset >= 7);
        Assert.Equal(before, DeniedAuditRows());

        clock.Now += TimeSpan.FromSeconds(61);
        telegram.Enqueue(Update(7, Group12, 1407, "/foo", sender: 555));
        await Until(client, _ => pilot.TelegramOffset >= 8);
        Assert.Equal(before + 1, DeniedAuditRows());
    }

    private static async Task F04Wait(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(50, deadline.Token);
    }

    // E2E-F04-1 (L2): real host + FakeTelegram private /owner flow (existing S06 owner flow).
    // Same-length wrong code, short/long length-mismatch codes and a wrong sender all fail closed
    // identically (no owner, no audit row, code not consumed, owner API still 403). The configured
    // owner with the exact code authenticates once, the reply is sent and the code is single-use.
    [Fact]
    public async Task F04_OwnerBootstrapCodeFailsClosedAndAuthenticatesOnce()
    {
        using var sandbox = new Sandbox(bootstrapOwner: false);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        await F04Wait(() => pilot.Snapshot().Bot is not null);
        var code = pilot.OwnerCode!;
        Assert.Equal(24, code.Length);
        int Bootstraps() => pilot.Snapshot().Activity.Count(x => x.Kind == "owner_bootstrap");

        // Pre-bootstrap the owner panel API is closed for the owner account.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/state")).StatusCode);

        var sameLengthWrong = code[..^1] + (code[^1] == '0' ? '1' : '0');
        telegram.Enqueue(Update(1, Owner, 5001, "/owner " + sameLengthWrong, "private"));
        telegram.Enqueue(Update(2, Owner, 5002, "/owner " + code[..12], "private"));
        telegram.Enqueue(Update(3, Owner, 5003, "/owner " + code + "F", "private"));
        telegram.Enqueue(Update(4, 555, 5004, "/owner " + code, "private"));
        await F04Wait(() => pilot.TelegramOffset >= 5);

        var afterWrong = pilot.Snapshot();
        Assert.Null(afterWrong.Owner);
        Assert.Equal(code, pilot.OwnerCode);
        Assert.Equal(0, Bootstraps());
        Assert.False(pilot.IsOwner(Owner));
        Assert.Empty(telegram.Sent);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/state")).StatusCode);

        // Existing S06 bootstrap flow: the configured owner with the exact code authenticates once.
        telegram.Enqueue(Update(5, Owner, 5005, "/owner " + code, "private"));
        await F04Wait(() => pilot.TelegramOffset >= 6 && pilot.IsOwner(Owner) && telegram.Sent.Count >= 1);
        Assert.Null(pilot.OwnerCode);
        Assert.Equal(Owner, pilot.Snapshot().Owner);
        Assert.Equal(1, Bootstraps());
        var reply = Assert.Single(telegram.Sent);
        Assert.Equal(Owner, reply.GetProperty("chat_id").GetInt64());
        Assert.Equal("اپراتور ثبت شد. در پنل محلی برای هر مشتری کد اتصال بگیرید.", reply.GetProperty("text").GetString());

        // The owner panel API now answers with the bootstrapped owner.
        var state = await State(client);
        Assert.Equal(Owner, state.GetProperty("state").GetProperty("owner").GetInt64());

        // Replaying the consumed code fails closed identically.
        telegram.Enqueue(Update(6, Owner, 5006, "/owner " + code, "private"));
        await F04Wait(() => pilot.TelegramOffset >= 7);
        Assert.True(pilot.IsOwner(Owner));
        Assert.Equal(1, Bootstraps());
        Assert.Single(telegram.Sent);
    }

    // E2E-F04-2 (L2): existing S06 owner bootstrap is unchanged — the standard owned sandbox
    // (TryOwn with the generated code, then links/bindings) still authenticates the owner panel.
    [Fact]
    public async Task F04_ExistingOwnerBootstrapFlowUnchanged()
    {
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        Assert.True(pilot.IsOwner(Owner));
        Assert.Null(pilot.OwnerCode);
        Assert.Equal(1, pilot.Snapshot().Activity.Count(x => x.Kind == "owner_bootstrap"));
        var state = await State(client);
        Assert.Equal(Owner, state.GetProperty("state").GetProperty("owner").GetInt64());
        Assert.Equal(2, state.GetProperty("state").GetProperty("groups").GetArrayLength());
    }

    // E2E-F05-1 (L2): real host + POST /api/demo with a fixed TestClock records all three synthetic
    // offline sample messages with SentAt equal to the injected clock (not the system clock).
    [Fact]
    public async Task F05_OfflineSampleUsesInjectedClock()
    {
        var fixedNow = new DateTimeOffset(2026, 3, 1, 8, 30, 0, TimeSpan.Zero);
        var clock = new TestClock { Now = fixedNow };
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var client = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        (await client.PostAsJsonAsync("/api/demo", new { })).EnsureSuccessStatusCode();

        var samples = pilot.Snapshot().Messages.Where(x => x.Mode == "sample").ToArray();
        Assert.Equal(3, samples.Length);
        Assert.All(samples, m => Assert.Equal(fixedNow, m.SentAt));
        Assert.All(samples, m => Assert.Equal(clock.GetUtcNow(), m.SentAt));

        var rows = Rows(await State(client)).Where(r => r.GetProperty("mode").GetString() == "sample").ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows, r => Assert.Equal(fixedNow, r.GetProperty("sentAt").GetDateTimeOffset()));
    }

    // E2E-F05-2 (L2): advancing the injected clock changes the SentAt recorded on the offline samples.
    [Fact]
    public async Task F05_AdvancingInjectedClockChangesOfflineSampleTimestamp()
    {
        var first = new DateTimeOffset(2026, 3, 1, 8, 30, 0, TimeSpan.Zero);
        var second = first.AddHours(2);
        var clock = new TestClock { Now = first };
        DateTimeOffset firstSent;
        using (var sandbox = new Sandbox())
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock))
        using (var client = Client(host))
        {
            (await client.PostAsJsonAsync("/api/demo", new { })).EnsureSuccessStatusCode();
            firstSent = host.Services.GetRequiredService<Pilot>().Snapshot().Messages
                .First(x => x.Mode == "sample").SentAt;
        }
        Assert.Equal(first, firstSent);

        clock.Now = second;
        using (var sandbox = new Sandbox())
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock))
        using (var client = Client(host))
        {
            (await client.PostAsJsonAsync("/api/demo", new { })).EnsureSuccessStatusCode();
            var samples = host.Services.GetRequiredService<Pilot>().Snapshot().Messages
                .Where(x => x.Mode == "sample").ToArray();
            Assert.Equal(3, samples.Length);
            Assert.All(samples, m => Assert.Equal(second, m.SentAt));
            Assert.NotEqual(firstSent, samples[0].SentAt);
        }
    }
}
