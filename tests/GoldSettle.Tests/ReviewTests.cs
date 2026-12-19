using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly ReviewFilter AllReviews = new(null, null, null, null, null, null);
    private static readonly ReviewPolicy QueuePolicy = new(true, 60, new() { [Owner] = 4,
        [301] = 1, [302] = 1, [303] = 1, [304] = 1, [305] = 1, [306] = 1 });
    private static StaffAccount[] ReviewOperators() =>
        Enumerable.Range(1, 6).Select(index => Account(300 + index, StaffRole.Operator, new((char)('a' + index), 64))).ToArray();
    private static TestClock ReviewClock() => new() { Now = DateTimeOffset.Parse(Day + "T18:20:00+03:30") };

    [Fact]
    public async Task S10ScopedOperatorsCompeteTransferAndExpire()
    {
        var staff = ReviewOperators();
        var clock = ReviewClock();
        using var sandbox = new Sandbox(staff, QueuePolicy);
        using (var pilot = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
        {
            for (int i = 0; i < staff.Length; i++)
                pilot.Allow(OwnerAccount, i < 3 ? Group12 : Group21, staff[i].TelegramId, StaffRole.Operator);
            SeedReview(pilot, Group12, 801, "17:30", null);
            SeedReview(pilot, Group12, 802, "18:00", "00045");
            SeedReview(pilot, Group21, 803, "17:40", "00046");
        }

        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var owner = Client(host);
        var clients = staff.Select((actor, index) =>
        {
            var client = Client(host);
            client.DefaultRequestHeaders.Authorization = new("Bearer", new string((char)('b' + index), 64));
            return client;
        }).ToArray();
        try
        {
            Assert.Equal(3, (await Queue(owner)).Length);
            for (var index = 0; index < clients.Length; index++)
            {
                var items = await Queue(clients[index]);
                Assert.Equal(index < 3 ? 2 : 1, items.Length);
                Assert.All(items, item => Assert.Equal((index < 3 ? Group12 : Group21).ToString(), item.Group));
            }
            var item = Assert.Single(await Queue(owner, "?group=-1201&bank=TESTBANK&amountIrr=800000&day=2026-01-15&cause=unreadable&owner=unassigned"));
            Assert.Equal("late", item.Timing);
            Assert.Equal("unreadable", item.Readability);
            Assert.Equal("unknown", item.Collection);
            Assert.Equal("not_booked", item.Booking);
            var held = Assert.Single(await Queue(owner, "?cause=cross_day_hold"));
            Assert.Equal("00045", held.Tracking);
            using var forbidden = await PostCommand(clients[3], item, "claim");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            var requests = await Task.WhenAll(PostCommand(clients[0], item, "claim"), PostCommand(clients[1], item, "claim"));
            Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, requests.Select(x => x.StatusCode).Order());
            var winner = Array.FindIndex(requests, x => x.IsSuccessStatusCode);
            var claimed = (await requests[winner].Content.ReadFromJsonAsync<ReviewItem>())!;
            Array.ForEach(requests, response => response.Dispose());
            using var noCapacity = await PostCommand(clients[winner], held, "claim");
            Assert.Equal(HttpStatusCode.Conflict, noCapacity.StatusCode);
            Assert.Equal(new[] { "101", (302 - winner).ToString(), "303" }, claimed.TransferTargets.Order());
            using var crossTransfer = await PostCommand(clients[winner], claimed, "transfer", target: "304");
            Assert.Equal(HttpStatusCode.Forbidden, crossTransfer.StatusCode);
            using var transfer = await PostCommand(clients[winner], claimed, "transfer", target: "303");
            transfer.EnsureSuccessStatusCode();
            var transferred = (await transfer.Content.ReadFromJsonAsync<ReviewItem>())!;
            Assert.Equal("303", transferred.Owner);
            Assert.Equal((301 + winner).ToString(), transferred.History.Last().Before);
            Assert.Equal("303", transferred.History.Last().After);
            Assert.Equal(clock.Now, transferred.History.Last().At);
            using var oldOwner = await PostCommand(clients[winner], transferred, "save_field", "bank", "NEWBANK");
            Assert.Equal(HttpStatusCode.Conflict, oldOwner.StatusCode);
            clock.Now = transferred.ClaimExpires!.Value;
            using var expired = await PostCommand(clients[2], transferred, "save_field", "bank", "NEWBANK");
            Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
            var reclaimable = Assert.Single(await Queue(clients[winner], "?cause=unreadable&owner=unassigned"));
            Assert.True(reclaimable.CanClaim);
            Assert.Equal("TESTBANK", reclaimable.Bank);
            Assert.Equal(2, reclaimable.History.Length);
        }
        finally { Array.ForEach(clients, client => client.Dispose()); }
    }

    [Fact]
    public async Task S10LegacyAndQueueRequireTrackingAndSeparateDepositorConfirmation()
    {
        var clock = ReviewClock();
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 4 }));
        using (var pilot = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
            SeedReview(pilot, Group12, 801, "17:30", "   ");
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var item = Assert.Single(await Queue(client));
        item = await Change(client, item, "claim");
        using var missing = await PostCommand(client, item, "recheck");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("پیگیری", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        item = await Change(client, item, "save_field", "tracking", "00041");
        Assert.False(item.CanSubmit);
        using var absent = await LegacyReview(client, item);
        Assert.Equal(HttpStatusCode.BadRequest, absent.StatusCode);
        Assert.Contains("واریزکننده", (await absent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        item = await Change(client, item, "save_field", "depositor", "نام آزمایشی");
        Assert.Null(item.OriginalDepositor);
        Assert.False(item.CanSubmit);
        Assert.Null(item.DepositorApproval);
        using var unconfirmed = await LegacyReview(client, item);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        item = await Change(client, item, "confirm_depositor", value: "نام آزمایشی");
        Assert.True(item.CanSubmit);
        Assert.Equal("synthetic original", item.DepositorApproval!.Source);
        using var approval = await LegacyReview(client, item);
        approval.EnsureSuccessStatusCode();
        item = (await approval.Content.ReadFromJsonAsync<ReviewItem>())!;
        Assert.Equal("reviewed_pending_validation", item.Status);
        Assert.Equal("00041", item.Tracking);
        item = await Change(client, item, "save_field", "depositor", "نام اصلاح‌شده");
        Assert.Equal("open", item.Status);
        Assert.Null(item.DepositorApproval);
        Assert.Null(item.OriginalDepositor);
        Assert.False(item.CanSubmit);
        Assert.Equal(new ReviewAudit("save_field", "depositor", "نام آزمایشی", "نام اصلاح‌شده",
            "synthetic original", "synthetic review", "101", clock.Now, item.Version), item.History.Last());
        using var edited = await LegacyReview(client, item);
        Assert.Equal(HttpStatusCode.BadRequest, edited.StatusCode);
        var state = await State(client);
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(telegram.Sent);
    }

    [Fact]
    public async Task S10SubstituteScopeWorkflowAndRollback()
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 4 }));
        var clock = ReviewClock();
        var settings = PilotSettings.Load(AppContext.BaseDirectory);
        string slipId;
        int messageId;
        using (var pilot = new Pilot(settings, clock))
        {
            var source = SeedReview(pilot, Group12, 801, "17:30", null);
            messageId = source.Id;
            SeedReview(pilot, Group12, 802, "17:34", null);
            var item = pilot.Queue(OwnerAccount, AllReviews).First();
            slipId = item.SlipId;
            item = pilot.ChangeReview(OwnerAccount, messageId, new(slipId, item.Version, "claim"));
            var draft = new ReviewCommand(slipId, item.Version, "approve_substitute", Value: "00122", Source: "synthetic bank reference",
                Reason: "synthetic unmapped form", Label: "form", CompleteUnmappedReference: true);
            Assert.Throws<PilotException>(() => pilot.ChangeReview(OwnerAccount, messageId, draft));
            Assert.Throws<PilotException>(() => pilot.ChangeReview(OwnerAccount, messageId, draft with
                { Label = "bank_reference", CompleteUnmappedReference = false }));
            item = pilot.ChangeReview(OwnerAccount, messageId, draft with { Label = "bank_reference" });
            Assert.Equal("00122", item.Substitute!.Evidence.Value);
            Assert.Equal("101", item.Substitute.Evidence.Actor);
            Assert.Equal(item.Version, item.Substitute.Evidence.Version);
            Assert.Null(pilot.Queue(OwnerAccount, AllReviews).Last().Substitute);
            item = pilot.ChangeReview(OwnerAccount, messageId, new(slipId, item.Version, "request_evidence", Reason: "synthetic"));
            Assert.Equal("evidence_requested", item.Status);
            item = pilot.ChangeReview(OwnerAccount, messageId, new(slipId, item.Version, "escalate", Reason: "synthetic"));
            Assert.Equal("escalated", item.Status);
            item = pilot.ChangeReview(OwnerAccount, messageId, new(slipId, item.Version, "follow_up",
                Reason: "synthetic", FollowUpAt: clock.Now.AddHours(1)));
            Assert.Equal("follow_up", item.Status);
            var original = pilot.ReceiptForAnalysis(OwnerAccount, messageId).Row;
            pilot.SaveReceiptAnalysis(OwnerAccount, original, original.ReceiptReadings![0]);
            var refreshed = pilot.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == messageId);
            Assert.Null(refreshed.Substitute);
            Assert.Null(refreshed.Owner);
            Assert.Throws<ReviewConflict>(() => pilot.ChangeReview(OwnerAccount, messageId, new(slipId, item.Version, "reject", Reason: "stale")));
            refreshed = pilot.ChangeReview(OwnerAccount, messageId, new(slipId, refreshed.Version, "claim"));
            pilot.ChangeReview(OwnerAccount, messageId, new(slipId, refreshed.Version, "reject", Reason: "synthetic"));
        }
        using (var rolledBack = new Pilot(settings with { ReviewQueue = new() }, clock))
        {
            var rejected = rolledBack.Queue(OwnerAccount, AllReviews).Single(x => x.MessageId == messageId);
            Assert.Equal("rejected", rejected.Status);
            Assert.False(rejected.CanClaim);
            Assert.False(rejected.CanEdit);
            Assert.Throws<ScopeDenied>(() => rolledBack.ChangeReview(OwnerAccount, messageId, new(slipId, rejected.Version, "claim")));
            var row = rolledBack.Snapshot().Messages[messageId - 1];
            Assert.Equal(2, row.Reviews!.Length);
            Assert.Equal("00122", row.Reviews[0].Substitute!.Evidence.Value);
            Assert.Equal("%PDF-synthetic-801"u8.ToArray(), rolledBack.Originals.Read(row));
        }
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false, clock: clock);
        using var client = Client(host);
        var visible = (await Queue(client)).First(x => x.MessageId != messageId);
        using var sensitive = await PostCommand(client, visible, "claim");
        Assert.Equal(HttpStatusCode.Forbidden, sensitive.StatusCode);
    }

    [Fact]
    public async Task S10CropUsesStoredRegionVersionAndSensitiveEvidenceGuard()
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 4 }));
        var clock = ReviewClock();
        var reader = new ReceiptReader(new(), new FixtureDocument(TwoRegions()),
            new FixtureVision([Printed("tracking: 00041")]));
        using (var pilot = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
        {
            var row = SeedReview(pilot, Group12, 801, "17:30", null);
            var (original, bytes) = pilot.ReceiptForAnalysis(OwnerAccount, row.Id);
            var reading = await reader.Read(bytes, original.Mime, original.Digest!, original.Revision, default, original.Id);
            pilot.SaveReceiptAnalysis(OwnerAccount, original, reading);
        }

        string path;
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock, receiptReader: reader))
        using (var client = Client(host))
        {
            var items = await Queue(client);
            Assert.Equal(2, items.Length);
            var item = items[0];
            path = $"/api/review/queue/{item.MessageId}/crop?slipId={Uri.EscapeDataString(item.SlipId)}&version={item.Version}";
            using var response = await client.GetAsync(path);
            response.EnsureSuccessStatusCode();
            Assert.Equal("image/bmp", response.Content.Headers.ContentType!.MediaType);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.Equal("BM"u8.ToArray(), bytes[..2]);
            Assert.True(BitConverter.ToInt32(bytes, 18) > 0);
            Assert.True(BitConverter.ToInt32(bytes, 22) < 0);
            Assert.Equal("%PDF-synthetic-801"u8.ToArray(), await client.GetByteArrayAsync($"/api/file/{item.MessageId}"));
            await Change(client, item, "claim");
            using var stale = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        using var blockedHost = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false, clock: clock, receiptReader: reader);
        using var blockedClient = Client(blockedHost);
        using var denied = await blockedClient.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [StageFact]
    public void S10PostgresReviewReopensWithHistoryAndNoFinancialWrites()
    {
        var clock = ReviewClock();
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 4 }));
        using var db = new StageTests.StageSandbox();
        sandbox.Activate(db.Connection);
        var settings = PilotSettings.Load(AppContext.BaseDirectory);
        using (var pilot = new Pilot(settings, clock))
        {
            var row = SeedReview(pilot, Group12, 801, "17:30", "00041");
            var item = Assert.Single(pilot.Queue(OwnerAccount, AllReviews));
            item = pilot.ChangeReview(OwnerAccount, row.Id, new(item.SlipId, item.Version, "claim"));
            pilot.ChangeReview(OwnerAccount, row.Id, new(item.SlipId, item.Version, "save_field", "depositor",
                "نام مصنوعی", "synthetic original", "synthetic correction"));
        }
        using var restarted = new Pilot(settings with { ActivateStagedStore = false }, clock);
        var recovered = Assert.Single(restarted.Queue(OwnerAccount, AllReviews));
        Assert.Equal("نام مصنوعی", recovered.Depositor);
        Assert.Equal("00041", recovered.Tracking);
        Assert.True(recovered.Mine);
        Assert.Equal(2, recovered.History.Length);
        Assert.Empty(restarted.Snapshot().Orders);
        Assert.Empty(restarted.Snapshot().Entries);
    }

    private static async Task<HttpResponseMessage> LegacyReview(HttpClient client, ReviewItem item) =>
        await client.PostAsJsonAsync("/api/review", new ReviewInput(item.MessageId, null, item.SlipId, item.Version, "synthetic review"));

    private static async Task<ReviewItem[]> Queue(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<ReviewItem[]>("/api/review/queue" + query))!;

    private static async Task<HttpResponseMessage> PostCommand(HttpClient client, ReviewItem item, string action,
        string? field = null, string? value = null, string? target = null) =>
        await client.PostAsJsonAsync("/api/review/queue/" + item.MessageId,
            new ReviewCommand(item.SlipId, item.Version, action, field, value, "synthetic original", "synthetic review", target));

    private static async Task<ReviewItem> Change(HttpClient client, ReviewItem item, string action, string? field = null, string? value = null)
    {
        using var response = await PostCommand(client, item, action, field, value);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ReviewItem>())!;
    }

    private static Incoming SeedReview(Pilot pilot, long group, long message, string time, string? tracking)
    {
        var sent = DateTimeOffset.Parse(Day + "T18:15:00+03:30");
        var row = pilot.AddIncoming(group, message, CustomerSender, "document", "", sent, null,
            "synthetic", ".pdf", null, mime: "application/pdf")!;
        var stored = pilot.Originals.Store(row.Id, ".pdf", System.Text.Encoding.ASCII.GetBytes($"%PDF-synthetic-{message}"));
        var slip = new Slip($"synthetic-slip-{row.Id}", 1, new(0, 0, 192, 96), [], 0, 192, 96, [],
            new() { ["date"] = Day, ["time"] = time, ["tracking"] = tracking, ["method"] = "MOCK",
                ["destination"] = "DEMO-4821", ["amount"] = "800000" },
            tracking is null ? ["tracking"] : [], "TESTBANK", null, null, 800_000, null, null);
        var reading = new ReceiptReading(row.Id, stored.Digest, row.Revision, 1, "fixture", "review",
            [new(1, 192, 96, [slip])], []);
        Assert.True(pilot.CompleteTelegram(pilot.NextTelegramJob(true)!, "receipt", "synthetic", stored, null, reading: reading));
        return row;
    }
}
