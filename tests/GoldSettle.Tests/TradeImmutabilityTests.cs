using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D01D — approved-trade immutability enforcement (API).
// Q-05 (owner-approved 2026-12-24): once a trade is approved it is final and immutable in every later
// state (approved, valued, obligation_created, posting_pending, posted, unknown, failed): no post-approval
// amendment, edit, cancellation or deletion. Pre-approval draft edit/reject (B-04) and pending_approval
// approve/reject are preserved.
// L2 evidence: real application host/API + disposable PostgreSQL + FakeKimia probe + fake Telegram /
// TestClock / real Telegram sensitive approval. Synthetic data only; mock only.
public sealed partial class BaselineTests
{
    private static async Task<string> ImmRaw(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/api/trades/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static void ImmAssertTradeStateUnchanged(PilotState before, PilotState after)
    {
        Assert.Equal(before.Trades, after.Trades);
        Assert.Equal(before.TradeChanges, after.TradeChanges);
        Assert.Equal(before.TradeReviews, after.TradeReviews);
        Assert.Equal(before.Obligations, after.Obligations);
        Assert.Equal(before.TradePostings, after.TradePostings);
        Assert.Equal(before.Activity, after.Activity);
    }

    private static async Task ImmAssertNoCancelAmendDeleteRoutes(HttpClient client, Guid id)
    {
        using (var delete = await client.DeleteAsync($"/api/trades/{id}"))
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Delete, $"/api/trades/{id}/cancel"),
            (HttpMethod.Post, $"/api/trades/{id}/cancel"),
            (HttpMethod.Post, $"/api/trades/{id}/amend"),
            (HttpMethod.Put, $"/api/trades/{id}/amend"),
            (HttpMethod.Patch, $"/api/trades/{id}"),
            (HttpMethod.Post, $"/api/trades/{id}/delete")
        })
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    // E2E-D01D-1: draft edit + reject before approval still work (B-04 regression); a rejected trade
    // rejects every further transition; no obligation/posting/financial row is created.
    [StageFact]
    public async Task TRD_ImmutabilityD01D1DraftEditAndRejectBeforeApprovalStillWork()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 10, 30) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // 1. Draft registration + draft edit before approval (B-04 preserved).
        var draft = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            TradeDraftOf(amount: "20000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-001")));
        var id = draft.GetProperty("id").GetGuid();
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal(1, draft.GetProperty("version").GetInt64());

        var edited = await TradeJson(await op.PutAsJsonAsync($"/api/trades/{id}",
            TradeDraftOf(amount: "25000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-001", expectedVersion: 1)));
        Assert.Equal("draft", edited.GetProperty("status").GetString());
        Assert.Equal(2, edited.GetProperty("version").GetInt64());
        Assert.Equal("250000", edited.GetProperty("amountIrr").GetString());
        Assert.Equal("25000", edited.GetProperty("amountToman").GetString());
        var rawEdited = await ImmRaw(op, id);

        // Stale version edit is 409 and changes nothing.
        using (var stale = await op.PutAsJsonAsync($"/api/trades/{id}",
            TradeDraftOf(amount: "26000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-001", expectedVersion: 1)))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(rawEdited, await ImmRaw(op, id));

        // 2. Draft rejection: reason required (400 unchanged), stale version 409 unchanged, then reject.
        using (var noReason = await op.PostAsJsonAsync($"/api/trades/{id}/reject", new TradeRejection(2, "   ")))
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(rawEdited, await ImmRaw(op, id));
        using (var staleReject = await op.PostAsJsonAsync($"/api/trades/{id}/reject", new TradeRejection(1, "دلیل آزمایشی")))
            Assert.Equal(HttpStatusCode.Conflict, staleReject.StatusCode);
        Assert.Equal(rawEdited, await ImmRaw(op, id));

        var rejected = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{id}/reject",
            new TradeRejection(2, "اعلام آزمایشی نادرست")));
        Assert.Equal("rejected", rejected.GetProperty("status").GetString());
        Assert.Equal(3, rejected.GetProperty("version").GetInt64());
        Assert.Equal("اعلام آزمایشی نادرست", rejected.GetProperty("rejectReason").GetString());
        var rawRejected = await ImmRaw(op, id);

        // 3. Rejected is terminal: edit, submit, re-reject and approve are all rejected with state unchanged.
        using (var reedit = await op.PutAsJsonAsync($"/api/trades/{id}",
            TradeDraftOf(amount: "27000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-001", expectedVersion: 3)))
            Assert.Equal(HttpStatusCode.Conflict, reedit.StatusCode);
        using (var resubmit = await op.PostAsJsonAsync($"/api/trades/{id}/submit", new TradeAction(3)))
            Assert.Equal(HttpStatusCode.Conflict, resubmit.StatusCode);
        using (var rereject = await op.PostAsJsonAsync($"/api/trades/{id}/reject", new TradeRejection(3, "دوباره")))
            Assert.Equal(HttpStatusCode.Conflict, rereject.StatusCode);
        var approveBody = Body(new TradeAction(3));
        var approveChallenge = await CMApprovalStart(accountant, $"/api/trades/{id}/approve", approveBody);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, approveChallenge, ++update);
        using (var approved = await CMApprovalRequest(accountant, $"/api/trades/{id}/approve", approveBody, approveChallenge.Id))
            Assert.Equal(HttpStatusCode.Conflict, approved.StatusCode);
        Assert.Equal(rawRejected, await ImmRaw(op, id));

        // 4. Append-only history preserves the draft edit/reject trail; no obligation/financial effect.
        var state = pilot.Snapshot();
        Assert.Equal(new[] { "create", "edit", "reject" },
            state.TradeChanges.Where(x => x.TradeId == id).Select(x => x.Action).ToArray());
        var rejectChange = state.TradeChanges.Last(x => x.TradeId == id);
        Assert.Equal("draft", rejectChange.Before!.Status);
        Assert.Equal("rejected", rejectChange.After.Status);
        Assert.Equal(250_000L, rejectChange.Before.AmountIrr);
        Assert.Equal("اعلام آزمایشی نادرست", rejectChange.Reason);
        Assert.Empty(state.Obligations);
        Assert.Empty(state.TradePostings);
        await AssertNoFinancialEffect(state, database);
    }

    // E2E-D01D-2: pending_approval approve and reject still work (real independent Telegram approval);
    // edit on pending_approval is rejected 409 with state unchanged.
    [StageFact]
    public async Task TRD_ImmutabilityD01D2PendingApprovalApproveAndRejectStillWorkEditRejected()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 10, 45) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // Trade A: pending_approval edit rejected 409 unchanged; approve by another staff member still works.
        var draftA = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            TradeDraftOf(amount: "20000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002A")));
        var idA = draftA.GetProperty("id").GetGuid();
        var pendingA = await TradeJson(await op.PostAsJsonAsync($"/api/trades/{idA}/submit", new TradeAction(1)));
        Assert.Equal("pending_approval", pendingA.GetProperty("status").GetString());
        Assert.Equal(2, pendingA.GetProperty("version").GetInt64());
        var rawPendingA = await ImmRaw(op, idA);
        using (var editCurrent = await op.PutAsJsonAsync($"/api/trades/{idA}",
            TradeDraftOf(amount: "21000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002A", expectedVersion: 2)))
            Assert.Equal(HttpStatusCode.Conflict, editCurrent.StatusCode);
        using (var editStale = await op.PutAsJsonAsync($"/api/trades/{idA}",
            TradeDraftOf(amount: "21000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002A", expectedVersion: 1)))
            Assert.Equal(HttpStatusCode.Conflict, editStale.StatusCode);
        Assert.Equal(rawPendingA, await ImmRaw(op, idA));

        var approveBodyA = Body(new TradeAction(2));
        var challengeA = await CMApprovalStart(accountant, $"/api/trades/{idA}/approve", approveBodyA);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, challengeA, ++update);
        var approvedA = await TradeJson(await CMApprovalRequest(accountant, $"/api/trades/{idA}/approve", approveBodyA, challengeA.Id));
        Assert.Equal("approved", approvedA.GetProperty("status").GetString());
        Assert.Equal(3, approvedA.GetProperty("version").GetInt64());
        Assert.Equal(TradeAccountant.TelegramId.ToString(), approvedA.GetProperty("approvedBy").GetString());
        Assert.Equal(clock.Now, approvedA.GetProperty("approvedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, approvedA.GetProperty("rejectReason").ValueKind);
        Assert.Equal(new[] { "create", "submit", "approve" },
            pilot.Snapshot().TradeChanges.Where(x => x.TradeId == idA).Select(x => x.Action).ToArray());

        // Trade B: pending_approval reject with reason still works; rejected is terminal afterwards.
        var draftB = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            TradeDraftOf(amount: "30000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002B")));
        var idB = draftB.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{idB}/submit", new TradeAction(1)));
        var rawPendingB = await ImmRaw(op, idB);
        using (var editB = await op.PutAsJsonAsync($"/api/trades/{idB}",
            TradeDraftOf(amount: "31000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002B", expectedVersion: 2)))
            Assert.Equal(HttpStatusCode.Conflict, editB.StatusCode);
        using (var noReason = await accountant.PostAsJsonAsync($"/api/trades/{idB}/reject", new TradeRejection(2, "")))
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(rawPendingB, await ImmRaw(op, idB));

        var rejectedB = await TradeJson(await accountant.PostAsJsonAsync($"/api/trades/{idB}/reject",
            new TradeRejection(2, "اطلاعات اعلام آزمایشی کامل نیست")));
        Assert.Equal("rejected", rejectedB.GetProperty("status").GetString());
        Assert.Equal(3, rejectedB.GetProperty("version").GetInt64());
        Assert.Equal("اطلاعات اعلام آزمایشی کامل نیست", rejectedB.GetProperty("rejectReason").GetString());
        var rawRejectedB = await ImmRaw(op, idB);
        using (var editAfterReject = await op.PutAsJsonAsync($"/api/trades/{idB}",
            TradeDraftOf(amount: "31000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-002B", expectedVersion: 3)))
            Assert.Equal(HttpStatusCode.Conflict, editAfterReject.StatusCode);
        using (var submitAfterReject = await op.PostAsJsonAsync($"/api/trades/{idB}/submit", new TradeAction(3)))
            Assert.Equal(HttpStatusCode.Conflict, submitAfterReject.StatusCode);
        using (var rejectAfterReject = await op.PostAsJsonAsync($"/api/trades/{idB}/reject", new TradeRejection(3, "دوباره")))
            Assert.Equal(HttpStatusCode.Conflict, rejectAfterReject.StatusCode);
        Assert.Equal(rawRejectedB, await ImmRaw(op, idB));
        Assert.Equal(new[] { "create", "submit", "reject" },
            pilot.Snapshot().TradeChanges.Where(x => x.TradeId == idB).Select(x => x.Action).ToArray());

        var state = pilot.Snapshot();
        Assert.Empty(state.Obligations);
        Assert.Empty(state.TradePostings);
        await AssertNoFinancialEffect(state, database);
    }

    // E2E-D01D-3: approved trade edit via PUT /api/trades/{id} rejected 409 with trade/valuation/obligation/
    // postings/history unchanged and no duplicate financial effect (fresh read + restart); identical
    // re-registration of the same Ganjineh identifier is a read-only idempotent return, never a mutation.
    [StageFact]
    public async Task TRD_ImmutabilityD01D3ApprovedTradeEditRejectedStateUnchangedAcrossRestart()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 12, 0) };
        Guid approvedId, lifecycleId;
        string rawApproved, rawPosted;
        using (var fake = new FakeKimia(sandbox.DataPath, "D01D", clock))
        {
            var probe = new TradePostingProbe(fake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
            using (var op = TradeClient(host, new string('b', 64)))
            using (var accountant = TradeClient(host, new string('c', 64)))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();

                // Approved trade: every edit variant is 409 and leaves the row/history untouched.
                var approved = await TradeApprovedFor(op, accountant,
                    TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003A"));
                approvedId = approved.GetProperty("id").GetGuid();
                Assert.Equal("approved", approved.GetProperty("status").GetString());
                Assert.Equal(3, approved.GetProperty("version").GetInt64());
                rawApproved = await ImmRaw(op, approvedId);
                var beforeApproved = pilot.Snapshot();
                using (var editCurrent = await op.PutAsJsonAsync($"/api/trades/{approvedId}",
                    TradeDraftOf(amount: "99999", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003A", expectedVersion: 3)))
                    Assert.Equal(HttpStatusCode.Conflict, editCurrent.StatusCode);
                using (var editStale = await op.PutAsJsonAsync($"/api/trades/{approvedId}",
                    TradeDraftOf(amount: "99999", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003A", expectedVersion: 2)))
                    Assert.Equal(HttpStatusCode.Conflict, editStale.StatusCode);
                using (var editMissing = await op.PutAsJsonAsync($"/api/trades/{approvedId}",
                    TradeDraftOf(amount: "99999", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003A", expectedVersion: null)))
                    Assert.Equal(HttpStatusCode.Conflict, editMissing.StatusCode);
                using (var editPayload = await op.PutAsJsonAsync($"/api/trades/{approvedId}",
                    TradeDraftOf(amount: "99999", unit: "irr", moznea: "2000000", ganjinehTradeId: "D01D-CHANGED",
                        direction: "CompanyPurchase", kind: "OutsideGanjineh", source: "اعلام صریح گروه", customer: "21", expectedVersion: 3)))
                    Assert.Equal(HttpStatusCode.Conflict, editPayload.StatusCode);
                Assert.Equal(rawApproved, await ImmRaw(op, approvedId));
                ImmAssertTradeStateUnchanged(beforeApproved, pilot.Snapshot());

                // Full lifecycle (approved → valued → obligation → posted): edit still 409, no new Kimia call.
                var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-003B");
                lifecycleId = obligated.GetProperty("id").GetGuid();
                var posted = await TradePost(op, lifecycleId, obligated.GetProperty("version").GetInt64());
                Assert.Equal("posted", posted.GetProperty("status").GetString());
                Assert.Equal(7, posted.GetProperty("version").GetInt64());
                rawPosted = await ImmRaw(op, lifecycleId);
                var beforeLifecycle = pilot.Snapshot();
                var callsBefore = probe.SnapshotCalls().Length;
                var pairsBefore = fake.GetChanges(0).Items.Count(c => c.Pair is not null);

                using (var editCurrent = await op.PutAsJsonAsync($"/api/trades/{lifecycleId}",
                    TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B", expectedVersion: 7)))
                    Assert.Equal(HttpStatusCode.Conflict, editCurrent.StatusCode);
                using (var editStale = await op.PutAsJsonAsync($"/api/trades/{lifecycleId}",
                    TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B", expectedVersion: 3)))
                    Assert.Equal(HttpStatusCode.Conflict, editStale.StatusCode);
                using (var editPayload = await op.PutAsJsonAsync($"/api/trades/{lifecycleId}",
                    TradeDraftOf(amount: "1", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B", expectedVersion: 7)))
                    Assert.Equal(HttpStatusCode.Conflict, editPayload.StatusCode);

                // Identical re-registration returns the existing trade without writing; changed payload is 409.
                var reRegistered = await TradeJson(await op.PostAsJsonAsync("/api/trades",
                    TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B",
                        direction: "CompanySale", kind: "InsideGanjineh", source: "اعلام صریح گروه", customer: "12")));
                Assert.Equal(lifecycleId, reRegistered.GetProperty("id").GetGuid());
                Assert.Equal("posted", reRegistered.GetProperty("status").GetString());
                Assert.Equal(7, reRegistered.GetProperty("version").GetInt64());
                using (var changedReRegister = await op.PostAsJsonAsync("/api/trades",
                    TradeDraftOf(amount: "20000001", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B",
                        direction: "CompanySale", kind: "InsideGanjineh", source: "اعلام صریح گروه", customer: "12")))
                    Assert.Equal(HttpStatusCode.Conflict, changedReRegister.StatusCode);

                Assert.Equal(rawPosted, await ImmRaw(op, lifecycleId));
                ImmAssertTradeStateUnchanged(beforeLifecycle, pilot.Snapshot());
                Assert.Equal(callsBefore, probe.SnapshotCalls().Length);
                Assert.Equal(pairsBefore, fake.GetChanges(0).Items.Count(c => c.Pair is not null));
                await AssertNoFinancialEffect(pilot.Snapshot(), database);
            }
        }

        // Restart on the same disposable PostgreSQL: identical reads, edits/rejects still 409 unchanged.
        using (var restartedFake = new FakeKimia(sandbox.DataPath, "D01D", clock, requireExistingJournal: true))
        {
            var probe = new TradePostingProbe(restartedFake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
            using (var op = TradeClient(host, new string('b', 64)))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();
                Assert.Equal(rawApproved, await ImmRaw(op, approvedId));
                Assert.Equal(rawPosted, await ImmRaw(op, lifecycleId));
                var before = pilot.Snapshot();
                using (var edit = await op.PutAsJsonAsync($"/api/trades/{lifecycleId}",
                    TradeDraftOf(amount: "1", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003B", expectedVersion: 7)))
                    Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
                using (var reject = await op.PostAsJsonAsync($"/api/trades/{lifecycleId}/reject",
                    new TradeRejection(7, "رد پس از راه‌اندازی مجدد")))
                    Assert.Equal(HttpStatusCode.Conflict, reject.StatusCode);
                using (var editApproved = await op.PutAsJsonAsync($"/api/trades/{approvedId}",
                    TradeDraftOf(amount: "99999", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-003A", expectedVersion: 3)))
                    Assert.Equal(HttpStatusCode.Conflict, editApproved.StatusCode);
                Assert.Equal(rawApproved, await ImmRaw(op, approvedId));
                Assert.Equal(rawPosted, await ImmRaw(op, lifecycleId));
                ImmAssertTradeStateUnchanged(before, pilot.Snapshot());
                await AssertNoFinancialEffect(pilot.Snapshot(), database);
            }
        }
    }

    // E2E-D01D-4: approved trade reject via POST /api/trades/{id}/reject rejected 409 with all state,
    // history and reject reason unchanged; no obligation/posting/financial effect.
    [StageFact]
    public async Task TRD_ImmutabilityD01D4ApprovedTradeRejectRejectedStateUnchanged()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 12, 15) };
        using var fake = new FakeKimia(sandbox.DataPath, "D01D", clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();

        var approved = await TradeApprovedFor(op, accountant,
            TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-004"));
        var id = approved.GetProperty("id").GetGuid();
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(3, approved.GetProperty("version").GetInt64());
        var rawApproved = await ImmRaw(op, id);
        var before = pilot.Snapshot();

        using (var currentVersion = await op.PostAsJsonAsync($"/api/trades/{id}/reject",
            new TradeRejection(3, "رد پس از تأیید معامله")))
            Assert.Equal(HttpStatusCode.Conflict, currentVersion.StatusCode);
        using (var staleVersion = await op.PostAsJsonAsync($"/api/trades/{id}/reject",
            new TradeRejection(2, "رد پس از تأیید معامله")))
            Assert.Equal(HttpStatusCode.Conflict, staleVersion.StatusCode);
        using (var blankReason = await op.PostAsJsonAsync($"/api/trades/{id}/reject",
            new TradeRejection(3, "   ")))
            Assert.Equal(HttpStatusCode.Conflict, blankReason.StatusCode);
        using (var missingVersion = await op.PostAsJsonAsync($"/api/trades/{id}/reject",
            new TradeRejection(0, "رد پس از تأیید معامله")))
            Assert.Equal(HttpStatusCode.Conflict, missingVersion.StatusCode);

        var after = pilot.Snapshot();
        Assert.Equal(rawApproved, await ImmRaw(op, id));
        ImmAssertTradeStateUnchanged(before, after);
        var trade = after.Trades.Single(x => x.Id == id);
        Assert.Equal("approved", trade.Status);
        Assert.Equal(3, trade.Version);
        Assert.Null(trade.RejectReason);
        Assert.Equal("103", trade.ApprovedBy?.ToString());
        Assert.DoesNotContain(after.TradeChanges.Where(x => x.TradeId == id), x => x.Action == "reject");
        Assert.Empty(after.Obligations);
        Assert.Empty(after.TradePostings);
        Assert.DoesNotContain(after.Activity, x => x.Kind == "trade" && x.Outcome.Contains("action=reject"));
        await AssertNoFinancialEffect(after, database);
    }

    // E2E-D01D-5: every later state (valued, obligation_created, posting_pending, posted, unknown, failed)
    // rejects edit/reject (and submit/approve) attempts; DELETE/cancel/amend routes are absent (404);
    // state and history stay unchanged including after a real host restart.
    [StageFact]
    public async Task TRD_ImmutabilityD01D5EveryPostApprovalStateImmutableAndNoCancelDeleteRoutes()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 12, 30) };
        var expected = new Dictionary<Guid, string>();
        var states = new List<(Guid Id, long Version, string Status)>();
        using (var fake = new FakeKimia(sandbox.DataPath, "D01D", clock))
        {
            var probe = new TradePostingProbe(fake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probe))
            using (var op = TradeClient(host, new string('b', 64)))
            using (var accountant = TradeClient(host, new string('c', 64)))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();

                // valued
                var valued = await TradeValuedFor(op, accountant,
                    TradeDraftOf(amount: "20000000", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-005-VALUED"));
                Assert.Equal("valued", valued.GetProperty("status").GetString());
                states.Add((valued.GetProperty("id").GetGuid(), valued.GetProperty("version").GetInt64(), "valued"));

            // obligation_created
            var obligated = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-005-OBLIG");
            Assert.Equal("obligation_created", obligated.GetProperty("status").GetString());
            states.Add((obligated.GetProperty("id").GetGuid(), obligated.GetProperty("version").GetInt64(), "obligation_created"));

            // posting_pending: intent is persisted before the adapter call; an unhandled adapter fault
            // leaves the durable state at posting_pending (no terminal outcome recorded).
            var pendingIntent = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-005-PENDING");
            var pendingId = pendingIntent.GetProperty("id").GetGuid();
            var pendingVersion = pendingIntent.GetProperty("version").GetInt64();
            var pendingKey = $"trade:{pendingId:N}:post:{pendingVersion}";
            probe.LookupOverride = k => k == pendingKey ? throw new ApplicationException("synthetic-d01d-crash") : null;
            HttpResponseMessage? crashed = null;
            try { crashed = await op.PostAsJsonAsync($"/api/trades/{pendingId}/post", new TradeAction(pendingVersion)); }
            catch (Exception) { crashed = null; }
            probe.LookupOverride = null;
            if (crashed is not null) Assert.Equal(HttpStatusCode.InternalServerError, crashed.StatusCode);
            var pendingState = pilot.Snapshot();
            Assert.Equal("posting_pending", pendingState.Trades.Single(x => x.Id == pendingId).Status);
            Assert.Equal("posting_pending", pendingState.TradePostings.Single(x => x.TradeId == pendingId).Status);
            Assert.Equal(pendingKey, pendingState.TradePostings.Single(x => x.TradeId == pendingId).OperationKey);
            states.Add((pendingId, pendingState.Trades.Single(x => x.Id == pendingId).Version, "posting_pending"));

            // posted
            var postedTrade = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-005-POSTED");
            var postedId = postedTrade.GetProperty("id").GetGuid();
            var posted = await TradePost(op, postedId, postedTrade.GetProperty("version").GetInt64());
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            states.Add((postedId, posted.GetProperty("version").GetInt64(), "posted"));

            // unknown (commit outcome unknown)
            var unknownTrade = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-005-UNKNOWN");
            var unknownId = unknownTrade.GetProperty("id").GetGuid();
            fake.InjectTimeout(FakeKimiaTimeout.BeforeCommit);
            var unknown = await TradePost(op, unknownId, unknownTrade.GetProperty("version").GetInt64());
            Assert.Equal("unknown", unknown.GetProperty("status").GetString());
            states.Add((unknownId, unknown.GetProperty("version").GetInt64(), "unknown"));

            // failed (definite adapter conflict)
            var failedTrade = await TradeObligated(op, accountant, ganjinehTradeId: "D01D-005-FAILED");
            var failedId = failedTrade.GetProperty("id").GetGuid();
            var failedVersion = failedTrade.GetProperty("version").GetInt64();
            var failedKey = $"trade:{failedId:N}:post:{failedVersion}";
            probe.LookupOverride = k => k == failedKey ? new KimiaResult(KimiaOutcome.Conflict) : null;
            var failed = await TradePost(op, failedId, failedVersion);
            probe.LookupOverride = null;
            Assert.Equal("failed", failed.GetProperty("status").GetString());
            states.Add((failedId, failed.GetProperty("version").GetInt64(), "failed"));

            Assert.Equal(6, states.Count);
            Assert.Equal(new[] { "valued", "obligation_created", "posting_pending", "posted", "unknown", "failed" },
                states.Select(x => x.Status).ToArray());

            foreach (var s in states)
            {
                var detail = await ImmRaw(op, s.Id);
                expected[s.Id] = detail;
                var before = pilot.Snapshot();
                var callsBefore = probe.SnapshotCalls().Length;
                var submissionsBefore = probe.Submissions;
                var pairsBefore = fake.GetChanges(0).Items.Count(c => c.Pair is not null);

                using (var edit = await op.PutAsJsonAsync($"/api/trades/{s.Id}",
                    TradeDraftOf(amount: "1234567", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-EDITED", expectedVersion: s.Version)))
                    Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
                using (var editStale = await op.PutAsJsonAsync($"/api/trades/{s.Id}",
                    TradeDraftOf(amount: "1234567", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-EDITED", expectedVersion: Math.Max(1, s.Version - 1))))
                    Assert.Equal(HttpStatusCode.Conflict, editStale.StatusCode);
                using (var editMissing = await op.PutAsJsonAsync($"/api/trades/{s.Id}",
                    TradeDraftOf(amount: "1234567", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-EDITED", expectedVersion: null)))
                    Assert.Equal(HttpStatusCode.Conflict, editMissing.StatusCode);
                using (var reject = await op.PostAsJsonAsync($"/api/trades/{s.Id}/reject",
                    new TradeRejection(s.Version, "رد پس از تأیید")))
                    Assert.Equal(HttpStatusCode.Conflict, reject.StatusCode);
                using (var rejectStale = await op.PostAsJsonAsync($"/api/trades/{s.Id}/reject",
                    new TradeRejection(Math.Max(1, s.Version - 1), "رد پس از تأیید")))
                    Assert.Equal(HttpStatusCode.Conflict, rejectStale.StatusCode);
                using (var submit = await op.PostAsJsonAsync($"/api/trades/{s.Id}/submit", new TradeAction(s.Version)))
                    Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
                using (var approve = await accountant.PostAsJsonAsync($"/api/trades/{s.Id}/approve", new TradeAction(s.Version)))
                    Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
                await ImmAssertNoCancelAmendDeleteRoutes(op, s.Id);

                Assert.Equal(detail, await ImmRaw(op, s.Id));
                var after = pilot.Snapshot();
                ImmAssertTradeStateUnchanged(before, after);
                var trade = after.Trades.Single(x => x.Id == s.Id);
                Assert.Equal(s.Status, trade.Status);
                Assert.Equal(s.Version, trade.Version);
                Assert.Null(trade.RejectReason);
                Assert.Equal(callsBefore, probe.SnapshotCalls().Length);
                Assert.Equal(submissionsBefore, probe.Submissions);
                Assert.Equal(pairsBefore, fake.GetChanges(0).Items.Count(c => c.Pair is not null));
            }
            await AssertNoFinancialEffect(pilot.Snapshot(), database);
            }
        }

        // Restart on the same disposable PostgreSQL: all six later states persist unchanged and still reject mutations.
        using (var restartedFake = new FakeKimia(sandbox.DataPath, "D01D", clock, requireExistingJournal: true))
        {
            var probeAfter = new TradePostingProbe(restartedFake);
            using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, posting: probeAfter))
            using (var op = TradeClient(host, new string('b', 64)))
            {
                var pilot = host.Services.GetRequiredService<Pilot>();
                var before = pilot.Snapshot();
                Assert.Equal(6, before.Trades.Count);
                foreach (var s in states)
                {
                    Assert.Equal(expected[s.Id], await ImmRaw(op, s.Id));
                    Assert.Equal(s.Status, before.Trades.Single(x => x.Id == s.Id).Status);
                    using (var edit = await op.PutAsJsonAsync($"/api/trades/{s.Id}",
                        TradeDraftOf(amount: "1234567", unit: "irr", moznea: "1000000", ganjinehTradeId: "D01D-EDITED", expectedVersion: s.Version)))
                        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
                    using (var reject = await op.PostAsJsonAsync($"/api/trades/{s.Id}/reject",
                        new TradeRejection(s.Version, "رد پس از راه‌اندازی مجدد")))
                        Assert.Equal(HttpStatusCode.Conflict, reject.StatusCode);
                    await ImmAssertNoCancelAmendDeleteRoutes(op, s.Id);
                    Assert.Equal(expected[s.Id], await ImmRaw(op, s.Id));
                }
                ImmAssertTradeStateUnchanged(before, pilot.Snapshot());
                Assert.Equal(0, probeAfter.Lookups + probeAfter.Submissions + probeAfter.Completions + probeAfter.References);
                await AssertNoFinancialEffect(pilot.Snapshot(), database);
            }
        }
    }

    // E2E-D01D-6: unauthorized/creator-only attempts return 401/403 and leave state unchanged (no new
    // authority); existing draft/pending approval behavior and audit behavior stay unchanged.
    [StageFact]
    public async Task TRD_ImmutabilityD01D6UnauthorizedAndCreatorOnlyAttemptsLeaveStateUnchanged()
    {
        using var sandbox = new Sandbox(additionalStaff: [TradeOperator, TradeAccountant, TradeManager, TradeSupport]);
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = Tehran(2026, 12, 25, 12, 45) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        var pilot = host.Services.GetRequiredService<Pilot>();
        long update = 0;

        // Pending trade (created by the operator) and a real-approved trade (approved by the accountant).
        var pendingDraft = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            TradeDraftOf(amount: "20000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-006-PEND")));
        var pendingId = pendingDraft.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{pendingId}/submit", new TradeAction(1)));

        var approvedDraft = await TradeJson(await op.PostAsJsonAsync("/api/trades",
            TradeDraftOf(amount: "30000", unit: "toman", moznea: "1000000", ganjinehTradeId: "D01D-006-APPROVED")));
        var approvedId = approvedDraft.GetProperty("id").GetGuid();
        await TradeJson(await op.PostAsJsonAsync($"/api/trades/{approvedId}/submit", new TradeAction(1)));
        var approveBody = Body(new TradeAction(2));
        var approveChallenge = await CMApprovalStart(accountant, $"/api/trades/{approvedId}/approve", approveBody);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, approveChallenge, ++update);
        var approved = await TradeJson(await CMApprovalRequest(accountant, $"/api/trades/{approvedId}/approve", approveBody, approveChallenge.Id));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(3, approved.GetProperty("version").GetInt64());

        var rawPending = await ImmRaw(op, pendingId);
        var rawApproved = await ImmRaw(op, approvedId);
        var before = pilot.Snapshot();

        // 1. Unauthenticated: 401 on every trade read/write route; nothing changes.
        using (var r = await anonymous.GetAsync($"/api/trades/{approvedId}")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "D01D-ANON"))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PutAsJsonAsync($"/api/trades/{approvedId}", TradeDraftOf(amount: "99999", unit: "toman", ganjinehTradeId: "D01D-006-APPROVED", expectedVersion: 3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/submit", new TradeAction(3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/approve", new TradeAction(3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/reject", new TradeRejection(3, "بدون احراز هویت"))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/valuation", new TradeValuationInput("1000000", "irr", 3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/obligation", new TradeAction(3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.PostAsJsonAsync($"/api/trades/{approvedId}/post", new TradeAction(3))) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await anonymous.GetAsync("/api/obligations")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        // 2. Manager keeps read-only trade access; every write route is 403 (existing authorization).
        using (var r = await manager.GetAsync($"/api/trades/{approvedId}")) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await manager.GetAsync("/api/trades")) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await manager.GetAsync("/api/obligations")) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync("/api/trades", TradeDraftOf(ganjinehTradeId: "D01D-MANAGER"))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PutAsJsonAsync($"/api/trades/{approvedId}", TradeDraftOf(amount: "99999", unit: "toman", ganjinehTradeId: "D01D-006-APPROVED", expectedVersion: 3))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{pendingId}/submit", new TradeAction(2))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{pendingId}/approve", new TradeAction(2))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{approvedId}/reject", new TradeRejection(3, "مدیر"))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{approvedId}/valuation", new TradeValuationInput("1000000", "irr", 3))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{approvedId}/obligation", new TradeAction(3))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await manager.PostAsJsonAsync($"/api/trades/{approvedId}/post", new TradeAction(3))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        // A manager-supplied approval header does not bypass the route role gate.
        using (var r = await CMApprovalRequest(manager, $"/api/trades/{pendingId}/approve", Body(new TradeAction(2)), Guid.NewGuid())) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        // 3. Support has no trade access at all: 403 on reads and writes.
        using (var r = await support.GetAsync($"/api/trades/{approvedId}")) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.GetAsync("/api/trades")) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.GetAsync("/api/obligations")) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PutAsJsonAsync($"/api/trades/{approvedId}", TradeDraftOf(amount: "99999", unit: "toman", ganjinehTradeId: "D01D-006-APPROVED", expectedVersion: 3))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync($"/api/trades/{pendingId}/approve", new TradeAction(2))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        using (var r = await support.PostAsJsonAsync($"/api/trades/{approvedId}/reject", new TradeRejection(3, "پشتیبانی"))) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        var afterUnauthorized = pilot.Snapshot();
        Assert.Equal(rawPending, await ImmRaw(op, pendingId));
        Assert.Equal(rawApproved, await ImmRaw(op, approvedId));
        Assert.Equal(before.Trades, afterUnauthorized.Trades);
        Assert.Equal(before.TradeChanges, afterUnauthorized.TradeChanges);
        Assert.Empty(afterUnauthorized.Obligations);
        Assert.Empty(afterUnauthorized.TradePostings);
        // Audit behavior unchanged: route-level denials are logged as authorization_denied, no trade mutation rows.
        var deniedRows = afterUnauthorized.Activity.Skip(before.Activity.Count).ToArray();
        Assert.All(deniedRows, row => Assert.Equal("authorization_denied", row.Kind));
        Assert.Contains(deniedRows, row => row.Outcome.Contains("actor=104"));
        Assert.Contains(deniedRows, row => row.Outcome.Contains("actor=105"));
        Assert.DoesNotContain(afterUnauthorized.Activity, row => row.Kind == "trade" && row.Outcome.Contains("action=reject"));

        // 4. Creator-only constraint unchanged: the registrant cannot approve their own pending trade
        // even after a confirmed private approval; the trade stays pending and another staff member approves it.
        var beforeCreator = pilot.Snapshot();
        var pendingBody = Body(new TradeAction(2));
        var selfChallenge = await CMApprovalStart(op, $"/api/trades/{pendingId}/approve", pendingBody);
        await TradeConfirm(owner, telegram, TradeOperator.TelegramId, selfChallenge, ++update);
        using (var selfApprove = await CMApprovalRequest(op, $"/api/trades/{pendingId}/approve", pendingBody, selfChallenge.Id))
            Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);
        var afterSelf = pilot.Snapshot();
        var pendingAfterSelf = afterSelf.Trades.Single(x => x.Id == pendingId);
        Assert.Equal("pending_approval", pendingAfterSelf.Status);
        Assert.Equal(2, pendingAfterSelf.Version);
        Assert.Null(pendingAfterSelf.ApprovedBy);
        Assert.Equal(rawPending, await ImmRaw(op, pendingId));
        Assert.Equal(beforeCreator.Trades, afterSelf.Trades);
        Assert.Equal(beforeCreator.TradeChanges, afterSelf.TradeChanges);
        Assert.DoesNotContain(afterSelf.Activity, row => row.Kind == "trade" &&
            row.Outcome.Contains($"id={pendingId}") && row.Outcome.Contains("action=approve"));

        var secondChallenge = await CMApprovalStart(accountant, $"/api/trades/{pendingId}/approve", pendingBody);
        await TradeConfirm(owner, telegram, TradeAccountant.TelegramId, secondChallenge, ++update);
        var approvedPending = await TradeJson(await CMApprovalRequest(accountant, $"/api/trades/{pendingId}/approve", pendingBody, secondChallenge.Id));
        Assert.Equal("approved", approvedPending.GetProperty("status").GetString());
        Assert.Equal(3, approvedPending.GetProperty("version").GetInt64());
        Assert.Equal(TradeAccountant.TelegramId.ToString(), approvedPending.GetProperty("approvedBy").GetString());
        var finalState = pilot.Snapshot();
        Assert.Equal(new[] { "create", "submit", "approve" },
            finalState.TradeChanges.Where(x => x.TradeId == pendingId).Select(x => x.Action).ToArray());
        Assert.Contains(finalState.Activity, row => row.Kind == "trade" && row.Outcome.Contains($"id={pendingId}") &&
            row.Outcome.Contains("action=approve") && row.Outcome.Contains("actor=103") && row.Outcome.Contains("status=approved"));
        Assert.Contains(finalState.Activity, row => row.Kind == "sensitive_approval");
        await AssertNoFinancialEffect(finalState, database);
    }
}
