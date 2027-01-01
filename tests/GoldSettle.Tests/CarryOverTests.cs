using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D03A1 — carry-over selection backend (Q-25 approved 2026-12-25; C-03 unchanged).
// Evidence class: real application host/HTTP API + disposable PostgreSQL + synthetic
// obligations/shares (created through the real trade/review APIs) + FakeTelegram/FakeModel/TestClock.
// No real Kimia, money movement, customer messages or Telegram traffic.
public sealed partial class BaselineTests
{
    private static async Task<JsonElement> CarryOverJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // E2E-D03A1-1: full/partial selection totals, remainder stays today's allocation, separate
    // next-day execution records, no financial effect, and original obligation/history untouched.
    [StageFact]
    public async Task D03A1_FullAndPartialSelectionTotalsAndRemainderStaysToday()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D03A1-1-500");
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D03A1-1-300");
        var before = pilot.Snapshot();
        var obligationsBefore = before.Obligations.ToArray();
        var changesBefore = before.TradeChanges.ToArray();
        clock.Now = Tehran(2026, 1, 15, 18, 5);

        var initial = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day/carry-over?day=2026-01-15");
        Assert.Equal("2026-01-15", initial.GetProperty("day").GetString());
        Assert.Equal("2026-01-16", initial.GetProperty("toDay").GetString());
        Assert.Equal("18:00", initial.GetProperty("cutoff").GetString());
        Assert.Equal("Asia/Tehran", initial.GetProperty("timeZone").GetString());
        var initialRows = initial.GetProperty("obligations").EnumerateArray().ToDictionary(r => r.GetProperty("obligationId").GetGuid());
        Assert.Equal(2, initialRows.Count);
        Assert.All(initialRows.Values, row =>
        {
            Assert.False(row.GetProperty("locked").GetBoolean());
            Assert.Equal("2026-01-15", row.GetProperty("originalDue").GetString());
            Assert.Equal("overdue", row.GetProperty("originalOverdueStatus").GetString());
            Assert.Equal("0", row.GetProperty("carriedIrr").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("nextDayExecution").ValueKind);
        });
        Assert.Equal("500000000", initialRows[o500].GetProperty("openIrr").GetString());
        Assert.Equal("500000000", initialRows[o500].GetProperty("remainingTodayIrr").GetString());

