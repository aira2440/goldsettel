using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

// C11M — single active Telegram group per customer enforcement, read-only conflict inspection and
// explicit Owner archive resolution, archive-on-revoke and staging rejection (Q-30 + revised Q-36).
// Synthetic data only; real host/API + disposable PostgreSQL where marked [StageFact].
public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions GsaJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset GsaNow = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");

    private static PilotState GsaClone(PilotState state) =>
        JsonSerializer.Deserialize<PilotState>(JsonSerializer.Serialize(state, GsaJson), GsaJson)!;

    private static void GsaAssertGroupsEqual(IEnumerable<Group> expected, IEnumerable<Group> actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected, GsaJson), JsonSerializer.Serialize(actual, GsaJson));

    private static string GsaStatePath(Sandbox sandbox) => Path.Combine(sandbox.DataPath, "store.json");

    private static void GsaSeekConflictOnState(PilotState state)
    {
        // Customer 12: two active bindings and two group rows.
        state.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow.AddMinutes(1)));
        state.Groups.Add(new Group("12", -1202, "Second Group", [Owner, CustomerSender], new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
        // Customer 21: revoked binding whose group row stayed behind (stale channel row).
        var index = state.Bindings.FindIndex(x => x.ChatId == Group21 && x.Customer == "21");
        state.Bindings[index] = state.Bindings[index] with { RevokedAt = GsaNow.AddMinutes(2) };
    }

    // E2E-C11M-1: binding a second group to a customer with an active group is rejected on every path
    // (panel/legacy link API, direct LinkCode/BindPrivate, ConfirmDiscovery after a race, ObserveDiscovery
    // while bound, StartDiscovery, and directly inside AddBinding); existing binding/group remain unchanged.
    [Fact]
    public async Task C11M_SecondGroupBindingRejectedOnAllPaths()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = GsaNow };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Legacy LinkCode path: exact Q-36 message; no state change.
        var error = Assert.Throws<PilotException>(() => pilot.LinkCode(OwnerAccount, "12", -1202));
        Assert.Equal("این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.", error.Message);
        using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1202" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(error.Message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        var profile12 = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12");
        using (var response = await owner.PostAsJsonAsync($"/api/customers/{profile12.Id}/groups/link", new { chatId = "-1202" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(error.Message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        using (var response = await owner.PostAsJsonAsync($"/api/customers/{profile12.Id}/groups/discovery", new { }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(error.Message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }

        // Fresh customer 0031: a link code issued before another group binds cannot bind a second group later.
        pilot.CreateCustomer(OwnerAccount, CMDraft("0031"));
        var staleCode = pilot.LinkCode(OwnerAccount, "0031", -3101);
        var secondCode = pilot.LinkCode(OwnerAccount, "0031", -3102);
        Assert.NotNull(pilot.BindPrivate(Owner, secondCode));
        Assert.Null(pilot.BindPrivate(Owner, staleCode));
        var error31 = Assert.Throws<PilotException>(() => pilot.LinkCode(OwnerAccount, "0031", -3103));
        Assert.Equal(error.Message, error31.Message);

        // AddBinding is the last line of defense: invoking it directly still rejects a second active group.
        var addBinding = typeof(Pilot).GetMethod("AddBinding", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var direct = Assert.Throws<TargetInvocationException>(() => addBinding.Invoke(pilot, new object[] { "12", -1204L, "Bypass", Owner }));
        Assert.IsType<PilotException>(direct.InnerException);
        Assert.Equal(error.Message, direct.InnerException!.Message);

        // ConfirmDiscovery after a race: discovery observed while the customer was free, then another group binds.
        using (var created = await owner.PostAsJsonAsync("/api/customers", CMDraft("0032", key: Guid.NewGuid())))
        {
            created.EnsureSuccessStatusCode();
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var path = "/api/customers/" + id;
            using var started = await owner.PostAsJsonAsync(path + "/groups/discovery", new { });
            started.EnsureSuccessStatusCode();
            var discovery = await started.Content.ReadFromJsonAsync<JsonElement>();
            var discoveryId = discovery.GetProperty("id").GetGuid();
            var command = discovery.GetProperty("command").GetString()!;
            telegram.Enqueue(Update(1, -3201, 8101, command, sender: Owner));
            await Until(owner, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a => a.GetProperty("kind").GetString() == "group_discovery"));
            Assert.Equal("observed", (await owner.GetFromJsonAsync<JsonElement>(path + "/groups/discovery/" + discoveryId)).GetProperty("state").GetString());
            var code = (await (await owner.PostAsJsonAsync(path + "/groups/link", new { chatId = "-3202" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
            telegram.Enqueue(Update(2, Owner, 8102, "/bind " + code, "private", Owner));
            await Until(owner, s => s.GetProperty("state").GetProperty("groups").EnumerateArray().Any(g => g.GetProperty("customer").GetString() == "0032"));
            using var confirm = await owner.PostAsJsonAsync(path + "/groups/discovery/" + discoveryId + "/confirm", new { });
            Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
            Assert.Equal(error.Message, (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
            Assert.Equal("observed", (await owner.GetFromJsonAsync<JsonElement>(path + "/groups/discovery/" + discoveryId)).GetProperty("state").GetString());
            var after = pilot.Snapshot();
            Assert.DoesNotContain(after.Groups, g => g.ChatId == -3201);
            Assert.DoesNotContain(after.Bindings, b => b.ChatId == -3201);
            Assert.Single(after.Groups, g => g.Customer == "0032" && g.ChatId == -3202);
        }

        // ObserveDiscovery after a race: customer becomes bound before the group /discover update is processed.
        using (var created = await owner.PostAsJsonAsync("/api/customers", CMDraft("0033", key: Guid.NewGuid())))
        {
            created.EnsureSuccessStatusCode();
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var path = "/api/customers/" + id;
            var started = (await (await owner.PostAsJsonAsync(path + "/groups/discovery", new { })).Content.ReadFromJsonAsync<JsonElement>());
            var discoveryId = started.GetProperty("id").GetGuid();
            var command = started.GetProperty("command").GetString()!;
            var code = (await (await owner.PostAsJsonAsync(path + "/groups/link", new { chatId = "-3302" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
            telegram.Enqueue(Update(3, Owner, 8103, "/bind " + code, "private", Owner));
            await Until(owner, s => s.GetProperty("state").GetProperty("groups").EnumerateArray().Any(g => g.GetProperty("customer").GetString() == "0033"));
            telegram.Enqueue(Update(4, -3301, 8104, command, sender: Owner));
            await Until(owner, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a =>
                a.GetProperty("kind").GetString() == "authorization_denied" && a.TryGetProperty("chat", out var chat) && chat.ValueKind == JsonValueKind.Number && chat.GetInt64() == -3301));
            Assert.Equal("pending", (await owner.GetFromJsonAsync<JsonElement>(path + "/groups/discovery/" + discoveryId)).GetProperty("state").GetString());
            Assert.DoesNotContain(pilot.Snapshot().Groups, g => g.ChatId == -3301);
        }

        // Existing active binding/group for customer 12 are unchanged; every rejected chat has no row.
        var final = pilot.Snapshot();
        var active12 = final.Bindings.Where(b => b.Customer == "12" && b.RevokedAt is null).ToArray();
        Assert.Single(active12);
        Assert.Equal((Group12, 1), (active12[0].ChatId, active12[0].Version));
        Assert.Single(final.Groups, g => g.Customer == "12");
        Assert.Equal(Group12, final.Groups.Single(g => g.Customer == "12").ChatId);
        foreach (var chat in new[] { -1202L, -1204L, -3101L, -3103L, -3201L, -3301L })
        {
            Assert.DoesNotContain(final.Groups, g => g.ChatId == chat);
            Assert.DoesNotContain(final.Bindings, b => b.ChatId == chat);
        }
        Assert.Equal(2, final.Groups.Count(g => g.Customer == "21" || g.Customer == "12"));
    }

    // E2E-C11M-2: PostgreSQL ix_channels_customerid stays UNIQUE (model + live index) across startup/restart;
    // RuntimeStore.Save rejects a state with a second group/active binding for one customer with an explicit
    // conflict error listing customer code and chat ids, writes nothing and keeps the writer usable.
    [StageFact]
    public async Task C11M_PostgresUniquenessPreservedAndSaveRejectsSecondGroup()
    {
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner)) { }
        Assert.Equal(21, RuntimeStore.CurrentSchemaVersion);
        Assert.Equal(21, new StoreDb(database.Connection).Checkpoints.Single().SchemaVersion);

        static void AssertUniqueIndex(string connection)
        {
            using var conn = new NpgsqlConnection(connection);
            conn.Open();
            using var command = new NpgsqlCommand(
                "SELECT indexdef FROM pg_indexes WHERE schemaname='goldsettle' AND tablename='Channels' AND indexname='IX_Channels_CustomerId'", conn);
            var definition = (string?)command.ExecuteScalar();
            Assert.NotNull(definition);
            Assert.StartsWith("CREATE UNIQUE INDEX", definition);
            Assert.Contains("IX_Channels_CustomerId", definition);
            using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_indexes WHERE schemaname='goldsettle' AND tablename='Channels' AND indexdef ILIKE '%(\"CustomerId\")%'", conn);
            Assert.Equal(1L, (long)count.ExecuteScalar()!);
            using var db = new StoreDb(connection);
            var entity = db.Model.FindEntityType(typeof(StoreChannel))!;
            var index = entity.GetIndexes().Single(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(StoreChannel.CustomerId) }));
            Assert.True(index.IsUnique);
        }
        AssertUniqueIndex(database.Connection);

        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: false, configuredOwner: Owner))
        {
            var baseline = store.Load();
            Assert.Equal(2, baseline.Groups.Count);
            Assert.Equal(2, baseline.Bindings.Count);
            Assert.Empty(baseline.ArchivedGroups);
            var bad = GsaClone(baseline);
            bad.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow));
            bad.Groups.Add(new Group("12", -1202, "Second Group", [Owner], null));
            var error = Assert.Throws<InvalidDataException>(() => store.Save(bad, sandbox.DataPath));
            Assert.Contains("Single active group per customer violated", error.Message);
            Assert.Contains("customer 12", error.Message);
            Assert.Contains("-1201", error.Message);
            Assert.Contains("-1202", error.Message);
            Assert.True(store.IsReady());
            using var db = new StoreDb(database.Connection);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(new[] { "12", "21" }, db.Channels.Select(c => c.CustomerId).OrderBy(x => x).ToArray());
            var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
            Assert.Equal(2, projection.Groups!.Count);
            Assert.Equal(2, projection.Bindings.Count);
            // A state with only a second active binding (no second group row) is also rejected.
            var badBinding = GsaClone(baseline);
            badBinding.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow));
            var bindingError = Assert.Throws<InvalidDataException>(() => store.Save(badBinding, sandbox.DataPath));
            Assert.Contains("customer 12", bindingError.Message);
            Assert.Contains("-1202", bindingError.Message);
            // The writer is still usable for a valid save after the rejected attempts.
            store.Save(baseline, sandbox.DataPath);
        }

        var clock = new TestClock { Now = GsaNow };
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        {
            Assert.Equal(21, new StoreDb(database.Connection).Checkpoints.Single().SchemaVersion);
            AssertUniqueIndex(database.Connection);
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Equal(2, pilot.Snapshot().Groups.Count);
        }
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        {
            var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(2, db.Channels.Count());
            AssertUniqueIndex(database.Connection);
            Assert.Equal(2, restarted.Services.GetRequiredService<Pilot>().Snapshot().Bindings.Count);
        }
    }

    // E2E-C11M-3 (JSON store): a legacy conflicting state loads without deleting/altering any record;
    // GET /api/groups/conflicts reports exact conflicts and deterministic conflictVersion (Owner only);
    // binding attempts for a conflicted customer return 409 with the conflict payload and no state change.
    [Fact]
    public async Task C11M_LegacyConflictInspectionIsReadOnlyJson()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        var path = GsaStatePath(sandbox);
        var seeded = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), GsaJson)!;
        GsaSeekConflictOnState(seeded);
        File.WriteAllText(path, JsonSerializer.Serialize(seeded, GsaJson));
        var before = File.ReadAllBytes(path);

        var clock = new TestClock { Now = GsaNow };
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock, backgroundWorkers: false);
        // Startup must not rewrite or repair the conflicting records.
        Assert.Equal(before, File.ReadAllBytes(path));
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var loaded = pilot.Snapshot();
        Assert.Equal(seeded.Bindings, loaded.Bindings);
        GsaAssertGroupsEqual(seeded.Groups, loaded.Groups);
        Assert.Empty(loaded.ArchivedGroups);

        var first = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
        var conflicts = first.GetProperty("conflicts").EnumerateArray().Select(x => x.Clone()).ToArray();
        Assert.Equal(3, conflicts.Length);
        var c12 = conflicts.Where(x => x.GetProperty("customerCode").GetString() == "12").ToArray();
        Assert.Equal(new[] { "multi_active_bindings", "multiple_group_rows" }, c12.Select(x => x.GetProperty("type").GetString()).OrderBy(x => x).ToArray());
        Assert.Single(c12.Select(x => x.GetProperty("conflictVersion").GetString()).Distinct());
        var v12 = c12[0].GetProperty("conflictVersion").GetString()!;
        Assert.Matches("^[0-9A-F]{64}$", v12);
        Assert.All(c12, entry =>
        {
            Assert.Equal("12", entry.GetProperty("customerName").GetString());
            Assert.True(entry.GetProperty("blocksNewBinding").GetBoolean());
            var active = entry.GetProperty("activeBindings").EnumerateArray().ToArray();
            Assert.Equal(2, active.Length);
            // Deterministic numeric-ascending chat order: -1202 before -1201.
            Assert.Equal(new[] { "-1202", "-1201" }, active.Select(b => b.GetProperty("chatId").GetString()).ToArray());
            Assert.Equal(new[] { 2, 1 }, active.Select(b => b.GetProperty("version").GetInt32()).ToArray());
            Assert.All(active, b => Assert.Equal("101", b.GetProperty("actor").GetString()));
            Assert.Equal(new[] { "Second Group", "" }, active.Select(b => b.GetProperty("title").GetString()).ToArray());
            var rows = entry.GetProperty("groupRows").EnumerateArray().ToArray();
            Assert.Equal(new[] { "-1202", "-1201" }, rows.Select(r => r.GetProperty("chatId").GetString()).ToArray());
            Assert.Equal(new[] { 2, 1 }, rows.Select(r => r.GetProperty("memberCount").GetInt32()).ToArray());
            Assert.All(rows, r => Assert.True(r.GetProperty("bound").GetBoolean()));
        });
        var c21 = Assert.Single(conflicts, x => x.GetProperty("customerCode").GetString() == "21");
        Assert.Equal("stale_channel_row", c21.GetProperty("type").GetString());
        Assert.Empty(c21.GetProperty("activeBindings").EnumerateArray());
        var staleRows = c21.GetProperty("groupRows").EnumerateArray().ToArray();
        var staleRow = Assert.Single(staleRows);
        Assert.Equal("-2101", staleRow.GetProperty("chatId").GetString());
        Assert.False(staleRow.GetProperty("bound").GetBoolean());
        Assert.Equal(1, staleRow.GetProperty("memberCount").GetInt32());
        Assert.NotEqual(v12, c21.GetProperty("conflictVersion").GetString());
        Assert.True(c21.GetProperty("blocksNewBinding").GetBoolean());
        // Deterministic: a second read returns the identical conflict set and versions.
        var second = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
        Assert.Equal(first.GetProperty("conflicts").GetRawText(), second.GetProperty("conflicts").GetRawText());

        // Unauthenticated 401; non-owner 403 (authorization_denied audit only).
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/groups/conflicts")).StatusCode);
        using var op = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        op.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/groups/conflicts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1203" })).StatusCode);

        // Binding attempts for conflicted customers → 409 with conflict payload, no state change.
        using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1203" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("12", body.GetProperty("conflict").GetProperty("customerCode").GetString());
            Assert.True(body.GetProperty("conflict").GetProperty("blocksNewBinding").GetBoolean());
        }
        using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "21", chatId = "-2102" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("stale_channel_row", body.GetProperty("conflict").GetProperty("type").GetString());
        }
        var after = pilot.Snapshot();
        Assert.Equal(seeded.Bindings, after.Bindings);
        GsaAssertGroupsEqual(seeded.Groups, after.Groups);
        Assert.Empty(after.ArchivedGroups);
        Assert.Contains(after.Activity, a => a.Kind == "authorization_denied");
    }

    // E2E-C11M-3 (PostgreSQL): seeded conflicting projection loads read-only (no record deleted or altered);
    // the conflict report is exact, binding is 409 and non-owner is 403; stored rows are identical afterwards.
    [StageFact]
    public async Task C11M_LegacyConflictInspectionIsReadOnlyPostgres()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner)) { }
        List<StoreChannelRow> channelsBefore;
        BindingVersion[] bindingsBefore;
        Group[] groupsBefore;
        using (var db = new StoreDb(database.Connection))
        {
            var checkpoint = db.Checkpoints.Single();
            Assert.Equal(21, checkpoint.SchemaVersion);
            var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, GsaJson)!;
            var seeded = new PilotState { Bindings = projection.Bindings, Groups = projection.Groups };
            GsaSeekConflictOnState(seeded);
            checkpoint.SecurityProjection = JsonSerializer.Serialize(projection with { Bindings = seeded.Bindings, Groups = seeded.Groups }, GsaJson);
            db.SaveChanges();
            bindingsBefore = seeded.Bindings.ToArray();
            groupsBefore = seeded.Groups.ToArray();
        }
        using (var db = new StoreDb(database.Connection))
            channelsBefore = db.Channels.AsNoTracking().OrderBy(x => x.Id).Select(x => new StoreChannelRow(x.Id, x.CustomerId, x.Title)).ToList();

        var clock = new TestClock { Now = GsaNow };
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock, backgroundWorkers: false))
        {
            using var owner = Client(host);
            using var op = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
            op.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
            var report = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
            var conflicts = report.GetProperty("conflicts").EnumerateArray().Select(x => x.Clone()).ToArray();
            Assert.Equal(3, conflicts.Length);
            Assert.Equal(2, conflicts.Count(x => x.GetProperty("customerCode").GetString() == "12"));
            Assert.Equal("stale_channel_row", conflicts.Single(x => x.GetProperty("customerCode").GetString() == "21").GetProperty("type").GetString());
            Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/groups/conflicts")).StatusCode);
            using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1203" }))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("12", body.GetProperty("conflict").GetProperty("customerCode").GetString());
            }
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Equal(bindingsBefore, pilot.Snapshot().Bindings);
            GsaAssertGroupsEqual(groupsBefore, pilot.Snapshot().Groups);
            Assert.Empty(pilot.Snapshot().ArchivedGroups);
        }

        using (var db = new StoreDb(database.Connection))
        {
            var checkpoint = db.Checkpoints.AsNoTracking().Single();
            Assert.Equal(21, checkpoint.SchemaVersion);
            var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, GsaJson)!;
            Assert.Equal(bindingsBefore, projection.Bindings);
            GsaAssertGroupsEqual(groupsBefore, projection.Groups!);
            Assert.True(projection.ArchivedGroups is null || projection.ArchivedGroups.Count == 0);
            var channelsAfter = db.Channels.AsNoTracking().OrderBy(x => x.Id).Select(x => new StoreChannelRow(x.Id, x.CustomerId, x.Title)).ToList();
            Assert.Equal(channelsBefore, channelsAfter);
        }
    }

    private sealed record StoreChannelRow(string Id, string CustomerId, string Title);

    // E2E-C11M-4: explicit Owner resolution through the real existing Telegram approval channel:
    // stale version 409, incomplete/overlapping sets 400 naming expected sets, acknowledge required,
    // non-owner 403, missing approval 403, success archives full snapshots + audit + Channels removal,
    // repeat rejected safely, archived snapshots survive restart, freed customer can bind a new group.
    [StageFact]
    public async Task C11M_ExplicitResolutionArchivesAndAudits()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner)) { }
        // Seed through the relational projection: customer 12 has two active bindings + two group rows with the
        // Channels slot occupied by the one that will be archived; customer 21 has a stale channel row.
        using (var db = new StoreDb(database.Connection))
        {
            var checkpoint = db.Checkpoints.Single();
            var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, GsaJson)!;
            var state = new PilotState { Bindings = projection.Bindings, Groups = projection.Groups };
            GsaSeekConflictOnState(state);
            checkpoint.SecurityProjection = JsonSerializer.Serialize(projection with { Bindings = state.Bindings, Groups = state.Groups }, GsaJson);
            var members12 = db.Members.Where(m => m.ChannelId == "-1201").ToList();
            db.Members.RemoveRange(members12);
            db.Channels.Remove(db.Channels.Single(c => c.Id == "-1201"));
            db.Channels.Add(new StoreChannel { Id = "-1202", CustomerId = "12", Title = "Second Group" });
            db.Members.Add(new StoreMember { ChannelId = "-1202", UserId = "201" });
            db.SaveChanges();
        }
        var path12 = "/api/groups/conflicts/12/resolve";
        var path21 = "/api/groups/conflicts/21/resolve";
        var clock = new TestClock { Now = GsaNow };
        string v12, v21;
        var fake = new FakeTelegram();
        using (var host = sandbox.Host(fake, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var approver = new StaffApprover(owner, fake);
            using var op = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
            op.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
            var pilot = host.Services.GetRequiredService<Pilot>();
            var report = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
            var conflicts = report.GetProperty("conflicts").EnumerateArray().ToArray();
            v12 = conflicts.First(x => x.GetProperty("customerCode").GetString() == "12").GetProperty("conflictVersion").GetString()!;
            v21 = conflicts.Single(x => x.GetProperty("customerCode").GetString() == "21").GetProperty("conflictVersion").GetString()!;
            var groupsBefore = pilot.Snapshot().Groups.ToArray();
            var bindingsBefore = pilot.Snapshot().Bindings.ToArray();

            // Non-owner 403; missing approval 403 with the exact operation label; no group change.
            var valid12 = new { conflictVersion = v12, keepChatId = "-1201", revokeChatIds = new[] { "-1202" }, archiveChatIds = new[] { "-1202" }, acknowledge = true };
            var body12 = StaffBody(valid12);
            using (var forbidden = await op.SendAsync(new HttpRequestMessage(HttpMethod.Post, path12) { Content = new StringContent(body12, System.Text.Encoding.UTF8, "application/json") }))
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            var challenge = await approver.Start(HttpMethod.Post, path12, valid12);
            Assert.Equal("رفع تعارض اتصال گروه", challenge.Action);
            GsaAssertGroupsEqual(groupsBefore, pilot.Snapshot().Groups);
            Assert.Equal(bindingsBefore, pilot.Snapshot().Bindings);

            // Stale conflict version → 409 with the current conflict; state unchanged.
            var stale = await approver.Status(HttpMethod.Post, path12, new { conflictVersion = new string('0', 64), keepChatId = "-1201", revokeChatIds = new[] { "-1202" }, archiveChatIds = new[] { "-1202" }, acknowledge = true });
            Assert.Equal(HttpStatusCode.Conflict, stale.Status);
            Assert.Contains("\"conflict\"", stale.Text);
            GsaAssertGroupsEqual(groupsBefore, pilot.Snapshot().Groups);

            // Incomplete / overlapping sets → 400 naming the exact expected sets.
            var incomplete = await approver.Status(HttpMethod.Post, path12, new { conflictVersion = v12, keepChatId = "-1201", revokeChatIds = Array.Empty<string>(), archiveChatIds = new[] { "-1202" }, acknowledge = true });
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.Status);
            Assert.Contains("[-1202]", incomplete.Text);
            var overlap = await approver.Status(HttpMethod.Post, path12, new { conflictVersion = v12, keepChatId = "-1201", revokeChatIds = new[] { "-1201", "-1202" }, archiveChatIds = new[] { "-1202" }, acknowledge = true });
            Assert.Equal(HttpStatusCode.BadRequest, overlap.Status);
            Assert.Contains("[-1202]", overlap.Text);
            var wrongArchive = await approver.Status(HttpMethod.Post, path12, new { conflictVersion = v12, keepChatId = "-1201", revokeChatIds = new[] { "-1202" }, archiveChatIds = new[] { "-1201" }, acknowledge = true });
            Assert.Equal(HttpStatusCode.BadRequest, wrongArchive.Status);
            Assert.Contains("[-1202]", wrongArchive.Text);
            var noAck = await approver.Status(HttpMethod.Post, path12, new { conflictVersion = v12, keepChatId = "-1201", revokeChatIds = new[] { "-1202" }, archiveChatIds = new[] { "-1202" }, acknowledge = false });
            Assert.Equal(HttpStatusCode.BadRequest, noAck.Status);
            Assert.Contains("acknowledge", noAck.Text);
            GsaAssertGroupsEqual(groupsBefore, pilot.Snapshot().Groups);
            Assert.Equal(bindingsBefore, pilot.Snapshot().Bindings);
            Assert.Empty(pilot.Snapshot().ArchivedGroups);

            // Success for customer 12 (keep -1201; revoke + archive -1202).
            var resolved12 = await approver.Ok(HttpMethod.Post, path12, valid12);
            Assert.True(resolved12.GetProperty("resolved").GetBoolean());
            Assert.Equal("-1201", resolved12.GetProperty("keepChatId").GetString());
            Assert.Equal(new[] { "-1202" }, resolved12.GetProperty("revokedChatIds").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal(new[] { "-1202" }, resolved12.GetProperty("archivedChatIds").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Empty(resolved12.GetProperty("conflicts").EnumerateArray());
            Assert.Equal("-1201", Assert.Single(resolved12.GetProperty("activeBindings").EnumerateArray()).GetProperty("chatId").GetString());
            Assert.Equal("-1201", Assert.Single(resolved12.GetProperty("groupRows").EnumerateArray()).GetProperty("chatId").GetString());

            var after12 = pilot.Snapshot();
            var archived12 = Assert.Single(after12.ArchivedGroups);
            Assert.Equal("conflict_resolution", archived12.Reason);
            Assert.Equal(Owner, archived12.ArchivedBy);
            Assert.Equal(-2101, after12.Groups.Single(g => g.Customer == "21").ChatId);
            Assert.Equal("Second Group", archived12.Group.Title);
            Assert.Equal(-1202, archived12.Group.ChatId);
            Assert.Equal("12", archived12.Group.Customer);
            Assert.Equal(new long[] { 101, 201 }, archived12.Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Operator, archived12.Group.Roles![102]);
            Assert.Single(after12.Groups, g => g.Customer == "12");
            Assert.Equal(-1201, after12.Groups.Single(g => g.Customer == "12").ChatId);
            Assert.Contains(after12.Bindings, b => b.Customer == "12" && b.ChatId == -1202 && b.Version == 2 && b.RevokedAt is not null);
            var keptBinding = after12.Bindings.Single(b => b.Customer == "12" && b.ChatId == -1201 && b.RevokedAt is null);
            Assert.Equal(1, keptBinding.Version);
            Assert.Contains(after12.Activity, a => a.Kind == "group_conflict_resolved" &&
                a.Outcome == $"actor=101;customer=12;keep=-1201;revoked=-1202;archived=-1202;conflictVersion={v12}");
            Assert.Contains(after12.Activity, a => a.Kind == "group_archived" && a.Chat == -1202 && a.Outcome.Contains("customer=12;reason=conflict_resolution"));

            // Repeat on the resolved customer is rejected safely (no conflict; no new approval effect).
            var repeat = await approver.Status(HttpMethod.Post, path12, valid12);
            Assert.Equal(HttpStatusCode.BadRequest, repeat.Status);
            Assert.Contains("تعارض اتصال گروه فعالی وجود ندارد", repeat.Text);

            // Resolve customer 21 stale row (keep none; archive stale -2101).
            var resolved21 = await approver.Ok(HttpMethod.Post, path21, new { conflictVersion = v21, keepChatId = (string?)null, revokeChatIds = Array.Empty<string>(), archiveChatIds = new[] { "-2101" }, acknowledge = true });
            Assert.True(resolved21.GetProperty("resolved").GetBoolean());
            Assert.Equal(JsonValueKind.Null, resolved21.GetProperty("keepChatId").ValueKind);
            Assert.Empty(resolved21.GetProperty("conflicts").EnumerateArray());
            var after21 = pilot.Snapshot();
            Assert.Equal(2, after21.ArchivedGroups.Count);
            var archived21 = after21.ArchivedGroups.Single(a => a.Group.ChatId == -2101 && a.Group.Customer == "21");
            Assert.Equal("conflict_resolution", archived21.Reason);
            Assert.Equal(Owner, archived21.ArchivedBy);
            Assert.DoesNotContain(after21.Groups, g => g.Customer == "21");
            Assert.Contains(after21.Activity, a => a.Kind == "group_conflict_resolved" &&
                a.Outcome == $"actor=101;customer=21;keep=none;revoked=;archived=-2101;conflictVersion={v21}");
            Assert.Contains(after21.Activity, a => a.Kind == "group_archived" && a.Chat == -2101 && a.Outcome.Contains("customer=21;reason=conflict_resolution"));
            Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts")).GetProperty("conflicts").EnumerateArray());

            // Stored relational state: Channels for 12 = -1201 only; no Channels row for 21.
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Equal(new[] { "-1201" }, db.Channels.AsNoTracking().Select(c => c.Id).OrderBy(x => x).ToArray());
                Assert.Equal("12", db.Channels.AsNoTracking().Single().CustomerId);
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
                Assert.Equal(2, projection.ArchivedGroups!.Count);
                Assert.Contains(projection.ArchivedGroups, a => a.Group.ChatId == -1202 && a.Group.Customer == "12" && a.Reason == "conflict_resolution" && a.Group.Title == "Second Group");
                Assert.Contains(projection.ArchivedGroups, a => a.Group.ChatId == -2101 && a.Group.Customer == "21" && a.Reason == "conflict_resolution");
                Assert.Equal(21, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
            }

            // Freed customer 21 binds a new group after resolution; a second active binding is still rejected;
            // archived rows are never re-bound automatically; customer 12 (kept -1201) rejects a new group.
            using (var link = await owner.PostAsJsonAsync("/api/link", new { customer = "21", chatId = "-2102" }))
            {
                Assert.Equal(HttpStatusCode.OK, link.StatusCode);
                var code = (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
                Assert.NotNull(pilot.BindPrivate(Owner, code!));
            }
            using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "21", chatId = "-2103" }))
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1203" }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal("این مشتری در حال حاضر یک گروه متصل فعال دارد؛ ابتدا اتصال گروه فعلی را قطع کنید.",
                    (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
            }
            var bound = pilot.Snapshot();
            Assert.Equal(new[] { (-2102L, "21", (DateTimeOffset?)null) }, bound.Bindings.Where(b => b.Customer == "21" && b.RevokedAt is null).Select(b => (b.ChatId, b.Customer, b.RevokedAt)).ToArray());
            Assert.DoesNotContain(bound.Groups, g => g.ChatId == -1202 || g.ChatId == -2101);
        }

        // Restart on the same disposable database: archived snapshots, revoked binding history and audit survive.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            Assert.Equal(2, state.ArchivedGroups.Count);
            Assert.Contains(state.ArchivedGroups, a => a.Group.ChatId == -1202 && a.Group.Customer == "12" && a.Group.Title == "Second Group"
                && a.Group.Members.Contains(101) && a.Group.Members.Contains(201) && a.Group.Roles![102] == StaffRole.Operator && a.Reason == "conflict_resolution");
            Assert.Contains(state.ArchivedGroups, a => a.Group.ChatId == -2101 && a.Group.Customer == "21" && a.Reason == "conflict_resolution");
            Assert.Contains(state.Bindings, b => b.ChatId == -1202 && b.Customer == "12" && b.RevokedAt is not null);
            Assert.Contains(state.Bindings, b => b.ChatId == -2101 && b.Customer == "21" && b.RevokedAt is not null);
            Assert.Contains(state.Activity, a => a.Kind == "group_conflict_resolved");
            Assert.Contains(state.Activity, a => a.Kind == "group_archived");
            using var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
            Assert.Equal(new[] { "-1201", "-2102" }, db.Channels.AsNoTracking().Select(c => c.Id).OrderBy(x => x).ToArray());
        }
    }

    // E2E-C11M-5 (PostgreSQL + real host/API): explicit approved disconnect archives the full group snapshot,
    // removes the Channels row, frees the customer slot for a new group and keeps binding/audit history;
    // removing a Channels row without an archive snapshot still throws "Historical row removal prohibited.".
    [StageFact]
    public async Task C11M_RevokeArchivesSnapshotAndFreesSlot()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = GsaNow };
        var fake = new FakeTelegram();
        using (var host = sandbox.Host(fake, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var approver = new StaffApprover(owner, fake);
            var pilot = host.Services.GetRequiredService<Pilot>();
            pilot.Allow(OwnerAccount, Group12, 102, StaffRole.Operator);
            var expectedGroup = pilot.Snapshot().Groups.Single(g => g.ChatId == Group12 && g.Customer == "12");
            Assert.Contains(201L, expectedGroup.Members);
            Assert.Contains(102L, expectedGroup.Members);
            Assert.Equal(StaffRole.Operator, expectedGroup.Roles![102]);

            var revoke = await approver.Status(HttpMethod.Post, "/api/binding/revoke", new { chatId = Group12 });
            Assert.Equal(HttpStatusCode.OK, revoke.Status);
            var after = pilot.Snapshot();
            var binding = after.Bindings.Single(b => b.ChatId == Group12 && b.Version == 1);
            Assert.NotNull(binding.RevokedAt);
            Assert.DoesNotContain(after.Groups, g => g.ChatId == Group12);
            var archived = Assert.Single(after.ArchivedGroups);
            Assert.Equal(expectedGroup.ChatId, archived.Group.ChatId);
            Assert.Equal(expectedGroup.Customer, archived.Group.Customer);
            Assert.Equal(expectedGroup.Title, archived.Group.Title);
            Assert.Equal(expectedGroup.Members, archived.Group.Members);
            Assert.Equal(expectedGroup.Roles!.Keys.OrderBy(x => x), archived.Group.Roles!.Keys.OrderBy(x => x));
            Assert.All(expectedGroup.Roles, pair => Assert.Equal(pair.Value, archived.Group.Roles![pair.Key]));
            Assert.Equal("revoke", archived.Reason);
            Assert.Equal(101, archived.ArchivedBy);
            Assert.Equal(GsaNow, archived.ArchivedAt);
            Assert.Contains(after.Activity, a => a.Kind == "group_revoke" && a.Chat == Group12 && a.Outcome == "actor=101;version=1");
            Assert.Contains(after.Activity, a => a.Kind == "group_archived" && a.Chat == Group12 && a.Outcome.Contains("customer=12;reason=revoke"));
            using (var db = new StoreDb(database.Connection))
            {
                Assert.DoesNotContain(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1201");
                Assert.DoesNotContain(db.Members.AsNoTracking().ToList(), m => m.ChannelId == "-1201");
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
                Assert.DoesNotContain(projection.Groups!, g => g.ChatId == Group12);
                Assert.Contains(projection.ArchivedGroups!, a => a.Group.ChatId == Group12 && a.Reason == "revoke");
            }

            // Slot freed: customer 12 may bind a different group; a second active group is still rejected.
            string code;
            using (var link = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1202" }))
            {
                Assert.Equal(HttpStatusCode.OK, link.StatusCode);
                code = (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
            }
            Assert.NotNull(pilot.BindPrivate(Owner, code!));
            var rebound = pilot.Snapshot();
            var active = Assert.Single(rebound.Bindings, b => b.Customer == "12" && b.RevokedAt is null);
            Assert.Equal((-1202L, 1), (active.ChatId, active.Version));
            Assert.Equal(-1202, rebound.Groups.Single(g => g.Customer == "12").ChatId);
            using (var response = await owner.PostAsJsonAsync("/api/link", new { customer = "12", chatId = "-1203" }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Contains("این مشتری در حال حاضر یک گروه متصل فعال دارد", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
            }
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Contains(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1202" && c.CustomerId == "12");
                Assert.DoesNotContain(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1201");
            }
        }

        // Direct store guard: removing a Channels row without a matching ArchivedGroups snapshot still throws;
        // removal with the archive snapshot in the same saved state is permitted.
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: false, configuredOwner: Owner))
        {
            var state = store.Load();
            var bad = GsaClone(state);
            bad.Groups.RemoveAll(g => g.ChatId == -1202 && g.Customer == "12");
            var error = Assert.Throws<InvalidDataException>(() => store.Save(bad, sandbox.DataPath));
            Assert.Equal("Historical row removal prohibited.", error.Message);
            using (var db = new StoreDb(database.Connection))
                Assert.Contains(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1202" && c.CustomerId == "12");

            var good = GsaClone(state);
            var group = good.Groups.Single(g => g.ChatId == -1202 && g.Customer == "12");
            good.Groups.Remove(group);
            var bindingIndex = good.Bindings.FindIndex(b => b.ChatId == -1202 && b.Customer == "12" && b.RevokedAt is null);
            good.Bindings[bindingIndex] = good.Bindings[bindingIndex] with { RevokedAt = GsaNow.AddMinutes(5) };
            good.ArchivedGroups.Add(new ArchivedGroup(Guid.NewGuid(), group, GsaNow.AddMinutes(5), Owner, "revoke"));
            store.Save(good, sandbox.DataPath);
            using (var db = new StoreDb(database.Connection))
            {
                Assert.DoesNotContain(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1202");
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
                Assert.Contains(projection.ArchivedGroups!, a => a.Group.ChatId == -1201 && a.Reason == "revoke");
                Assert.Contains(projection.ArchivedGroups!, a => a.Group.ChatId == -1202 && a.Reason == "revoke");
                Assert.DoesNotContain(projection.Groups!, g => g.Customer == "12");
            }
        }
    }

    // E2E-C11M-5 edge (JSON store): a Revoke whose group row is already missing is refused when nothing was
    // archived (inconsistent) and is idempotent (no duplicate archive snapshot) when the archive already exists.
    [Fact]
    public void C11M_RevokeMissingGroupIsInconsistentOrIdempotent()
    {
        var brokenDir = Path.Combine(Path.GetTempPath(), "goldsettle-c11m-broken-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(brokenDir);
        try
        {
            var state = new PilotState { Owner = Owner, Bot = 700, Offset = 0 };
            state.Bindings.Add(new BindingVersion(Group12, "12", 1, Owner, GsaNow));
            File.WriteAllText(Path.Combine(brokenDir, "store.json"), JsonSerializer.Serialize(state, GsaJson));
            // An active binding without a group row or archived snapshot is an unsafe shape: startup fails
            // closed (no auto-repair); the stored file is untouched.
            var before = File.ReadAllBytes(Path.Combine(brokenDir, "store.json"));
            var error = Assert.Throws<PilotException>(() => new Pilot(new PilotSettings { DataPath = brokenDir, Staff = [OwnerAccount] }));
            Assert.Contains("Unsafe group state", error.Message);
            Assert.Contains("-1201", error.Message);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(brokenDir, "store.json")));
        }
        finally { Directory.Delete(brokenDir, true); }

        var idempotentDir = Path.Combine(Path.GetTempPath(), "goldsettle-c11m-idem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(idempotentDir);
        try
        {
            var snapshot = new Group("12", Group12, "Archived Before", [201], null);
            var state = new PilotState { Owner = Owner, Bot = 700, Offset = 0 };
            state.Bindings.Add(new BindingVersion(Group12, "12", 1, Owner, GsaNow));
            state.ArchivedGroups.Add(new ArchivedGroup(Guid.NewGuid(), snapshot, GsaNow.AddMinutes(-1), Owner, "revoke"));
            File.WriteAllText(Path.Combine(idempotentDir, "store.json"), JsonSerializer.Serialize(state, GsaJson));
            using var pilot = new Pilot(new PilotSettings { DataPath = idempotentDir, Staff = [OwnerAccount] });
            pilot.Revoke(OwnerAccount, Group12);
            var after = pilot.Snapshot();
            Assert.NotNull(Assert.Single(after.Bindings).RevokedAt);
            var archive = Assert.Single(after.ArchivedGroups);
            Assert.Equal("Archived Before", archive.Group.Title);
            Assert.Contains(after.Activity, a => a.Kind == "group_revoke");
            Assert.DoesNotContain(after.Activity, a => a.Kind == "group_archived");
        }
        finally { Directory.Delete(idempotentDir, true); }
    }

    // E2E-C11F-1 (L2 real host/API + disposable PostgreSQL, A01): bind → revoke → rebind the same chat to the
    // same customer (panel path after re-observation) → revoke yields two full snapshots with distinct Ids and
    // their own members/roles/title, both binding versions revoked, two group_archived audit rows; survives restart.
    [StageFact]
    public async Task C11M_RevokeArchivesEveryBindingLifecycleSnapshot()
    {
        using var sandbox = new Sandbox(additionalStaff:
        [
            Account(102, StaffRole.Operator, new string('b', 64)),
            Account(103, StaffRole.Accountant, new string('c', 64))
        ]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = GsaNow };
        var fake = new FakeTelegram();
        Guid firstSnapshotId, secondSnapshotId;
        using (var host = sandbox.Host(fake, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            long update = 0;
            async Task<HttpResponseMessage> Approved(HttpMethod method, string path, object payload)
            {
                var body = StaffBody(payload);
                var challenge = await CMApprovalStart(owner, path, body, method);
                await CMApprovalConfirm(owner, fake, challenge, ++update);
                return await CMApprovalRequest(owner, path, body, challenge.Id, method);
            }
            async Task<JsonElement> ApprovedOk(HttpMethod method, string path, object payload)
            {
                using var response = await Approved(method, path, payload);
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.IsSuccessStatusCode, $"{method} {path} -> {(int)response.StatusCode} {text}");
                return JsonDocument.Parse(text).RootElement.Clone();
            }

            // Lifecycle 1: seeded binding -1201 v1 (sender 201); grant Operator to 102.
            pilot.Allow(OwnerAccount, Group12, 102, StaffRole.Operator);
            var before1 = pilot.Snapshot();
            var seeded = Assert.Single(before1.Bindings, b => b.ChatId == Group12 && b.Customer == "12" && b.RevokedAt is null);
            Assert.Equal(1, seeded.Version);
            var expected1 = before1.Groups.Single(g => g.ChatId == Group12 && g.Customer == "12");
            Assert.Equal("", expected1.Title);
            Assert.Equal(new long[] { 102, 201 }, expected1.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Operator, expected1.Roles![102]);
            Assert.Single(expected1.Roles);

            using (var revoke1 = await Approved(HttpMethod.Post, "/api/binding/revoke", new { chatId = Group12 }))
                Assert.Equal(HttpStatusCode.OK, revoke1.StatusCode);
            var after1 = pilot.Snapshot();
            Assert.NotNull(after1.Bindings.Single(b => b.ChatId == Group12 && b.Version == 1).RevokedAt);
            Assert.DoesNotContain(after1.Groups, g => g.ChatId == Group12);
            var archived1 = Assert.Single(after1.ArchivedGroups);
            firstSnapshotId = archived1.Id;
            Assert.Equal("revoke", archived1.Reason);
            Assert.Equal(Owner, archived1.ArchivedBy);
            Assert.Equal(GsaNow, archived1.ArchivedAt);
            Assert.Equal(Group12, archived1.Group.ChatId);
            Assert.Equal("12", archived1.Group.Customer);
            Assert.Equal(expected1.Title, archived1.Group.Title);
            Assert.Equal(expected1.Members.OrderBy(x => x), archived1.Group.Members.OrderBy(x => x));
            Assert.Equal(StaffRole.Operator, archived1.Group.Roles![102]);
            Assert.Single(archived1.Group.Roles);
            Assert.Contains(after1.Activity, a => a.Kind == "group_archived" && a.Chat == Group12 &&
                a.Outcome == $"actor=101;customer=12;reason=revoke;archive={firstSnapshotId:D}");

            // Re-observed as member after the disconnect; the observed chat title becomes lifecycle 2's title.
            fake.Enqueue(MemberMyChatUpdate(++update, Group12, 999, "member"));
            await WaitForObserved(pilot, x => x.ChatId == Group12 && x.Title == "Synthetic" && x.CurrentlyMember, "re-observed -1201");

            // Rebind the same chat to the same customer via the existing panel path (independent approval).
            var profile12 = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "12");
            var rebound = await ApprovedOk(HttpMethod.Post, "/api/groups/-1201/binding", new { customerId = profile12.Id });
            Assert.Equal("-1201", rebound.GetProperty("chatId").GetString());
            Assert.Equal("12", rebound.GetProperty("customerCode").GetString());
            Assert.Equal("bound", rebound.GetProperty("state").GetString());
            var afterBind = pilot.Snapshot();
            var binding2 = Assert.Single(afterBind.Bindings, b => b.ChatId == Group12 && b.RevokedAt is null);
            Assert.Equal((Group12, "12", 2), (binding2.ChatId, binding2.Customer, binding2.Version));
            Assert.Single(afterBind.Groups, g => g.ChatId == Group12 && g.Customer == "12");
            Assert.Single(afterBind.ArchivedGroups);

            // Lifecycle 2: Accountant 103 and a changed customer sender 202; clock moves so archive times differ.
            pilot.Allow(OwnerAccount, Group12, 103, StaffRole.Accountant);
            pilot.SetCustomerSender(OwnerAccount, Group12, 202, true);
            clock.Now = GsaNow.AddMinutes(30);
            var expected2 = pilot.Snapshot().Groups.Single(g => g.ChatId == Group12 && g.Customer == "12");
            Assert.Equal("Synthetic", expected2.Title);
            Assert.Equal(new long[] { 103, 202 }, expected2.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, expected2.Roles![103]);
            Assert.Single(expected2.Roles);

            using (var revoke2 = await Approved(HttpMethod.Post, "/api/binding/revoke", new { chatId = Group12 }))
                Assert.Equal(HttpStatusCode.OK, revoke2.StatusCode);
            var after2 = pilot.Snapshot();
            var snapshots = after2.ArchivedGroups.Where(a => a.Group.ChatId == Group12 && a.Group.Customer == "12")
                .OrderBy(a => a.ArchivedAt).ToArray();
            Assert.Equal(2, snapshots.Length);
            Assert.Equal(firstSnapshotId, snapshots[0].Id);
            secondSnapshotId = snapshots[1].Id;
            Assert.NotEqual(firstSnapshotId, secondSnapshotId);
            // Snapshot #1 is untouched (append-only).
            Assert.Equal("revoke", snapshots[0].Reason);
            Assert.Equal(GsaNow, snapshots[0].ArchivedAt);
            Assert.Equal(expected1.Title, snapshots[0].Group.Title);
            Assert.Equal(expected1.Members.OrderBy(x => x), snapshots[0].Group.Members.OrderBy(x => x));
            Assert.Equal(StaffRole.Operator, snapshots[0].Group.Roles![102]);
            // Snapshot #2 carries its own lifecycle title/members/roles.
            Assert.Equal("revoke", snapshots[1].Reason);
            Assert.Equal(Owner, snapshots[1].ArchivedBy);
            Assert.Equal(GsaNow.AddMinutes(30), snapshots[1].ArchivedAt);
            Assert.Equal(expected2.Title, snapshots[1].Group.Title);
            Assert.Equal(expected2.Members.OrderBy(x => x), snapshots[1].Group.Members.OrderBy(x => x));
            Assert.Equal(StaffRole.Accountant, snapshots[1].Group.Roles![103]);
            Assert.Single(snapshots[1].Group.Roles!);
            Assert.NotEqual(snapshots[0].Group.Title, snapshots[1].Group.Title);
            Assert.NotEqual(snapshots[0].Group.Members.OrderBy(x => x), snapshots[1].Group.Members.OrderBy(x => x));
            Assert.NotEqual(snapshots[0].Group.Roles!.Keys.OrderBy(x => x), snapshots[1].Group.Roles!.Keys.OrderBy(x => x));

            // Both binding versions revoked; no live group row remains for chat -1201.
            var bindings12 = after2.Bindings.Where(b => b.ChatId == Group12 && b.Customer == "12").OrderBy(b => b.Version).ToArray();
            Assert.Equal(new[] { 1, 2 }, bindings12.Select(b => b.Version).ToArray());
            Assert.All(bindings12, b => Assert.NotNull(b.RevokedAt));
            Assert.DoesNotContain(after2.Bindings, b => b.ChatId == Group12 && b.RevokedAt is null);
            Assert.DoesNotContain(after2.Groups, g => g.ChatId == Group12);
            var archivedAudits = after2.Activity.Where(a => a.Kind == "group_archived" && a.Chat == Group12).ToArray();
            Assert.Equal(2, archivedAudits.Length);
            Assert.Contains(archivedAudits, a => a.Outcome == $"actor=101;customer=12;reason=revoke;archive={firstSnapshotId:D}");
            Assert.Contains(archivedAudits, a => a.Outcome == $"actor=101;customer=12;reason=revoke;archive={secondSnapshotId:D}");
            Assert.Contains(after2.Activity, a => a.Kind == "group_revoke" && a.Chat == Group12 && a.Outcome == "actor=101;version=1");
            Assert.Contains(after2.Activity, a => a.Kind == "group_revoke" && a.Chat == Group12 && a.Outcome == "actor=101;version=2");
            Assert.Empty(after2.Orders);
            Assert.Empty(after2.Entries);
            using (var db = new StoreDb(database.Connection))
            {
                Assert.DoesNotContain(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1201");
                Assert.DoesNotContain(db.Members.AsNoTracking().ToList(), m => m.ChannelId == "-1201");
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
                Assert.Equal(2, projection.ArchivedGroups!.Count(a => a.Group.ChatId == Group12 && a.Group.Customer == "12" && a.Reason == "revoke"));
            }
        }

        // Restart on the same disposable database: both snapshots, binding history and audit survive.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            var snapshots = state.ArchivedGroups.Where(a => a.Group.ChatId == Group12 && a.Group.Customer == "12")
                .OrderBy(a => a.ArchivedAt).ToArray();
            Assert.Equal(2, snapshots.Length);
            Assert.Equal(firstSnapshotId, snapshots[0].Id);
            Assert.Equal(secondSnapshotId, snapshots[1].Id);
            Assert.Equal("", snapshots[0].Group.Title);
            Assert.Equal(new long[] { 102, 201 }, snapshots[0].Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Operator, snapshots[0].Group.Roles![102]);
            Assert.Equal("Synthetic", snapshots[1].Group.Title);
            Assert.Equal(new long[] { 103, 202 }, snapshots[1].Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, snapshots[1].Group.Roles![103]);
            Assert.All(new[] { 1, 2 }, version =>
                Assert.NotNull(state.Bindings.Single(b => b.ChatId == Group12 && b.Customer == "12" && b.Version == version).RevokedAt));
            Assert.Equal(2, state.Activity.Count(a => a.Kind == "group_archived" && a.Chat == Group12));
            using var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
            Assert.DoesNotContain(db.Channels.AsNoTracking().ToList(), c => c.Id == "-1201");
        }
    }

    // E2E-C11F-2 (L2 real host/API + disposable PostgreSQL, A01): conflict resolution always archives every
    // removed live Group row again, even when an older snapshot with the same chat/customer/title exists.
    [StageFact]
    public async Task C11M_ResolveConflictArchivesRepeatedLifecycleSnapshot()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner)) { }
        var priorId = Guid.NewGuid();
        using (var db = new StoreDb(database.Connection))
        {
            var checkpoint = db.Checkpoints.Single();
            var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, GsaJson)!;
            var state = new PilotState { Bindings = projection.Bindings, Groups = projection.Groups, ArchivedGroups = projection.ArchivedGroups ?? [] };
            // Customer 12: second active binding + live group row with the same chat/customer/title as the
            // prior archived lifecycle, but its own members/roles.
            state.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow.AddMinutes(1)));
            state.Groups.Add(new Group("12", -1202, "Repeated Group", [Owner, CustomerSender, 102],
                new Dictionary<long, StaffRole> { [102] = StaffRole.Accountant }));
            state.ArchivedGroups.Add(new ArchivedGroup(priorId, new Group("12", -1202, "Repeated Group", [Owner, 202],
                new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }), GsaNow.AddDays(-1), Owner, "revoke"));
            checkpoint.SecurityProjection = JsonSerializer.Serialize(projection with
            {
                Bindings = state.Bindings, Groups = state.Groups, ArchivedGroups = state.ArchivedGroups
            }, GsaJson);
            db.SaveChanges();
        }

        var clock = new TestClock { Now = GsaNow };
        var fake = new FakeTelegram();
        Guid freshId;
        using (var host = sandbox.Host(fake, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var approver = new StaffApprover(owner, fake);
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Single(pilot.Snapshot().ArchivedGroups, a => a.Id == priorId);
            var report = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
            var conflict12 = report.GetProperty("conflicts").EnumerateArray().First(x => x.GetProperty("customerCode").GetString() == "12");
            var v12 = conflict12.GetProperty("conflictVersion").GetString()!;
            var liveRow = pilot.Snapshot().Groups.Single(g => g.ChatId == -1202 && g.Customer == "12");
            Assert.Equal("Repeated Group", liveRow.Title);

            var resolved = await approver.Ok(HttpMethod.Post, "/api/groups/conflicts/12/resolve", new
            {
                conflictVersion = v12, keepChatId = "-1201", revokeChatIds = new[] { "-1202" },
                archiveChatIds = new[] { "-1202" }, acknowledge = true
            });
            Assert.True(resolved.GetProperty("resolved").GetBoolean());
            Assert.Equal(new[] { "-1202" }, resolved.GetProperty("archivedChatIds").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Empty(resolved.GetProperty("conflicts").EnumerateArray());

            var after = pilot.Snapshot();
            Assert.Equal(2, after.ArchivedGroups.Count);
            var archivedPrior = after.ArchivedGroups.Single(a => a.Id == priorId);
            Assert.Equal("revoke", archivedPrior.Reason);
            Assert.Equal("Repeated Group", archivedPrior.Group.Title);
            Assert.Equal(new long[] { 101, 202 }, archivedPrior.Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Operator, archivedPrior.Group.Roles![102]);
            var fresh = Assert.Single(after.ArchivedGroups, a => a.Id != priorId);
            freshId = fresh.Id;
            Assert.Equal("conflict_resolution", fresh.Reason);
            Assert.Equal(Owner, fresh.ArchivedBy);
            Assert.Equal(GsaNow, fresh.ArchivedAt);
            Assert.Equal(-1202, fresh.Group.ChatId);
            Assert.Equal("12", fresh.Group.Customer);
            Assert.Equal("Repeated Group", fresh.Group.Title);
            Assert.Equal(liveRow.Members.OrderBy(x => x).ToArray(), fresh.Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, fresh.Group.Roles![102]);
            Assert.Single(fresh.Group.Roles);
            Assert.DoesNotContain(after.Groups, g => g.ChatId == -1202);
            Assert.Single(after.Groups, g => g.Customer == "12" && g.ChatId == -1201);
            Assert.Contains(after.Bindings, b => b.ChatId == -1202 && b.Customer == "12" && b.Version == 2 && b.RevokedAt is not null);
            Assert.Contains(after.Activity, a => a.Kind == "group_archived" && a.Chat == -1202 &&
                a.Outcome == $"actor=101;customer=12;reason=conflict_resolution;archive={freshId:D}");
            Assert.Contains(after.Activity, a => a.Kind == "group_conflict_resolved" &&
                a.Outcome == $"actor=101;customer=12;keep=-1201;revoked=-1202;archived=-1202;conflictVersion={v12}");
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Equal(new[] { "-1201", "-2101" }, db.Channels.AsNoTracking().Select(c => c.Id).OrderBy(x => x).ToArray());
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
                Assert.Equal(2, projection.ArchivedGroups!.Count);
                Assert.Contains(projection.ArchivedGroups, a => a.Id == priorId && a.Reason == "revoke" && a.Group.ChatId == -1202);
                Assert.Contains(projection.ArchivedGroups, a => a.Id == freshId && a.Reason == "conflict_resolution" && a.Group.ChatId == -1202);
                Assert.Equal(21, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
            }
        }

        // Restart on the same disposable database: both lifecycle snapshots survive append-only.
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: false, clock: clock))
        {
            var state = restarted.Services.GetRequiredService<Pilot>().Snapshot();
            Assert.Equal(2, state.ArchivedGroups.Count);
            Assert.Equal(2, state.ArchivedGroups.Count(a => a.Group.ChatId == -1202 && a.Group.Customer == "12" && a.Group.Title == "Repeated Group"));
            Assert.Single(state.ArchivedGroups, a => a.Id == priorId && a.Reason == "revoke");
            var fresh = Assert.Single(state.ArchivedGroups, a => a.Reason == "conflict_resolution");
            Assert.Equal(freshId, fresh.Id);
            Assert.Equal(new long[] { 101, 102, 201 }, fresh.Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, fresh.Group.Roles![102]);
            Assert.Contains(state.Bindings, b => b.ChatId == -1202 && b.Customer == "12" && b.Version == 2 && b.RevokedAt is not null);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
        }
    }

    // E2E-C11M-6: legacy staging rejects a multi-group snapshot with an explicit InvalidDataException listing
    // customer codes/chat ids and inserts zero rows; a fresh staging database keeps UNIQUE
    // IX_Channels_CustomerId; schema 19 (no archivedGroups) → 20 upgrade preserves rows and loads empty archives.
    [StageFact]
    public async Task C11M_StagingRejectsConflictsAndSchemaUpgradePreservesRows()
    {
        using var staging = new StageTests.StageSandbox();
        var root = Path.Combine(Path.GetTempPath(), "goldsettle-c11m-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var conflicting = new PilotState { Owner = Owner, Bot = 700, Offset = 0 };
            conflicting.Groups.Add(new Group("12", -1201, "Group A", [Owner]));
            conflicting.Groups.Add(new Group("12", -1202, "Group B", [Owner]));
            conflicting.Bindings.Add(new BindingVersion(-1201, "12", 1, Owner, GsaNow));
            conflicting.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow.AddMinutes(1)));
            var conflictingPath = Path.Combine(root, "multi-group.json");
            File.WriteAllText(conflictingPath, JsonSerializer.Serialize(conflicting, GsaJson));
            var error = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(staging.Connection, conflictingPath));
            Assert.Contains("single active group per customer", error.Message);
            Assert.Contains("customer 12", error.Message);
            Assert.Contains("-1201", error.Message);
            Assert.Contains("-1202", error.Message);
            using (var db = new StoreDb(staging.Connection))
            {
                Assert.Empty(db.Checkpoints);
                Assert.Empty(db.Customers);
                Assert.Empty(db.Channels);
                Assert.Empty(db.Members);
                Assert.Empty(db.Inbox);
                Assert.Empty(db.Orders);
                Assert.Empty(db.Entries);
                Assert.Empty(db.Audit);
                Assert.Empty(db.Jobs);
                Assert.Empty(db.Outbox);
            }

            // A conflicting-only-bindings snapshot (two active bindings, single group row) is also rejected.
            var bindingConflict = new PilotState { Owner = Owner, Bot = 700, Offset = 0 };
            bindingConflict.Groups.Add(new Group("12", -1201, "Group A", [Owner]));
            bindingConflict.Bindings.Add(new BindingVersion(-1201, "12", 1, Owner, GsaNow));
            bindingConflict.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow.AddMinutes(1)));
            var bindingPath = Path.Combine(root, "binding-conflict.json");
            File.WriteAllText(bindingPath, JsonSerializer.Serialize(bindingConflict, GsaJson));
            var bindingError = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(staging.Connection, bindingPath));
            Assert.Contains("customer 12", bindingError.Message);
            Assert.Contains("-1202", bindingError.Message);
            using (var db = new StoreDb(staging.Connection))
            {
                Assert.Empty(db.Checkpoints);
                Assert.Empty(db.Channels);
                Assert.Empty(db.Customers);
            }

            // A single-group snapshot still stages and keeps the UNIQUE index in the fresh staging database.
            var single = new PilotState { Owner = Owner, Bot = 700, Offset = 0 };
            single.Groups.Add(new Group("12", -1201, "Group A", [Owner, 201]));
            single.Bindings.Add(new BindingVersion(-1201, "12", 1, Owner, GsaNow));
            var singlePath = Path.Combine(root, "single-group.json");
            File.WriteAllText(singlePath, JsonSerializer.Serialize(single, GsaJson));
            var result = LegacyStage.Import(staging.Connection, singlePath);
            Assert.False(result.AlreadyImported);
            using (var db = new StoreDb(staging.Connection))
            {
                Assert.Equal(21, RuntimeStore.CurrentSchemaVersion);
                Assert.Equal(21, db.Checkpoints.Single().SchemaVersion);
                Assert.Single(db.Channels);
                Assert.Equal("12", db.Channels.Single().CustomerId);
                var projection = JsonSerializer.Deserialize<SecurityProjection>(db.Checkpoints.Single().SecurityProjection!, GsaJson)!;
                Assert.True(projection.ArchivedGroups is null || projection.ArchivedGroups.Count == 0);
            }
            using (var conn = new NpgsqlConnection(staging.Connection))
            {
                conn.Open();
                using var command = new NpgsqlCommand(
                    "SELECT indexdef FROM pg_indexes WHERE schemaname='goldsettle' AND tablename='Channels' AND indexname='IX_Channels_CustomerId'", conn);
                var definition = (string?)command.ExecuteScalar();
                Assert.NotNull(definition);
                Assert.StartsWith("CREATE UNIQUE INDEX", definition);
            }
        }
        finally { Directory.Delete(root, true); }

        // Schema 19 (pre-archivedGroups) → 20 upgrade preserves rows; old projections load with empty archives.
        using var sandbox = new Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = GsaNow };
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Equal(21, RuntimeStore.CurrentSchemaVersion);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.Single().SchemaVersion);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"archivedGroups\"", projection);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(2, db.Customers.Count());
        }
        using (var db = new StoreDb(database.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 19,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'archivedGroups')::text;
                """);
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false))
        {
            var state = restarted.Services.GetRequiredService<Pilot>().Snapshot();
            Assert.Empty(state.ArchivedGroups);
            Assert.Equal(2, state.Groups.Count);
            Assert.Equal(2, state.Bindings.Count);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(21, db.Checkpoints.Single().SchemaVersion);
            Assert.Contains("\"archivedGroups\"", db.Checkpoints.Single().SecurityProjection!);
            Assert.Equal(2, db.Channels.Count());
            Assert.Equal(2, db.Customers.Count());
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
        }
    }

    // C11G (A03, pure): ConflictVersion hashes exact sorted member ids and sorted (user=role) pairs inside
    // unambiguous [ ] lists with a length-prefixed title, so a same-count member swap or role value change
    // changes the version, identical content is stable regardless of list order, and delimiters inside a
    // title cannot imitate another row / field (delimiter collision).
    [Fact]
    public void C11G_ConflictVersionHashesExactMembersAndRoles()
    {
        var types = new[] { "multi_active_bindings", "multiple_group_rows" };
        static PilotState With(params Group[] rows) => new() { Groups = rows.ToList() };
        static Group Row(string title, long[] members, Dictionary<long, StaffRole>? roles = null) =>
            new("12", -1202, title, members.ToList(), roles);

        var baseline = With(Row("Second Group", [101, 201, 102], new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
        var v = GroupRules.ConflictVersion(baseline, "12", types);
        Assert.Matches("^[0-9A-F]{64}$", v);

        // Deterministic: a fresh identical state with the same members in another list order has the same hash.
        var same = With(new Group("12", -1202, "Second Group", [102, 101, 201],
            new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
        Assert.Equal(v, GroupRules.ConflictVersion(same, "12", types));

        // Same member count (3) and role count (1): a swapped member id changes the version.
        var swapped = With(Row("Second Group", [101, 203, 102], new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
        Assert.Equal(baseline.Groups[0].Members.Count, swapped.Groups[0].Members.Count);
        Assert.Equal(baseline.Groups[0].Roles!.Count, swapped.Groups[0].Roles!.Count);
        Assert.NotEqual(v, GroupRules.ConflictVersion(swapped, "12", types));

        // Same member and role counts: role value Operator -> Accountant changes the version.
        var roleChanged = With(Row("Second Group", [101, 201, 102], new Dictionary<long, StaffRole> { [102] = StaffRole.Accountant }));
        Assert.Equal(baseline.Groups[0].Members.Count, roleChanged.Groups[0].Members.Count);
        Assert.Equal(baseline.Groups[0].Roles!.Count, roleChanged.Groups[0].Roles!.Count);
        Assert.NotEqual(v, GroupRules.ConflictVersion(roleChanged, "12", types));

        // Same member list and role count: the role holder moved to another member id changes the version.
        var roleHolderChanged = With(Row("Second Group", [101, 201, 102], new Dictionary<long, StaffRole> { [103] = StaffRole.Operator }));
        Assert.NotEqual(v, GroupRules.ConflictVersion(roleHolderChanged, "12", types));

        // Delimiter collision closed: without the title length prefix, the single row
        // title "T:[101]:[]|-1202:U" + members [102] renders the same text as the two rows
        // ("T", members [101]) + ("U", members [102]); the length-prefixed hash must differ.
        var oneRow = With(new Group("12", -1202, "T:[101]:[]|-1202:U", [102], null));
        var twoRows = With(new Group("12", -1202, "T", [101], null), new Group("12", -1202, "U", [102], null));
        Assert.NotEqual(GroupRules.ConflictVersion(oneRow, "12", types), GroupRules.ConflictVersion(twoRows, "12", types));

        // A title change alone changes the version.
        var retitled = With(Row("Renamed Group", [101, 201, 102], new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
        Assert.NotEqual(v, GroupRules.ConflictVersion(retitled, "12", types));
    }

    // E2E-C11G-1/2/3 (L2 real host/API + disposable PostgreSQL, A03): conflictVersion is a stale-state token
    // over the exact conflicting state. With a customer-12 conflict, a member swap that keeps counts equal
    // and a role value change that keeps counts equal each change the version; resolving with the old
    // version returns the existing 409 and changes nothing; unchanged state keeps the same version and
    // resolves as before.
    [StageFact]
    public async Task C11G_MemberSwapAndRoleChangeInvalidateConflictVersion()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(102, StaffRole.Operator, new string('b', 64))]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var store = new RuntimeStore(database.Connection, sandbox.DataPath, activate: true, configuredOwner: Owner)) { }
        using (var db = new StoreDb(database.Connection))
        {
            var checkpoint = db.Checkpoints.Single();
            var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, GsaJson)!;
            var state = new PilotState { Bindings = projection.Bindings, Groups = projection.Groups, ArchivedGroups = projection.ArchivedGroups ?? [] };
            // Customer 12: second active binding + second live group row (member 102 holds an Operator role).
            state.Bindings.Add(new BindingVersion(-1202, "12", 2, Owner, GsaNow.AddMinutes(1)));
            state.Groups.Add(new Group("12", -1202, "Second Group", [Owner, CustomerSender, 102],
                new Dictionary<long, StaffRole> { [102] = StaffRole.Operator }));
            checkpoint.SecurityProjection = JsonSerializer.Serialize(projection with
            {
                Bindings = state.Bindings, Groups = state.Groups, ArchivedGroups = state.ArchivedGroups
            }, GsaJson);
            db.SaveChanges();
        }

        var clock = new TestClock { Now = GsaNow };
        var fake = new FakeTelegram();
        using (var host = sandbox.Host(fake, new FakeModel(), approve: false, clock: clock))
        {
            using var owner = Client(host);
            var approver = new StaffApprover(owner, fake);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var path = "/api/groups/conflicts/12/resolve";

            async Task<string> ConflictVersion12()
            {
                var report = await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts");
                var entries = report.GetProperty("conflicts").EnumerateArray()
                    .Where(x => x.GetProperty("customerCode").GetString() == "12").Select(x => x.Clone()).ToArray();
                Assert.NotEmpty(entries);
                var versions = entries.Select(x => x.GetProperty("conflictVersion").GetString()!).Distinct().ToArray();
                var version = Assert.Single(versions);
                Assert.Matches("^[0-9A-F]{64}$", version);
                return version;
            }

            var v0 = await ConflictVersion12();
            Assert.Equal(v0, await ConflictVersion12());
            Assert.Empty(pilot.Snapshot().ArchivedGroups);
            var beforeMembers = pilot.Snapshot().Groups.Single(g => g.ChatId == -1202 && g.Customer == "12");
            Assert.Equal(new long[] { 101, 102, 201 }, beforeMembers.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Operator, Assert.Single(beforeMembers.Roles!.Values));
            Assert.Single(beforeMembers.Roles!);

            // E2E-C11G-1: member swap with the same counts (201 removed, 203 added; still 3 members, 1 role).
            pilot.SetCustomerSender(OwnerAccount, -1202, CustomerSender, false);
            pilot.SetCustomerSender(OwnerAccount, -1202, 203, true);
            var afterSwap = pilot.Snapshot().Groups.Single(g => g.ChatId == -1202 && g.Customer == "12");
            Assert.Equal(new long[] { 101, 102, 203 }, afterSwap.Members.OrderBy(x => x).ToArray());
            Assert.Equal(beforeMembers.Members.Count, afterSwap.Members.Count);
            Assert.Equal(beforeMembers.Roles!.Count, afterSwap.Roles!.Count);
            var v1 = await ConflictVersion12();
            Assert.NotEqual(v0, v1);

            var snapshotAfterSwap = pilot.Snapshot();
            var staleSwap = await approver.Status(HttpMethod.Post, path, new
            {
                conflictVersion = v0, keepChatId = "-1201", revokeChatIds = new[] { "-1202" },
                archiveChatIds = new[] { "-1202" }, acknowledge = true
            });
            Assert.Equal(HttpStatusCode.Conflict, staleSwap.Status);
            Assert.Contains("نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض‌ها را دوباره بخوانید.", staleSwap.Text);
            using (var staleJson = JsonDocument.Parse(staleSwap.Text))
                Assert.Equal(v1, staleJson.RootElement.GetProperty("conflict").GetProperty("conflictVersion").GetString());
            GsaAssertGroupsEqual(snapshotAfterSwap.Groups, pilot.Snapshot().Groups);
            Assert.Equal(snapshotAfterSwap.Bindings, pilot.Snapshot().Bindings);
            Assert.Empty(pilot.Snapshot().ArchivedGroups);
            Assert.DoesNotContain(pilot.Snapshot().Activity, a => a.Kind is "group_archived" or "group_conflict_resolved");

            // E2E-C11G-2: role value change with the same counts (member 102 Operator -> Accountant; still 3 members, 1 role).
            pilot.Allow(OwnerAccount, -1202, 102, StaffRole.Accountant);
            var afterRole = pilot.Snapshot().Groups.Single(g => g.ChatId == -1202 && g.Customer == "12");
            Assert.Equal(new long[] { 101, 102, 203 }, afterRole.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, afterRole.Roles![102]);
            Assert.Single(afterRole.Roles);
            Assert.Equal(afterSwap.Members.Count, afterRole.Members.Count);
            Assert.Equal(afterSwap.Roles!.Count, afterRole.Roles.Count);
            var v2 = await ConflictVersion12();
            Assert.NotEqual(v1, v2);
            Assert.NotEqual(v0, v2);

            var snapshotAfterRole = pilot.Snapshot();
            var staleRole = await approver.Status(HttpMethod.Post, path, new
            {
                conflictVersion = v1, keepChatId = "-1201", revokeChatIds = new[] { "-1202" },
                archiveChatIds = new[] { "-1202" }, acknowledge = true
            });
            Assert.Equal(HttpStatusCode.Conflict, staleRole.Status);
            Assert.Contains("نسخهٔ تعارض تغییر کرده است؛ فهرست تعارض‌ها را دوباره بخوانید.", staleRole.Text);
            using (var staleJson = JsonDocument.Parse(staleRole.Text))
                Assert.Equal(v2, staleJson.RootElement.GetProperty("conflict").GetProperty("conflictVersion").GetString());
            GsaAssertGroupsEqual(snapshotAfterRole.Groups, pilot.Snapshot().Groups);
            Assert.Equal(snapshotAfterRole.Bindings, pilot.Snapshot().Bindings);
            Assert.Empty(pilot.Snapshot().ArchivedGroups);

            // E2E-C11G-3: unchanged state keeps the same version and resolves as before.
            Assert.Equal(v2, await ConflictVersion12());
            var resolved = await approver.Ok(HttpMethod.Post, path, new
            {
                conflictVersion = v2, keepChatId = "-1201", revokeChatIds = new[] { "-1202" },
                archiveChatIds = new[] { "-1202" }, acknowledge = true
            });
            Assert.True(resolved.GetProperty("resolved").GetBoolean());
            Assert.Equal("-1201", resolved.GetProperty("keepChatId").GetString());
            Assert.Equal(new[] { "-1202" }, resolved.GetProperty("revokedChatIds").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal(new[] { "-1202" }, resolved.GetProperty("archivedChatIds").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Empty(resolved.GetProperty("conflicts").EnumerateArray());
            var after = pilot.Snapshot();
            var archived = Assert.Single(after.ArchivedGroups);
            Assert.Equal("conflict_resolution", archived.Reason);
            Assert.Equal(Owner, archived.ArchivedBy);
            Assert.Equal(-1202, archived.Group.ChatId);
            Assert.Equal("12", archived.Group.Customer);
            Assert.Equal("Second Group", archived.Group.Title);
            Assert.Equal(new long[] { 101, 102, 203 }, archived.Group.Members.OrderBy(x => x).ToArray());
            Assert.Equal(StaffRole.Accountant, archived.Group.Roles![102]);
            Assert.Single(archived.Group.Roles);
            Assert.Equal(-1201, after.Groups.Single(g => g.Customer == "12").ChatId);
            Assert.Contains(after.Bindings, b => b.ChatId == -1202 && b.Customer == "12" && b.Version == 2 && b.RevokedAt is not null);
            Assert.Contains(after.Activity, a => a.Kind == "group_conflict_resolved" &&
                a.Outcome == $"actor=101;customer=12;keep=-1201;revoked=-1202;archived=-1202;conflictVersion={v2}");
            Assert.Contains(after.Activity, a => a.Kind == "group_archived" && a.Chat == -1202 &&
                a.Outcome == $"actor=101;customer=12;reason=conflict_resolution;archive={archived.Id:D}");
            Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/api/groups/conflicts")).GetProperty("conflicts").EnumerateArray());
            using var finalDb = new StoreDb(database.Connection);
            Assert.Equal(21, finalDb.Checkpoints.AsNoTracking().Single().SchemaVersion);
            Assert.Equal(new[] { "-1201", "-2101" }, finalDb.Channels.AsNoTracking().Select(c => c.Id).OrderBy(x => x).ToArray());
            var finalProjection = JsonSerializer.Deserialize<SecurityProjection>(finalDb.Checkpoints.AsNoTracking().Single().SecurityProjection!, GsaJson)!;
            Assert.Contains(finalProjection.ArchivedGroups!, a => a.Id == archived.Id && a.Reason == "conflict_resolution" &&
                a.Group.ChatId == -1202 && a.Group.Roles![102] == StaffRole.Accountant);
        }
    }
}
