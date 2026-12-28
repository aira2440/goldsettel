using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

public sealed class StageFactAttribute : FactAttribute
{
    public StageFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG")))
            Skip = "Set GOLDSETTLE_TEST_PG to a disposable PostgreSQL server with CREATE DATABASE access.";
    }
}

public sealed class StageTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [Fact]
    public void UnitsUseCheckedIntegerIrr()
    {
        Assert.Equal(8_000_000_000L, StoreUnits.ToIrr(800_000_000));
        Assert.Equal(800_000_000L, StoreUnits.ToToman(8_000_000_000));
        Assert.Throws<OverflowException>(() => StoreUnits.ToIrr(long.MaxValue));
        Assert.Throws<InvalidDataException>(() => StoreUnits.ToToman(11));
        Assert.Throws<InvalidDataException>(() => LegacyStage.Import("Host=127.0.0.1;Database=production", "not-read"));
    }

    [StageFact]
    public void RepeatImportCrashRollbackAndQuarantine()
    {
        using var sandbox = new StageSandbox();
        var snapshot = sandbox.Snapshot();
        var source = File.ReadAllBytes(snapshot);
        var original = JsonSerializer.Deserialize<PilotState>(source, Json)!;
        Assert.Throws<InvalidOperationException>(() => LegacyStage.Import(sandbox.Connection, snapshot,
            () => throw new InvalidOperationException("synthetic mid-import crash")));
        using (var db = new StoreDb(sandbox.Connection))
        {
            Assert.Empty(db.Checkpoints); Assert.Empty(db.Inbox); Assert.Empty(db.Orders);
            Assert.Empty(db.Entries); Assert.Empty(db.Jobs); Assert.Empty(db.Outbox);
        }
        var first = LegacyStage.Import(sandbox.Connection, snapshot);
        var second = LegacyStage.Import(sandbox.Connection, snapshot);
        Assert.False(first.AlreadyImported); Assert.True(second.AlreadyImported);
        Assert.Equal(first.Counts, second.Counts); Assert.Equal(first.SourceSha256, second.SourceSha256);
        Assert.Equal(first.AttachmentLinksSha256, second.AttachmentLinksSha256);
        using (var db = new StoreDb(sandbox.Connection))
        {
            Assert.Equal(2, db.Customers.Count()); Assert.Single(db.Channels); Assert.Single(db.Members);
            Assert.Equal(4, db.Inbox.Count()); Assert.Single(db.Attachments); Assert.Single(db.Jobs);
            Assert.Single(db.Audit); Assert.Equal(2, db.Outbox.Count());
            Assert.All(db.Outbox, x => { Assert.True(x.Quarantined); Assert.Equal("held", x.Status); });
            var order = Assert.Single(db.Orders); Assert.True(order.Quarantined);
            Assert.Equal(8_000_000_000L, order.AmountIrr); Assert.Equal(3_000_000_000L, order.PaidIrr);
            var entry = Assert.Single(db.Entries); Assert.True(entry.Quarantined); Assert.Equal("00041", entry.Reference);
            Assert.Equal("0012", db.Customers.OrderBy(x => x.Id).First().Id);
            var message = db.Inbox.Single(x => x.Id == 1);
            Assert.Equal(TimeSpan.Zero, message.SentUtc.Offset); Assert.Equal(210, message.OffsetMinutes);
            Assert.Equal("-1201", message.ChatId); Assert.Equal("41", message.MessageId);
            Assert.Equal("19", db.Checkpoints.Single().Cursor); Assert.Empty(db.Updates);
            Assert.Equal(source, Convert.FromBase64String(db.Checkpoints.Single().OriginalSnapshotBase64));
        }
        var preview = LegacyStage.ReadPreview(sandbox.Connection);
        Assert.Equal(original.Orders[0], preview.Orders[0]); Assert.Equal(original.Entries[0], preview.Entries[0]);
        Assert.Equal(500_000_000, preview.Orders[0].Amount - preview.Orders[0].Paid);
        Assert.Equal(source, File.ReadAllBytes(snapshot));
        var restore = Path.Combine(sandbox.Root, "restore.json");
        using (var db = new StoreDb(sandbox.Connection)) File.WriteAllBytes(restore, Convert.FromBase64String(db.Checkpoints.Single().OriginalSnapshotBase64));
        Assert.Equal(source, File.ReadAllBytes(restore));
        // DB-level constraints forbid duplicate source and update keys and orphan analysis jobs.
        using (var db = new StoreDb(sandbox.Connection))
        {
            db.Inbox.Add(new StoreInbox { Id = 99, Channel = "telegram", ChatId = "-1201", MessageId = "41", CustomerId = "0012", SentUtc = DateTimeOffset.UtcNow });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        using (var db = new StoreDb(sandbox.Connection))
        {
            db.Updates.Add(new() { BotId = "007", UpdateId = "0001" }); db.SaveChanges();
        }
        using (var db = new StoreDb(sandbox.Connection))
        {
            db.Updates.Add(new() { BotId = "007", UpdateId = "0001" });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        using (var db = new StoreDb(sandbox.Connection))
        {
            db.Jobs.Add(new() { InboxId = 999 }); Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        File.AppendAllText(snapshot, " ");
        Assert.Throws<InvalidDataException>(() => LegacyStage.Import(sandbox.Connection, snapshot));
    }

    [StageFact]
    public void RuntimeCutoverRestartAndHistoricalGuards()
    {
        using var sandbox = new StageSandbox();
        var snapshot = sandbox.Snapshot(); var original = File.ReadAllBytes(snapshot);
        LegacyStage.Import(sandbox.Connection, snapshot);
        using (var v1 = new StoreDb(sandbox.Connection))
            v1.Database.ExecuteSqlRaw("DROP TABLE goldsettle.\"Revisions\"; ALTER TABLE goldsettle.\"Checkpoints\" DROP COLUMN \"ActivationId\", DROP COLUMN \"SecurityProjection\";");
        var settings = new PilotSettings { DataPath = sandbox.Root, StoreConnection = sandbox.Connection, Staff = [BaselineTests.OwnerAccount] };
        Assert.Throws<PilotException>(() => new Pilot(settings));
        Assert.Throws<PilotException>(() => new Pilot(settings with { ActivateStagedStore = true, Staff = [] }));
        using (var pilot = new Pilot(settings with { ActivateStagedStore = true }))
        {
            Assert.All(pilot.Snapshot().Messages, x => Assert.True(x.Quarantined));
            var binding = Assert.Single(pilot.Snapshot().Bindings);
            Assert.Equal((1, "0012", 101L), (binding.Version, binding.Customer, binding.Actor));
            Assert.Equal(800_000_000L, pilot.Snapshot().Orders[0].Amount);
            Assert.Equal(300_000_000L, pilot.Snapshot().Entries[0].Amount);
            Assert.Throws<PilotException>(() => pilot.QueueInstruction(BaselineTests.OwnerAccount, 1)); Assert.All(pilot.Snapshot().Entries, entry => Assert.True(entry.Quarantined));
            Assert.Throws<PilotException>(() => pilot.SaveLegacyDraft(BaselineTests.OwnerAccount, new(3, "2026-01-15", 10, "DEMO-4821")));
            Assert.Throws<PilotException>(() => pilot.QuestionTarget(4));
            Assert.ThrowsAny<IOException>(() => new Pilot(new PilotSettings { DataPath = sandbox.Root }));
            var job = pilot.NextTelegramJob()!; Assert.Equal(4, job.Message.Id);
            pilot.Analyse(4, "account", "synthetic", null, null, null);
            Assert.Null(pilot.NextTelegramJob());
            var row = pilot.AddIncoming(-1201, 43, 101, "text", "new", DateTimeOffset.UtcNow, null, null, "", null, 19)!;
            Assert.False(row.Quarantined); pilot.UpdateOffset(20);
            pilot.MarkEdited(-1201, 43, 101, 20, "new version"); pilot.UpdateOffset(21);
            pilot.MarkEdited(-1201, 43, 101, 20, "new version");
            Assert.Equal(1, pilot.Snapshot().Messages.Last().Revision);
            Assert.NotNull(pilot.BindPrivate(101, pilot.LinkCode(BaselineTests.OwnerAccount, "12", -1202)));
            Assert.NotNull(pilot.BindPrivate(101, pilot.LinkCode(BaselineTests.OwnerAccount, "21", -2101)));
            var source = pilot.AddIncoming(-1202, 44, 101, "text", "new account", DateTimeOffset.UtcNow, null, null, "", null)!;
            pilot.Analyse(source.Id, "account", "synthetic", null, null, null);
            pilot.SaveLegacyDraft(BaselineTests.OwnerAccount, new(source.Id, "2026-01-15", 800_000_000, "DEMO-4821"));
            Assert.Single(pilot.Snapshot().Orders);
            var order = LegacyOrderFixture.Add(pilot, new(2, "12", "21", "2026-01-15", 800_000_000, 0,
                "DEMO-4821", source.Id, -1202, -2101, SendStatus: "sending", PayerBinding: 1));
            Assert.Equal(800_000_000L, order.Amount);
        }
        Assert.Throws<PilotException>(() => new Pilot(new PilotSettings { DataPath = sandbox.Root }));
        using (var restarted = new Pilot(settings))
        {
            Assert.Single(restarted.Snapshot().ReceiveRequests);
            Assert.Equal(3, restarted.Snapshot().Bindings.Count);
            Assert.Equal(21, restarted.TelegramOffset); Assert.Equal(1, restarted.TelegramQueueCount);
            Assert.Equal(43, restarted.NextTelegramJob()!.Message.MessageId);
            Assert.Equal("unknown", restarted.Snapshot().Orders.Last().SendStatus);
            Assert.Throws<PilotException>(() => restarted.QueueInstruction(BaselineTests.OwnerAccount, restarted.Snapshot().Orders.Last().Id));
            Assert.All(restarted.Snapshot().Entries, entry => Assert.True(entry.Quarantined));
            Assert.Null(restarted.AddIncoming(-1201, 43, 101, "text", "replay", DateTimeOffset.UtcNow, null, null, "", null, 19));
        }
        using var db = new StoreDb(sandbox.Connection);
        Assert.Equal(2, db.Updates.Count()); Assert.Equal(2, db.Revisions.Count());
        Assert.Equal(8_000_000_000L, db.Orders.Single(x=>!x.Quarantined).AmountIrr);
        Assert.Equal("held", db.Outbox.Single(x=>x.BusinessKey=="order:1").Status);
        Assert.Equal("unknown", db.Outbox.Single(x=>x.BusinessKey=="order:2").Status);
        Assert.Equal(original, File.ReadAllBytes(snapshot));
        var recovery = Path.Combine(sandbox.Root, "recovery");
        using (var pilot = new Pilot(settings)) pilot.RollbackTo(recovery);
        Assert.Throws<PilotException>(() => new Pilot(settings));
        using (var rolledBack = new Pilot(new PilotSettings { DataPath = recovery, Staff = [BaselineTests.OwnerAccount] }))
        {
            Assert.Equal(3, rolledBack.Snapshot().Bindings.Count);
            Assert.Equal(21, rolledBack.TelegramOffset); Assert.Equal(1, rolledBack.TelegramQueueCount);
            Assert.Equal("unknown", rolledBack.Snapshot().Orders.Last().SendStatus);
            Assert.Throws<PilotException>(() => rolledBack.QueueInstruction(BaselineTests.OwnerAccount, 1)); Assert.All(rolledBack.Snapshot().Entries, entry => Assert.True(entry.Quarantined));
        }
        Assert.Equal(original, File.ReadAllBytes(snapshot));
    }

    [StageFact]
    public void AmbiguousAttachmentStopsImportWithoutChangingSource()
    {
        using var sandbox = new StageSandbox();
        var snapshot = sandbox.Snapshot();
        var original = File.ReadAllBytes(snapshot);
        File.WriteAllText(Path.Combine(sandbox.Root, "synthetic.jpg"), "not the original");
        Assert.Throws<InvalidDataException>(() => LegacyStage.Import(sandbox.Connection, snapshot));
        Assert.Equal(original, File.ReadAllBytes(snapshot));
    }

    internal sealed class StageSandbox : IDisposable
    {
        // V01 (revision 4.6): a reusable task database goldsettle_stage_task_<task>_<lane> (slot 1) or
        // goldsettle_stage_task_<task>_<lane>_s<n> (slot n>1 for a simultaneous sandbox in the same test),
        // reset to a verified empty baseline before each isolated test. Any name-guard, lease,
        // ownership/isolation or reset failure is recorded and falls back to a fresh disposable
        // goldsettle_stage_<guid> database dropped WITH (FORCE) on Dispose. Test bodies are never wrapped.
        private readonly TaskTestDatabase.Lease lease;
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "gs-s05-" + Guid.NewGuid().ToString("N"));
        internal string Connection => lease.Connection;
        internal string DatabaseName => lease.DatabaseName;
        internal int Slot => lease.Slot;
        internal bool UsedFallback => lease.UsedFallback;
        internal string? FallbackReason => lease.FallbackReason;
        internal StageSandbox()
        {
            lease = TaskTestDatabase.Acquire(Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG") ?? "");
            Directory.CreateDirectory(Root);
        }
        internal string Snapshot()
        {
            var time = DateTimeOffset.Parse("2026-01-15T17:55:00+03:30");
            var file = Path.Combine(Root, "synthetic.jpg"); File.WriteAllText(file, "synthetic image");
            var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            var state = new PilotState { Owner = 101, Bot = 700, Offset = 19 };
            state.Groups.Add(new("0012", -1201, "synthetic", [101]));
            state.Messages.Add(new(1, -1201, 41, 101, "0012", "text", "synthetic", time, "live", "ordered"));
            state.Messages.Add(new(2, 0, 0, 0, "0021", "photo", "synthetic", time, "sample", "booked", "synthetic.jpg", digest, 1));
            state.Messages.Add(new(3, 0, 0, 0, "0021", "photo", "synthetic", time, "sample", "review"));
            state.Messages.Add(new(4, -1201, 42, 101, "0012", "text", "synthetic pending", time, "live", "received"));
            state.Orders.Add(new(1, "0012", "0021", "2026-01-15", 800_000_000, 300_000_000, "DEMO-4821", 1, -1201, null, SendStatus: "sending"));
            state.Entries.Add(new(2, 1, "TESTBANK", "MOCK", "00041", "2026-01-15", 300_000_000, "DEMO-4821", "M-D", "M-C", "0021", "0012", "pending"));
            state.PendingTelegram.Add(new(4, null, "", null)); state.Activity.Add(new(time, "receive", -1201, 42, "synthetic"));
            var path = Path.Combine(Root, "store.json"); File.WriteAllText(path, JsonSerializer.Serialize(state, Json)); return path;
        }
        public void Dispose()
        {
            // Release the slot first, then the lease and (fallback only) the disposable database.
            // A Dispose-time infrastructure failure must never convert a failed test into a pass, so
            // the disposable drop failure is recorded as a warning and the temp root is still cleaned.
            try
            {
                lease.Dispose();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[V01][fallback-drop-failed] db={DatabaseName} error={ex.Message}");
            }
            finally
            {
                try
                {
                    if (Directory.Exists(Root)) Directory.Delete(Root, true);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[V01][root-cleanup-failed] root={Root} error={ex.Message}");
                }
            }
        }
    }
}
