using System.Globalization;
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

    // D01B helper: register an explicit trade, submit it and approve it by another staff member (ApproveFixture).
    private static async Task<JsonElement> TradeApproved(HttpClient op, HttpClient accountant, string direction, string amount,
        string unit = "irr", string? moznea = null, string? ganjinehTradeId = null, string kind = "InsideGanjineh")
    {
        var created = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            new TradeDraft("12", direction, kind, amount, unit, moznea, ganjinehTradeId, "اعلام صریح گروه", null)));
        var id = created.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{id}/submit", new TradeAction(1)));
        var approved = await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{id}/approve", new TradeAction(2)));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(3, approved.GetProperty("version").GetInt64());
        return approved;
    }

    private static async Task<JsonElement> TradeValued(HttpClient writer, Guid id, string? moznea, string? unit, long? version) =>
        await TradeJson(await writer.PostAsJsonAsync($"/api/trades/{id}/valuation", new TradeValuationInput(moznea, unit, version)));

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
            Assert.Equal(17, db.Checkpoints.Single().SchemaVersion);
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
            Assert.Equal(17, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(17, schema.Checkpoints.Single().SchemaVersion);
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

    // E2E-D01B-1/4/5: Q-21 Definition B (owner-approved 2026-12-24) customer-favorable rounding for both
    // directions: CompanySale (customer buys) ceil, CompanyPurchase (customer sells) floor; exact two-decimal
    // values unchanged; agreed AmountIrr unchanged (weight-only); Half-up never applied; no financial effect.
    [StageFact]
    public async Task TRD_MozneaValuationDefinitionBVectors()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Exact decimal weights 10.1200…10.1300 g: AmountIrr = N×50, MozneaIrr = 2,165,901
        // (4.331802 = 2,165,901 / 500,000 → exact weight = N/10,000 g).
        const string unitMoznea = "2165901";
        var vectors = new (long AmountIrr, string Buy, string Sell)[]
        {
            (5_060_000, "1012", "1012"), // 10.1200 exact two decimals
            (5_060_500, "1013", "1012"), // 10.1210
            (5_062_000, "1013", "1012"), // 10.1240 (owner example)
            (5_062_450, "1013", "1012"), // 10.1249
            (5_062_500, "1013", "1012"), // 10.1250
            (5_062_550, "1013", "1012"), // 10.1251
            (5_063_000, "1013", "1012"), // 10.1260
            (5_064_500, "1013", "1012"), // 10.1290
            (5_065_000, "1013", "1013")  // 10.1300 exact two decimals
        };
        var results = new Dictionary<(string Direction, long AmountIrr), string>();
        foreach (var (amountIrr, buy, sell) in vectors)
        {
            foreach (var (direction, expected) in new[] { ("CompanySale", buy), ("CompanyPurchase", sell) })
            {
                var approved = await TradeApproved(op, accountant, direction, amountIrr.ToString(CultureInfo.InvariantCulture),
                    moznea: null, ganjinehTradeId: $"B-{direction}-{amountIrr}");
                var id = approved.GetProperty("id").GetGuid();
                var valued = await TradeValued(op, id, unitMoznea, "irr", 3);
                Assert.Equal("valued", valued.GetProperty("status").GetString());
                Assert.Equal(4, valued.GetProperty("version").GetInt64());
                Assert.Equal(expected, valued.GetProperty("weightGramsX100").GetString());
                Assert.Equal("محاسبه‌شده", valued.GetProperty("weightState").GetString());
                Assert.Equal("moznea-v2", valued.GetProperty("formulaVersion").GetString());
                Assert.Equal(unitMoznea, valued.GetProperty("mozneaIrr").GetString());
                Assert.Equal(amountIrr.ToString(CultureInfo.InvariantCulture), valued.GetProperty("amountIrr").GetString());
                Assert.Equal($"B-{direction}-{amountIrr}", valued.GetProperty("ganjinehTradeId").GetString());
                results[(direction, amountIrr)] = valued.GetProperty("weightGramsX100").GetString()!;
            }
        }
        // E2E-D01B-5: Half-up is not applied — customer sell 10.1290 → 10.12 (not 10.13);
        // customer buy 10.1210 → 10.13 (not 10.12); customer sell 10.1250 → 10.12 (not 10.13).
        Assert.Equal("1012", results[("CompanyPurchase", 5_064_500)]);
        Assert.Equal("1013", results[("CompanySale", 5_060_500)]);
        Assert.Equal("1012", results[("CompanyPurchase", 5_062_500)]);

        // Documented sample 20e9 IRR @ 100e6 IRR = 866.3604 g → 866.37 customer buys / 866.36 customer sells.
        // Moznea was recorded at registration; valuation uses the stored moznea (no moznea in the request body).
        foreach (var (direction, expected) in new[] { ("CompanySale", "86637"), ("CompanyPurchase", "86636") })
        {
            var approved = await TradeApproved(op, accountant, direction, "20000000000", moznea: "100000000",
                ganjinehTradeId: $"S-{direction}-20e9");
            var valued = await TradeValued(op, approved.GetProperty("id").GetGuid(), null, null, 3);
            Assert.Equal("valued", valued.GetProperty("status").GetString());
            Assert.Equal(expected, valued.GetProperty("weightGramsX100").GetString());
            Assert.Equal("100000000", valued.GetProperty("mozneaIrr").GetString());
            Assert.Equal("20000000000", valued.GetProperty("amountIrr").GetString());
            Assert.Equal("moznea-v2", valued.GetProperty("formulaVersion").GetString());
        }

        // Synthetic sample 12e9 @ 100e6 = 519.81624 g → 519.82 customer buys / 519.81 customer sells.
        // Moznea is supplied at valuation time (explicit unit) and stored on the trade.
        foreach (var (direction, expected) in new[] { ("CompanySale", "51982"), ("CompanyPurchase", "51981") })
        {
            var approved = await TradeApproved(op, accountant, direction, "12000000000", moznea: null,
                ganjinehTradeId: $"X-{direction}-12e9");
            var valued = await TradeValued(op, approved.GetProperty("id").GetGuid(), "100000000", "irr", 3);
            Assert.Equal(expected, valued.GetProperty("weightGramsX100").GetString());
            Assert.Equal("100000000", valued.GetProperty("mozneaIrr").GetString());
            Assert.Equal("12000000000", valued.GetProperty("amountIrr").GetString());
        }

        // History/audit: every valued trade has an append-only valuation change (before approved → after valued)
        // and one trade activity; no obligation/posting/financial row exists in memory or in PostgreSQL.
        var state = pilot.Snapshot();
        Assert.Equal(22, state.Trades.Count);
        Assert.All(state.Trades, trade => Assert.Equal("valued", trade.Status));
        Assert.Equal(22, state.TradeChanges.Count(x => x.Action == "valuation"));
        var sampleId = state.Trades.Single(x => x.GanjinehTradeId == "S-CompanySale-20e9").Id;
        var history = state.TradeChanges.Where(x => x.TradeId == sampleId).Select(x => x.Action).ToArray();
        Assert.Equal(new[] { "create", "submit", "approve", "valuation" }, history);
        var valuationChange = state.TradeChanges.Last(x => x.TradeId == sampleId);
        Assert.Equal("approved", valuationChange.Before!.Status);
        Assert.Null(valuationChange.Before.WeightGramsX100);
        Assert.Equal("valued", valuationChange.After.Status);
        Assert.Equal("86637", valuationChange.After.WeightGramsX100);
        Assert.Equal("moznea-v2", valuationChange.After.FormulaVersion);
        Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={sampleId}") &&
            x.Outcome.Contains("action=valuation") && x.Outcome.Contains("status=valued"));
        Assert.Empty(state.TradeReviews);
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
        using var db = new StoreDb(database.Connection);
        Assert.Empty(db.Orders);
        Assert.Empty(db.Entries);
        Assert.Empty(db.Outbox);
        Assert.Empty(db.Jobs);
    }

    // E2E-D01B-2: missing/zero/unknown moznea/unit rejected and never guessed; valuation only from
    // approved; stale version 409; conflicting recorded moznea 409; writer roles only; identical replay
    // is idempotent; rejected attempts never mutate state.
    [StageFact]
    public async Task TRD_ValuationRejectsMissingZeroUnknownAndInvalidState()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        var approved = await TradeApproved(op, accountant, "CompanySale", "20000", unit: "toman", moznea: null,
            ganjinehTradeId: "E-001");
        var id = approved.GetProperty("id").GetGuid();
        Assert.Equal("200000", approved.GetProperty("amountIrr").GetString());

        // Missing / empty / zero / negative / non-numeric moznea and unknown unit are 400; nothing is guessed.
        foreach (var bad in new TradeValuationInput[]
        {
            new(null, null, 3), new("", "irr", 3), new("0", "irr", 3), new("-5", "irr", 3), new("abc", "irr", 3),
            new("1000000", "gram", 3)
        })
        {
            using var response = await op.PostAsJsonAsync($"/api/trades/{id}/valuation", bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        // Stale/missing/future expected version is 409.
        foreach (var version in new long?[] { 2, null, 4 })
        {
            using var response = await op.PostAsJsonAsync($"/api/trades/{id}/valuation", new TradeValuationInput("1000000", "irr", version));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        // Role scopes: Manager reads but cannot value; Support has no trade access.
        using (var managerPost = await manager.PostAsJsonAsync($"/api/trades/{id}/valuation", new TradeValuationInput("1000000", "irr", 3)))
            Assert.Equal(HttpStatusCode.Forbidden, managerPost.StatusCode);
        using (var supportPost = await support.PostAsJsonAsync($"/api/trades/{id}/valuation", new TradeValuationInput("1000000", "irr", 3)))
            Assert.Equal(HttpStatusCode.Forbidden, supportPost.StatusCode);
        var unchanged = await TradeJson(await op.GetAsync($"/api/trades/{id}"));
        Assert.Equal("approved", unchanged.GetProperty("status").GetString());
        Assert.Equal(3, unchanged.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("weightGramsX100").ValueKind);
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("weightState").ValueKind);
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("formulaVersion").ValueKind);
        Assert.DoesNotContain(pilot.Snapshot().TradeChanges, x => x.Action == "valuation");

        // Draft, pending_approval and rejected trades can never be valued (409), even with valid input.
        var draft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "E-002", amount: "20000")));
        var draftId = draft.GetProperty("id").GetGuid();
        using (var draftValue = await op.PostAsJsonAsync($"/api/trades/{draftId}/valuation", new TradeValuationInput("100000000", "irr", 1)))
            Assert.Equal(HttpStatusCode.Conflict, draftValue.StatusCode);
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{draftId}/submit", new TradeAction(1)));
        using (var pendingValue = await op.PostAsJsonAsync($"/api/trades/{draftId}/valuation", new TradeValuationInput("100000000", "irr", 2)))
            Assert.Equal(HttpStatusCode.Conflict, pendingValue.StatusCode);
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{draftId}/reject", new TradeRejection(2, "رد آزمایشی")));
        using (var rejectedValue = await op.PostAsJsonAsync($"/api/trades/{draftId}/valuation", new TradeValuationInput("100000000", "irr", 3)))
            Assert.Equal(HttpStatusCode.Conflict, rejectedValue.StatusCode);

        // A moznea recorded at registration cannot be silently replaced by a different valuation input.
        var recorded = await TradeApproved(op, accountant, "CompanySale", "20000000", unit: "irr", moznea: "1000000",
            ganjinehTradeId: "E-003");
        var recordedId = recorded.GetProperty("id").GetGuid();
        using (var mismatch = await op.PostAsJsonAsync($"/api/trades/{recordedId}/valuation", new TradeValuationInput("1000001", "irr", 3)))
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);

        // Explicit unit conversion: recorded moznea 1,000,000 IRR equals 100,000 toman; valuation succeeds → valued.
        var valued = await TradeValued(op, recordedId, "100000", "toman", 3);
        Assert.Equal("valued", valued.GetProperty("status").GetString());
        Assert.Equal(4, valued.GetProperty("version").GetInt64());
        Assert.Equal("1000000", valued.GetProperty("mozneaIrr").GetString());
        // 20,000,000 × 4.331802 / 1,000,000 = 86.63604 g → customer buys ceil to 86.64 g.
        Assert.Equal("8664", valued.GetProperty("weightGramsX100").GetString());

        // Idempotent replay: same valuation (including stale version or stored moznea) returns the stored record.
        var replay = await TradeValued(op, recordedId, "1000000", "irr", 3);
        Assert.Equal("valued", replay.GetProperty("status").GetString());
        Assert.Equal(4, replay.GetProperty("version").GetInt64());
        Assert.Equal("8664", replay.GetProperty("weightGramsX100").GetString());
        var replayStored = await TradeValued(op, recordedId, null, null, 4);
        Assert.Equal("valued", replayStored.GetProperty("status").GetString());
        Assert.Equal(4, replayStored.GetProperty("version").GetInt64());
        Assert.Single(pilot.Snapshot().TradeChanges, x => x.TradeId == recordedId && x.Action == "valuation");
        // A different valuation on an already valued trade conflicts.
        using (var reValue = await op.PostAsJsonAsync($"/api/trades/{recordedId}/valuation", new TradeValuationInput("2000000", "irr", 4)))
            Assert.Equal(HttpStatusCode.Conflict, reValue.StatusCode);
    }

    // E2E-D01B-3: valuation fields (moznea, WeightGramsX100, WeightState, FormulaVersion, status valued)
    // persist in schema 16 across a host restart; no schema bump; no financial/outbox row.
    [StageFact]
    public async Task TRD_ValuationPersistsAcrossRestart()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        Guid tradeId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var approved = await TradeApproved(op, accountant, "CompanySale", "20000000000", moznea: "100000000",
                ganjinehTradeId: "P-001");
            tradeId = approved.GetProperty("id").GetGuid();
            var valued = await TradeValued(op, tradeId, null, null, 3);
            Assert.Equal("valued", valued.GetProperty("status").GetString());
            using var db = new StoreDb(database.Connection);
            Assert.Equal(17, db.Checkpoints.Single().SchemaVersion);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"weightGramsX100\":\"86637\"", projection);
            Assert.Contains("\"formulaVersion\":\"moznea-v2\"", projection);
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Empty(db.Outbox);
            Assert.Empty(db.Jobs);
        }
        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock))
        using (var owner = Client(restarted))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var stored = Assert.Single(pilot.Snapshot().Trades);
            Assert.Equal("valued", stored.Status);
            Assert.Equal(4L, stored.Version);
            Assert.Equal(100_000_000L, stored.MozneaIrr);
            Assert.Equal("86637", stored.WeightGramsX100);
            Assert.Equal("محاسبه‌شده", stored.WeightState);
            Assert.Equal("moznea-v2", stored.FormulaVersion);
            Assert.Equal(20_000_000_000L, stored.AmountIrr);
            Assert.Equal("P-001", stored.GanjinehTradeId);
            Assert.Equal(TradeAccountant.TelegramId, stored.ApprovedBy);
            Assert.Equal(new[] { "create", "submit", "approve", "valuation" },
                pilot.Snapshot().TradeChanges.Where(x => x.TradeId == tradeId).Select(x => x.Action).ToArray());
            var one = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{tradeId}");
            Assert.Equal("valued", one.GetProperty("status").GetString());
            Assert.Equal("86637", one.GetProperty("weightGramsX100").GetString());
            Assert.Equal("محاسبه‌شده", one.GetProperty("weightState").GetString());
            Assert.Equal("moznea-v2", one.GetProperty("formulaVersion").GetString());
            Assert.Equal("100000000", one.GetProperty("mozneaIrr").GetString());
            Assert.Empty(pilot.Snapshot().Orders);
            Assert.Empty(pilot.Snapshot().Entries);
            Assert.Empty(pilot.Snapshot().Postings);
        }
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(17, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(17, db.Checkpoints.Single().SchemaVersion);
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Empty(db.Outbox);
            Assert.Empty(db.Jobs);
        }
    }

    // D01U additive reads (G2): GET /api/trades/{id} exposes append-only changes plus
    // createdByMe, and GET /api/trades/customers is a permitted TradeWriter-only selector
    // (active profiles, code + name only). No business logic, no customer PII, the owner-only
    // /api/customers authorization is unchanged, and no financial effect is created.
    [StageFact]
    public async Task TRD_DetailReadsExposeChangesAndPermittedTradeCustomers()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        // Authoritative FakeKimia S13 journal (one synthetic cash snapshot) for mock trade posting.
        using var fakeKimia = new FakeKimia(sandbox.DataPath, "S13", clock);
        fakeKimia.SetCashBalance("12", new DateOnly(2026, 1, 15), 1_000_000_000);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: fakeKimia);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Synthetic active/inactive profiles through the real customer service; only code/name may be exposed.
        pilot.CreateCustomer(OwnerAccount, new CustomerDraft("0042", "Individual", "سارا", "آزمایشی", null,
            "سارا آزمایشی فعال", "09120000042", null, null, null, Guid.NewGuid()));
        pilot.CreateCustomer(OwnerAccount, new CustomerDraft("0043", "Organization", null, null, "سازمان آزمایشی",
            "سازمان غیرفعال آزمایشی", "09120000043", null, null, null, Guid.NewGuid()));
        var inactive = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0043");
        pilot.ChangeCustomerStatus(OwnerAccount, inactive.Id, new CustomerStatusInput("INACTIVE", 1, "آزمون مصنوعی"));

        // Permitted trade-writer customer selector: active only, code + name only; Manager/Support 403.
        using var unauthCustomers = await host.CreateClient().GetAsync("/api/trades/customers");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthCustomers.StatusCode);
        foreach (var (client, expected) in new[] { (owner, HttpStatusCode.OK), (op, HttpStatusCode.OK),
                     (accountant, HttpStatusCode.OK), (manager, HttpStatusCode.Forbidden), (support, HttpStatusCode.Forbidden) })
        {
            using var response = await client.GetAsync("/api/trades/customers");
            Assert.Equal(expected, response.StatusCode);
        }
        var customers = await TradeJson(await op.GetAsync("/api/trades/customers"));
        var codes = customers.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("code").GetString()).ToArray();
        Assert.Contains("0042", codes);
        Assert.DoesNotContain("0043", codes);
        Assert.Equal(customers.GetProperty("total").GetInt32(), codes.Length);
        var activeItem = customers.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("code").GetString() == "0042");
        Assert.Equal("سارا آزمایشی فعال", activeItem.GetProperty("name").GetString());
        Assert.Equal(new[] { "code", "name" }, activeItem.EnumerateObject().Select(x => x.Name).ToArray());
        // Owner-only Customers endpoint remains owner-only; the trades selector never weakens it.
        using (var opCustomers = await op.GetAsync("/api/customers"))
            Assert.Equal(HttpStatusCode.Forbidden, opCustomers.StatusCode);
        using (var managerCustomers = await manager.GetAsync("/api/customers"))
            Assert.Equal(HttpStatusCode.Forbidden, managerCustomers.StatusCode);
        using (var ownerCustomers = await owner.GetAsync("/api/customers"))
            Assert.Equal(HttpStatusCode.OK, ownerCustomers.StatusCode);

        // Full lifecycle: detail reads carry the append-only timeline with actor/before/after/reason.
        var created = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "20000", ganjinehTradeId: "U-001")));
        var tradeId = created.GetProperty("id").GetGuid();
        Assert.True(created.GetProperty("createdByMe").GetBoolean());
        var detail = await TradeJson(await op.GetAsync($"/api/trades/{tradeId}"));
        Assert.True(detail.GetProperty("createdByMe").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("obligation").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("posting").ValueKind);
        var changes = detail.GetProperty("changes");
        Assert.Equal(1, changes.GetArrayLength());
        Assert.Equal("create", changes[0].GetProperty("action").GetString());
        Assert.Equal("102", changes[0].GetProperty("actor").GetString());
        Assert.Equal(JsonValueKind.Null, changes[0].GetProperty("before").ValueKind);
        Assert.Equal("draft", changes[0].GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("200000", changes[0].GetProperty("after").GetProperty("amountIrr").GetString());
        Assert.Equal(JsonValueKind.Null, changes[0].GetProperty("reason").ValueKind);
        // Another reader is never marked as the creator.
        var accountantRead = await TradeJson(await accountant.GetAsync($"/api/trades/{tradeId}"));
        Assert.False(accountantRead.GetProperty("createdByMe").GetBoolean());
        var managerRead = await TradeJson(await manager.GetAsync($"/api/trades/{tradeId}"));
        Assert.False(managerRead.GetProperty("createdByMe").GetBoolean());
        using (var supportRead = await support.GetAsync($"/api/trades/{tradeId}"))
            Assert.Equal(HttpStatusCode.Forbidden, supportRead.StatusCode);

        await TradeJson(await op.PutAsJsonAsync($"/api/trades/{tradeId}", TradeDraftOf(amount: "21000", ganjinehTradeId: "U-001", expectedVersion: 1)));
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/submit", new TradeAction(2)));
        await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{tradeId}/approve", new TradeAction(3)));
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/valuation", new TradeValuationInput(null, null, 4)));
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/obligation", new TradeAction(5)));
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/post", new TradeAction(6)));
        var final = await TradeJson(await op.GetAsync($"/api/trades/{tradeId}"));
        Assert.Equal("posted", final.GetProperty("status").GetString());
        var timeline = final.GetProperty("changes").EnumerateArray().ToArray();
        Assert.Equal(new[] { "create", "edit", "submit", "approve", "valuation", "obligation", "posting", "posting" },
            timeline.Select(x => x.GetProperty("action").GetString()).ToArray());
        var edit = timeline[1];
        Assert.Equal("200000", edit.GetProperty("before").GetProperty("amountIrr").GetString());
        Assert.Equal("210000", edit.GetProperty("after").GetProperty("amountIrr").GetString());
        Assert.Equal("102", edit.GetProperty("actor").GetString());
        var submit = timeline[2];
        Assert.Equal("draft", submit.GetProperty("before").GetProperty("status").GetString());
        Assert.Equal("pending_approval", submit.GetProperty("after").GetProperty("status").GetString());
        var approve = timeline[3];
        Assert.Equal("103", approve.GetProperty("actor").GetString());
        Assert.Equal("pending_approval", approve.GetProperty("before").GetProperty("status").GetString());
        Assert.Equal("approved", approve.GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("103", approve.GetProperty("after").GetProperty("approvedBy").GetString());
        var valuation = timeline[4];
        Assert.Equal("approved", valuation.GetProperty("before").GetProperty("status").GetString());
        Assert.Equal("valued", valuation.GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("10", valuation.GetProperty("after").GetProperty("weightGramsX100").GetString());
        Assert.Equal("obligation_created", timeline[5].GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("posting_pending", timeline[6].GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("posted", timeline[7].GetProperty("after").GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, final.GetProperty("obligation").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, final.GetProperty("posting").ValueKind);
        // List items expose the same additive reads and viewer flag.
        var list = await TradeJson(await op.GetAsync("/api/trades"));
        var listed = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == tradeId);
        Assert.True(listed.GetProperty("createdByMe").GetBoolean());
        Assert.Equal(8, listed.GetProperty("changes").GetArrayLength());
        // Reads are side-effect free: repeated GETs and list reads never append history.
        var historyCount = pilot.Snapshot().TradeChanges.Count;
        await TradeJson(await op.GetAsync($"/api/trades/{tradeId}"));
        await TradeJson(await op.GetAsync("/api/trades"));
        Assert.Equal(historyCount, pilot.Snapshot().TradeChanges.Count);

        // Rejected history keeps the reason and the before/after snapshots.
        var rejectedDraft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "30000", ganjinehTradeId: "U-002")));
        var rejectedId = rejectedDraft.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{rejectedId}/reject", new TradeRejection(1, "رد آزمایشی مصنوعی")));
        var rejected = await TradeJson(await op.GetAsync($"/api/trades/{rejectedId}"));
        var rejectChange = rejected.GetProperty("changes").EnumerateArray().Last();
        Assert.Equal("reject", rejectChange.GetProperty("action").GetString());
        Assert.Equal("رد آزمایشی مصنوعی", rejectChange.GetProperty("reason").GetString());
        Assert.Equal("draft", rejectChange.GetProperty("before").GetProperty("status").GetString());
        Assert.Equal("rejected", rejectChange.GetProperty("after").GetProperty("status").GetString());
        Assert.Equal("رد آزمایشی مصنوعی", rejectChange.GetProperty("after").GetProperty("rejectReason").GetString());
        // No financial rows, no schema change and no new stored state fields from these additive reads.
        using var db = new StoreDb(database.Connection);
        Assert.Equal(17, RuntimeStore.CurrentSchemaVersion);
        Assert.Equal(17, db.Checkpoints.Single().SchemaVersion);
        Assert.Empty(db.Orders);
        Assert.Empty(db.Entries);
        Assert.Empty(db.Outbox);
    }

    // E2E-D01B-3 (JSON store): a schema-16 record written before FormulaVersion existed loads with null
    // valuation fields, can be valued, and the valuation persists across a fresh Pilot instance.
    [Fact]
    public void TRD_ValuationJsonStorePersistsAndOldRecordLoadsWithoutFormulaVersion()
    {
        var data = Path.Combine(Path.GetTempPath(), "goldsettle-d01b-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var snapshot = new PilotState { Owner = Owner };
            snapshot.Groups.Add(new("12", Group12, "synthetic", [Owner]));
            var approved = new Trade(Guid.NewGuid(), "12", TradeDirection.CompanySale, TradeKind.InsideGanjineh,
                20_000_000_000L, "irr", 100_000_000L, null, null, "000900", "اعلام صریح گروه", "approved", 3,
                Owner, TradeAccountant.TelegramId, DateTimeOffset.FromUnixTimeSeconds(Sent), DateTimeOffset.FromUnixTimeSeconds(Sent));
            snapshot.Trades.Add(approved);
            var node = System.Text.Json.Nodes.JsonNode.Parse(
                JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!.AsObject();
            // Simulate a pre-D01B v16 trade record persisted before FormulaVersion existed.
            Assert.True(node["trades"]![0]!.AsObject().Remove("formulaVersion"));
            File.WriteAllText(Path.Combine(data, "store.json"), node.ToJsonString());

            using (var pilot = new Pilot(new PilotSettings { DataPath = data, Staff = [OwnerAccount] }))
            {
                var loaded = Assert.Single(pilot.Snapshot().Trades);
                Assert.Null(loaded.FormulaVersion);
                Assert.Null(loaded.WeightGramsX100);
                Assert.Equal(TradeDirection.CompanySale, loaded.Direction);
                Assert.NotNull(pilot.ValueTrade(OwnerAccount, approved.Id, new TradeValuationInput(null, null, 3)));
            }
            using (var reloaded = new Pilot(new PilotSettings { DataPath = data, Staff = [OwnerAccount] }))
            {
                var state = reloaded.Snapshot();
                var stored = Assert.Single(state.Trades);
                Assert.Equal("valued", stored.Status);
                Assert.Equal(4L, stored.Version);
                Assert.Equal("86637", stored.WeightGramsX100);
                Assert.Equal(TradeValuation.WeightState, stored.WeightState);
                Assert.Equal("moznea-v2", stored.FormulaVersion);
                Assert.Equal(100_000_000L, stored.MozneaIrr);
                Assert.Equal(20_000_000_000L, stored.AmountIrr);
                Assert.Equal("000900", stored.GanjinehTradeId);
                Assert.Equal(TradeAccountant.TelegramId, stored.ApprovedBy);
                var change = Assert.Single(state.TradeChanges, x => x.TradeId == approved.Id);
                Assert.Equal("valuation", change.Action);
                Assert.Equal("approved", change.Before!.Status);
                Assert.Null(change.Before.WeightGramsX100);
                Assert.Equal("valued", change.After.Status);
                Assert.Equal("86637", change.After.WeightGramsX100);
                Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains("action=valuation"));
                Assert.Empty(state.Orders);
                Assert.Empty(state.Entries);
                Assert.Empty(state.Postings);
            }
        }
        finally { Directory.Delete(data, true); }
    }
}
