using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions DashboardJson = new(JsonSerializerDefaults.Web);
    private const string DashboardRestrictionText =
        "حد 12 2026-01-15 2026-01-15T17:55+03:30 2026-01-15T18:00+03:30 5000000000 0";

    private static void SeedDashboard(Sandbox sandbox, TestClock clock)
    {
        MutateMatchStore(sandbox, state =>
        {
            for (var i = 1; i <= 51; i++)
            {
                var plan = Guid.NewGuid();
                var sent = clock.Now.AddMinutes(-3);
                var digest = "synthetic-digest-" + i;
                var amount = i == 1 ? 500 * MillionToman : 10L;
                var applied = i <= 48 ? amount : i == 49 ? 5 : 0;
                var payment = Guid.NewGuid();
                state.Orders.Add(new(i, "12", "21", Day, amount / 10, applied / 10, "synthetic-secret",
                    i, Group12, Group21, SendStatus: "confirmed",
                    Cancellation: i == 51 ? new(Owner, sent, "synthetic", "verified", VerifiedAt: clock.Now) : null,
                    AllocationAmountIrr: amount, AllocationPlanId: plan, PaidAmountIrr: applied));
                var reviews = i == 1 ? new ReviewCase[] { new("v1", 1, 1, 1, new Dictionary<string, ReviewField>(),
                    [new("recheck", null, null, "matched", "fixture", "fixture", StoreUnits.Id(ReceiveOperators()[0].TelegramId), sent, 1)]) } : [];
                state.Messages.Add(new(i, Group21, i, CustomerSender, "21", "photo", "synthetic-private-content",
                    sent, "live", "booked", Digest: digest, OrderId: i, Revision: 1, ReceivedAt: sent.AddSeconds(12), Reviews: reviews));
                var claim = new PaymentClaim(payment, i, plan, 1, 0, "fixture", "pending_credited", "tracking",
                    new(i, "v1", 1, 1, 1, new(0, 0, 1, 1), digest, "region", []),
                    new("Test A", "PAYA", "tracking", "00001" + i, PolicyDay, new(17, 50),
                        applied > 0 ? applied : amount, i, 1), sent);
                var share = new AllocationShare(i, "21", Group21, 1, amount, amount, 1, sent, "fixture",
                    applied > 0 ? [new(claim.OperationKey, applied)] : [], i == 51 ? amount : 0);
                state.Allocations.Add(new(plan, Guid.NewGuid(), Owner, i, 1, PolicyDay, null,
                    new(1, 0, new()), [share], sent));
                if (i <= 50)
                {
                    state.PaymentClaims.Add(claim);
                    state.Postings.Add(new(payment, claim.OperationKey, i, plan, claim.Identity.AmountIrr, "21", "12", null,
                        i < 50 ? "verified" : "unknown", "opaque-a-" + i, i < 50 ? "opaque-b-" + i : null,
                        Delivery: i == 1 ? new(Group12, 1, 1, "sent", [new(clock.Now, "sent")]) : null));
                }
            }
            state.TimingCases.Add(new("synthetic-unknown-time", 50, "v2", 1, 1,
                new("UnknownTime", null, null, null, clock.Now, null, PolicyDay, null), null, 50, "fixture", clock.Now));
        });

        if (Environment.GetEnvironmentVariable("GOLDSETTLE_S22_UI_FIXTURE") is { } fixture)
        {
            Directory.CreateDirectory(fixture);
            var dataPath = Path.Combine(fixture, "data");
            Directory.CreateDirectory(dataPath);
            foreach (var name in new[] { "store.json" })
                File.Copy(Path.Combine(sandbox.DataPath, name), Path.Combine(dataPath, name), overwrite: true);
            File.WriteAllText(Path.Combine(fixture, "fixture.json"), JsonSerializer.Serialize(
                LoadPolicySettings() with { DataPath = dataPath, Panel = new() { Port = 51959 }, Telegram = new() }, DashboardJson));
        }
    }

    [Fact]
    public async Task S22DashboardCountsCashOnceSeparatesDelaysAndScopesDrillDown()
    {
        var limited = Account(106, StaffRole.Manager, new string('e', 64));
        var op = ReceiveOperators()[0];
        var support = Account(107, StaffRole.Support, new string('f', 64));
        var policy = PolicySettings with { Scopes = new(PolicySettings.Scopes!) { [limited.TelegramId] = new(["12"]) } };
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, limited, op, support], managerPolicy: policy);
        var clock = PolicyClock();
        SeedDashboard(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), clock: clock);
        using var owner = Client(host);
        using var staff = Client(host);
        staff.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        var path = "/api/dashboard?from=" + Day + "&to=" + Day;
        var dashboard = await staff.GetFromJsonAsync<JsonElement>(path + "&metric=outstanding");
        Assert.Equal(48, dashboard.GetProperty("completion").GetProperty("completed").GetInt32());
        Assert.Equal(50, dashboard.GetProperty("completion").GetProperty("total").GetInt32());
        Assert.Equal(96m, dashboard.GetProperty("completion").GetProperty("percent").GetDecimal());
        Assert.Equal(2, dashboard.GetProperty("totalCases").GetInt32());
        Assert.Equal(new[] { "49", "50" }, dashboard.GetProperty("cases").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()).ToArray());
        var next = await staff.GetFromJsonAsync<JsonElement>(path + "&metric=outstanding&page=2&pageSize=1");
        Assert.Equal("50", Assert.Single(next.GetProperty("cases").EnumerateArray()).GetProperty("id").GetString());
        var net = (500 * MillionToman + 475).ToString();
        Assert.Equal(net, dashboard.GetProperty("turnoverIrr").GetString());
        Assert.Equal(net, dashboard.GetProperty("creditedPendingIrr").GetString());
        Assert.Equal(JsonValueKind.Null, dashboard.GetProperty("independentlyCollectedIrr").ValueKind);
        Assert.Equal(JsonValueKind.Null, dashboard.GetProperty("creditIrr").ValueKind);
        Assert.Equal(1, dashboard.GetProperty("cancelled").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("unknownTiming").GetInt32());
        Assert.Equal("15", dashboard.GetProperty("outstandingIrr").GetString());
        Assert.Equal("15", dashboard.GetProperty("exposureIrr").GetString());
        Assert.Equal(50, dashboard.GetProperty("onTime").GetProperty("total").GetInt32());
        Assert.Equal(120m, dashboard.GetProperty("customerDelay").GetProperty("medianSeconds").GetDecimal());
        Assert.Equal(12m, dashboard.GetProperty("serverDelay").GetProperty("meanSeconds").GetDecimal());
        var isolated = await staff.GetFromJsonAsync<JsonElement>(path + "&metric=incomplete_pair");
        Assert.Equal(1, isolated.GetProperty("totalCases").GetInt32());
        Assert.Equal("50", Assert.Single(isolated.GetProperty("cases").EnumerateArray()).GetProperty("instructionId").GetString());
        var delivery = await staff.GetFromJsonAsync<JsonElement>(path + "&metric=delivery");
        Assert.Equal(1, delivery.GetProperty("totalCases").GetInt32());
        var work = await staff.GetFromJsonAsync<JsonElement>(path + "&metric=operator");
        Assert.Equal(1, work.GetProperty("operatorRechecks").GetProperty("completed").GetInt32());
        Assert.Equal("matched", Assert.Single(work.GetProperty("cases").EnumerateArray()).GetProperty("detail").GetString());
        Assert.DoesNotContain("synthetic-private-content", dashboard.GetRawText());
        Assert.DoesNotContain("opaque-", dashboard.GetRawText());
        Assert.DoesNotContain("synthetic-secret", dashboard.GetRawText());
        var excluded = await staff.GetFromJsonAsync<JsonElement>("/api/dashboard?from=2026-01-16&metric=turnover");
        Assert.Equal(0, excluded.GetProperty("totalCases").GetInt32());
        Assert.Equal("0", excluded.GetProperty("turnoverIrr").GetString());

        staff.DefaultRequestHeaders.Authorization = new("Bearer", new string('e', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(path + "&customer=21")).StatusCode);
        var limitedView = await staff.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("12", Assert.Single(limitedView.GetProperty("codes").EnumerateArray()).GetString());
        Assert.Equal(0, limitedView.GetProperty("customerDelay").GetProperty("samples").GetInt32());
        staff.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(path + "&customer=21")).StatusCode);
        staff.DefaultRequestHeaders.Authorization = new("Bearer", new string('f', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(path)).StatusCode);
        var ownerView = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(net, ownerView.GetProperty("turnoverIrr").GetString());
        Assert.False(ownerView.GetProperty("commandAvailable").GetBoolean());
    }

    [Fact]
    public async Task S22TextAndVoiceAreProposalsAndPolicyConfirmationRequiresExactPrivateApproval()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        var telegram = new FakeTelegram();
        const string confirm = "/api/policies/confirm";
        const string propose = "/api/policies/text-preview";
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock, transcript: new DashboardTranscript());
        using var manager = Client(host);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        using var owner = Client(host);
        using var voice = await manager.PostAsJsonAsync("/api/policies/voice-transcript", new ManagerVoiceInput("AQID", "audio/ogg"));
        var result = await voice.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("transcribed", result.GetProperty("state").GetString());
        Assert.Equal(DashboardRestrictionText, result.GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(propose, new ManagerCommandInput(DashboardRestrictionText))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsJsonAsync(propose, new ManagerCommandInput("حد نامشخص"))).StatusCode);
        var pilot = host.Services.GetRequiredService<Pilot>();
        Assert.Empty(pilot.Snapshot().Policies);

        var preview = await (await manager.PostAsJsonAsync(propose, new ManagerCommandInput(DashboardRestrictionText)))
            .Content.ReadFromJsonAsync<PolicyPreview>();
        Assert.NotNull(preview);
        Assert.Equal("0", preview!.Rule.MinimumCreditIrr);
        Assert.Empty(pilot.Snapshot().Policies);
        var body = JsonSerializer.Serialize(new PolicyConfirmation(preview.Preview), DashboardJson);
        var approval = await CMApprovalStart(manager, confirm, body);
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(manager, confirm, body, approval.Id)).StatusCode);
        telegram.Enqueue(Update(1, PolicyManager.TelegramId, 10001, approval.Command, "private", PolicyManager.TelegramId));
        await CMWaitOffset(owner, telegram, 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(manager, confirm, body + " ", approval.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CMApprovalRequest(manager, confirm, body, approval.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(manager, confirm, body, approval.Id)).StatusCode);
        Assert.Single(pilot.Snapshot().Policies);
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Empty(pilot.Snapshot().Orders);
        var dashboard = await manager.GetFromJsonAsync<JsonElement>("/api/dashboard?customer=12");
        var limit = Assert.Single(dashboard.GetProperty("limits").EnumerateArray());
        Assert.Equal("manager_policy", limit.GetProperty("source").GetString());
        Assert.Equal("0", limit.GetProperty("minimumCreditIrr").GetString());
        Assert.Equal(JsonValueKind.Null, dashboard.GetProperty("creditIrr").ValueKind);

        SetPolicy(pilot, Rule(clock, PolicyAction.ExclusivePayer) with { Payer = "21" });
        var conflict = $"اولویت 12 {Day} {Day}T17:55+03:30 {Day}T18:00+03:30 12";
        Assert.Equal(HttpStatusCode.Conflict,
            (await manager.PostAsJsonAsync(propose, new ManagerCommandInput(conflict))).StatusCode);
        Assert.Equal(2, pilot.Snapshot().Policies.Count);
    }

    [StageFact]
    public async Task S22PostgresCorrectionAndCommandRollbackRetainHistoryAndReadAccess()
    {
        using var sandbox = MatchSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        const long amount = 800 * MillionToman;
        fake.SetCashBalance("21", PolicyDay, amount, []);
        var settings = PostingSettings() with { StoreConnection = database.Connection, ActivateStagedStore = true };
        string originalRef;
        using (var pilot = new Pilot(settings, clock, fake, fake))
        {
            await PostingInstruction(pilot, clock, amount);
            var op = ReceiveOperators()[0];
            pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1,
                amount: 500 * MillionToman, status: "pending")));
            for (var i = 0; i < 2; i++) await pilot.ProcessPosting(id, default);
            originalRef = Assert.Single(pilot.Snapshot().Postings).RefA!;
            JsonElement Read(string metric) => JsonSerializer.SerializeToElement(
                pilot.Dashboard(OwnerAccount, null, null, null, metric, 1, 25), DashboardJson);
            Assert.Equal((500 * MillionToman).ToString(), Read("turnover").GetProperty("turnoverIrr").GetString());
            var report = new NonPaymentInput(Guid.NewGuid(), "آزمایشی", pilot.Snapshot().PaymentClaims.Single().ReviewVersion, "ثبت آزمایش");
            pilot.ReportNonPayment(op, id, report);
            pilot.ReportNonPayment(op, id, report);
            Assert.Equal(1, Read("non_payment").GetProperty("totalCases").GetInt32());
            Assert.Equal((500 * MillionToman).ToString(), Read("turnover").GetProperty("turnoverIrr").GetString());
            for (var i = 0; i < 5; i++) await pilot.ProcessPostingQueue(default);
            Assert.Equal("0", Read("turnover").GetProperty("turnoverIrr").GetString());
            Assert.Equal(0, Read("non_payment").GetProperty("totalCases").GetInt32());
            Assert.Equal(amount.ToString(), Read("outstanding").GetProperty("outstandingIrr").GetString());
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
        }
        var configPath = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!;
        File.WriteAllText(configPath, JsonSerializer.Serialize(settings with { ManagerCommandsEnabled = false }, DashboardJson));
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), clock: clock);
        using var manager = Client(host);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        var dashboard = await manager.GetFromJsonAsync<JsonElement>("/api/dashboard");
        Assert.True(dashboard.GetProperty("emergencyStopped").GetBoolean());
        Assert.False(dashboard.GetProperty("commandAvailable").GetBoolean());
        Assert.Equal("0", dashboard.GetProperty("turnoverIrr").GetString());
        foreach (var route in new[] { "preview", "text-preview", "voice-transcript", "confirm" })
            Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/policies/" + route, new { })).StatusCode);
        var restarted = host.Services.GetRequiredService<Pilot>();
        var state = restarted.Snapshot();
        Assert.Equal(originalRef, Assert.Single(state.Postings, row => row.OriginalKey is null).RefA);
        Assert.Equal(2, state.Postings.Count);
        Assert.Single(state.NonPaymentReports);
        Assert.Single(state.Policies);
        Assert.Equal(0, Assert.Single(state.Orders).StoredPaidIrr);
        Assert.Equal(2, PostedPairs(fake).Length);
        Assert.True(state.Activity.Count(row => row.Kind == "dossier_dashboard_view") >= 7);
        Assert.Throws<ScopeDenied>(() => restarted.PreviewPolicy(PolicyManager, Emergency(clock, PolicyAction.EmergencyResume)));
    }

    private sealed class DashboardTranscript : ILocalTranscript
    {
        public Task<string?> ReadAsync(byte[] audio, CancellationToken cancellationToken) => Task.FromResult<string?>(DashboardRestrictionText);
    }
}
