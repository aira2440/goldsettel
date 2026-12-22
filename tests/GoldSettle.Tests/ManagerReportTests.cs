using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D11 — manager daily private report + dashboard gap metrics (discovery v0.9).
// Primary evidence is HTTP E2E through the real host against a disposable PostgreSQL
// store with a fake Telegram transport and a fake clock. Synthetic data only.
public sealed partial class BaselineTests
{
    private const long ReportOrderAmount = 800 * MillionToman;
    private const long ReportPaidAmount = 500 * MillionToman;

    private static void ConfigureManagerReports(Sandbox sandbox, bool enabled, string? sendAt, long[] recipients) =>
        ConfigureManagerReports(Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!, enabled, sendAt, recipients);

    private static void ConfigureManagerReports(string path, bool enabled, string? sendAt, long[] recipients)
    {
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var report = new JsonObject { ["enabled"] = enabled };
        if (sendAt is not null) report["sendAt"] = sendAt;
        var ids = new JsonArray();
        foreach (var id in recipients) ids.Add(id);
        report["recipients"] = ids;
        node["managerReports"] = report;
        File.WriteAllText(path, node.ToJsonString());
    }

    private static string ReportFinancials(Pilot pilot)
    {
        var state = pilot.Snapshot();
        return JsonSerializer.Serialize(new { state.Orders, state.Entries, state.Postings, state.PaymentClaims,
            state.Allocations, state.ExtraLedger, state.NonPaymentReports });
    }

    private static JsonElement[] ReportMessages(FakeTelegram telegram) => telegram.Sent
        .Where(row => (row.GetProperty("text").GetString() ?? "").Contains("گزارش روزانه", StringComparison.Ordinal))
        .ToArray();

    private static JsonElement Metric(JsonElement report, string key) => report.GetProperty("payload")
        .GetProperty("metrics").EnumerateArray().Single(item => item.GetProperty("key").GetString() == key);

