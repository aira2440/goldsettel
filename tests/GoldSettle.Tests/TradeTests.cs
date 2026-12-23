using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D01A — trade registration and approval (no obligation, no Kimia call, no financial effect).
// L2 evidence: real application host/API + disposable PostgreSQL + fake Telegram/TestClock,
// including the real TelegramSensitiveApproval adapter for approval. Synthetic data only.
public sealed partial class BaselineTests
{
    private static readonly StaffAccount TradeOperator = Account(102, StaffRole.Operator, new string('b', 64));
    private static readonly StaffAccount TradeAccountant = Account(103, StaffRole.Accountant, new string('c', 64));
    private static readonly StaffAccount TradeManager = Account(104, StaffRole.Manager, new string('d', 64));
    private static readonly StaffAccount TradeSupport = Account(105, StaffRole.Support, new string('e', 64));

    private static HttpClient TradeClient(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static TradeDraft TradeDraftOf(string amount = "20000", string? ganjinehTradeId = "000123",
        string direction = "CompanySale", string kind = "InsideGanjineh", string unit = "toman",
        string? moznea = "1000000", string source = "اعلام صریح گروه", string customer = "12",
        long? expectedVersion = null) =>
        new(customer, direction, kind, amount, unit, moznea, ganjinehTradeId, source, expectedVersion);

    private static async Task TradeConfirm(HttpClient owner, FakeTelegram telegram, long actor,
        (Guid Id, string Command) challenge, long update)
    {
        telegram.Enqueue(Update(update, actor, 10000 + update, challenge.Command, "private", actor));
        await Until(owner, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a =>
            a.GetProperty("kind").GetString() == "sensitive_approval" &&
            (a.GetProperty("outcome").GetString() ?? "").Contains(challenge.Id.ToString()) &&
            (a.GetProperty("outcome").GetString() ?? "").EndsWith("outcome=confirmed")));
    }

