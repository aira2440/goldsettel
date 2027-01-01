using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D01C — obligation creation + mock-Kimia trade posting.
// L2 evidence: real application host/API + disposable PostgreSQL + FakeKimia posting
// adapter (isolated filesystem journal) + fake Telegram / TestClock / real Telegram
// sensitive approval. Synthetic data only; no real Kimia, no real money, no Telegram
// messages to customers.
public sealed partial class BaselineTests
{
    private const string D01CCompany = "company";

    // Isolated FakeKimia probe: records every adapter call so tests can assert
    // lookup-before-submit/retry, readback and no duplicate submissions.
    private sealed class TradePostingProbe(FakeKimia fake) : IKimiaPosting
    {
        private readonly object sync = new();
        internal FakeKimia Fake { get; set; } = fake;
        internal Func<string, KimiaResult?>? LookupOverride { get; set; }
        internal Func<string, long, string, string, KimiaResult?>? SubmitOverride { get; set; }
        internal List<string> Calls { get; } = [];
        internal int Submissions, Completions, Lookups, References;

        public KimiaResult Lookup(string operationKey)
        {
            KimiaResult? injected;
            lock (sync) { Lookups++; Calls.Add("lookup:" + operationKey); injected = LookupOverride?.Invoke(operationKey); }
            return injected ?? Fake.Lookup(operationKey);
        }

        public KimiaResult LookupReference(string reference)
        {
            lock (sync) { References++; Calls.Add("ref:" + reference); }
            return Fake.LookupReference(reference);
        }

        public KimiaResult Submit(string paymentKey, long amountIrr, string payer, string receiver)
        {
            KimiaResult? injected;
            lock (sync) { Submissions++; Calls.Add("submit:" + paymentKey); injected = SubmitOverride?.Invoke(paymentKey, amountIrr, payer, receiver); }
            return injected ?? Fake.Submit(paymentKey, amountIrr, payer, receiver);
        }

        public KimiaResult Complete(KimiaDocumentPair partial)
        {
            lock (sync) { Completions++; Calls.Add("complete:" + partial.OperationKey); }
            return Fake.Complete(partial);
        }

        public KimiaResult Correct(string correctionKey, string originalKey) => Fake.Correct(correctionKey, originalKey);

        internal string[] SnapshotCalls() { lock (sync) return [.. Calls]; }
        internal int ResetCounters()
        {
            lock (sync) { Submissions = 0; Completions = 0; Lookups = 0; References = 0; Calls.Clear(); }
            return 0;
        }
    }

