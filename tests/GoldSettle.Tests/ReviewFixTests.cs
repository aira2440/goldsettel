using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
}
