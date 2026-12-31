using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    private static string AppToken(string code) => new(code[^1], 64);
    private static AppAccount MakeAppAccount(PilotState state, string code, int offset)
    {
        var customer = state.CustomerProfiles.Single(c => c.KimiaCode == code);
        return new(customer.Id, customer.KimiaCode, long.MaxValue - offset, 1,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppToken(code)))), SummaryConsent: true,
            ReviewOperators: [ReceiveOperators()[0].TelegramId]);
    }

    private static PilotSettings AppSettings(PilotSettings settings, PilotState state) => settings with
    {
        AppSimulationEnabled = true, Telegram = new(), Ollama = new(), MockPostingEnabled = true,
        AppAccounts = [MakeAppAccount(state, "12", 12), MakeAppAccount(state, "21", 21)],
        SummaryRecipients = [Group12],
        PaymentMatching = MatchPolicy with { Rules = [new("Test A", "PAYA", "transfer", "v2", "tracking", "tracking", "[0-9]{6}")] }
    };

    private static AppRequest AppDraft() => new(Guid.NewGuid(), "iban", IbanOne, SyntheticOwner, SyntheticBank, "1231", "irr", Day);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task S20RoutesShareClaimsPaymentAndSummary(bool appPayer, bool appReceiver)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        var original = PostingSettings();
        PilotSettings settings;
        using (var seed = new Pilot(original, clock)) settings = AppSettings(original, seed.Snapshot());
        var receiver = settings.AppAccounts[0];
        var payer = settings.AppAccounts[1];
        using var fake = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(settings, clock, fake, fake);
        var before = AllocationView(await pilot.AppBalances(payer, PolicyDay, default)).GetProperty("cashIrr").GetString();
        if (appPayer) pilot.Revoke(OwnerAccount, Group21);
        if (appReceiver)
        {
            var draft = AppDraft();
            Assert.Equal(1, AllocationView(pilot.AppCreateRequest(receiver, draft)).GetProperty("id").GetInt32());
            Assert.Equal(1, AllocationView(pilot.AppCreateRequest(receiver, draft)).GetProperty("id").GetInt32());
            Assert.Throws<ReceiveConflict>(() => pilot.AppCreateRequest(receiver, draft with { Amount = "1" }));
            pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1));
        }
        else AddAllocationRequest(pilot, clock, 920, InstructionAmount);

        // D02A: the app-created request path also needs approved allocation criteria before proposing.
        EnsureAllocationCriteria(pilot);
        const int orderId = 1;
        var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
        await pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(proposal), default);
        Assert.Equal("1231", AllocationView(await pilot.AppBalances(payer, PolicyDay, default)).GetProperty("reservedIrr").GetString());
        Assert.Throws<AppNotFound>(() => pilot.AppCopyInstruction(payer, orderId));
        pilot.QueueInstruction(OwnerAccount, orderId);
        var sent = await pilot.DispatchNextInstruction((chat, _, _) =>
        {
            Assert.Equal(Group21, chat);
            return Task.FromResult(711L);
        }, default);
        Assert.Equal(!appPayer, sent);
        Assert.Contains("GS-1", AllocationView(pilot.AppCopyInstruction(payer, orderId)).GetProperty("text").GetString());
        Assert.Throws<AppNotFound>(() => pilot.AppCopyInstruction(receiver, orderId));
        Assert.Throws<AppNotFound>(() => pilot.AppOrderStatus(payer, 900));
        Assert.Throws<AppNotFound>(() => pilot.AppAssistant(payer, "status", 900));
        if (appPayer && appReceiver && Environment.GetEnvironmentVariable("GOLDSETTLE_S20_UI_FIXTURE") is { } fixture)
            WriteAppBrowserFixture(fixture, settings, pilot.Snapshot());

        S25Evidence("before_duplicate_receipts", pilot, fake);
        // A linked Telegram payer can submit both copies. The same canonical
        // review/claim gate also processes an app-only payer in both receiver routes.
        var appTask = Task.Run(() => MatchReceipt(pilot, 971, 711, 1, tracking: "001234", appAccount: payer));
        var parallel = Task.Run(() => MatchReceipt(pilot, 972, 711, 1, tracking: "001234",
            appAccount: appPayer ? payer : null));
        var copies = (await Task.WhenAll(appTask, parallel)).OrderBy(c => c.MessageId).ToArray();
        // Race first authorization as well. If the newer copy reaches the check
        // first, its second check must resolve to the original canonical payment.
        var reviewed = await Task.WhenAll(copies.Select(review => Task.Run(() => MatchForPosting(pilot, review))));
        var id = PostingId(reviewed[0]);
        var duplicate = reviewed[1].Match?.PaymentId is not null ? reviewed[1] : ActMatch(pilot, reviewed[1], "recheck");
        Assert.Equal(id, PostingId(duplicate));
        Assert.Equal("duplicate_payment", duplicate.Status);
        Assert.Single(pilot.Snapshot().PaymentClaims);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => pilot.ProcessPosting(id, default)));
        await pilot.ProcessPostingQueue(default);
        var pair = Assert.Single(PostedPairs(fake));
        Assert.NotEmpty(pair.RefA);
        Assert.NotEqual(pair.RefA, pair.RefB);
        Assert.Equal(100L, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
        Assert.Equal(2, pilot.Snapshot().CustomerProfiles.Count);
        Assert.Single(pilot.Snapshot().Allocations);
        var after = AllocationView(await pilot.AppBalances(payer, PolicyDay, default));
        Assert.Equal(before, after.GetProperty("cashIrr").GetString());
        Assert.Equal("1131", after.GetProperty("reservedIrr").GetString());

        S25Evidence("after_duplicate_receipts", pilot, fake);
        var ack = new AppAction(Guid.NewGuid(), "receipt_acknowledged");
        pilot.AppSubmitAction(receiver, orderId, ack);
        pilot.AppSubmitAction(receiver, orderId, ack);
        pilot.AppSubmitAction(receiver, orderId, new(Guid.NewGuid(), "collection_claim", "مدرک مصنوعی"));
        pilot.AppSubmitAction(receiver, orderId, new(Guid.NewGuid(), "dispute", "اعتراض مصنوعی"));
        pilot.AppSubmitAction(payer, orderId, new(Guid.NewGuid(), "correction_requested", "درخواست بررسی مصنوعی"));
        Assert.Throws<AppNotFound>(() => pilot.AppSubmitAction(payer, orderId, ack));
        var receiverDetail = AllocationView(pilot.AppOrderStatus(receiver, orderId));
        Assert.Equal(3, receiverDetail.GetProperty("submissions").GetArrayLength());
        Assert.Empty(receiverDetail.GetProperty("uploads").EnumerateArray());
        var payment = receiverDetail.GetProperty("payments")[0];
        Assert.Equal("unverified", payment.GetProperty("collection").GetString());
        Assert.Empty(pilot.Snapshot().NonPaymentReports);
        Assert.Single(PostedPairs(fake));

        var summary = payment.GetProperty("summary");
        if (appReceiver)
        {
            Assert.Equal(new[] { "instructionId", "amount", "bankTime", "status", "bank", "tracking" },
                summary.EnumerateObject().Select(x => x.Name));
            Assert.Contains("001234", summary.GetProperty("tracking").GetString());
            Assert.Contains("انتظار وصول", summary.GetProperty("status").GetString());
            var replay = AllocationView(pilot.AppOrderStatus(receiver, orderId)).GetProperty("payments")[0].GetProperty("summary");
            Assert.Equal(summary.GetRawText(), replay.GetRawText());
            Assert.False(await pilot.DispatchSummary((_, _, _) => throw new InvalidOperationException("App IDs never reach Telegram"), default));
            var op = ReceiveOperators()[0];
            if (!appPayer) pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            var claim = Assert.Single(pilot.Snapshot().PaymentClaims);
            pilot.ReportNonPayment(op, id, new(Guid.NewGuid(), "گزارش مصنوعی", claim.ReviewVersion, "مدرک مصنوعی"));
            var held = AllocationView(pilot.AppOrderStatus(receiver, orderId)).GetProperty("payments")[0].GetProperty("summary");
            Assert.Equal(JsonValueKind.Null, held.ValueKind);
            await pilot.ProcessPostingQueue(default);
            await pilot.ProcessPostingQueue(default);
            Assert.Equal(0L, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
            Assert.Equal(2, PostedPairs(fake).Length);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, summary.ValueKind);
            var bodies = new List<string>();
            Task<long> Send(long chat, string text, CancellationToken _)
            {
                Assert.Equal(Group12, chat);
                bodies.Add(text);
                return bodies.Count == 1 ? Task.FromException<long>(new TelegramFailure("fixture", true)) : Task.FromResult(900L);
            }
            Assert.True(await pilot.DispatchSummary(Send, default));
            clock.Now = clock.Now.AddSeconds(31);
            Assert.True(await pilot.DispatchSummary(Send, default));
            Assert.Equal(2, bodies.Count);
            Assert.Equal(bodies[0], bodies[1]);
            Assert.Equal(6, bodies[0].Split('\n').Length);
            Assert.Contains("001234", bodies[0]);
            Assert.DoesNotContain(SyntheticOwner, bodies[0]);
        }
    }

    [Fact]
    public async Task S20AppIdentityCannotEnterStaffRoutesOrGuessOrders()
    {
        using var sandbox = MatchSandbox();
        var original = PostingSettings();
        PilotSettings settings;
        using (var seed = new Pilot(original)) settings = AppSettings(original, seed.Snapshot());
        var config = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!;
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(settings, AllocationJson));
        var wire = new FakeTelegram();
        using var host = sandbox.Host(wire, new FakeModel(), approve: false);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AppToken("12"));
        using var me = await client.GetAsync("/api/customer-app/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("no-store", me.Headers.CacheControl?.ToString());
        Assert.Equal("simulated", (await me.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("adapter").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/customer-app/orders/12")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/customer-app/assistant?topic=status&id=12")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/customer-app/orders/12/receipts",
            new AppUpload(Guid.NewGuid(), "application/pdf", "Zml4dHVyZQ=="))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/state")).StatusCode);
        using var entered = await client.PostAsJsonAsync("/api/customer-app/requests", AppDraft());
        Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AppToken("21"));
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/customer-app/me")).GetProperty("requests").EnumerateArray());
        Assert.Empty(wire.Sent);
    }

    private static void WriteAppBrowserFixture(string directory, PilotSettings settings, PilotState state)
    {
        directory = Path.GetFullPath(directory);
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        var due = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TehranClock.Zone).DateTime).AddDays(1);
        var order = Assert.Single(state.Orders);
        state.Orders[0] = order with { Day = due.ToString("yyyy-MM-dd") };
        // This unrelated historical order is known to exist. The app payer's guessed
        // ID and the request to copy its account destination must both return 404.
        state.Orders.Add(new(2, "12", "35", due.ToString("yyyy-MM-dd"), 10, 0, "SYNTHETIC", order.SourceId, null, null));
        var reserve = Assert.Single(state.Allocations);
        state.Allocations[0] = reserve with { Due = due };
        var request = Assert.Single(state.ReceiveRequests);
        state.ReceiveRequests[0] = request with { Revisions = request.Revisions.Select(r => r with { Due = due }).ToArray() };
        Originals.CopyKey(settings.DataPath, data);
        File.WriteAllText(Path.Combine(data, "store.json"), JsonSerializer.Serialize(state, AllocationJson));
        File.WriteAllText(Path.Combine(directory, "app-fixture.json"), JsonSerializer.Serialize(settings with
        {
            DataPath = data, Panel = new(51957), SettlementDays = new(), StoreConnection = null
        }, AllocationJson));
        File.WriteAllText(Path.Combine(directory, "due.txt"), due.ToString("yyyy-MM-dd"));
    }

    [StageFact]
    public async Task S20PostgresReplayAndDisableKeepAppEvidence()
    {
        using var sandbox = MatchSandbox();
        using var pg = new StageTests.StageSandbox();
        sandbox.Activate(pg.Connection);
        var clock = PolicyClock();
        var original = PostingSettings();
        PilotSettings settings;
        using (var seed = new Pilot(original, clock)) settings = AppSettings(original, seed.Snapshot());
        var draft = AppDraft();
        var receiver = settings.AppAccounts[0];
        using (var pilot = new Pilot(settings, clock))
        {
            pilot.AppCreateRequest(receiver, draft);
            Assert.Throws<ScopeDenied>(() => pilot.Revoke(OwnerAccount, receiver.ChannelId));
            Assert.Throws<ScopeDenied>(() => pilot.Import(OwnerAccount,
                new(receiver.ChannelId, receiver.KimiaCode, "app", "synthetic", clock.Now, null, null)));
            using var db = new StoreDb(pg.Connection);
            Assert.Equal("app", Assert.Single(db.Inbox).Channel);
            Assert.Single(db.Revisions);
        }
        using (var disabled = new Pilot(settings with { AppSimulationEnabled = false }, clock))
        {
            Assert.Throws<ScopeDenied>(() => disabled.AppCreateRequest(receiver, draft));
            Assert.Single(disabled.Snapshot().ReceiveRequests);
            Assert.Single(disabled.Snapshot().Revisions);
        }
        using var restored = new Pilot(settings, clock);
        restored.AppCreateRequest(receiver, draft);
        Assert.Single(restored.Snapshot().ReceiveRequests);
        Assert.Single(restored.Snapshot().Revisions);
    }
}