    private static DateTimeOffset Tehran(int year, int month, int day, int hour, int minute) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.FromHours(3.5));

    private static string Body(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    // Approve by a different staff member (ApproveFixture host) with an arbitrary draft.
    private static async Task<JsonElement> TradeApprovedFor(HttpClient op, HttpClient accountant, TradeDraft draft)
    {
        var created = await TradeJson(await op.PostAsJsonAsync("/api/trades", draft));
        var id = created.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{id}/submit", new TradeAction(1)));
        return await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{id}/approve", new TradeAction(2)));
    }

    private static async Task<JsonElement> TradeValuedFor(HttpClient op, HttpClient accountant, TradeDraft draft)
    {
        var approved = await TradeApprovedFor(op, accountant, draft);
        var valued = await TradeValued(op, approved.GetProperty("id").GetGuid(), null, null, 3);
        Assert.Equal("valued", valued.GetProperty("status").GetString());
        return valued;
    }

    private static async Task<JsonElement> TradeObligated(HttpClient op, HttpClient accountant, string direction = "CompanySale",
        string amount = "20000000", string unit = "irr", string? moznea = "1000000", string? ganjinehTradeId = null, string customer = "12")
    {
        var approved = await TradeApprovedFor(op, accountant, TradeDraftOf(customer: customer, direction: direction,
            amount: amount, unit: unit, moznea: moznea, ganjinehTradeId: ganjinehTradeId));
        var id = approved.GetProperty("id").GetGuid();
        var valued = await TradeValued(op, id, null, null, 3);
        Assert.Equal("valued", valued.GetProperty("status").GetString());
        var obligated = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{id}/obligation",
            new TradeAction(4)));
        Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
        return obligated;
    }

    private static async Task<JsonElement> TradePost(HttpClient writer, Guid tradeId, long expectedVersion) =>
        await TradeJson(await writer.PostAsJsonAsync($"/api/trades/{tradeId}/post", new TradeAction(expectedVersion)));

    private static async Task<(JsonElement Result, long Update)> RepeatSensitive(HttpClient client, HttpClient owner, FakeTelegram telegram,
        long actor, string path, object payload, long update)
    {
        var body = Body(payload);
        var challenge = await CMApprovalStart(client, path, body);
        var next = update + 1;
        await TradeConfirm(owner, telegram, actor, challenge, next);
        return (await TradeJson(await CMApprovalRequest(client, path, body, challenge.Id)), next);
    }

    private static async Task AssertNoFinancialEffect(PilotState state, StageTests.StageSandbox database)
    {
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

    private static readonly string[] ProjectionBeforeD01C =
    [
        "bindings", "groups", "receiveRequests", "policies", "allocations", "dayClosures", "dayNotices",
        "reminderDays", "timingCases", "extraLedger", "paymentClaims", "postings", "nonPaymentReports",
        "customerProfiles", "customerChanges", "representatives", "discoveries", "representativeChanges",
        "releaseFlags", "releaseEvents", "shadowDecisions", "managerReports", "groupMembers", "groupMemberEvents",
        "trades", "tradeChanges", "tradeReviews"
    ];

    private static void AssertProjectionAppendOnly(string projection)
    {
        var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(ProjectionBeforeD01C, names.Take(ProjectionBeforeD01C.Length).ToArray());
        Assert.Equal(new[] { "obligations", "tradePostings", "paymentShares", "staffDirectory", "archivedGroups", "observedChats", "queueWarningSettings", "queueWarnings", "creditCeilings", "creditReconciliations", "allocationCriteriaSettings", "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^17..]);
    }

    // E2E-D01C-1 (with E2E-D01C-4/5 reads and E2E-D01C-7 safety): register -> submit ->
    // approve by different staff through the real Telegram sensitive approval -> value ->
    // create obligation («ایجاد تعهد») -> post to FakeKimia («ثبت در کیمیا (ماک)»):
    // one obligation, one posting operation/key, opaque refs, transitions recorded once,
    // append-only history and audit, idempotent repeats, reader roles and additive reads.
    [StageFact]
    public async Task TRD_ObligationAndMockPostingFullFlowWithRealApproval()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 10, 30) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock, posting: probe);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // 1. Register + submit (D01A preserved): draft has no obligation/posting.
        var draft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "2000000",
            unit: "toman", moznea: "100000", ganjinehTradeId: "000123", direction: "CompanySale")));
        var tradeId = draft.GetProperty("id").GetGuid();
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal("20000000", draft.GetProperty("amountIrr").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("obligation").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("posting").ValueKind);
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/submit", new TradeAction(1)));

        // 2. Approve by a different staff member through the real sensitive approval.
        var approveBody = Body(new TradeAction(2));
        var approveChallenge = await CMApprovalStart(accountant, $"/api/trades/{tradeId}/approve", approveBody);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, approveChallenge, ++update);
        var approved = await TradeJson(await CMApprovalRequest(accountant, $"/api/trades/{tradeId}/approve", approveBody, approveChallenge.Id));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(clock.Now, approved.GetProperty("approvedAt").GetDateTimeOffset());

        // 3. Valuation (D01B preserved): 20,000,000 IRR @ 1,000,000 IRR -> 86.64 g customer buys.
        var valued = await TradeValued(op, tradeId, null, null, 3);
        Assert.Equal("valued", valued.GetProperty("status").GetString());
        Assert.Equal("8664", valued.GetProperty("weightGramsX100").GetString());
        var earlyBody = Body(new TradeAction(4));
        var earlyChallenge = await CMApprovalStart(op, $"/api/trades/{tradeId}/post", earlyBody);
        await TradeConfirm(owner, telegram, TradeOperator.TelegramId, earlyChallenge, ++update);
        using (var beforeObligation = await CMApprovalRequest(op, $"/api/trades/{tradeId}/post", earlyBody, earlyChallenge.Id))
            Assert.Equal(HttpStatusCode.Conflict, beforeObligation.StatusCode);

        // 4. Create obligation through the real sensitive approval («ایجاد تعهد»).
        var obligationBody = Body(new TradeAction(4));
        var obligationChallenge = await CMApprovalStart(op, $"/api/trades/{tradeId}/obligation", obligationBody);
        await TradeConfirm(owner, telegram, TradeOperator.TelegramId, obligationChallenge, ++update);
        var obligated = await TradeJson(await CMApprovalRequest(op, $"/api/trades/{tradeId}/obligation", obligationBody, obligationChallenge.Id));
        Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
        Assert.Equal(5, obligated.GetProperty("version").GetInt64());
        var obligation = obligated.GetProperty("obligation");
        var obligationId = obligation.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, obligationId);
        Assert.Equal(tradeId, obligation.GetProperty("sourceTradeId").GetGuid());
        Assert.Equal("12", obligation.GetProperty("customer").GetString());
        Assert.Equal("receivable", obligation.GetProperty("side").GetString());
        Assert.Equal("20000000", obligation.GetProperty("originalIrr").GetString());
        Assert.Equal("20000000", obligation.GetProperty("openIrr").GetString());
        Assert.Equal("2026-12-25", obligation.GetProperty("due").GetString());
        Assert.Equal("open", obligation.GetProperty("status").GetString());
        Assert.Equal(1, obligation.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, obligated.GetProperty("posting").ValueKind);
        Assert.Equal(0, probe.Submissions);
        Assert.Equal(0, probe.Lookups);

        // 5. Post to mock Kimia through the real sensitive approval («ثبت در کیمیا (ماک)»).
        var expectedKey = $"trade:{tradeId:N}:post:5";
        var postBody = Body(new TradeAction(5));
        var postChallenge = await CMApprovalStart(op, $"/api/trades/{tradeId}/post", postBody);
        await TradeConfirm(owner, telegram, TradeOperator.TelegramId, postChallenge, ++update);
        var posted = await TradeJson(await CMApprovalRequest(op, $"/api/trades/{tradeId}/post", postBody, postChallenge.Id));
        Assert.Equal("posted", posted.GetProperty("status").GetString());
        Assert.Equal(7, posted.GetProperty("version").GetInt64());
        var posting = posted.GetProperty("posting");
        Assert.Equal(obligationId, posting.GetProperty("obligationId").GetGuid());
        Assert.Equal(expectedKey, posting.GetProperty("operationKey").GetString());
        Assert.Equal("posted", posting.GetProperty("status").GetString());
        var refA = posting.GetProperty("refA").GetString();
        var refB = posting.GetProperty("refB").GetString();
        Assert.False(string.IsNullOrWhiteSpace(refA));
        Assert.False(string.IsNullOrWhiteSpace(refB));
        Assert.NotEqual(refA, refB);
        Assert.StartsWith("KIMIA-FAKE-D01C-", refA);
        Assert.StartsWith("KIMIA-FAKE-D01C-", refB);
        Assert.NotEqual(JsonValueKind.Null, posting.GetProperty("at").ValueKind);
        Assert.Equal(2, posting.GetProperty("version").GetInt64());

        // Lookup-before-submit, then readback of key + both references before «posted».
        var callLog = probe.SnapshotCalls();
        Assert.Equal("lookup:" + expectedKey, callLog[0]);
        Assert.Equal("submit:" + expectedKey, callLog[1]);
        Assert.Equal("lookup:" + expectedKey, callLog[2]);
        Assert.Equal(1, probe.Submissions);
        Assert.Equal(0, probe.Completions);
        Assert.Contains("ref:" + refA, callLog);
        Assert.Contains("ref:" + refB, callLog);
        var journal = fake.GetChanges(0);
        var pair = journal.Items.Single(c => c.Pair is not null).Pair!;
        Assert.Equal(expectedKey, pair.OperationKey);
        Assert.Null(pair.OriginalKey);
        Assert.Equal(20_000_000L, pair.AmountIrr);
        Assert.Equal("12", pair.Payer);
        Assert.Equal(D01CCompany, pair.Receiver);
        Assert.Equal(refA, pair.RefA);
        Assert.Equal(refB, pair.RefB);

        // 6. State, append-only history and audit: transitions recorded once.
        var state = pilot.Snapshot();
        var storedObligation = Assert.Single(state.Obligations);
        Assert.Equal(obligationId, storedObligation.Id);
        var storedPosting = Assert.Single(state.TradePostings);
        Assert.Equal(expectedKey, storedPosting.OperationKey);
        Assert.Equal("posted", storedPosting.Status);
        Assert.Equal(new[] { "create", "submit", "approve", "valuation", "obligation", "posting", "posting" },
            state.TradeChanges.Where(x => x.TradeId == tradeId).Select(x => x.Action).ToArray());
        var postingChanges = state.TradeChanges.Where(x => x.TradeId == tradeId && x.Action == "posting").ToArray();
        Assert.Equal("obligation_created", postingChanges[0].Before!.Status);
        Assert.Equal("posting_pending", postingChanges[0].After.Status);
        Assert.Equal("posting_pending", postingChanges[1].Before!.Status);
        Assert.Equal("posted", postingChanges[1].After.Status);
        Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={tradeId}") &&
            x.Outcome.Contains("action=obligation") && x.Outcome.Contains("status=obligation_created"));
        Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains($"id={tradeId}") &&
            x.Outcome.Contains("action=posting") && x.Outcome.Contains("status=posted"));
        await AssertNoFinancialEffect(state, database);

        // 7. Idempotent repeats: no new obligation/change and no new Kimia call.
        var (repeatedObligation, updateAfterObligation) = await RepeatSensitive(op, owner, telegram, TradeOperator.TelegramId,
            $"/api/trades/{tradeId}/obligation", new TradeAction(4), update);
        Assert.Equal("posted", repeatedObligation.GetProperty("status").GetString());
        Assert.Equal(7, repeatedObligation.GetProperty("version").GetInt64());
        Assert.Equal(obligationId, repeatedObligation.GetProperty("obligation").GetProperty("id").GetGuid());
        var callsBefore = probe.SnapshotCalls().Length;
        var (repeatedPost, _) = await RepeatSensitive(op, owner, telegram, TradeOperator.TelegramId,
            $"/api/trades/{tradeId}/post", new TradeAction(7), updateAfterObligation);
        Assert.Equal("posted", repeatedPost.GetProperty("status").GetString());
        Assert.Equal(7, repeatedPost.GetProperty("version").GetInt64());
        Assert.Equal(refA, repeatedPost.GetProperty("posting").GetProperty("refA").GetString());
        Assert.Equal(callsBefore, probe.SnapshotCalls().Length);
        var afterRepeats = pilot.Snapshot();
        Assert.Single(afterRepeats.Obligations);
        Assert.Single(afterRepeats.TradePostings);
        Assert.Equal(7, afterRepeats.TradeChanges.Count(x => x.TradeId == tradeId));
        Assert.Equal(1, fake.GetChanges(0).Items.Count(c => c.Pair is not null));

        // 8. Additive reads: GET /api/trades/{id} returns obligation/posting; GET /api/obligations?customer=.
        var detail = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{tradeId}");
        Assert.Equal("posted", detail.GetProperty("status").GetString());
        Assert.Equal(obligationId, detail.GetProperty("obligation").GetProperty("id").GetGuid());
        Assert.Equal("2026-12-25", detail.GetProperty("obligation").GetProperty("due").GetString());
        Assert.Equal("posted", detail.GetProperty("posting").GetProperty("status").GetString());
        Assert.Equal(refA, detail.GetProperty("posting").GetProperty("refA").GetString());
        Assert.Equal(refB, detail.GetProperty("posting").GetProperty("refB").GetString());
        var list12 = await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        Assert.Equal(1, list12.GetProperty("total").GetInt32());
        var item = Assert.Single(list12.GetProperty("items").EnumerateArray());
        Assert.Equal(obligationId, item.GetProperty("id").GetGuid());
        Assert.Equal(obligationId, item.GetProperty("id").GetGuid());
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=21")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await manager.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12")).GetProperty("total").GetInt32());
        using (var managerRead = await manager.GetAsync($"/api/trades/{tradeId}"))
            Assert.Equal(HttpStatusCode.OK, managerRead.StatusCode);
        using (var supportObligations = await support.GetAsync("/api/obligations?customer=12"))
            Assert.Equal(HttpStatusCode.Forbidden, supportObligations.StatusCode);
        using (var supportTrade = await support.GetAsync($"/api/trades/{tradeId}"))
            Assert.Equal(HttpStatusCode.Forbidden, supportTrade.StatusCode);

        // 9. PostgreSQL schema 17 with trailing append-only projection lists.
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(23,RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(23,db.Checkpoints.Single().SchemaVersion);
            AssertProjectionAppendOnly(db.Checkpoints.Single().SecurityProjection!);
            Assert.Empty(db.Orders);
            Assert.Empty(db.Entries);
            Assert.Empty(db.Outbox);
            Assert.Empty(db.Jobs);
        }
    }

    // E2E-D01C-2: FakeKimia faults (AfterFirstReference, AfterCommit, BeforeCommit, lookup unknown,
    // conflict / unverifiable readback) and concurrent duplicate /post: lookup-before-submit and
    // lookup-before-retry, same stored key, no duplicate Submit/pair, Partial completes only the
    // missing reference and becomes posted only after key + both refs readback, unresolved stays
    // unknown/failed without a new key.
    [StageFact]
    public async Task TRD_MockPostingRecoveryLookupConflictAndConcurrency()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 11, 0) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        int PairsFor(string key) => fake.GetChanges(0).Items.Count(c => c.Pair?.OperationKey == key);
        int PostingChanges(Guid id) => pilot.Snapshot().TradeChanges.Count(x => x.TradeId == id && x.Action == "posting");

        // (a) AfterFirstReference: Submit writes only the first reference, then times out.
        // The retry path completes only the missing reference and posts after both refs readback.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-AFTER-FIRST");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            fake.InjectTimeout(FakeKimiaTimeout.AfterFirstReference);
            var posted = await TradePost(op, tradeId, version);
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            var posting = posted.GetProperty("posting");
            Assert.Equal("posted", posting.GetProperty("status").GetString());
            Assert.Equal(key, posting.GetProperty("operationKey").GetString());
            var refA = posting.GetProperty("refA").GetString();
            var refB = posting.GetProperty("refB").GetString();
            Assert.False(string.IsNullOrWhiteSpace(refA));
            Assert.False(string.IsNullOrWhiteSpace(refB));
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(1, probe.Completions);
            Assert.Equal(1, PairsFor(key));
            Assert.Single(fake.GetChanges(0).Items, c => c.PartialPair?.OperationKey == key);
            var calls = probe.SnapshotCalls();
            // lookup -> submit -> lookup(partial) -> ref(partial.RefA) -> complete -> lookup -> readback both refs
            Assert.Equal("lookup:" + key, calls[0]);
            Assert.Equal("submit:" + key, calls[1]);
            Assert.Equal("lookup:" + key, calls[2]);
            Assert.Contains("ref:" + refA, calls);
            Assert.Contains("complete:" + key, calls);
            Assert.Equal("lookup:" + key, calls[^3]);
            Assert.Contains("ref:" + refA, calls[^2..]);
            Assert.Contains("ref:" + refB, calls[^2..]);
        }

        // (b) AfterCommit: the pair is committed by FakeKimia but the acknowledgement times out.
        // The authoritative lookup + both-ref readback posts without any retry or second submit.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-AFTER-COMMIT");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            fake.InjectTimeout(FakeKimiaTimeout.AfterCommit);
            var posted = await TradePost(op, tradeId, version);
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            Assert.Equal("posted", posted.GetProperty("posting").GetProperty("status").GetString());
            Assert.Equal(key, posted.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(0, probe.Completions);
            Assert.Equal(1, PairsFor(key));
            Assert.Equal(2, PostingChanges(tradeId));
            var calls = probe.SnapshotCalls();
            Assert.Equal("lookup:" + key, calls[0]);
            Assert.Equal("submit:" + key, calls[1]);
            Assert.Equal("lookup:" + key, calls[2]);
            Assert.Contains("ref:" + posted.GetProperty("posting").GetProperty("refA").GetString(), calls);
            Assert.Contains("ref:" + posted.GetProperty("posting").GetProperty("refB").GetString(), calls);
        }

        // (c) BeforeCommit: nothing was written. The first call stays unknown with no pair, and the
        // retry looks up first, then submits the SAME stored key successfully.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-BEFORE-COMMIT");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            fake.InjectTimeout(FakeKimiaTimeout.BeforeCommit);
            var unknown = await TradePost(op, tradeId, version);
            Assert.Equal("unknown", unknown.GetProperty("status").GetString());
            var unknownPosting = unknown.GetProperty("posting");
            Assert.Equal("unknown", unknownPosting.GetProperty("status").GetString());
            Assert.Equal(key, unknownPosting.GetProperty("operationKey").GetString());
            Assert.Equal(JsonValueKind.Null, unknownPosting.GetProperty("refA").ValueKind);
            Assert.Equal(JsonValueKind.Null, unknownPosting.GetProperty("refB").ValueKind);
            Assert.Equal(0, PairsFor(key));
            Assert.Equal(1, probe.Submissions);
            var retry = await TradePost(op, tradeId, unknown.GetProperty("version").GetInt64());
            Assert.Equal("posted", retry.GetProperty("status").GetString());
            Assert.Equal(key, retry.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(1, PairsFor(key));
            Assert.Equal(2, probe.Submissions);
            var calls = probe.SnapshotCalls();
            // Every Submit is preceded by a Lookup of the same key (lookup-before-retry).
            for (var i = 0; i < calls.Length; i++)
                if (calls[i].StartsWith("submit:", StringComparison.Ordinal))
                    Assert.Equal("lookup:" + key, calls[i - 1]);
        }

        // (d) Lookup unknown: unresolved stays unknown with no Submit; the retry looks up first
        // and posts with the same stored key.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-LOOKUP-UNKNOWN");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            probe.LookupOverride = k => k == key ? new KimiaResult(KimiaOutcome.Unknown) : null;
            var unknown = await TradePost(op, tradeId, version);
            Assert.Equal("unknown", unknown.GetProperty("status").GetString());
            Assert.Equal("unknown", unknown.GetProperty("posting").GetProperty("status").GetString());
            Assert.Equal(key, unknown.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(0, probe.Submissions);
            Assert.Equal(0, PairsFor(key));
            probe.LookupOverride = null;
            var posted = await TradePost(op, tradeId, unknown.GetProperty("version").GetInt64());
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            Assert.Equal(key, posted.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(1, PairsFor(key));
        }

        // (e) Conflict and unverifiable readback: definite conflict -> failed without Submit;
        // a mismatched pair readback is never accepted as posted; retry reuses the same key.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-CONFLICT");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            probe.LookupOverride = k => k == key ? new KimiaResult(KimiaOutcome.Conflict) : null;
            var conflict = await TradePost(op, tradeId, version);
            Assert.Equal("failed", conflict.GetProperty("status").GetString());
            Assert.Equal("failed", conflict.GetProperty("posting").GetProperty("status").GetString());
            Assert.Equal(key, conflict.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(JsonValueKind.Null, conflict.GetProperty("posting").GetProperty("refA").ValueKind);
            Assert.Equal(0, probe.Submissions);
            Assert.Equal(0, PairsFor(key));

            // A verified-looking pair with the wrong amount is an unverifiable readback -> failed.
            probe.LookupOverride = k => k == key
                ? new KimiaResult(KimiaOutcome.VerifiedPair, new KimiaDocumentPair(key, 1, "12", D01CCompany, "FAKE-A", "FAKE-B", 1))
                : null;
            var mismatch = await TradePost(op, tradeId, conflict.GetProperty("version").GetInt64());
            Assert.Equal("failed", mismatch.GetProperty("status").GetString());
            Assert.Equal("failed", mismatch.GetProperty("posting").GetProperty("status").GetString());
            Assert.Equal(key, mismatch.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(JsonValueKind.Null, mismatch.GetProperty("posting").GetProperty("refA").ValueKind);
            Assert.Equal(0, probe.Submissions);
            Assert.Equal(0, PairsFor(key));

            probe.LookupOverride = null;
            var posted = await TradePost(op, tradeId, mismatch.GetProperty("version").GetInt64());
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            Assert.Equal(key, posted.GetProperty("posting").GetProperty("operationKey").GetString());
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(1, PairsFor(key));
        }

        // (f) Concurrent duplicate /post shares one operation: one Submit, one pair,
        // one transition to posted; both callers receive 200.
        {
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "R-CONCURRENT");
            var tradeId = obligated.GetProperty("id").GetGuid();
            var version = obligated.GetProperty("version").GetInt64();
            var key = $"trade:{tradeId:N}:post:{version}";
            probe.ResetCounters();
            var responses = await Task.WhenAll(
                op.PostAsJsonAsync($"/api/trades/{tradeId}/post", new TradeAction(version)),
                op.PostAsJsonAsync($"/api/trades/{tradeId}/post", new TradeAction(version)));
            foreach (var response in responses)
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bodies = await Task.WhenAll(responses.Select(async r => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone()));
            Assert.All(bodies, b => Assert.Equal("posted", b.GetProperty("status").GetString()));
            Assert.All(bodies, b => Assert.Equal(key, b.GetProperty("posting").GetProperty("operationKey").GetString()));
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(1, PairsFor(key));
            Assert.Equal(2, PostingChanges(tradeId));
            Assert.Equal("posted", pilot.Snapshot().Trades.Single(x => x.Id == tradeId).Status);
        }
    }

    // E2E-D01C-3: obligation/posting/refs/keys/changes persist across a real host restart on the
    // same disposable PostgreSQL (schema 17); repeated /obligation and /post are idempotent and
    // make no new Kimia pair.
    [StageFact]
    public async Task TRD_ObligationAndPostingPersistAcrossRestart()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 11, 0) };
        Guid tradeId, obligationId;
        string key, refA, refB;
        using (var fake = new FakeKimia(sandbox.DataPath, "D01C", clock))
        {
            var probe = new TradePostingProbe(fake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
            using (var op = TradeClient(host, new string('b', 64)))
            using (var accountant = TradeClient(host, new string('c', 64)))
            {
                var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "P-001");
                tradeId = obligated.GetProperty("id").GetGuid();
                obligationId = obligated.GetProperty("obligation").GetProperty("id").GetGuid();
                var posted = await TradePost(op, tradeId, obligated.GetProperty("version").GetInt64());
                var posting = posted.GetProperty("posting");
                key = posting.GetProperty("operationKey").GetString()!;
                refA = posting.GetProperty("refA").GetString()!;
                refB = posting.GetProperty("refB").GetString()!;
                Assert.Equal($"trade:{tradeId:N}:post:5", key);
                using var db = new StoreDb(database.Connection);
                Assert.Equal(23,db.Checkpoints.Single().SchemaVersion);
                AssertProjectionAppendOnly(db.Checkpoints.Single().SecurityProjection!);
                Assert.Empty(db.Orders);
                Assert.Empty(db.Entries);
                Assert.Empty(db.Outbox);
                Assert.Empty(db.Jobs);
            }
        }
        using (var restartedFake = new FakeKimia(sandbox.DataPath, "D01C", clock, requireExistingJournal: true))
        {
            var probe = new TradePostingProbe(restartedFake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
            using (var owner = Client(host))
            using (var op = TradeClient(host, new string('b', 64)))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();
                var state = pilot.Snapshot();
                var obligation = Assert.Single(state.Obligations);
                Assert.Equal(obligationId, obligation.Id);
                Assert.Equal(tradeId, obligation.SourceTradeId);
                Assert.Equal("receivable", obligation.Side);
                Assert.Equal(20_000_000L, obligation.OriginalIrr);
                Assert.Equal(20_000_000L, obligation.OpenIrr);
                Assert.Equal(new DateOnly(2026, 12, 25), obligation.Due);
                Assert.Equal("open", obligation.Status);
                var posting = Assert.Single(state.TradePostings);
                Assert.Equal(obligationId, posting.ObligationId);
                Assert.Equal(key, posting.OperationKey);
                Assert.Equal("posted", posting.Status);
                Assert.Equal(refA, posting.RefA);
                Assert.Equal(refB, posting.RefB);
                Assert.NotNull(posting.At);
                Assert.Equal("posted", state.Trades.Single(x => x.Id == tradeId).Status);
                Assert.Equal(new[] { "create", "submit", "approve", "valuation", "obligation", "posting", "posting" },
                    state.TradeChanges.Where(x => x.TradeId == tradeId).Select(x => x.Action).ToArray());

                var detail = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{tradeId}");
                Assert.Equal("posted", detail.GetProperty("status").GetString());
                Assert.Equal(7, detail.GetProperty("version").GetInt64());
                Assert.Equal(obligationId, detail.GetProperty("obligation").GetProperty("id").GetGuid());
                Assert.Equal(key, detail.GetProperty("posting").GetProperty("operationKey").GetString());
                Assert.Equal(refA, detail.GetProperty("posting").GetProperty("refA").GetString());
                Assert.Equal(refB, detail.GetProperty("posting").GetProperty("refB").GetString());

                // Repeated /obligation and /post after restart: idempotent, no new change, no Kimia call/pair.
                var repeatedObligation = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/obligation", new TradeAction(7)));
                Assert.Equal(obligationId, repeatedObligation.GetProperty("obligation").GetProperty("id").GetGuid());
                Assert.Equal(7, repeatedObligation.GetProperty("version").GetInt64());
                var beforeCalls = probe.SnapshotCalls().Length;
                var repeatedPost = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/post", new TradeAction(7)));
                Assert.Equal("posted", repeatedPost.GetProperty("status").GetString());
                Assert.Equal(7, repeatedPost.GetProperty("version").GetInt64());
                Assert.Equal(beforeCalls, probe.SnapshotCalls().Length);
                Assert.Equal(0, probe.Submissions);
                Assert.Single(pilot.Snapshot().Obligations);
                Assert.Single(pilot.Snapshot().TradePostings);
                Assert.Equal(7, pilot.Snapshot().TradeChanges.Count(x => x.TradeId == tradeId));
                Assert.Equal(1, restartedFake.GetChanges(0).Items.Count(c => c.Pair is not null));
                await AssertNoFinancialEffect(pilot.Snapshot(), database);
            }
        }
    }

    // E2E-D01C-3 (migration): a v16 PostgreSQL state (trades present, no obligation keys) upgrades
    // forward to schema 17 with empty Obligations/TradePostings and keeps working; a JSON v16
    // record without obligation keys loads with empty lists.
    [StageFact]
    public async Task TRD_Schema16UpgradeLoadsEmptyListsAndThenCreatesObligation()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 11, 0) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        Guid tradeId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var valued = await TradeValuedFor(op, accountant, TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "M-001"));
            tradeId = valued.GetProperty("id").GetGuid();
            Assert.Equal("valued", valued.GetProperty("status").GetString());
            using var db = new StoreDb(database.Connection);
            Assert.Equal(23,db.Checkpoints.Single().SchemaVersion);
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SchemaVersion" = 16,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'obligations' - 'tradePostings')::text;
                """);
            db.ChangeTracker.Clear();
            Assert.Equal(16, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
        }
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
        using (var op = TradeClient(host, new string('b', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            var state = pilot.Snapshot();
            Assert.Single(state.Trades);
            Assert.Equal("valued", state.Trades.Single().Status);
            Assert.Equal("8664", state.Trades.Single().WeightGramsX100);
            Assert.Empty(state.Obligations);
            Assert.Empty(state.TradePostings);
            using (var db = new StoreDb(database.Connection))
            {
                Assert.Equal(23,db.Checkpoints.Single().SchemaVersion);
                AssertProjectionAppendOnly(db.Checkpoints.Single().SecurityProjection!);
            }
            // The upgraded state creates obligation + mock posting normally.
            var obligated = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/obligation", new TradeAction(4)));
            Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
            var posted = await TradePost(op, tradeId, obligated.GetProperty("version").GetInt64());
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            Assert.Single(pilot.Snapshot().Obligations);
            Assert.Single(pilot.Snapshot().TradePostings);
            Assert.Equal(new[] { "create", "submit", "approve", "valuation", "obligation", "posting", "posting" },
                pilot.Snapshot().TradeChanges.Where(x => x.TradeId == tradeId).Select(x => x.Action).ToArray());
            await AssertNoFinancialEffect(pilot.Snapshot(), database);
        }
    }

    // E2E-D01C-3 (JSON store): a schema-16 record written before Obligations/TradePostings existed
    // loads with empty lists, an old valued trade gains an obligation and posting, and the new
    // records persist across a fresh Pilot instance (posting adapter absent -> unknown, never a
    // real financial effect).
    [Fact]
    public void TRD_ObligationJsonStoreLoadsOldRecordAndPersists()
    {
        var data = Path.Combine(Path.GetTempPath(), "goldsettle-d01c-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var snapshot = new PilotState { Owner = Owner };
            snapshot.Groups.Add(new("12", Group12, "synthetic", [Owner]));
            var approvedAt = Tehran(2026, 12, 25, 9, 0);
            var valued = new Trade(Guid.NewGuid(), "12", TradeDirection.CompanySale, TradeKind.InsideGanjineh,
                20_000_000L, "irr", 1_000_000L, "8664", "محاسبه‌شده", "000900", "اعلام صریح گروه", "valued", 4,
                Owner, TradeAccountant.TelegramId, approvedAt, approvedAt, null, "moznea-v2");
            snapshot.Trades.Add(valued);
            var node = System.Text.Json.Nodes.JsonNode.Parse(
                JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!.AsObject();
            Assert.True(node.Remove("obligations"));
            Assert.True(node.Remove("tradePostings"));
            File.WriteAllText(Path.Combine(data, "store.json"), node.ToJsonString());

            Guid obligationId;
            using (var pilot = new Pilot(new PilotSettings { DataPath = data, Staff = [OwnerAccount] }))
            {
                var loaded = pilot.Snapshot();
                Assert.Single(loaded.Trades);
                Assert.Empty(loaded.Obligations);
                Assert.Empty(loaded.TradePostings);
                var created = pilot.CreateObligation(OwnerAccount, valued.Id, new TradeAction(4));
                Assert.NotNull(created);
                var obligation = Assert.Single(pilot.Snapshot().Obligations);
                obligationId = obligation.Id;
                Assert.Equal(new DateOnly(2026, 12, 25), obligation.Due);
                Assert.Equal("receivable", obligation.Side);
                var posted = pilot.PostTrade(OwnerAccount, valued.Id, new TradeAction(5));
                Assert.NotNull(posted);
                Assert.Equal("unknown", pilot.Snapshot().Trades.Single().Status);
                Assert.Equal($"trade:{valued.Id:N}:post:5", pilot.Snapshot().TradePostings.Single().OperationKey);
            }
            using (var reloaded = new Pilot(new PilotSettings { DataPath = data, Staff = [OwnerAccount] }))
            {
                var state = reloaded.Snapshot();
                var obligation = Assert.Single(state.Obligations);
                Assert.Equal(obligationId, obligation.Id);
                Assert.Equal(20_000_000L, obligation.OriginalIrr);
                Assert.Equal(20_000_000L, obligation.OpenIrr);
                Assert.Equal(new DateOnly(2026, 12, 25), obligation.Due);
                var posting = Assert.Single(state.TradePostings);
                Assert.Equal(obligationId, posting.ObligationId);
                Assert.Equal("unknown", posting.Status);
                Assert.Equal("unknown", state.Trades.Single().Status);
                Assert.Equal(new[] { "obligation", "posting", "posting" },
                    state.TradeChanges.Where(x => x.TradeId == valued.Id).Select(x => x.Action).ToArray());
                Assert.Contains(state.Activity, x => x.Kind == "trade" && x.Outcome.Contains("action=obligation"));
                Assert.Empty(state.Orders);
                Assert.Empty(state.Entries);
                Assert.Empty(state.Postings);
            }
        }
        finally { Directory.Delete(data, true); }
    }

    // E2E-D01C-4: authorization, state and conflict guards. Support/Manager cannot write; writer
    // roles are Owner/Operator/Accountant; obligation only from valued; post only after
    // obligation; stale/missing expectedVersion 409; missing trade consistent with D01A/D01B;
    // no GET side effect; duplicate calls are idempotent.
    [StageFact]
    public async Task TRD_ObligationAuthorizationStateAndConflictGuards()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 11, 0) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        var pilot = host.Services.GetRequiredService<Pilot>();

        // Unauthenticated: 401. Manager/Support writes: 403. Readers keep 200.
        var valued = await TradeValuedFor(op, accountant, TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "G-001"));
        var valuedId = valued.GetProperty("id").GetGuid();
        using (var anonTrade = await anonymous.GetAsync($"/api/trades/{valuedId}"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonTrade.StatusCode);
        using (var anonObligation = await anonymous.PostAsJsonAsync($"/api/trades/{valuedId}/obligation", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Unauthorized, anonObligation.StatusCode);
        using (var managerObligation = await manager.PostAsJsonAsync($"/api/trades/{valuedId}/obligation", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, managerObligation.StatusCode);
        using (var managerPost = await manager.PostAsJsonAsync($"/api/trades/{valuedId}/post", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, managerPost.StatusCode);
        using (var supportObligation = await support.PostAsJsonAsync($"/api/trades/{valuedId}/obligation", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, supportObligation.StatusCode);
        using (var supportPost = await support.PostAsJsonAsync($"/api/trades/{valuedId}/post", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, supportPost.StatusCode);
        using (var managerRead = await manager.GetAsync($"/api/trades/{valuedId}"))
            Assert.Equal(HttpStatusCode.OK, managerRead.StatusCode);
        using (var managerObligations = await manager.GetAsync("/api/obligations?customer=12"))
            Assert.Equal(HttpStatusCode.OK, managerObligations.StatusCode);
        using (var supportRead = await support.GetAsync($"/api/trades/{valuedId}"))
            Assert.Equal(HttpStatusCode.Forbidden, supportRead.StatusCode);
        using (var supportObligations = await support.GetAsync("/api/obligations?customer=12"))
            Assert.Equal(HttpStatusCode.Forbidden, supportObligations.StatusCode);

        // Stale / missing / future expectedVersion on obligation creation: 409, nothing created.
        foreach (var version in new[] { 0L, 3L, 5L })
        {
            using var stale = await op.PostAsJsonAsync($"/api/trades/{valuedId}/obligation", new TradeAction(version));
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        Assert.Empty(pilot.Snapshot().Obligations);
        Assert.Equal("valued", pilot.Snapshot().Trades.Single(x => x.Id == valuedId).Status);

        // Post before obligation: 409, no Kimia call.
        using (var earlyPost = await op.PostAsJsonAsync($"/api/trades/{valuedId}/post", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Conflict, earlyPost.StatusCode);
        Assert.Equal(0, probe.Lookups);
        Assert.Equal(0, probe.Submissions);

        // Obligation only from valued: draft, pending_approval, approved and rejected are 409.
        var draft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "20000", unit: "toman", ganjinehTradeId: "G-002")));
        var draftId = draft.GetProperty("id").GetGuid();
        using (var draftObligation = await op.PostAsJsonAsync($"/api/trades/{draftId}/obligation", new TradeAction(1)))
            Assert.Equal(HttpStatusCode.Conflict, draftObligation.StatusCode);
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{draftId}/submit", new TradeAction(1)));
        using (var pendingObligation = await op.PostAsJsonAsync($"/api/trades/{draftId}/obligation", new TradeAction(2)))
            Assert.Equal(HttpStatusCode.Conflict, pendingObligation.StatusCode);
        using (var pendingPost = await op.PostAsJsonAsync($"/api/trades/{draftId}/post", new TradeAction(2)))
            Assert.Equal(HttpStatusCode.Conflict, pendingPost.StatusCode);
        var approved = await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{draftId}/approve", new TradeAction(2)));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        using (var approvedObligation = await op.PostAsJsonAsync($"/api/trades/{draftId}/obligation", new TradeAction(3)))
            Assert.Equal(HttpStatusCode.Conflict, approvedObligation.StatusCode);
        using (var approvedPost = await op.PostAsJsonAsync($"/api/trades/{draftId}/post", new TradeAction(3)))
            Assert.Equal(HttpStatusCode.Conflict, approvedPost.StatusCode);
        var rejectedDraft = await TradeJson(await op.PostAsJsonAsync("/api/trades", TradeDraftOf(amount: "20000", unit: "toman", ganjinehTradeId: "G-003")));
        var rejectedId = rejectedDraft.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{rejectedId}/reject", new TradeRejection(1, "رد آزمایشی")));
        using (var rejectedObligation = await op.PostAsJsonAsync($"/api/trades/{rejectedId}/obligation", new TradeAction(2)))
            Assert.Equal(HttpStatusCode.Conflict, rejectedObligation.StatusCode);
        using (var rejectedPost = await op.PostAsJsonAsync($"/api/trades/{rejectedId}/post", new TradeAction(2)))
            Assert.Equal(HttpStatusCode.Conflict, rejectedPost.StatusCode);
        Assert.Empty(pilot.Snapshot().Obligations);
        Assert.Equal(0, probe.Submissions);

        // Missing trade is 403 consistent with D01A/D01B (ScopeDenied).
        using (var missingTrade = await op.GetAsync($"/api/trades/{Guid.NewGuid()}"))
            Assert.Equal(HttpStatusCode.Forbidden, missingTrade.StatusCode);
        using (var missingObligation = await op.PostAsJsonAsync($"/api/trades/{Guid.NewGuid()}/obligation", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, missingObligation.StatusCode);
        using (var missingPost = await op.PostAsJsonAsync($"/api/trades/{Guid.NewGuid()}/post", new TradeAction(4)))
            Assert.Equal(HttpStatusCode.Forbidden, missingPost.StatusCode);

        // No GET side effect: repeated reads do not change trade/obligations or call Kimia.
        var beforeReads = pilot.Snapshot();
        for (var i = 0; i < 3; i++)
        {
            await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{valuedId}");
            await owner.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
            await owner.GetFromJsonAsync<JsonElement>("/api/trades");
        }
        var afterReads = pilot.Snapshot();
        Assert.Equal(beforeReads.Trades.Single(x => x.Id == valuedId).Version, afterReads.Trades.Single(x => x.Id == valuedId).Version);
        Assert.Equal(beforeReads.TradeChanges.Count, afterReads.TradeChanges.Count);
        Assert.Empty(afterReads.Obligations);
        Assert.Equal(0, probe.Lookups);
        Assert.Equal(0, probe.Submissions);

        // Writer roles: Owner, Operator and Accountant may create obligations and post.
        // Accountant creates + posts; Owner creates + posts; Operator creates + posts.
        foreach (var (writer, tag) in new[] { (accountant, "G-ACC"), (owner, "G-OWN"), (op, "G-OPR") })
        {
            var draftFor = await TradeValuedFor(op, accountant, TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: tag));
            var id = draftFor.GetProperty("id").GetGuid();
            var obligated = await TradeJson(await writer.PostAsJsonAsync($"/api/trades/{id}/obligation", new TradeAction(4)));
            Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
            // Stale version on posting is 409; durable state unchanged.
            using (var stalePost = await writer.PostAsJsonAsync($"/api/trades/{id}/post", new TradeAction(4)))
                Assert.Equal(HttpStatusCode.Conflict, stalePost.StatusCode);
            Assert.Equal("obligation_created", pilot.Snapshot().Trades.Single(x => x.Id == id).Status);
            var posted = await TradePost(writer, id, obligated.GetProperty("version").GetInt64());
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            // Duplicate obligation call is idempotent (stale or current version) -> 200, no new row.
            var duplicate = await TradeJson(await writer.PostAsJsonAsync($"/api/trades/{id}/obligation", new TradeAction(4)));
            Assert.Equal("posted", duplicate.GetProperty("status").GetString());
            Assert.Equal(obligated.GetProperty("obligation").GetProperty("id").GetGuid(), duplicate.GetProperty("obligation").GetProperty("id").GetGuid());
            // Duplicate post is idempotent 200 with no new Kimia call.
            var calls = probe.SnapshotCalls().Length;
            var duplicatePost = await TradePost(writer, id, posted.GetProperty("version").GetInt64());
            Assert.Equal("posted", duplicatePost.GetProperty("status").GetString());
            Assert.Equal(calls, probe.SnapshotCalls().Length);
        }
        var finalState = pilot.Snapshot();
        Assert.Equal(3, finalState.Obligations.Count);
        Assert.Equal(3, finalState.TradePostings.Count);
        Assert.All(finalState.TradePostings, p => Assert.Equal("posted", p.Status));
        Assert.Equal(3, finalState.TradePostings.Select(p => p.OperationKey).Distinct().Count());
        Assert.Equal(3, fake.GetChanges(0).Items.Count(c => c.Pair is not null));
        await AssertNoFinancialEffect(finalState, database);
    }

    // E2E-D01C-5 + E2E-D01C-7: obligation correctness for both directions (CompanySale ->
    // receivable customer -> company, CompanyPurchase -> payable company -> customer), exact
    // agreed AmountIrr preserved (no rounding), Kimia customer code, Q-23 due, one obligation per
    // trade, customer filter, additive reads, and no prohibited financial/outbox side effects;
    // projection stays append-only.
    [StageFact]
    public async Task TRD_ObligationCorrectnessSafetyAndNoFinancialEffect()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 9, 0) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        Assert.Equal(new TimeOnly(18, 0), TehranClock.Cutoff);
        Assert.Equal("Asia/Tehran", TehranClock.Zone.Id);

        // CompanySale customer 12: exact odd IRR amount is preserved with no rounding/re-derivation.
        var saleApproved = await TradeApprovedFor(op, accountant, TradeDraftOf(customer: "12", direction: "CompanySale",
            amount: "12345679", unit: "irr", moznea: "100000000", ganjinehTradeId: "S-001"));
        var saleValued = await TradeValued(op, saleApproved.GetProperty("id").GetGuid(), null, null, 3);
        Assert.Equal("12345679", saleValued.GetProperty("amountIrr").GetString());
        var saleId = saleValued.GetProperty("id").GetGuid();
        var saleObligated = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{saleId}/obligation", new TradeAction(4)));
        var saleObligation = saleObligated.GetProperty("obligation");
        Assert.Equal("receivable", saleObligation.GetProperty("side").GetString());
        Assert.Equal("12", saleObligation.GetProperty("customer").GetString());
        Assert.Equal("12345679", saleObligation.GetProperty("originalIrr").GetString());
        Assert.Equal("12345679", saleObligation.GetProperty("openIrr").GetString());
        Assert.Equal("2026-12-25", saleObligation.GetProperty("due").GetString());
        Assert.Equal("open", saleObligation.GetProperty("status").GetString());
        Assert.Equal(1, saleObligation.GetProperty("version").GetInt64());
        var salePosted = await TradePost(op, saleId, saleObligated.GetProperty("version").GetInt64());
        Assert.Equal("posted", salePosted.GetProperty("status").GetString());

        // CompanyPurchase customer 21 -> payable.
        var buyApproved = await TradeApprovedFor(op, accountant, TradeDraftOf(customer: "21", direction: "CompanyPurchase",
            amount: "9876543", unit: "irr", moznea: "100000000", ganjinehTradeId: "B-001"));
        var buyValued = await TradeValued(op, buyApproved.GetProperty("id").GetGuid(), null, null, 3);
        var buyId = buyValued.GetProperty("id").GetGuid();
        var buyObligated = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{buyId}/obligation", new TradeAction(4)));
        var buyObligation = buyObligated.GetProperty("obligation");
        Assert.Equal("payable", buyObligation.GetProperty("side").GetString());
        Assert.Equal("21", buyObligation.GetProperty("customer").GetString());
        Assert.Equal("9876543", buyObligation.GetProperty("originalIrr").GetString());
        Assert.Equal("9876543", buyObligation.GetProperty("openIrr").GetString());
        Assert.Equal("2026-12-25", buyObligation.GetProperty("due").GetString());
        var buyPosted = await TradePost(op, buyId, buyObligated.GetProperty("version").GetInt64());
        Assert.Equal("posted", buyPosted.GetProperty("status").GetString());

        // FakeKimia parties: receivable = customer -> company; payable = company -> customer.
        var pairs = fake.GetChanges(0).Items.Where(c => c.Pair is not null).Select(c => c.Pair!).ToArray();
        Assert.Equal(2, pairs.Length);
        var salePair = pairs.Single(p => p.OperationKey == $"trade:{saleId:N}:post:5");
        Assert.Equal("12", salePair.Payer);
        Assert.Equal(D01CCompany, salePair.Receiver);
        Assert.Equal(12_345_679L, salePair.AmountIrr);
        Assert.Null(salePair.OriginalKey);
        var buyPair = pairs.Single(p => p.OperationKey == $"trade:{buyId:N}:post:5");
        Assert.Equal(D01CCompany, buyPair.Payer);
        Assert.Equal("21", buyPair.Receiver);
        Assert.Equal(9_876_543L, buyPair.AmountIrr);
        Assert.Null(buyPair.OriginalKey);
        Assert.All(pairs, p => Assert.StartsWith("KIMIA-FAKE-D01C-", p.RefA));

        // One obligation per trade; customer filter and additive reads.
        Assert.Equal(2, pilot.Snapshot().Obligations.Count);
        var saleDetail = await owner.GetFromJsonAsync<JsonElement>($"/api/trades/{saleId}");
        Assert.Equal(saleObligation.GetProperty("id").GetGuid(), saleDetail.GetProperty("obligation").GetProperty("id").GetGuid());
        Assert.Equal("posted", saleDetail.GetProperty("posting").GetProperty("status").GetString());
        var duplicateObligation = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{saleId}/obligation", new TradeAction(5)));
        Assert.Equal(saleObligation.GetProperty("id").GetGuid(), duplicateObligation.GetProperty("obligation").GetProperty("id").GetGuid());
        Assert.Equal(2, pilot.Snapshot().Obligations.Count);
        var all = await manager.GetFromJsonAsync<JsonElement>("/api/obligations");
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        var only12 = await manager.GetFromJsonAsync<JsonElement>("/api/obligations?customer=12");
        Assert.Equal(1, only12.GetProperty("total").GetInt32());
        Assert.Equal("receivable", only12.GetProperty("items")[0].GetProperty("side").GetString());
        var only21 = await manager.GetFromJsonAsync<JsonElement>("/api/obligations?customer=21");
        Assert.Equal(1, only21.GetProperty("total").GetInt32());
        Assert.Equal("payable", only21.GetProperty("items")[0].GetProperty("side").GetString());
        Assert.Equal(0, (await manager.GetFromJsonAsync<JsonElement>("/api/obligations?customer=99")).GetProperty("total").GetInt32());
        var tradeDetailForManager = await manager.GetFromJsonAsync<JsonElement>($"/api/trades/{buyId}");
        Assert.Equal("payable", tradeDetailForManager.GetProperty("obligation").GetProperty("side").GetString());
        Assert.Equal(2, probe.Submissions);
        Assert.Equal(0, probe.Completions);

        // E2E-D01C-7: no financial/outbox/order/entry row, no schema reorder/removal, mock-only.
        var state = pilot.Snapshot();
        await AssertNoFinancialEffect(state, database);
        Assert.Equal(2, state.TradePostings.Count);
        Assert.All(state.TradePostings, p => Assert.Equal("posted", p.Status));
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(23,db.Checkpoints.Single().SchemaVersion);
            AssertProjectionAppendOnly(db.Checkpoints.Single().SecurityProjection!);
        }
        // Obligation exposes only the approved D01C fields (no Q-25 carry-over/effective due/overdue).
        var obligationNames = saleObligation.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(new[] { "id", "sourceTradeId", "customer", "side", "originalIrr", "openIrr", "due", "status", "version" },
            obligationNames);
        Assert.DoesNotContain(state.Activity, x => x.Kind is "posting" or "payment" or "order");
    }

    // E2E-D01C-6: Q-23 due matrix — approval at Tehran 17:59, 18:00, 18:01 and 23:59 all yield the
    // same approval-date Due; UTC-vs-Tehran date boundary; obligation created on a later day still
    // uses the stored approval date; explicit closed day and AutomaticCloseDays do not shift Due
    // (no rollover/grace/next-working-day); due instant = TehranClock.At(Due, 18:00); existing
    // DayClosure behavior preserved; Q-25 carry-over/overdue not implemented.
    [StageFact]
    public async Task TRD_ObligationDueDateQ23MatrixAndCutoffHolidayPreservation()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant],
            settlementDays: new SettlementDaySettings(AutomaticCloseDays: [new DateOnly(2026, 12, 27)]));
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 9, 0) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01C", clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        var nextDay = Tehran(2026, 12, 27, 9, 0);
        var created = 0;

        async Task<JsonElement> ObligationFor(DateTimeOffset approvedAt, DateTimeOffset? createdAt = null, string? id = null)
        {
            clock.Now = approvedAt;
            var approved = await TradeApprovedFor(op, accountant, TradeDraftOf(amount: "20000000", unit: "irr",
                moznea: "1000000", ganjinehTradeId: id ?? $"Q23-{++created}"));
            var tradeId = approved.GetProperty("id").GetGuid();
            var valued = await TradeValued(op, tradeId, null, null, 3);
            Assert.Equal("valued", valued.GetProperty("status").GetString());
            clock.Now = createdAt ?? approvedAt;
            return await TradeJson(await op.PostAsJsonAsync($"/api/trades/{tradeId}/obligation", new TradeAction(4)));
        }

        // Tehran 17:59, 18:00, 18:01 and 23:59 on 2026-12-25 -> same Due; created later (2026-12-27).
        foreach (var approvedAt in new[]
        {
            Tehran(2026, 12, 25, 17, 59), Tehran(2026, 12, 25, 18, 0),
            Tehran(2026, 12, 25, 18, 1), Tehran(2026, 12, 25, 23, 59)
        })
        {
            var obligated = await ObligationFor(approvedAt, nextDay);
            var obligation = obligated.GetProperty("obligation");
            Assert.Equal("2026-12-25", obligation.GetProperty("due").GetString());
        }
        // The last one was approved at 23:59 Tehran = 20:29 UTC on the same UTC date; also verify the
        // 18:00-approval row was not rolled to the next day even though obligation creation happened later.

        // Tehran-vs-UTC date boundary: 2026-12-24T20:45:00Z = 2026-12-25 00:15 Tehran -> Due 2026-12-25.
        var boundary = await ObligationFor(DateTimeOffset.Parse("2026-12-24T20:45:00Z", CultureInfo.InvariantCulture), nextDay, "Q23-UTC-A");
        Assert.Equal("2026-12-25", boundary.GetProperty("obligation").GetProperty("due").GetString());
        Assert.Equal("2026-12-25", TehranClock.Day(DateTimeOffset.Parse("2026-12-24T20:45:00Z", CultureInfo.InvariantCulture)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        // 2026-12-25T20:30:00Z = 2026-12-26 00:00 Tehran -> Due 2026-12-26 (UTC date is still 2026-12-25).
        var boundary2 = await ObligationFor(DateTimeOffset.Parse("2026-12-25T20:30:00Z", CultureInfo.InvariantCulture), nextDay, "Q23-UTC-B");
        Assert.Equal("2026-12-26", boundary2.GetProperty("obligation").GetProperty("due").GetString());

        // 2026-12-25T20:29:59Z = 2026-12-25 23:59:59 Tehran -> Due 2026-12-25 (not the UTC next day).
        var boundary3 = await ObligationFor(DateTimeOffset.Parse("2026-12-25T20:29:59Z", CultureInfo.InvariantCulture), nextDay, "Q23-UTC-C");
        Assert.Equal("2026-12-25", boundary3.GetProperty("obligation").GetProperty("due").GetString());

        // Explicit closed day: close 2026-12-25 after 18:00 Tehran, then approve on the closed day
        // (after cutoff) and create the obligation next day -> Due stays 2026-12-25 (no rollover).
        clock.Now = Tehran(2026, 12, 25, 18, 10);
        var closure = pilot.CloseSettlementDay(OwnerAccount, new CloseDayInput(new DateOnly(2026, 12, 25), "بستن آزمایشی روز"));
        Assert.Equal(new DateOnly(2026, 12, 25), closure.Day);
        var closedApproval = Tehran(2026, 12, 25, 18, 30);
        var closedDayObligation = await ObligationFor(closedApproval, nextDay, "Q23-CLOSED");
        Assert.Equal("2026-12-25", closedDayObligation.GetProperty("obligation").GetProperty("due").GetString());
        var closedState = pilot.Snapshot();
        Assert.Contains(closedState.DayClosures, x => x.Day == new DateOnly(2026, 12, 25));
        Assert.DoesNotContain(closedState.DayClosures, x => x.Day == new DateOnly(2026, 12, 26));
        // Existing close behavior: closing the same day again returns the stored closure (no duplicate).
        clock.Now = Tehran(2026, 12, 25, 19, 0);
        Assert.Equal(closure.ClosedAt, pilot.CloseSettlementDay(OwnerAccount, new CloseDayInput(new DateOnly(2026, 12, 25), "دوباره")).ClosedAt);
        Assert.Single(pilot.Snapshot().DayClosures, x => x.Day == new DateOnly(2026, 12, 25));

        // AutomaticCloseDays: the configured 2026-12-27 is auto-closed by the existing schedule;
        // an approval on that closed day (after cutoff) still yields Due = 2026-12-27.
        clock.Now = Tehran(2026, 12, 27, 18, 10);
        pilot.RunSettlementSchedule();
        Assert.Contains(pilot.Snapshot().DayClosures, x => x.Day == new DateOnly(2026, 12, 27));
        var automaticClosedObligation = await ObligationFor(Tehran(2026, 12, 27, 19, 0), Tehran(2026, 12, 28, 9, 0), "Q23-AUTO-CLOSED");
        Assert.Equal("2026-12-27", automaticClosedObligation.GetProperty("obligation").GetProperty("due").GetString());
        Assert.DoesNotContain(pilot.Snapshot().DayClosures, x => x.Day == new DateOnly(2026, 12, 28));

        // Due instant = TehranClock.At(Due, 18:00 Asia/Tehran) and Q-25/overdue is not implemented.
        var due = new DateOnly(2026, 12, 25);
        var dueInstant = TehranClock.At(due, TehranClock.Cutoff);
        Assert.Equal(new TimeOnly(18, 0), TimeOnly.FromDateTime(dueInstant.DateTime));
        Assert.Equal(TimeSpan.FromHours(3.5), dueInstant.Offset);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T14:30:00Z", CultureInfo.InvariantCulture), dueInstant.ToUniversalTime());
        clock.Now = Tehran(2026, 12, 29, 20, 0);
        var afterDue = await op.GetFromJsonAsync<JsonElement>($"/api/trades/{boundary.GetProperty("id").GetGuid()}");
        var staleObligation = afterDue.GetProperty("obligation");
        Assert.Equal("2026-12-25", staleObligation.GetProperty("due").GetString());
        Assert.Equal("open", staleObligation.GetProperty("status").GetString());
        Assert.Equal("open", pilot.Snapshot().Obligations.Single(o => o.Id == staleObligation.GetProperty("id").GetGuid()).Status);
        Assert.All(pilot.Snapshot().Obligations, o => Assert.Equal("open", o.Status));
        Assert.Equal(0, probe.Submissions);
        await AssertNoFinancialEffect(pilot.Snapshot(), database);
    }
}