    // Real pilot actions after activation: allocate/instruction 800M IRR, match and post a 500M IRR receipt.
    private static async Task SeedReportState(Pilot pilot, TestClock clock, FakeKimia fake)
    {
        fake.SetCashBalance("21", PolicyDay, ReportOrderAmount, []);
        await PostingInstruction(pilot, clock, ReportOrderAmount);
        pilot.Allow(OwnerAccount, Group21, ReceiveOperators()[0].TelegramId, StaffRole.Operator);
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: ReportPaidAmount, status: "pending")));
        for (var i = 0; i < 4; i++) await pilot.ProcessPosting(id, default);
    }

    // Real pilot actions: order 5B IRR with a 5.5B split receipt (approved ordinary 5B + surplus 500M,
    // not posted) and a repeated identical receipt that lands in stored duplicate_payment review.
    private static async Task SeedGapState(Pilot pilot, TestClock clock, FakeKimia fake)
    {
        fake.SetCashBalance("21", PolicyDay, SplitOrdinary, []);
        await SplitInstruction(pilot, clock);
        var review = await SplitReceipt(pilot);
        var proposed = pilot.ProposeSplit(OwnerAccount, review.MessageId, SuggestSplit(review));
        pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, DecideSplit(proposed));
        var duplicate = await MatchReceipt(pilot, 972, 711, 1, amount: SplitGross);
        duplicate = ActMatch(pilot, ActMatch(pilot, duplicate, "claim"), "recheck");
        Assert.Equal("duplicate_payment", duplicate.Status);
    }

    private static Sandbox GapSandbox(params StaffAccount[] extra)
    {
        var splits = MatchPolicy with { SplitsEnabled = true, SplitApprovers = [Owner] };
        return new Sandbox(additionalStaff: [PolicyManager, ReceiveOperators()[0], .. extra], receiveApprovals: true,
            managerPolicy: PolicySettings, allocationEnabled: true, instructionDispatchEnabled: true,
            reviewPolicy: new(true, 600, new() { [Owner] = 8 }), paymentMatching: splits,
            settlementDays: new(CaseDecisionsEnabled: true));
    }

    [StageFact]
    public async Task D11ManagerReportCloseQueuesOneReportPerRecipientAndRestartDoesNotResend()
    {
        using var sandbox = MatchSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        ConfigureManagerReports(sandbox, true, null, [Owner, PolicyManager.TelegramId]);
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        using (var seed = new Pilot(PostingSettings(), clock, fake, fake))
            await SeedReportState(seed, clock, fake);
        var telegram = new FakeTelegram { StopPolling = true };
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var owner = Client(host);
        using var manager = Client(host);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var financials = ReportFinancials(pilot);
        Assert.Equal(ReportOrderAmount, Assert.Single(pilot.Snapshot().Orders).StoredAmountIrr);
        Assert.Single(pilot.Snapshot().Postings, row => row.State == "verified");

        clock.Now = AtSettlement("18:05:00");
        using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی D11"));
        Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
        await Until(owner, _ => ReportMessages(telegram).Length >= 2);
        var sent = ReportMessages(telegram);
        Assert.Equal(new[] { Owner, PolicyManager.TelegramId }.OrderBy(id => id),
            sent.Select(row => row.GetProperty("chat_id").GetInt64()).OrderBy(id => id));
        Assert.All(sent, row => Assert.DoesNotContain("synthetic-private-content", row.GetProperty("text").GetString()));

        var ownerReports = (await owner.GetFromJsonAsync<JsonElement>("/api/manager-reports")).GetProperty("reports").EnumerateArray().ToArray();
        Assert.Equal(2, ownerReports.Length);
        var own = Assert.Single((await manager.GetFromJsonAsync<JsonElement>("/api/manager-reports")).GetProperty("reports").EnumerateArray());
        Assert.Equal("report:2026-01-15:104", own.GetProperty("key").GetString());
        Assert.Equal("sent", own.GetProperty("status").GetString());
        Assert.Equal("manager", own.GetProperty("recipientRole").GetString());
        Assert.Equal("scoped", own.GetProperty("payload").GetProperty("scope").GetString());
        Assert.Equal(1, Metric(own, "due").GetProperty("count").GetInt32());
        Assert.Equal(ReportOrderAmount.ToString(), Metric(own, "due").GetProperty("amountIrr").GetString());
        Assert.Equal(0, Metric(own, "settled").GetProperty("count").GetInt32());
        Assert.Equal(1, Metric(own, "outstanding").GetProperty("count").GetInt32());
        Assert.Equal((ReportOrderAmount - ReportPaidAmount).ToString(), Metric(own, "outstanding").GetProperty("amountIrr").GetString());
        Assert.Equal(new[] { "1" }, Metric(own, "outstanding").GetProperty("ids").EnumerateArray().Select(id => id.GetString()).ToArray());
        Assert.Equal(1, Metric(own, "partial").GetProperty("count").GetInt32());
        Assert.Equal(ReportPaidAmount.ToString(), Metric(own, "partial").GetProperty("amountIrr").GetString());
        Assert.Equal(1, Metric(own, "paid").GetProperty("count").GetInt32());
        Assert.Equal(ReportPaidAmount.ToString(), Metric(own, "paid").GetProperty("amountIrr").GetString());
        Assert.Equal(0, Metric(own, "cancelled").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "timing_open").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "incomplete_pair").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "non_payment").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "delivery_failure").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "unknown_due").GetProperty("count").GetInt32());
        Assert.Equal(0, Metric(own, "unknown_timing").GetProperty("count").GetInt32());
        var ownerReport = ownerReports.Single(row => row.GetProperty("recipient").GetInt64() == Owner);
        Assert.Equal("owner", ownerReport.GetProperty("recipientRole").GetString());
        Assert.Equal("all", ownerReport.GetProperty("payload").GetProperty("scope").GetString());
        Assert.Equal(own.GetProperty("payload").GetProperty("metrics").GetRawText(),
            ownerReport.GetProperty("payload").GetProperty("metrics").GetRawText());
        Assert.Equal(financials, ReportFinancials(pilot));

        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(2, db.Outbox.AsEnumerable().Count(row => row.BusinessKey.StartsWith("report:", StringComparison.Ordinal) && row.Status == "sent"));
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("report:2026-01-15:101", projection);
            Assert.Contains("report:2026-01-15:104", projection);
        }

        // Repeating close must not queue or send a second report for the day.
        using (var repeated = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی تکراری")))
            Assert.True(repeated.IsSuccessStatusCode);
        await Task.Delay(1200, default);
        Assert.Equal(2, ReportMessages(telegram).Length);
        Assert.Equal(2, pilot.Snapshot().ManagerReports.Count);
        Assert.Equal(financials, ReportFinancials(pilot));

        // A restart cannot prove an in-flight send; sent reports are never replayed.
        host.Dispose();
        var restartedTelegram = new FakeTelegram { StopPolling = true };
        using var restarted = sandbox.Host(restartedTelegram, new FakeModel(), clock: clock);
        using var ownerAgain = Client(restarted);
        await Task.Delay(1500, default);
        Assert.Empty(ReportMessages(restartedTelegram));
        var again = (await ownerAgain.GetFromJsonAsync<JsonElement>("/api/manager-reports")).GetProperty("reports").EnumerateArray().ToArray();
        Assert.Equal(2, again.Length);
        Assert.All(again, row => Assert.Equal("sent", row.GetProperty("status").GetString()));
        Assert.Equal(financials, ReportFinancials(restarted.Services.GetRequiredService<Pilot>()));
    }

    [StageFact]
    public async Task D11ManagerReportHonorsRecipientsRecoveryEmergencyAndUnknownScope()
    {
        // 1. No configured recipient: nothing queued and nothing sent.
        using (var sandbox = new Sandbox())
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, []);
            var clock = PolicyClock();
            var telegram = new FakeTelegram { StopPolling = true };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی بدون گیرنده"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Task.Delay(800, default);
            Assert.Empty(pilot.Snapshot().ManagerReports);
            Assert.Empty(ReportMessages(telegram));
            Assert.False(await pilot.DispatchManagerReport((_, _, _) => throw new InvalidOperationException("no recipient"), default));
        }

        // 2. Emergency stop active at close: no report queued, no dispatch.
        using (var sandbox = new Sandbox(additionalStaff: [PolicyManager], managerPolicy: PolicySettings))
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, [Owner, PolicyManager.TelegramId]);
            var clock = PolicyClock();
            var telegram = new FakeTelegram { StopPolling = true };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی توقف اضطراری"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Task.Delay(800, default);
            Assert.Empty(pilot.Snapshot().ManagerReports);
            Assert.Empty(ReportMessages(telegram));
            Assert.False(await pilot.DispatchManagerReport((_, _, _) => throw new InvalidOperationException("emergency"), default));
        }

        // 3. Recovery hold: close is recorded but no report is queued or sent until resumed.
        using (var sandbox = new Sandbox(additionalStaff: [PolicyManager], managerPolicy: PolicySettings))
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, [Owner, PolicyManager.TelegramId]);
            var clock = PolicyClock();
            File.WriteAllText(Path.Combine(sandbox.DataPath, "store.recovery"), Guid.NewGuid().ToString("D"));
            var telegram = new FakeTelegram { StopPolling = true };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.True(pilot.RecoveryHeld);
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی بازیابی"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, closed.StatusCode);
            await Task.Delay(500, default);
            Assert.Empty(pilot.Snapshot().ManagerReports);
            Assert.Empty(ReportMessages(telegram));
            Assert.False(await pilot.DispatchManagerReport((_, _, _) => throw new InvalidOperationException("recovery held"), default));
        }

        // 3b. Configured report time: closing before SendAt queues nothing; the schedule queues once when it passes.
        using (var sandbox = new Sandbox())
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, "19:00", [Owner]);
            var clock = PolicyClock();
            var telegram = new FakeTelegram { StopPolling = true };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی زمان گزارش"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Task.Delay(900, default);
            Assert.Empty(pilot.Snapshot().ManagerReports);
            Assert.Empty(ReportMessages(telegram));
            clock.Now = AtSettlement("19:00:01");
            await Until(owner, _ => ReportMessages(telegram).Length >= 1);
            var scheduled = Assert.Single(pilot.Snapshot().ManagerReports);
            Assert.Equal("report:2026-01-15:101", scheduled.Key);
            Assert.NotNull(scheduled.QueuedAt);
        }

        // 4. Manager whose scope matches no readable customer gets unknown figures, never zero;
        //    group and customer chats receive nothing.
        var unscoped = Account(109, StaffRole.Manager, new string('7', 64));
        var policy = PolicySettings with { Scopes = new(PolicySettings.Scopes!)
        {
            [104] = new(["12", "21"], GlobalEmergency: true), [109] = new(["99"])
        } };
        using (var sandbox = new Sandbox(additionalStaff: [PolicyManager, unscoped], managerPolicy: policy))
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, [unscoped.TelegramId]);
            var clock = PolicyClock();
            var telegram = new FakeTelegram { StopPolling = true };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            using var unknown = Client(host);
            unknown.DefaultRequestHeaders.Authorization = new("Bearer", new string('7', 64));
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی دامنه نامعلوم"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Until(owner, _ => ReportMessages(telegram).Length >= 1);
            var sent = Assert.Single(ReportMessages(telegram));
            Assert.Equal(unscoped.TelegramId, sent.GetProperty("chat_id").GetInt64());
            Assert.Contains("نامشخص", sent.GetProperty("text").GetString());
            Assert.DoesNotContain(telegram.Sent, row => row.GetProperty("chat_id").GetInt64() is Group12 or Group21 or CustomerSender);
            var own = Assert.Single((await unknown.GetFromJsonAsync<JsonElement>("/api/manager-reports")).GetProperty("reports").EnumerateArray());
            Assert.Equal("unknown", own.GetProperty("payload").GetProperty("scope").GetString());
            Assert.All(own.GetProperty("payload").GetProperty("metrics").EnumerateArray(), metric =>
            {
                Assert.Equal(JsonValueKind.Null, metric.GetProperty("count").ValueKind);
                Assert.Equal(JsonValueKind.Null, metric.GetProperty("amountIrr").ValueKind);
            });
            Assert.Equal(JsonValueKind.Null, own.GetProperty("payload").GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("key").GetString() == "outstanding").GetProperty("count").ValueKind);
        }
    }

    [StageFact]
    public async Task D11ManagerReportBoundedRetryUnknownNeverResentAndNoFinancialChange()
    {
        // Definite Telegram rejection (HTTP 400): three bounded attempts, then failed.
        using (var sandbox = new Sandbox())
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, [Owner]);
            var clock = PolicyClock();
            var attempts = 0;
            var telegram = new FakeTelegram
            {
                StopPolling = true,
                SendOutcome = body =>
                {
                    if (!(body.GetProperty("text").GetString() ?? "").Contains("گزارش روزانه", StringComparison.Ordinal)) return null;
                    Interlocked.Increment(ref attempts);
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
            };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var financials = ReportFinancials(pilot);
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی تلاش"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Until(owner, _ => pilot.Snapshot().ManagerReports.Single().Status == "retry");
            Assert.Equal(1, attempts);
            clock.Now = clock.Now.AddSeconds(31);
            await Until(owner, _ => pilot.Snapshot().ManagerReports.Single().Attempts!.Length == 2 && pilot.Snapshot().ManagerReports.Single().Status == "retry");
            clock.Now = clock.Now.AddSeconds(31);
            await Until(owner, _ => pilot.Snapshot().ManagerReports.Single().Status == "failed");
            Assert.Equal(3, attempts);
            clock.Now = clock.Now.AddMinutes(10);
            await Task.Delay(1000, default);
            Assert.Equal(3, attempts);
            var report = Assert.Single(pilot.Snapshot().ManagerReports);
            Assert.Equal(3, report.Attempts!.Length);
            Assert.All(report.Attempts, attempt => Assert.Equal("retry", attempt.Outcome));
            Assert.Equal(financials, ReportFinancials(pilot));
        }

        // Unknown outcome: never blindly resent; one attempt only.
        using (var sandbox = new Sandbox())
        {
            using var database = new StageTests.StageSandbox();
            sandbox.Activate(database.Connection);
            ConfigureManagerReports(sandbox, true, null, [Owner]);
            var clock = PolicyClock();
            var attempts = 0;
            var telegram = new FakeTelegram
            {
                StopPolling = true,
                SendOutcome = body =>
                {
                    if (!(body.GetProperty("text").GetString() ?? "").Contains("گزارش روزانه", StringComparison.Ordinal)) return null;
                    Interlocked.Increment(ref attempts);
                    throw new OperationCanceledException("synthetic response timeout");
                }
            };
            using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
            using var owner = Client(host);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var financials = ReportFinancials(pilot);
            clock.Now = AtSettlement("18:05:00");
            using var closed = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی نامعلوم"));
            Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
            await Until(owner, _ => pilot.Snapshot().ManagerReports.Single().Status == "unknown");
            Assert.Equal(1, attempts);
            clock.Now = clock.Now.AddMinutes(10);
            await Task.Delay(1200, default);
            Assert.Equal(1, attempts);
            var report = Assert.Single(pilot.Snapshot().ManagerReports);
            Assert.Equal("unknown", report.Status);
            Assert.Null(report.Message);
            Assert.Single(report.Attempts!);
            Assert.Equal(financials, ReportFinancials(pilot));
        }
    }

    [StageFact]
    public async Task D11DashboardGapMetricsDrillDownAndReportRouteScope()
    {
        var support = Account(107, StaffRole.Support, new string('f', 64));
        using var sandbox = GapSandbox(support);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        ConfigureManagerReports(sandbox, true, null, [Owner, PolicyManager.TelegramId]);
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_D11_UI_FIXTURE") is { } fixture)
            await WriteManagerReportUiFixture(fixture);
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        using (var seed = new Pilot(PostingSettings(), clock, fake, fake))
            await SeedGapState(seed, clock, fake);
        var telegram = new FakeTelegram { StopPolling = true };
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var owner = Client(host);
        using var manager = Client(host);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        var path = "/api/dashboard?from=2026-01-15&to=2026-01-15";

        // Before the next Tehran day the order is due today, not overdue.
        var dueToday = await manager.GetFromJsonAsync<JsonElement>(path + "&metric=overdue");
        Assert.Equal(0, dueToday.GetProperty("overdue").GetInt32());

        var duplicates = await manager.GetFromJsonAsync<JsonElement>(path + "&metric=duplicate_suspected");
        Assert.Equal(2, duplicates.GetProperty("duplicateSuspected").GetInt32());
        Assert.Equal(2, duplicates.GetProperty("totalCases").GetInt32());
        Assert.Equal(new[] { "duplicate_digest", "duplicate_payment" }, duplicates.GetProperty("cases")
            .EnumerateArray().Select(item => item.GetProperty("status").GetString()).OrderBy(value => value).ToArray());
        Assert.DoesNotContain("synthetic-private-content", duplicates.GetRawText());

        var surplus = await manager.GetFromJsonAsync<JsonElement>(path + "&metric=overpayment_surplus");
        Assert.Equal(1, surplus.GetProperty("overpaymentSurplus").GetInt32());
        Assert.Equal((SplitGross - SplitOrdinary).ToString(), surplus.GetProperty("overpaymentSurplusIrr").GetString());
        var surplusCase = Assert.Single(surplus.GetProperty("cases").EnumerateArray());
        Assert.Equal((SplitGross - SplitOrdinary).ToString(), surplusCase.GetProperty("amountIrr").GetString());
        Assert.Equal("approved", surplusCase.GetProperty("status").GetString());

        // Next Tehran day: the unposted order 1 (5B IRR) is overdue.
        clock.Now = AtSettlement("10:00:00").AddDays(1);
        var overdue = await manager.GetFromJsonAsync<JsonElement>(path + "&metric=overdue");
        Assert.Equal(1, overdue.GetProperty("overdue").GetInt32());
        Assert.Equal(SplitOrdinary.ToString(), overdue.GetProperty("overdueIrr").GetString());
        var overdueCase = Assert.Single(overdue.GetProperty("cases").EnumerateArray());
        Assert.Equal("1", overdueCase.GetProperty("id").GetString());
        Assert.Equal("unpaid", overdueCase.GetProperty("status").GetString());
        Assert.Equal(SplitOrdinary.ToString(), overdueCase.GetProperty("amountIrr").GetString());
        var laterPeriod = await manager.GetFromJsonAsync<JsonElement>("/api/dashboard?from=2026-01-16&to=2026-01-16&metric=overdue");
        Assert.Equal(0, laterPeriod.GetProperty("overdue").GetInt32());
        Assert.Equal("0", laterPeriod.GetProperty("overdueIrr").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/dashboard?metric=duplicate_unknown")).StatusCode);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/manager-reports")).StatusCode);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", new string('f', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/manager-reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/dashboard")).StatusCode);
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/manager-reports")).StatusCode);

        // Close on the next Tehran day: day 2026-01-15 closes, reports queue only for owner and scoped manager.
        using var closedResponse = await owner.PostAsJsonAsync("/api/settlement-day/close", new CloseDayInput(PolicyDay, "بستن مصنوعی داشبورد"));
        Assert.True(closedResponse.IsSuccessStatusCode, await closedResponse.Content.ReadAsStringAsync());
        await Until(owner, _ => ReportMessages(telegram).Length >= 2);
        var ownerReports = await owner.GetFromJsonAsync<JsonElement>("/api/manager-reports?day=2026-01-15");
        Assert.Equal(2, ownerReports.GetProperty("reports").GetArrayLength());
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/manager-reports?day=2026-01-16")).GetProperty("reports").GetArrayLength());
        var managerReport = Assert.Single((await manager.GetFromJsonAsync<JsonElement>("/api/manager-reports")).GetProperty("reports").EnumerateArray());
        Assert.Equal(SplitOrdinary.ToString(), Metric(managerReport, "outstanding").GetProperty("amountIrr").GetString());
        Assert.Equal(0, Metric(managerReport, "paid").GetProperty("count").GetInt32());
    }

    [Fact]
    public void D11ReportTextAndDayKeyAreDeterministic()
    {
        var day = new DateOnly(2026, 1, 15);
        Assert.Equal("report:2026-01-15:104", ManagerReports.DayKey(day, 104));
        Assert.Equal(ManagerReports.DayKey(day, 104), ManagerReports.DayKey(day, 104));
        Assert.NotEqual(ManagerReports.DayKey(day, 104), ManagerReports.DayKey(day, 105));
        Assert.NotEqual(ManagerReports.DayKey(day, 104), ManagerReports.DayKey(day.AddDays(1), 104));
        var payload = new ManagerReportPayload(day, "scoped", ["12"],
        [
            new ReportMetric("due", 2, "5000000490", []),
            new ReportMetric("timing_open", 1, null, ["case"]),
            new ReportMetric("paid", null, null, [])
        ]);
        var text = payload.Text();
        Assert.Contains("گزارش روزانهٔ تسویهٔ 2026-01-15", text);
        Assert.Contains("دامنه: مشتریان 12", text);
        Assert.Contains("دستورهای سررسید روز: 2 · 5000000490 ریال", text);
        Assert.Contains("موارد زمانی باز: 1", text);
        Assert.DoesNotContain("موارد زمانی باز: 1 ·", text);
        Assert.Contains("پرداخت تأییدشده: نامشخص", text);
        var unknown = new ManagerReportPayload(day, "unknown", [], [new ReportMetric("due", null, null, [])]);
        Assert.Contains("دامنه: نامشخص", unknown.Text());
        Assert.Contains("دستورهای سررسید روز: نامشخص", unknown.Text());
        Assert.All(ManagerReports.MetricKeys, key => Assert.True(ManagerReports.PersianLabels.ContainsKey(key)));
    }

    private static async Task WriteManagerReportUiFixture(string fixture)
    {
        using var sandbox = GapSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        using (var seed = new Pilot(LoadPolicySettings() with { MockPostingEnabled = true }, clock, fake, fake))
            await SeedGapState(seed, clock, fake);
        Directory.CreateDirectory(fixture);
        var dataPath = Path.Combine(fixture, "data");
        Directory.CreateDirectory(dataPath);
        foreach (var name in new[] { "originals.key" })
            if (File.Exists(Path.Combine(sandbox.DataPath, name)))
                File.Copy(Path.Combine(sandbox.DataPath, name), Path.Combine(dataPath, name), overwrite: true);
        var store = JsonNode.Parse(File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json")))!.AsObject();
        object MetricNode(string key, int count, string? amount, params string[] ids) => new { key, count, amountIrr = amount, ids };
        JsonNode Report(string recipientRole, long recipient, string scope) => JsonNode.Parse(JsonSerializer.Serialize(new
        {
            key = $"report:2026-01-15:{recipient}", day = "2026-01-15", recipient, recipientRole, status = "sent",
            message = 900 + recipient, queuedAt = clock.Now, text = "گزارش روزانهٔ تسویهٔ 2026-01-15",
            attempts = new[] { new { at = clock.Now, outcome = "sent" } },
            payload = new
            {
                day = "2026-01-15", scope, customers = new[] { "12", "21" },
                metrics = new[]
                {
                    MetricNode("due", 1, SplitOrdinary.ToString()), MetricNode("settled", 0, "0"),
                    MetricNode("outstanding", 1, SplitOrdinary.ToString(), "1"), MetricNode("partial", 0, "0"),
                    MetricNode("paid", 0, "0"), MetricNode("non_payment", 0, "0"),
                    MetricNode("timing_open", 0, null), MetricNode("incomplete_pair", 0, null),
                    MetricNode("delivery_failure", 0, null), MetricNode("cancelled", 0, null),
                    MetricNode("unknown_due", 0, null), MetricNode("unknown_timing", 0, null)
                }
            }
        }))!;
        store["managerReports"] = new JsonArray(Report("manager", PolicyManager.TelegramId, "scoped"), Report("owner", Owner, "all"));
        File.WriteAllText(Path.Combine(dataPath, "store.json"), store.ToJsonString());
        var fixtureSettings = LoadPolicySettings() with
        {
            StoreConnection = null, ActivateStagedStore = false, DataPath = dataPath,
            Panel = new() { Port = 51962 }, Telegram = new()
        };
        var configPath = Path.Combine(fixture, "fixture.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(fixtureSettings, DashboardJson));
        ConfigureManagerReports(configPath, true, null, [Owner, PolicyManager.TelegramId]);
    }
}