    private static async Task<JsonElement> TradeJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // E2E-D01A-1/2/3: draft lifecycle edit/reject/submit/approve through the real
    // independent private approval; self-approval and unauthorized roles are 403;
    // no obligation/financial row/outbox is created.
    [StageFact]
    public async Task TRD_DraftLifecycleAndRealSensitiveApprovalWithoutFinancialEffect()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // 1. Explicit registration by an operator creates a draft; the identifier keeps leading zeros.
        var draft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf()));
        var tradeId = draft.GetProperty("id").GetGuid();
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal(1, draft.GetProperty("version").GetInt64());
        Assert.Equal("12", draft.GetProperty("customer").GetString());
        Assert.Equal("CompanySale", draft.GetProperty("direction").GetString());
        Assert.Equal("InsideGanjineh", draft.GetProperty("kind").GetString());
        Assert.Equal("200000", draft.GetProperty("amountIrr").GetString());
        Assert.Equal("20000", draft.GetProperty("amountToman").GetString());
        Assert.Equal("toman", draft.GetProperty("unit").GetString());
        Assert.Equal("10000000", draft.GetProperty("mozneaIrr").GetString());
        Assert.Equal("000123", draft.GetProperty("ganjinehTradeId").GetString());
        Assert.Equal("102", draft.GetProperty("createdBy").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("approvedBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("weightGramsX100").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("weightState").ValueKind);

        // 2. Role scopes: Manager reads but cannot register; Support has no trade access.
        using (var managerPost = await manager.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000998")))
            Assert.Equal(HttpStatusCode.Forbidden, managerPost.StatusCode);
        using (var supportPost = await support.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000999")))
            Assert.Equal(HttpStatusCode.Forbidden, supportPost.StatusCode);
        using (var managerList = await manager.GetAsync("/api/trades"))
            Assert.Equal(HttpStatusCode.OK, managerList.StatusCode);
        using (var supportList = await support.GetAsync("/api/trades"))
            Assert.Equal(HttpStatusCode.Forbidden, supportList.StatusCode);
        using (var one = await owner.GetAsync($"/api/trades/{tradeId}"))
            Assert.Equal(HttpStatusCode.OK, one.StatusCode);

        // 3. Draft edit before approval (B-04); stale version is 409 and history keeps before/after.
        var edited = await TradeJson(await op.PutAsJsonAsync($"/api/trades/{tradeId}", TradeDraftOf(amount: "25000", expectedVersion: 1)));
        Assert.Equal("draft", edited.GetProperty("status").GetString());
        Assert.Equal(2, edited.GetProperty("version").GetInt64());
        Assert.Equal("250000", edited.GetProperty("amountIrr").GetString());
        using (var stale = await op.PutAsJsonAsync($"/api/trades/{tradeId}", TradeDraftOf(amount: "26000", expectedVersion: 1)))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // 4. Draft rejection before approval; terminal states reject every further transition with 409.
        var rejectedDraft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000124", amount: "30000")));
        var rejectedId = rejectedDraft.GetProperty("id").GetGuid();
        var rejected = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{rejectedId}/reject", new TradeRejection(1, "اعلام نادرست آزمایشی")));
        Assert.Equal("rejected", rejected.GetProperty("status").GetString());
        Assert.Equal("اعلام نادرست آزمایشی", rejected.GetProperty("rejectReason").GetString());
        Assert.Equal(2, rejected.GetProperty("version").GetInt64());
        using (var resubmit = await op.PostAsJsonAsync($"/api/trades/{rejectedId}/submit", new TradeAction(2)))
            Assert.Equal(HttpStatusCode.Conflict, resubmit.StatusCode);
        using (var reedit = await op.PutAsJsonAsync($"/api/trades/{rejectedId}", TradeDraftOf(ganjinehTradeId: "000124", expectedVersion: 2)))
            Assert.Equal(HttpStatusCode.Conflict, reedit.StatusCode);
        using (var rereject = await op.PostAsJsonAsync($"/api/trades/{rejectedId}/reject", new TradeRejection(2, "دوباره")))
            Assert.Equal(HttpStatusCode.Conflict, rereject.StatusCode);

        // 5. Submit moves draft → pending_approval; pending drafts can no longer be edited.
        var pending = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/submit", new TradeAction(2)));
        Assert.Equal("pending_approval", pending.GetProperty("status").GetString());
        Assert.Equal(3, pending.GetProperty("version").GetInt64());
        using (var pendingEdit = await op.PutAsJsonAsync($"/api/trades/{tradeId}", TradeDraftOf(amount: "26000", expectedVersion: 3)))
            Assert.Equal(HttpStatusCode.Conflict, pendingEdit.StatusCode);

        // 6. Self-approval is rejected fail-closed even after a valid private approval is confirmed.
        var body = JsonSerializer.Serialize(new TradeAction(3), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var self = await CMApprovalStart(op, $"/api/trades/{tradeId}/approve", body);
        await TradeConfirm(owner, telegram, TradeOperator.TelegramId, self, ++update);
        using (var selfApproved = await CMApprovalRequest(op, $"/api/trades/{tradeId}/approve", body, self.Id))
            Assert.Equal(HttpStatusCode.Forbidden, selfApproved.StatusCode);
        var afterSelf = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{tradeId}");
        Assert.Equal("pending_approval", afterSelf.GetProperty("status").GetString());
        Assert.Equal(3, afterSelf.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, afterSelf.GetProperty("approvedBy").ValueKind);

        // 7. Another staff member cannot reuse the challenge actor's approval identifier.
        var challenge = await CMApprovalStart(accountant, $"/api/trades/{tradeId}/approve", body);
        using (var wrongActor = await CMApprovalRequest(op, $"/api/trades/{tradeId}/approve", body, challenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, wrongActor.StatusCode);
        using (var unapproved = await CMApprovalRequest(accountant, $"/api/trades/{tradeId}/approve", body, challenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, unapproved.StatusCode);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, challenge, ++update);
        var approved = await TradeJson(await CMApprovalRequest(accountant, $"/api/trades/{tradeId}/approve", body, challenge.Id));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(4, approved.GetProperty("version").GetInt64());
        Assert.Equal("103", approved.GetProperty("approvedBy").GetString());
        Assert.NotEqual(JsonValueKind.Null, approved.GetProperty("approvedAt").ValueKind);
        using (var replay = await CMApprovalRequest(accountant, $"/api/trades/{tradeId}/approve", body, challenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        using (var postReject = await op.PostAsJsonAsync($"/api/trades/{tradeId}/reject", new TradeRejection(4, "پس از تأیید")))
            Assert.Equal(HttpStatusCode.Conflict, postReject.StatusCode);
        using (var postSubmit = await op.PostAsJsonAsync($"/api/trades/{tradeId}/submit", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Conflict, postSubmit.StatusCode);

        // 8. History and audit are append-only; no obligation/financial/outbox row exists.
        var state = pilot.Snapshot();
        Assert.Equal(2, state.Trades.Count);
        var trade = state.Trades.Single(x => x.Id == tradeId);
        Assert.Equal("approved", trade.Status);
        Assert.Equal(TradeOperator.TelegramId, trade.CreatedBy);
        Assert.Equal(TradeAccountant.TelegramId, trade.ApprovedBy);
        var history = state.TradeChanges.Where(x => x.TradeId == tradeId).ToArray();
        Assert.Equal(new[] { "create", "edit", "submit", "approve" }, history.Select(x => x.Action).ToArray());
        Assert.Equal(new[] { 200000L, 250000L, 250000L }, history.Skip(1).Select(x => x.Before!.AmountIrr).ToArray());
        Assert.Equal(new[] { 250000L, 250000L, 250000L }, history.Skip(1).Select(x => x.After.AmountIrr).ToArray());
        Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={tradeId}") && x.Outcome.Contains("action=approve"));
        Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={tradeId}") && x.Outcome.Contains("action=edit"));
        Assert.Empty(state.Orders);
        Assert.Empty(state.Entries);
        Assert.Empty(state.Postings);
        Assert.Empty(state.PaymentClaims);
        Assert.Empty(state.Allocations);
        Assert.Empty(state.ExtraLedger);
        Assert.Empty(state.NonPaymentReports);
        Assert.Empty(state.PendingTelegram);
        Assert.Empty(state.DayNotices);
        Assert.Empty(state.ManagerReports);
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Empty(db.Outbox);
            Assert.Empty(db.Jobs);
            Assert.Contains("\"trades\"", db.Checkpoints.Single().SecurityProjection!);
            Assert.Contains("\"tradeChanges\"", db.Checkpoints.Single().SecurityProjection!);
        }
    }

    // E2E-D01A-4/5: Ganjineh identifier replay is idempotent, changed payload conflicts,
    // and a similar announcement without an identifier becomes a human review record only.
    [StageFact]
    public async Task TRD_GanjinehIdempotencyConflictAndSimilarNoIdReview()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram { StopPolling = true };
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        var first = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000777", amount: "20000")));
        var firstId = first.GetProperty("id").GetGuid();
        Assert.Equal("000777", first.GetProperty("ganjinehTradeId").GetString());

        // Identical payload replay (including Persian-digit spelling) returns the same trade without a new row.
        var replay = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000777", amount: "20000")));
        Assert.Equal(firstId, replay.GetProperty("id").GetGuid());
        Assert.Equal(1, replay.GetProperty("version").GetInt64());
        var localized = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "۰۰۰۷۷۷", amount: "20000")));
        Assert.Equal(firstId, localized.GetProperty("id").GetGuid());
        Assert.Single(pilot.Snapshot().Trades);
        Assert.Single(pilot.Snapshot().TradeChanges);

        // Same identifier with changed payload is a conflict.
        using (var conflict = await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000777", amount: "21000")))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        // Leading zeros are part of the opaque identifier: "777" is a different identifier.
        var distinct = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "777", amount: "20000")));
        Assert.NotEqual(firstId, distinct.GetProperty("id").GetGuid());
        Assert.Equal("777", distinct.GetProperty("ganjinehTradeId").GetString());

        // First announcement without an identifier creates a draft.
        var noId = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: null, amount: "15000",
            direction: "CompanyPurchase", kind: "OutsideGanjineh")));
        var noIdId = noId.GetProperty("id").GetGuid();
        Assert.Equal("draft", noId.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, noId.GetProperty("ganjinehTradeId").ValueKind);

        // The similar second no-ID announcement lands in human review; no second trade is created.
        var review = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: null, amount: "15000",
            direction: "CompanyPurchase", kind: "OutsideGanjineh")));
        Assert.Equal("review", review.GetProperty("status").GetString());
        Assert.Equal("similar_without_identifier", review.GetProperty("reason").GetString());
        Assert.Equal(noIdId, review.GetProperty("similarTradeId").GetGuid());
        Assert.NotEqual(noIdId, review.GetProperty("id").GetGuid());

        var list = await owner.GetFromJsonAsync<JsonElement>("/api/trades");
        Assert.Equal(3, list.GetProperty("items").GetArrayLength());
        Assert.Equal(1, list.GetProperty("reviews").GetArrayLength());
        Assert.Equal("review", list.GetProperty("reviews")[0].GetProperty("status").GetString());
        var state = pilot.Snapshot();
        Assert.Equal(3, state.Trades.Count);
        Assert.Single(state.TradeReviews);
        Assert.Contains(state.Activity, x => x.Kind == "trade_review" && x.Outcome.Contains($"similar={noIdId}"));
        Assert.Empty(state.Orders);
        Assert.Empty(state.Entries);
        Assert.Empty(state.Postings);
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Empty(db.Outbox);
        }
    }

    // E2E-D01A-6: schema 15 → 16 forward upgrade and restart preserve trades, statuses and history.
    [StageFact]
    public async Task TRD_RestartAndSchema15UpgradePreserveTrades()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using (var schema = new StoreDb(database.Connection))
        {
            schema.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 15,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'trades' - 'tradeChanges' - 'tradeReviews')::text;
                """);
            Assert.Equal(15, schema.Checkpoints.Single().SchemaVersion);
        }
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        Guid approvedId;
        Guid rejectedId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            var created = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000500", amount: "40000")));
            approvedId = created.GetProperty("id").GetGuid();
            await TradeJson(await op.PostAsJsonAsync($"/api/trades/{approvedId}/submit", new TradeAction(1)));
            var approved = await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{approvedId}/approve", new TradeAction(2)));
            Assert.Equal("approved", approved.GetProperty("status").GetString());
            Assert.Equal(3, approved.GetProperty("version").GetInt64());
            var second = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "000501", amount: "41000")));
            rejectedId = second.GetProperty("id").GetGuid();
            await TradeJson(await op.PostAsJsonAsync($"/api/trades/{rejectedId}/reject", new TradeRejection(1, "رد آزمایشی")));
            using var db = new StoreDb(database.Connection);
            Assert.Equal(16, db.Checkpoints.Single().SchemaVersion);
        }

        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(restarted))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            Assert.Equal(2, state.Trades.Count);
            var approved = state.Trades.Single(x => x.Id == approvedId);
            Assert.Equal("approved", approved.Status);
            Assert.Equal(3L, approved.Version);
            Assert.Equal(TradeAccountant.TelegramId, approved.ApprovedBy);
            Assert.Equal("000500", approved.GanjinehTradeId);
            var rejected = state.Trades.Single(x => x.Id == rejectedId);
            Assert.Equal("rejected", rejected.Status);
            Assert.Equal(2L, rejected.Version);
            Assert.Equal("رد آزمایشی", rejected.RejectReason);
            Assert.Equal(3, state.TradeChanges.Count(x => x.TradeId == approvedId));
            Assert.Equal(2, state.TradeChanges.Count(x => x.TradeId == rejectedId));
            Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={approvedId}") && x.Outcome.Contains("action=approve"));
            var list = await owner.GetFromJsonAsync<JsonElement>("/api/trades");
            Assert.Equal(2, list.GetProperty("items").GetArrayLength());
            var one = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{approvedId}");
            Assert.Equal("approved", one.GetProperty("status").GetString());
            Assert.Equal("103", one.GetProperty("approvedBy").GetString());
            Assert.Empty(state.Orders);
            Assert.Empty(state.Entries);
        }
        using (var schema = new StoreDb(database.Connection))
        {
            Assert.Equal(16, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(16, schema.Checkpoints.Single().SchemaVersion);
            Assert.Contains("\"trades\"", schema.Checkpoints.Single().SecurityProjection!);
            Assert.Empty(schema.Orders);
            Assert.Empty(schema.Entries);
            Assert.Empty(schema.Outbox);
        }
    }

    // Input validation: positive IRR, explicit unit/direction/kind, known customer and clean identifier.
    [Fact]
    public async Task TRD_InputValidationRejectsInvalidDraftsAndAcceptsPersianDigits()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator]);
        var telegram = new FakeTelegram { StopPolling = true };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) });
        using var op = TradeClient(host, new string('b', 64));
        using var owner = Client(host);
        var invalid = new[]
        {
            TradeDraftOf(customer: "99"),
            TradeDraftOf(direction: "Unknown"),
            TradeDraftOf(kind: "Unknown"),
            TradeDraftOf(unit: "gram"),
            TradeDraftOf(amount: "0"),
            TradeDraftOf(amount: "-5"),
            TradeDraftOf(amount: "abc"),
            TradeDraftOf(moznea: "0"),
            TradeDraftOf(source: " "),
            TradeDraftOf(ganjinehTradeId: "12 34"),
            TradeDraftOf(amount: null!)
        };
        foreach (var draft in invalid)
        {
            using var response = await op.PostAsJsonAsync("/api/trades", draft);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var state = host.Services.GetRequiredService<Pilot>().Snapshot();
        Assert.Empty(state.Trades);
        Assert.Empty(state.TradeChanges);
        Assert.DoesNotContain(state.Activity, x => x.Kind is "trade" or "trade_review");

        var valid = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "۲۰۰۰۰", moznea: null, ganjinehTradeId: " 000123 ")));
        Assert.Equal("200000", valid.GetProperty("amountIrr").GetString());
        Assert.Equal(JsonValueKind.Null, valid.GetProperty("mozneaIrr").ValueKind);
        Assert.Equal("000123", valid.GetProperty("ganjinehTradeId").GetString());
        using var list = await owner.GetAsync("/api/trades");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        // A v15 JSON store without trade lists loads with empty lists and keeps accepting trades.
        var data = Path.Combine(Path.GetTempPath(), "goldsettle-d01a-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var snapshot = new PilotState { Owner = Owner };
            snapshot.Groups.Add(new("12", Group12, "synthetic", [Owner]));
            var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!.AsObject();
            node.Remove("trades");
            node.Remove("tradeChanges");
            node.Remove("tradeReviews");
            File.WriteAllText(Path.Combine(data, "store.json"), node.ToJsonString());
            using var pilot = new Pilot(new PilotSettings { DataPath = data, Staff = [OwnerAccount] });
            var loaded = pilot.Snapshot();
            Assert.Empty(loaded.Trades);
            Assert.Empty(loaded.TradeChanges);
            Assert.Empty(loaded.TradeReviews);
            var created = pilot.CreateTrade(OwnerAccount, TradeDraftOf(amount: "10000", ganjinehTradeId: "001"));
            Assert.NotNull(created);
            Assert.Single(pilot.Snapshot().Trades);
        }
        finally { Directory.Delete(data, true); }
    }
}