        using var overOpen = await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o500, amountIrr = 500000001L } }, reason = "زیاد"
        });
        Assert.Equal(HttpStatusCode.BadRequest, overOpen.StatusCode);

        var carry = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15",
            items = new[]
            {
                new { obligationId = o500, amountIrr = 400000000L },
                new { obligationId = o300, amountIrr = 300000000L }
            },
            reason = "  انتقال آزمایشی  "
        }));
        var carryId = carry.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, carryId);
        Assert.Equal("2026-01-15", carry.GetProperty("fromDay").GetString());
        Assert.Equal("2026-01-16", carry.GetProperty("toDay").GetString());
        Assert.Equal("selected", carry.GetProperty("status").GetString());
        Assert.Equal(1, carry.GetProperty("version").GetInt64());
        Assert.Equal(102, carry.GetProperty("createdBy").GetInt64());
        Assert.Equal("انتقال آزمایشی", carry.GetProperty("reason").GetString());
        Assert.Equal(700000000L, carry.GetProperty("totalIrr").GetInt64());
        var items = carry.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal(new[] { o500, o300 }, items.Select(item => item.GetProperty("obligationId").GetGuid()).ToArray());
        Assert.Equal(new long[] { 400000000L, 300000000L }, items.Select(item => item.GetProperty("amountIrr").GetInt64()).ToArray());
        Assert.All(items, item =>
        {
            Assert.Equal("2026-01-15", item.GetProperty("originalDue").GetString());
            Assert.Equal("overdue", item.GetProperty("originalOverdueStatus").GetString());
        });
        var executions = carry.GetProperty("nextDayExecutions").EnumerateArray().ToArray();
        Assert.Equal(2, executions.Length);
        Assert.Equal(2, executions.Select(e => e.GetProperty("operationKey").GetString()).Distinct().Count());
        Assert.All(executions, execution =>
        {
            Assert.Equal(carryId, execution.GetProperty("carryOverId").GetGuid());
            Assert.Equal("2026-01-16", execution.GetProperty("executionDay").GetString());
            Assert.Equal("scheduled", execution.GetProperty("status").GetString());
        });
        var execution500 = executions.Single(e => e.GetProperty("obligationId").GetGuid() == o500);
        Assert.Equal($"carry:{carryId:N}:{o500:N}", execution500.GetProperty("operationKey").GetString());
        Assert.Equal(400000000L, execution500.GetProperty("amountIrr").GetInt64());

        var afterView = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day/carry-over?day=2026-01-15");
        var rows = afterView.GetProperty("obligations").EnumerateArray().ToDictionary(r => r.GetProperty("obligationId").GetGuid());
        Assert.Equal("400000000", rows[o500].GetProperty("carriedIrr").GetString());
        Assert.Equal("100000000", rows[o500].GetProperty("remainingTodayIrr").GetString());
        Assert.Equal("500000000", rows[o500].GetProperty("openIrr").GetString());
        Assert.Equal("300000000", rows[o300].GetProperty("carriedIrr").GetString());
        Assert.Equal("0", rows[o300].GetProperty("remainingTodayIrr").GetString());
        Assert.True(rows[o500].GetProperty("locked").GetBoolean());
        Assert.Equal("carry_over_scheduled", rows[o500].GetProperty("lockReason").GetString());
        Assert.Equal("2026-01-16", rows[o500].GetProperty("nextDayExecution").GetProperty("executionDay").GetString());
        Assert.Equal("scheduled", rows[o500].GetProperty("nextDayExecution").GetProperty("status").GetString());
        Assert.Equal("2026-01-15", rows[o500].GetProperty("originalDue").GetString());
        Assert.Equal("overdue", rows[o500].GetProperty("originalOverdueStatus").GetString());
        Assert.Equal(1, afterView.GetProperty("carryOvers").GetArrayLength());
        Assert.Equal(2, afterView.GetProperty("nextDayExecutions").GetArrayLength());
        Assert.Equal("700000000", afterView.GetProperty("totals").GetProperty("totalIrr").GetString());
        Assert.Equal("100000000", afterView.GetProperty("totals").GetProperty("totalRemainingTodayIrr").GetString());
        Assert.Equal(2, afterView.GetProperty("totals").GetProperty("lockedCount").GetInt32());

        var state = pilot.Snapshot();
        Assert.Equal(obligationsBefore, state.Obligations.ToArray());
        Assert.Equal(changesBefore, state.TradeChanges.ToArray());
        Assert.Equal(new DateOnly(2026, 1, 15), state.Obligations.Single(o => o.Id == o500).Due);
        Assert.Equal(500000000L, state.Obligations.Single(o => o.Id == o500).OpenIrr);
        Assert.Equal(1, state.Obligations.Single(o => o.Id == o500).Version);
        Assert.Single(state.CarryOvers);
        Assert.Equal(2, state.NextDayExecutions.Count);
        Assert.Empty(state.Orders);
        Assert.Empty(state.Entries);
        Assert.Empty(state.Postings);
        Assert.Empty(state.PaymentClaims);
        Assert.Empty(state.Allocations);
        Assert.Empty(state.DayClosures);
        var audit = Assert.Single(state.Activity, item => item.Kind == "carry_over");
        Assert.Contains($"id={carryId:D}", audit.Outcome);
        Assert.Contains("fromDay=2026-01-15", audit.Outcome);
        Assert.Contains("toDay=2026-01-16", audit.Outcome);
        Assert.Contains("totalIrr=700000000", audit.Outcome);
        using var db = new StoreDb(database.Connection);
        Assert.Empty(db.Orders);
        Assert.Empty(db.Entries);
        Assert.Empty(db.Outbox);
    }

    // E2E-D03A1-2: an active allocation hold (pending ObligationShare from real Q-22 matching) locks the
    // obligation; carrying it is rejected and the hold/claim/obligation are never moved or changed.
    [StageFact]
    public async Task D03A1_ActiveHoldLockedAndNotMoved()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 7401, 41, 300 * D05Million, "AB-3001");
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o300 = await CreateObligationViaApi(op, accountant, "300000000", "D03A1-2-300");
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D03A1-2-500");
        clock.Now = Tehran(2026, 1, 15, 17, 55);
        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("matched", review.Status);
        var share = Assert.Single(review.Match!.ObligationShares!);
        Assert.Equal(o300, share.ObligationId);
        Assert.Equal(300 * D05Million, share.ShareIrr);
        var held = pilot.Snapshot();
        var shareBefore = Assert.Single(held.PaymentShares);
        Assert.Equal("pending", shareBefore.Status);
        var claimBefore = Assert.Single(held.PaymentClaims);
        clock.Now = Tehran(2026, 1, 15, 18, 5);

        var view = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day/carry-over?day=2026-01-15");
        var rows = view.GetProperty("obligations").EnumerateArray().ToDictionary(r => r.GetProperty("obligationId").GetGuid());
        Assert.True(rows[o300].GetProperty("locked").GetBoolean());
        Assert.Equal("active_allocation", rows[o300].GetProperty("lockReason").GetString());
        Assert.Equal("0", rows[o300].GetProperty("carriedIrr").GetString());
        Assert.False(rows[o500].GetProperty("locked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[o500].GetProperty("lockReason").ValueKind);

        using (var locked = await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o300, amountIrr = 100000000L } }, reason = "قفل"
        }))
            Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        var blocked = pilot.Snapshot();
        Assert.Empty(blocked.CarryOvers);
        Assert.Empty(blocked.NextDayExecutions);
        Assert.Equal(shareBefore, Assert.Single(blocked.PaymentShares));
        Assert.Equal(JsonSerializer.Serialize(claimBefore), JsonSerializer.Serialize(Assert.Single(blocked.PaymentClaims)));
        Assert.Equal(held.Obligations, blocked.Obligations);
        Assert.Empty(blocked.Orders);
        Assert.Empty(blocked.Entries);
        Assert.Empty(blocked.Postings);

        var carry = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o500, amountIrr = 200000000L } }, reason = "انتقال آزاد"
        }));
        Assert.Equal("selected", carry.GetProperty("status").GetString());
        Assert.Equal(o500, Assert.Single(carry.GetProperty("items").EnumerateArray()).GetProperty("obligationId").GetGuid());
        var after = pilot.Snapshot();
        Assert.Equal(shareBefore, Assert.Single(after.PaymentShares));
        Assert.Equal(JsonSerializer.Serialize(claimBefore), JsonSerializer.Serialize(Assert.Single(after.PaymentClaims)));
        Assert.Equal(held.Obligations, after.Obligations);
        Assert.Single(after.CarryOvers);
        Assert.Single(after.NextDayExecutions);
        Assert.Empty(after.Orders);
        Assert.Empty(after.Entries);
        Assert.Empty(after.Postings);
    }

    // E2E-D03A1-3: repeat request and restart are idempotent (same CarryOver id/version/items and same
    // NextDayExecution OperationKey; no duplicate rows or audit), and the trailing projection lists persist.
    [StageFact]
    public async Task D03A1_RepeatAndRestartIdempotent()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        Guid obligationId;
        Guid carryId;
        string[] operationKeys;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            obligationId = await CreateObligationViaApi(op, accountant, "500000000", "D03A1-3-500");
            clock.Now = Tehran(2026, 1, 15, 18, 5);
            var payload = new
            {
                day = "2026-01-15", items = new[] { new { obligationId, amountIrr = 250000000L } }, reason = "تکرار"
            };
            var first = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", payload));
            carryId = first.GetProperty("id").GetGuid();
            operationKeys = first.GetProperty("nextDayExecutions").EnumerateArray()
                .Select(e => e.GetProperty("operationKey").GetString()!).ToArray();
            var auditBefore = pilot.Snapshot().Activity.Count;

            var second = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", payload));
            Assert.Equal(carryId, second.GetProperty("id").GetGuid());
            Assert.Equal(1, second.GetProperty("version").GetInt64());
            Assert.Equal(operationKeys, second.GetProperty("nextDayExecutions").EnumerateArray()
                .Select(e => e.GetProperty("operationKey").GetString()!).ToArray());
            var unchanged = pilot.Snapshot();
            Assert.Single(unchanged.CarryOvers);
            Assert.Single(unchanged.NextDayExecutions);
            Assert.Equal(auditBefore, unchanged.Activity.Count);
            Assert.Equal(250000000L, Assert.Single(unchanged.CarryOvers).Items[0].AmountIrr);
            Assert.Equal(250000000L, Assert.Single(unchanged.NextDayExecutions).AmountIrr);

            using var db = new StoreDb(database.Connection);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^6..]);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
        }

        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(restarted))
        using (var op = TradeClient(restarted, new string('b', 64)))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var loaded = pilot.Snapshot();
            Assert.Equal(carryId, Assert.Single(loaded.CarryOvers).Id);
            Assert.Equal(operationKeys, loaded.NextDayExecutions.Select(e => e.OperationKey).ToArray());
            var payload = new
            {
                day = "2026-01-15", items = new[] { new { obligationId, amountIrr = 250000000L } }, reason = "تکرار"
            };
            var replay = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", payload));
            Assert.Equal(carryId, replay.GetProperty("id").GetGuid());
            Assert.Equal(operationKeys, replay.GetProperty("nextDayExecutions").EnumerateArray()
                .Select(e => e.GetProperty("operationKey").GetString()!).ToArray());
            var after = pilot.Snapshot();
            Assert.Single(after.CarryOvers);
            Assert.Single(after.NextDayExecutions);
            var view = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day/carry-over?day=2026-01-15");
            Assert.Equal(carryId, Assert.Single(view.GetProperty("carryOvers").EnumerateArray()).GetProperty("id").GetGuid());
            Assert.Equal("scheduled", Assert.Single(view.GetProperty("nextDayExecutions").EnumerateArray()).GetProperty("status").GetString());

            using var changed = await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
            {
                day = "2026-01-15", items = new[] { new { obligationId, amountIrr = 100000000L } }, reason = "تغییر"
            });
            Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
            Assert.Single(pilot.Snapshot().CarryOvers);
        }
    }

    // E2E-D03A1-4: unauthorized roles are 403 (anonymous 401), Owner/Operator/Manager are allowed per
    // existing settlement-day permissions, and invalid input creates no carry-over/execution.
    [StageFact]
    public async Task D03A1_Unauthorized403RoleGuardsAndValidation()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var anonymous = host.CreateClient();
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = (await TradeObligated(op, accountant, amount: "500000000", unit: "irr", moznea: "1000000",
            ganjinehTradeId: "D03A1-4-500")).GetProperty("obligation").GetProperty("id").GetGuid();
        var o300 = (await TradeObligated(op, accountant, amount: "300000000", unit: "irr", moznea: "1000000",
            ganjinehTradeId: "D03A1-4-300")).GetProperty("obligation").GetProperty("id").GetGuid();
        clock.Now = Tehran(2026, 1, 15, 18, 5);
        var payload = new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o500, amountIrr = 100000000L } }, reason = "نقش"
        };

        using (var anonGet = await anonymous.GetAsync("/api/settlement-day/carry-over?day=2026-01-15"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonGet.StatusCode);
        using (var anonPost = await anonymous.PostAsJsonAsync("/api/settlement-day/carry-over", payload))
            Assert.Equal(HttpStatusCode.Unauthorized, anonPost.StatusCode);
        foreach (var deniedClient in new[] { support, accountant })
        {
            using var get = await deniedClient.GetAsync("/api/settlement-day/carry-over?day=2026-01-15");
            Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
            using var post = await deniedClient.PostAsJsonAsync("/api/settlement-day/carry-over", payload);
            Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        }
        Assert.Empty(pilot.Snapshot().CarryOvers);

        using (var overOpen = await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o500, amountIrr = 500000001L } }, reason = "زیاد"
        }))
            Assert.Equal(HttpStatusCode.BadRequest, overOpen.StatusCode);
        var invalid = new object[]
        {
            new { day = "2026-01-15", items = Array.Empty<object>(), reason = "خالی" },
            new { day = "2026-01-15", items = new[] { new { obligationId = o300, amountIrr = 0L } }, reason = "صفر" },
            new { day = "2026-01-15", items = new[] { new { obligationId = Guid.NewGuid(), amountIrr = 1L } }, reason = "ناموجود" },
            new { day = "2026-01-16", items = new[] { new { obligationId = o300, amountIrr = 1L } }, reason = "روز" },
            new { day = "2026-01-15", items = new[] { new { obligationId = o300, amountIrr = 1L }, new { obligationId = o300, amountIrr = 1L } }, reason = "تکراری" }
        };
        foreach (var body in invalid)
        {
            using var response = await op.PostAsJsonAsync("/api/settlement-day/carry-over", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var badGet = await owner.GetAsync("/api/settlement-day/carry-over?day=bad"))
            Assert.Equal(HttpStatusCode.BadRequest, badGet.StatusCode);
        Assert.Empty(pilot.Snapshot().CarryOvers);

        var managerResult = await CarryOverJson(await manager.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o300, amountIrr = 150000000L } }, reason = "مدیر"
        }));
        Assert.Equal("selected", managerResult.GetProperty("status").GetString());
        Assert.Equal(104, managerResult.GetProperty("createdBy").GetInt64());
        var operatorResult = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", payload));
        Assert.Equal("selected", operatorResult.GetProperty("status").GetString());
        Assert.Equal(102, operatorResult.GetProperty("createdBy").GetInt64());
        using var managerGet = await manager.GetAsync("/api/settlement-day/carry-over?day=2026-01-15");
        Assert.Equal(HttpStatusCode.OK, managerGet.StatusCode);
        Assert.Equal(2, pilot.Snapshot().CarryOvers.Count);
        Assert.Equal(2, pilot.Snapshot().NextDayExecutions.Count);
    }

    // E2E-D03A1-5: original due/overdue status and history remain unchanged after carry-over selection
    // and a next-day run record stays separate; explicit closed-day behavior and the fixed 18:00 Tehran
    // cutoff are unchanged (no new holiday/close-day rule), and no financial rows are created.
    [StageFact]
    public async Task D03A1_OriginalDueOverdueHistoryUnchangedAndClosedDayFollowsExistingHandling()
    {
        using var sandbox = ObligationSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        clock.Now = Tehran(2026, 1, 15, 9, 0);
        var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D03A1-5-500");
        var before = pilot.Snapshot();
        var obligationBefore = Assert.Single(before.Obligations);
        var changesBefore = before.TradeChanges.ToArray();
        clock.Now = Tehran(2026, 1, 15, 18, 5);

        using (var close = await owner.PostAsJsonAsync("/api/settlement-day/close",
            new CloseDayInput(new DateOnly(2026, 1, 15), "بستن آزمایشی")))
            Assert.True(close.IsSuccessStatusCode, await close.Content.ReadAsStringAsync());

        var carry = await CarryOverJson(await op.PostAsJsonAsync("/api/settlement-day/carry-over", new
        {
            day = "2026-01-15", items = new[] { new { obligationId = o500, amountIrr = 500000000L } }, reason = "پس از بستن"
        }));
        var carryId = carry.GetProperty("id").GetGuid();
        var item = Assert.Single(carry.GetProperty("items").EnumerateArray());
        Assert.Equal("2026-01-15", item.GetProperty("originalDue").GetString());
        Assert.Equal("overdue", item.GetProperty("originalOverdueStatus").GetString());
        var execution = Assert.Single(carry.GetProperty("nextDayExecutions").EnumerateArray());
        Assert.Equal("2026-01-16", execution.GetProperty("executionDay").GetString());
        Assert.Equal("scheduled", execution.GetProperty("status").GetString());

        var after = pilot.Snapshot();
        Assert.Equal(obligationBefore, Assert.Single(after.Obligations));
        Assert.Equal(changesBefore, after.TradeChanges.ToArray());
        Assert.Equal(new DateOnly(2026, 1, 15), Assert.Single(after.Obligations).Due);
        Assert.Equal(500000000L, Assert.Single(after.Obligations).OpenIrr);
        Assert.Equal("open", Assert.Single(after.Obligations).Status);
        var closure = Assert.Single(after.DayClosures);
        Assert.Equal(new DateOnly(2026, 1, 15), closure.Day);
        Assert.Single(after.CarryOvers);
        Assert.Single(after.NextDayExecutions);

        clock.Now = Tehran(2026, 1, 16, 10, 0);
        var view = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day/carry-over?day=2026-01-15");
        var row = Assert.Single(view.GetProperty("obligations").EnumerateArray());
        Assert.Equal(o500, row.GetProperty("obligationId").GetGuid());
        Assert.Equal("2026-01-15", row.GetProperty("originalDue").GetString());
        Assert.Equal("overdue", row.GetProperty("originalOverdueStatus").GetString());
        Assert.Equal("0", row.GetProperty("remainingTodayIrr").GetString());
        Assert.Equal(carryId, row.GetProperty("nextDayExecution").GetProperty("carryOverId").GetGuid());
        Assert.Equal("2026-01-16", row.GetProperty("nextDayExecution").GetProperty("executionDay").GetString());
        Assert.Equal("scheduled", row.GetProperty("nextDayExecution").GetProperty("status").GetString());
        Assert.Equal("overdue", row.GetProperty("nextDayExecution").GetProperty("originalOverdueStatus").GetString());

        var obligations = await accountant.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        var apiObligation = Assert.Single(obligations.GetProperty("items").EnumerateArray());
        Assert.Equal("2026-01-15", apiObligation.GetProperty("due").GetString());
        Assert.Equal("500000000", apiObligation.GetProperty("openIrr").GetString());
        Assert.Equal("open", apiObligation.GetProperty("status").GetString());
        Assert.Equal(1, apiObligation.GetProperty("version").GetInt64());

        Assert.Equal(new TimeOnly(18, 0), TehranClock.Cutoff);
        Assert.Equal("18:00", view.GetProperty("cutoff").GetString());
        Assert.Single(pilot.Snapshot().DayClosures);
        Assert.Empty(after.Orders);
        Assert.Empty(after.Entries);
        Assert.Empty(after.Postings);
        Assert.Empty(after.PaymentClaims);
        Assert.Empty(after.Allocations);
        using var db = new StoreDb(database.Connection);
        Assert.Empty(db.Orders);
        Assert.Empty(db.Entries);
        Assert.Empty(db.Outbox);
    }
}