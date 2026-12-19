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
    public void AmbiguousAttachmentStopsImportWithoutChangingSource()
    {
        using var sandbox = new StageSandbox();
        var snapshot = sandbox.Snapshot();
        var original = File.ReadAllBytes(snapshot);
        File.WriteAllText(Path.Combine(sandbox.Root, "synthetic.jpg"), "not the original");
        Assert.Throws<InvalidDataException>(() => LegacyStage.Import(sandbox.Connection, snapshot));
        Assert.Equal(original, File.ReadAllBytes(snapshot));
    }

    private sealed class StageSandbox : IDisposable
    {
        private readonly string admin;
        private readonly string database = "goldsettle_stage_" + Guid.NewGuid().ToString("N");
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "gs-s05-" + Guid.NewGuid().ToString("N"));
        internal string Connection { get; }
        internal StageSandbox()
        {
            var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG"));
            builder.Pooling = false;
            admin = builder.ConnectionString;
            builder.Database = database;
            Connection = builder.ConnectionString;
            Directory.CreateDirectory(Root);
            using var conn = new NpgsqlConnection(admin); conn.Open();
            using var command = new NpgsqlCommand($"CREATE DATABASE {database}", conn); command.ExecuteNonQuery();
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
            using var conn = new NpgsqlConnection(admin); conn.Open();
            using var command = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", conn); command.ExecuteNonQuery();
            Directory.Delete(Root, true);
        }
    }
}
