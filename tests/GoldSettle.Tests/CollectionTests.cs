using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D06A1 — non-collection report, reconciliation and correction backend.
// Q-09 approved 2026-12-25 (OWNER-DECISIONS §J): a valid group payment slip constitutes payment
// after the existing validation controls; the Operator reports non-collection as soon as possible
// and by 18:00 Tehran on the anchor day; the existing approved correction mechanism is used once
// with no second financial effect; bank collection is never assumed from the slip; audit history
// is preserved; EDGE-Q09-1 (late report) and EDGE-Q09-2 (anchor day) are flagged and routed to
// reconciliation review without inventing policy.
// Evidence class: real application host/HTTP API + disposable PostgreSQL + FakeKimia journal
// ("S13", PolicyFakeBalances mock) + TestClock + FakeTelegram; synthetic data only. No real
// Kimia/Telegram/bank traffic, no real financial rows, no application-database writes.
public sealed partial class BaselineTests
{
    private static Sandbox CollectionSandbox() => new(
        additionalStaff: [PolicyManager, ReceiveOperators()[0], TradeAccountant, TradeSupport],
        receiveApprovals: true, managerPolicy: PolicySettings,
        allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }), paymentMatching: MatchPolicy,
        settlementDays: new(CaseDecisionsEnabled: true), mockPostingEnabled: true);

    private static FakeKimia D06Journal(Sandbox sandbox, TestClock clock) =>
        new(sandbox.DataPath, "S13", clock, requireExistingJournal: true);

    private static async Task<JsonElement> D06Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // Seed one synthetic order/instruction allocation (existing legacy posting path) and one
    // matched payment claim on the same PostgreSQL store before the real host starts. This is
    // test setup only; the non-payment report / collection routes and posting/correction passes
    // are driven on the real host.
    private static async Task<Guid> SeedLegacyClaimForCollection(Sandbox sandbox, TestClock clock)
    {
        var settings = LoadPolicySettings();
        using (var fake = new FakeKimia(sandbox.DataPath, "S13", clock))
            fake.SetCashBalance("21", PolicyDay, 3 * InstructionAmount, []);
        var provider = new PolicyFakeBalances(settings, clock);
        using var seed = new Pilot(settings, clock, provider, provider);
        await MatchInstruction(seed, clock, 920, 711);
        seed.Allow(OwnerAccount, Group21, 102, StaffRole.Operator);
        seed.Allow(OwnerAccount, Group21, 103, StaffRole.Accountant);
        var matched = MatchForPosting(seed, await MatchReceipt(seed, 971, 711, 1, amount: InstructionAmount));
        Assert.Equal("matched", matched.Status);
        return PostingId(matched);
    }

    private static async Task VerifyOriginalPosting(Pilot pilot, Guid id)
    {
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        var original = Assert.Single(pilot.Snapshot().Postings);
        Assert.Equal(id.ToString("N"), original.Key);
        Assert.Equal("verified", original.State);
        Assert.Null(original.OriginalKey);
    }

    // Q-11: the collection payload is allowlisted (no raw media, sender/chat, depositor, account
    // owner or IBAN) and carries no positive collection-confirmation field. Values are decoded from
    // JSON so escaped Persian text is checked, not just the wire form.
    private static void D06AssertRecipientSafe(JsonElement view)
    {
        var names = new List<string>();
        var values = new List<string>();
        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        names.Add(property.Name);
                        Walk(property.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray()) Walk(item);
                    break;
                case JsonValueKind.String:
                    values.Add(element.GetString() ?? "");
                    break;
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    values.Add(element.GetRawText());
                    break;
            }
        }
        Walk(view);
        var text = string.Join("\n", values);
        Assert.DoesNotContain(SyntheticOwner, text);
        Assert.DoesNotContain(IbanOne, text);
        Assert.DoesNotContain("واریزکنندهٔ مصنوعی", text);
        Assert.DoesNotContain("-1201", text);
        Assert.DoesNotContain("-2101", text);
        foreach (var forbidden in new[] { "depositor", "accountOwner", "sourceAccount", "iban", "card", "phone",
                     "media", "chats", "collected", "collectionConfirmed", "positiveConfirmation", "bankCollection" })
            Assert.DoesNotContain(names, name => name.Equals(forbidden, StringComparison.OrdinalIgnoreCase));
        var collection = view.GetProperty("collectionStatus").GetString();
        Assert.True(new[] { "unknown", "reported_unpaid", "corrected" }.Contains(collection));
    }

    // E2E-D06A1-1: a valid group slip is payment after the existing validation controls; an on-time
    // Operator non-collection report queues the existing Correct mechanism exactly once via
    // original.Key + ":non-payment" with no second financial effect; original history is preserved.
    [StageFact]
    public async Task D06A1_OnTimeReportQueuesExistingCorrectionOnceNoSecondEffect()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var id = await SeedLegacyClaimForCollection(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var op = TradeClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        await VerifyOriginalPosting(pilot, id);
        var posted = pilot.Snapshot();
        var original = Assert.Single(posted.Postings);
        Assert.Equal(InstructionAmount, Assert.Single(posted.Orders).StoredPaidIrr);
        Assert.Empty(posted.NonPaymentReports);
        using (var beforeJournal = D06Journal(sandbox, clock))
            Assert.Single(PostedPairs(beforeJournal));

        var version = Assert.Single(posted.PaymentClaims).ReviewVersion;
        var reportKey = Guid.NewGuid();
        var body = new
        {
            key = reportKey, expectedVersion = version, reason = "عدم وصول مصنوعی",
            evidence = "پروندهٔ بانکی مصنوعی", note = "بررسی هم‌ترازی مصنوعی"
        };
        using var response = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body);
        var reported = await D06Json(response);
        Assert.Equal(id, reported.GetProperty("paymentId").GetGuid());
        Assert.Equal("reported_unpaid", reported.GetProperty("collectionStatus").GetString());
        Assert.Equal("correction_queued", reported.GetProperty("reconciliationStatus").GetString());
        Assert.True(reported.GetProperty("onTime").GetBoolean());
        Assert.False(reported.GetProperty("lateFlag").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("anchorAmbiguous").ValueKind);
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), reported.GetProperty("dueAt").GetDateTimeOffset());
        Assert.Equal(clock.Now, reported.GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal("بررسی هم‌ترازی مصنوعی", reported.GetProperty("reconciliationNote").GetString());
        Assert.Equal(1, reported.GetProperty("actorRole").GetInt64());

        var queued = pilot.Snapshot();
        var report = Assert.Single(queued.NonPaymentReports);
        Assert.Equal(id, report.PaymentId);
        Assert.Equal(reportKey, report.Audit.Key);
        Assert.Equal("عدم وصول مصنوعی", report.Audit.Reason);
        Assert.Equal("پروندهٔ بانکی مصنوعی", report.Audit.Evidence);
        Assert.Equal("102", report.Audit.Actor);
        Assert.Equal(clock.Now, report.ReportedAt);
        Assert.Equal(clock.Now, report.Audit.At);
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), report.DueAt);
        Assert.True(report.OnTime);
        Assert.False(report.LateFlag);
        Assert.Equal("correction_queued", report.ReconciliationStatus);
        Assert.Equal("بررسی هم‌ترازی مصنوعی", report.ReconciliationNote);
        Assert.Equal(1, report.ActorRole);
        Assert.Null(report.AnchorAmbiguous);
        var correction = Assert.Single(queued.Postings, item => item.OriginalKey is not null);
        Assert.Equal(original.Key + ":non-payment", correction.Key);
        Assert.Equal(original.Key, correction.OriginalKey);
        Assert.Equal("ready", correction.State);
        Assert.Equal(InstructionAmount, correction.AmountIrr);
        Assert.Equal(InstructionAmount, Assert.Single(queued.Orders).StoredPaidIrr);
        var audit = Assert.Single(queued.Activity, item => item.Kind == "non_payment_report");
        Assert.Contains($"id={id:D};", audit.Outcome);
        Assert.Contains($"key={reportKey:D};", audit.Outcome);
        Assert.Contains("status=correction_queued", audit.Outcome);
        Assert.Contains("onTime=true", audit.Outcome);
        Assert.Contains("late=false", audit.Outcome);
        Assert.Contains("anchorAmbiguous=false", audit.Outcome);
        Assert.Contains("edge=none", audit.Outcome);
        Assert.Contains("actorRole=1", audit.Outcome);
        Assert.Contains($"actor=102;", audit.Outcome);
        using (var queuedJournal = D06Journal(sandbox, clock))
            Assert.Single(PostedPairs(queuedJournal));

        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        var corrected = pilot.Snapshot();
        Assert.Equal(2, corrected.Postings.Count);
        var verifiedCorrection = Assert.Single(corrected.Postings, item => item.OriginalKey is not null);
        Assert.Equal("verified", verifiedCorrection.State);
        Assert.Equal(original.Key, verifiedCorrection.OriginalKey);
        Assert.False(string.IsNullOrWhiteSpace(verifiedCorrection.RefA));
        Assert.False(string.IsNullOrWhiteSpace(verifiedCorrection.RefB));
        Assert.NotEqual(verifiedCorrection.RefA, verifiedCorrection.RefB);
        Assert.Equal(0, Assert.Single(corrected.Orders).StoredPaidIrr);
        var history = Assert.Single(corrected.Allocations.Single().Shares.Single().Verified!);
        Assert.Equal(original.Key, history.OperationKey);
        Assert.Equal(verifiedCorrection.Key, history.CorrectionKey);
        Assert.Equal(InstructionAmount, history.AmountIrr);
        Assert.Equal("corrected", Assert.Single(corrected.NonPaymentReports).ReconciliationStatus);
        Assert.Contains(corrected.Activity, item => item.Kind == "payment_posting" &&
            item.Outcome.Contains($"id={id:D};") && item.Outcome.Contains("action=non_payment_correction") &&
            item.Outcome.Contains("status=verified"));
        Assert.Null(pilot.PostingSummaryFor(id, Group12));
        var held = Assert.Single(RuntimeStore.PostingOutbox(corrected));
        Assert.Equal("held", held.Status);
        Assert.Single(corrected.Orders);
        Assert.Empty(corrected.Entries);
        using (var journal = D06Journal(sandbox, clock))
        {
            var pairs = PostedPairs(journal);
            Assert.Equal(2, pairs.Length);
            var originalPair = Assert.Single(pairs, pair => pair.OriginalKey is null);
            Assert.Equal(id.ToString("N"), originalPair.OperationKey);
            var correctionPair = Assert.Single(pairs, pair => pair.OriginalKey is not null);
            Assert.Equal(id.ToString("N") + ":non-payment", correctionPair.OperationKey);
            Assert.Equal(originalPair.OperationKey, correctionPair.OriginalKey);
            Assert.Equal(InstructionAmount, correctionPair.AmountIrr);
            Assert.Equal(originalPair.Payer, correctionPair.Payer);
            Assert.Equal(originalPair.Receiver, correctionPair.Receiver);
            Assert.Equal(verifiedCorrection.RefA, correctionPair.RefA);
            Assert.Equal(verifiedCorrection.RefB, correctionPair.RefB);
        }

        // Duplicate replay is idempotent: same record, same single correction/pair, no second effect.
        using (var replay = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
        {
            var viewed = await D06Json(replay);
            Assert.Equal("corrected", viewed.GetProperty("collectionStatus").GetString());
            Assert.Equal("corrected", viewed.GetProperty("reconciliationStatus").GetString());
        }
        for (var i = 0; i < 3; i++) await pilot.ProcessPostingQueue(default);
        var stable = pilot.Snapshot();
        Assert.Single(stable.NonPaymentReports);
        Assert.Equal(2, stable.Postings.Count);
        Assert.Single(stable.Postings, item => item.OriginalKey is not null);
        Assert.Equal(0, Assert.Single(stable.Orders).StoredPaidIrr);
        Assert.Single(stable.Activity, item => item.Kind == "non_payment_report");
        using (var journal = D06Journal(sandbox, clock))
            Assert.Equal(2, PostedPairs(journal).Length);
        using (var conflict = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                   new { key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "پروندهٔ بانکی مصنوعی", note = "بررسی هم‌ترازی مصنوعی" }))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(0, db.Orders.Single().PaidIrr);
            Assert.Empty(db.Entries);
            var outbox = Assert.Single(db.Outbox, item => item.BusinessKey.StartsWith("payment:"));
            Assert.Equal("held", outbox.Status);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"reconciliationStatus\":\"corrected\"", projection);
            Assert.Contains("\"actorRole\":1", projection);
        }
    }

    // E2E-D06A1-2: collection status reflects the report/correction without assuming confirmed bank
    // collection or exposing a positive-confirmation route/field; reports at exactly 18:00 Tehran are
    // on time (late only when ReportedAt > DueAt).
    [StageFact]
    public async Task D06A1_CollectionStatusNeverAssumesBankCollection()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var id = await SeedLegacyClaimForCollection(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        await VerifyOriginalPosting(pilot, id);

        var before = await owner.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
        D06AssertRecipientSafe(before);
        Assert.Equal("pending_credited", before.GetProperty("bankStatus").GetString());
        Assert.Equal("unknown", before.GetProperty("collectionStatus").GetString());
        Assert.Equal("verified", before.GetProperty("postingState").GetString());
        Assert.Equal("credited_pending_bank_collection", before.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("AB-0007", before.GetProperty("identifier").GetString());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("report").ValueKind);
        Assert.Equal(JsonValueKind.Null, before.GetProperty("correction").ValueKind);
        Assert.Equal(JsonValueKind.Null, before.GetProperty("reconciliationStatus").ValueKind);
        Assert.Equal(0, before.GetProperty("audit").GetArrayLength());
        Assert.False(before.GetProperty("canReport").GetBoolean());
        Assert.True((await op.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection")).GetProperty("canReport").GetBoolean());
        using (var accountantView = await accountant.GetAsync($"/api/payments/{id}/collection"))
            Assert.Equal(HttpStatusCode.OK, accountantView.StatusCode);

        // No positive collection-confirmation route exists; the collection resource is read-only.
        using (var postCollection = await op.PostAsJsonAsync($"/api/payments/{id}/collection", new { confirm = true }))
            Assert.Contains(postCollection.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        using (var confirmRoute = await op.PostAsJsonAsync($"/api/payments/{id}/collection/confirm", new { }))
            Assert.Equal(HttpStatusCode.NotFound, confirmRoute.StatusCode);

        clock.Now = Tehran(2026, 1, 15, 18, 0);
        var version = Assert.Single(pilot.Snapshot().PaymentClaims).ReviewVersion;
        using var response = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
            new { key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول در مرز", evidence = "پروندهٔ مرزی" });
        var reported = await D06Json(response);
        Assert.True(reported.GetProperty("onTime").GetBoolean());
        Assert.False(reported.GetProperty("lateFlag").GetBoolean());
        Assert.Equal("reported_unpaid", reported.GetProperty("collectionStatus").GetString());
        Assert.Equal("correction_queued", reported.GetProperty("reconciliationStatus").GetString());
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), reported.GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), reported.GetProperty("dueAt").GetDateTimeOffset());

        var during = await accountant.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
        D06AssertRecipientSafe(during);
        Assert.Equal("reported_unpaid", during.GetProperty("collectionStatus").GetString());
        Assert.Equal("correction_queued", during.GetProperty("reconciliationStatus").GetString());
        Assert.Equal("ready", during.GetProperty("correction").GetProperty("state").GetString());
        Assert.False(during.GetProperty("correction").GetProperty("verified").GetBoolean());
        Assert.Equal("102", during.GetProperty("report").GetProperty("actor").GetString());
        Assert.Equal(1, during.GetProperty("report").GetProperty("actorRole").GetInt64());
        Assert.Equal("correction_queued", during.GetProperty("report").GetProperty("reconciliationStatus").GetString());
        Assert.True(during.GetProperty("report").GetProperty("onTime").GetBoolean());
        Assert.False(during.GetProperty("report").GetProperty("lateFlag").GetBoolean());
        Assert.Contains(during.GetProperty("audit").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "non_payment_report");

        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        var after = await owner.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
        D06AssertRecipientSafe(after);
        Assert.Equal("corrected", after.GetProperty("collectionStatus").GetString());
        Assert.Equal("corrected", after.GetProperty("reconciliationStatus").GetString());
        Assert.Equal("corrected", after.GetProperty("report").GetProperty("reconciliationStatus").GetString());
        Assert.True(after.GetProperty("correction").GetProperty("verified").GetBoolean());
        Assert.Equal(id.ToString("N") + ":non-payment", after.GetProperty("correction").GetProperty("key").GetString());
        Assert.Equal(id.ToString("N"), after.GetProperty("correction").GetProperty("originalKey").GetString());
        Assert.Contains(after.GetProperty("audit").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "payment_posting" &&
                    (item.GetProperty("outcome").GetString() ?? "").Contains("action=non_payment_correction"));
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
    }

    // E2E-D06A1-3: a late report (ReportedAt > DueAt) is stored with LateFlag + audit and routed to
    // reconciliation review; it never auto-applies a correction and never auto-rejects (EDGE-Q09-1).
    [StageFact]
    public async Task D06A1_LateReportFlaggedReviewNoAutoCorrectionOrRejection()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var id = await SeedLegacyClaimForCollection(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        await VerifyOriginalPosting(pilot, id);

        clock.Now = Tehran(2026, 1, 15, 19, 0);
        var version = Assert.Single(pilot.Snapshot().PaymentClaims).ReviewVersion;
        var body = new
        {
            key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول دیرهنگام",
            evidence = "پروندهٔ بانکی مصنوعی"
        };
        using var response = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body);
        var reported = await D06Json(response);
        Assert.Equal("reported_unpaid", reported.GetProperty("collectionStatus").GetString());
        Assert.Equal("late_review", reported.GetProperty("reconciliationStatus").GetString());
        Assert.False(reported.GetProperty("onTime").GetBoolean());
        Assert.True(reported.GetProperty("lateFlag").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("anchorAmbiguous").ValueKind);
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), reported.GetProperty("dueAt").GetDateTimeOffset());
        Assert.Equal(Tehran(2026, 1, 15, 19, 0), reported.GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("correctionState").ValueKind);
        Assert.Equal(1, reported.GetProperty("actorRole").GetInt64());

        var flagged = pilot.Snapshot();
        var report = Assert.Single(flagged.NonPaymentReports);
        Assert.Equal("late_review", report.ReconciliationStatus);
        Assert.True(report.LateFlag);
        Assert.False(report.OnTime);
        Assert.Equal(Tehran(2026, 1, 15, 18, 0), report.DueAt);
        Assert.Equal(Tehran(2026, 1, 15, 19, 0), report.ReportedAt);
        Assert.Null(report.AnchorAmbiguous);
        Assert.Equal(1, report.ActorRole);
        var original = Assert.Single(flagged.Postings);
        Assert.Equal("verified", original.State);
        Assert.Null(original.OriginalKey);
        Assert.Equal(InstructionAmount, Assert.Single(flagged.Orders).StoredPaidIrr);
        Assert.Equal("verified", Assert.Single(flagged.PaymentClaims).FinancialState);
        Assert.Null(Assert.Single(flagged.PaymentClaims).Invalidation);
        Assert.Single(flagged.Activity, item => item.Kind == "non_payment_report" &&
            item.Outcome.Contains("status=late_review") && item.Outcome.Contains("onTime=false") &&
            item.Outcome.Contains("late=true") && item.Outcome.Contains("edge=EDGE-Q09-1"));
        using (var journal = D06Journal(sandbox, clock))
            Assert.Single(PostedPairs(journal));

        // Reconciliation queue passes and retries never auto-apply a correction or reject the claim.
        for (var i = 0; i < 3; i++) await pilot.ProcessPosting(id, default);
        for (var i = 0; i < 2; i++) await pilot.ProcessPostingQueue(default);
        var stable = pilot.Snapshot();
        Assert.Single(stable.NonPaymentReports);
        Assert.Single(stable.Postings);
        Assert.Equal("verified", Assert.Single(stable.Postings).State);
        Assert.Equal(InstructionAmount, Assert.Single(stable.Orders).StoredPaidIrr);
        Assert.Equal("verified", Assert.Single(stable.PaymentClaims).FinancialState);
        Assert.Null(Assert.Single(stable.PaymentClaims).Invalidation);
        Assert.Equal("late_review", Assert.Single(stable.NonPaymentReports).ReconciliationStatus);
        using (var journal = D06Journal(sandbox, clock))
            Assert.Single(PostedPairs(journal));

        var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
        D06AssertRecipientSafe(view);
        Assert.Equal("reported_unpaid", view.GetProperty("collectionStatus").GetString());
        Assert.Equal("late_review", view.GetProperty("reconciliationStatus").GetString());
        Assert.True(view.GetProperty("lateFlag").GetBoolean());
        Assert.False(view.GetProperty("onTime").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("correction").ValueKind);
        Assert.Equal("late_review", view.GetProperty("report").GetProperty("reconciliationStatus").GetString());
        Assert.True(view.GetProperty("report").GetProperty("lateFlag").GetBoolean());
        Assert.Contains(view.GetProperty("audit").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "non_payment_report");
        Assert.Null(pilot.PostingSummaryFor(id, Group12));
        Assert.Equal("held", Assert.Single(RuntimeStore.PostingOutbox(stable)).Status);

        // A replay later keeps the originally stored classification; a different report conflicts.
        clock.Now = Tehran(2026, 1, 16, 10, 0);
        using (var replay = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
        {
            var viewed = await D06Json(replay);
            Assert.Equal("late_review", viewed.GetProperty("reconciliationStatus").GetString());
            Assert.True(viewed.GetProperty("lateFlag").GetBoolean());
            Assert.Equal(Tehran(2026, 1, 15, 19, 0), viewed.GetProperty("reportedAt").GetDateTimeOffset());
        }
        using (var conflict = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                   new { key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول دیرهنگام", evidence = "پروندهٔ بانکی مصنوعی" }))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var db = new StoreDb(database.Connection))
        {
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"lateFlag\":true", projection);
            Assert.Contains("\"reconciliationStatus\":\"late_review\"", projection);
            Assert.Equal(InstructionAmount, db.Orders.Single().PaidIrr);
            Assert.Empty(db.Entries);
        }
    }

    // EDGE-Q09-2: when the existing bank-day and receipt-timestamp evidence fall on different
    // Tehran days the anchor day is ambiguous. The report is recorded with the ambiguity flag and
    // routed to reconciliation review; no anchor is guessed, no correction or rejection is applied.
    [StageFact]
    public async Task D06A1_AnchorDayAmbiguityFlaggedNoGuess()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var settings = LoadPolicySettings();
        using (var fake = new FakeKimia(sandbox.DataPath, "S13", clock))
            fake.SetCashBalance("21", PolicyDay, 3 * InstructionAmount, []);
        Guid id;
        using (var seed = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock), new PolicyFakeBalances(settings, clock)))
        {
            await MatchInstruction(seed, clock, 920, 711);
            seed.Allow(OwnerAccount, Group21, 102, StaffRole.Operator);
            seed.Allow(OwnerAccount, Group21, 103, StaffRole.Accountant);
            clock.Now = Tehran(2026, 1, 16, 9, 0);
            // Bank day and Telegram slip timestamp are 2026-01-15; local receipt (Import) is next day.
            var item = await MatchReceipt(seed, 974, 711, 2, amount: InstructionAmount, instruction: "GS-1",
                time: "10:00:00", sentAt: Tehran(2026, 1, 15, 10, 0), app: true);
            var matched = MatchForPosting(seed, item);
            Assert.Equal("matched", matched.Status);
            id = PostingId(matched);
            var claim = Assert.Single(seed.Snapshot().PaymentClaims);
            var row = seed.Snapshot().Messages.Single(message => message.Id == claim.Evidence.MessageId);
            Assert.Equal(new DateOnly(2026, 1, 15), claim.Identity.Day);
            Assert.Equal(new DateOnly(2026, 1, 15), TehranClock.Day(row.SentAt));
            Assert.Equal(new DateOnly(2026, 1, 16), TehranClock.Day(row.ReceivedAt!.Value));
        }
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var op = TradeClient(host, new string('b', 64));
        var pilot = host.Services.GetRequiredService<Pilot>();
        var version = Assert.Single(pilot.Snapshot().PaymentClaims).ReviewVersion;
        var body = new
        {
            key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول با لنگر مبهم",
            evidence = "پروندهٔ بانکی مصنوعی"
        };
        using var response = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body);
        var reported = await D06Json(response);
        Assert.Equal("reported_unpaid", reported.GetProperty("collectionStatus").GetString());
        Assert.Equal("late_review", reported.GetProperty("reconciliationStatus").GetString());
        Assert.True(reported.GetProperty("anchorAmbiguous").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("dueAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("onTime").ValueKind);
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("lateFlag").ValueKind);
        Assert.Equal(JsonValueKind.Null, reported.GetProperty("correctionState").ValueKind);

        var snapshot = pilot.Snapshot();
        var report = Assert.Single(snapshot.NonPaymentReports);
        Assert.Equal("late_review", report.ReconciliationStatus);
        Assert.True(report.AnchorAmbiguous);
        Assert.Null(report.DueAt);
        Assert.Null(report.OnTime);
        Assert.Null(report.LateFlag);
        Assert.Single(snapshot.Activity, item => item.Kind == "non_payment_report" &&
            item.Outcome.Contains("status=late_review") && item.Outcome.Contains("anchorAmbiguous=true") &&
            item.Outcome.Contains("onTime=null") && item.Outcome.Contains("edge=EDGE-Q09-2"));
        Assert.Empty(snapshot.Postings);
        Assert.Equal(0, Assert.Single(snapshot.Orders).StoredPaidIrr);
        Assert.Null(Assert.Single(snapshot.PaymentClaims).Invalidation);

        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPostingQueue(default);
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
        Assert.Single(pilot.Snapshot().NonPaymentReports);
        using (var journal = D06Journal(sandbox, clock))
            Assert.Empty(PostedPairs(journal));

        using var owner = Client(host);
        var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
        D06AssertRecipientSafe(view);
        Assert.Equal("late_review", view.GetProperty("reconciliationStatus").GetString());
        Assert.True(view.GetProperty("anchorAmbiguous").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("dueAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("correction").ValueKind);
        Assert.True(view.GetProperty("report").GetProperty("anchorAmbiguous").GetBoolean());
        using (var replay = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
        {
            var viewed = await D06Json(replay);
            Assert.Equal("late_review", viewed.GetProperty("reconciliationStatus").GetString());
            Assert.True(viewed.GetProperty("anchorAmbiguous").GetBoolean());
        }
        using (var db = new StoreDb(database.Connection))
            Assert.Contains("\"anchorAmbiguous\":true", db.Checkpoints.Single().SecurityProjection!);
    }

    // E2E-D06A1-4: unauthorized roles are denied and the report stays Operator-only; the collection
    // reader is Owner/Operator/Accountant only. Anonymous is 401.
    [StageFact]
    public async Task D06A1_UnauthorizedRoles403AndOperatorOnly()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var id = await SeedLegacyClaimForCollection(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var op = TradeClient(host, new string('b', 64));
        using var accountant = TradeClient(host, new string('c', 64));
        using var manager = TradeClient(host, new string('d', 64));
        using var support = TradeClient(host, new string('e', 64));
        var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        var pilot = host.Services.GetRequiredService<Pilot>();
        await VerifyOriginalPosting(pilot, id);
        var version = Assert.Single(pilot.Snapshot().PaymentClaims).ReviewVersion;
        var body = new { key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "پروندهٔ بانکی مصنوعی" };

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/payments/{id}/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync($"/api/payments/{id}/non-payment", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/payments/{id}/non-payment", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync($"/api/payments/{id}/non-payment", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync($"/api/payments/{id}/non-payment", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/payments/{id}/non-payment", body)).StatusCode);
        Assert.Empty(pilot.Snapshot().NonPaymentReports);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/payments/{id}/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync($"/api/payments/{id}/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await accountant.GetAsync($"/api/payments/{id}/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"/api/payments/{id}/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"/api/payments/{id}/collection")).StatusCode);

        using var accepted = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Single(pilot.Snapshot().NonPaymentReports);
    }

    // E2E-D06A1-6: duplicate report is idempotent/409 (same key+audit+note replay vs changed
    // request), a real host restart on the same PostgreSQL keeps the report/audit/reconciliation
    // status and the single correction with no duplicate financial effect.
    [StageFact]
    public async Task D06A1_DuplicateReportIdempotentAndRestartPersistence()
    {
        using var sandbox = CollectionSandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var id = await SeedLegacyClaimForCollection(sandbox, clock);
        long version;
        var reportKey = Guid.NewGuid();
        var body = new
        {
            key = reportKey, expectedVersion = 0L, reason = "عدم وصول مصنوعی",
            evidence = "پروندهٔ بانکی مصنوعی", note = "یادداشت هم‌ترازی"
        };
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false))
        using (var op = TradeClient(host, new string('b', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            await VerifyOriginalPosting(pilot, id);
            version = Assert.Single(pilot.Snapshot().PaymentClaims).ReviewVersion;
            body = new { key = reportKey, expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "پروندهٔ بانکی مصنوعی", note = "یادداشت هم‌ترازی" };
            using (var first = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
                Assert.Equal("correction_queued", (await D06Json(first)).GetProperty("reconciliationStatus").GetString());
            using (var replay = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
                Assert.Equal("correction_queued", (await D06Json(replay)).GetProperty("reconciliationStatus").GetString());
            Assert.Single(pilot.Snapshot().NonPaymentReports);
            Assert.Single(pilot.Snapshot().Postings, item => item.OriginalKey is not null);
            Assert.Single(pilot.Snapshot().Activity, item => item.Kind == "non_payment_report");

            await pilot.ProcessPosting(id, default);
            await pilot.ProcessPosting(id, default);
            Assert.Equal("corrected", Assert.Single(pilot.Snapshot().NonPaymentReports).ReconciliationStatus);
            Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);

            using (var sameAfterCorrection = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
                Assert.Equal("corrected", (await D06Json(sameAfterCorrection)).GetProperty("collectionStatus").GetString());
            using (var changedReason = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                       new { key = reportKey, expectedVersion = version, reason = "دلیل دیگر", evidence = "پروندهٔ بانکی مصنوعی", note = "یادداشت هم‌ترازی" }))
                Assert.Equal(HttpStatusCode.Conflict, changedReason.StatusCode);
            using (var changedNote = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                       new { key = reportKey, expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "پروندهٔ بانکی مصنوعی", note = "یادداشت دیگر" }))
                Assert.Equal(HttpStatusCode.Conflict, changedNote.StatusCode);
            using (var changedEvidence = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                       new { key = reportKey, expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "مدرک دیگر", note = "یادداشت هم‌ترازی" }))
                Assert.Equal(HttpStatusCode.Conflict, changedEvidence.StatusCode);
            using (var changedKey = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment",
                       new { key = Guid.NewGuid(), expectedVersion = version, reason = "عدم وصول مصنوعی", evidence = "پروندهٔ بانکی مصنوعی", note = "یادداشت هم‌ترازی" }))
                Assert.Equal(HttpStatusCode.Conflict, changedKey.StatusCode);
            using var journal = D06Journal(sandbox, clock);
            Assert.Equal(2, PostedPairs(journal).Length);
        }

        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true, clock: clock, backgroundWorkers: false))
        using (var owner = Client(restarted))
        using (var op = TradeClient(restarted, new string('b', 64)))
        {
            var pilot = restarted.Services.GetRequiredService<Pilot>();
            var loaded = pilot.Snapshot();
            var report = Assert.Single(loaded.NonPaymentReports);
            Assert.Equal(id, report.PaymentId);
            Assert.Equal(reportKey, report.Audit.Key);
            Assert.Equal(clock.Now, report.ReportedAt);
            Assert.Equal(Tehran(2026, 1, 15, 18, 0), report.DueAt);
            Assert.True(report.OnTime);
            Assert.False(report.LateFlag);
            Assert.Equal("corrected", report.ReconciliationStatus);
            Assert.Equal("یادداشت هم‌ترازی", report.ReconciliationNote);
            Assert.Equal(1, report.ActorRole);
            Assert.Null(report.AnchorAmbiguous);
            Assert.Equal(2, loaded.Postings.Count);
            Assert.Equal(0, Assert.Single(loaded.Orders).StoredPaidIrr);
            Assert.Equal("verified", Assert.Single(loaded.Postings, item => item.OriginalKey is not null).State);

            var view = await owner.GetFromJsonAsync<JsonElement>($"/api/payments/{id}/collection");
            D06AssertRecipientSafe(view);
            Assert.Equal("corrected", view.GetProperty("collectionStatus").GetString());
            Assert.Equal("corrected", view.GetProperty("reconciliationStatus").GetString());
            Assert.Equal(clock.Now, view.GetProperty("reportedAt").GetDateTimeOffset());
            Assert.Equal(Tehran(2026, 1, 15, 18, 0), view.GetProperty("dueAt").GetDateTimeOffset());
            Assert.True(view.GetProperty("onTime").GetBoolean());
            Assert.False(view.GetProperty("lateFlag").GetBoolean());
            Assert.Equal("یادداشت هم‌ترازی", view.GetProperty("reconciliationNote").GetString());
            Assert.Equal(1, view.GetProperty("actorRole").GetInt64());
            Assert.True(view.GetProperty("correction").GetProperty("verified").GetBoolean());
            Assert.Equal(id.ToString("N") + ":non-payment", view.GetProperty("correction").GetProperty("key").GetString());
            Assert.Equal(id.ToString("N"), view.GetProperty("correction").GetProperty("originalKey").GetString());
            Assert.Equal(reportKey, view.GetProperty("report").GetProperty("key").GetGuid());
            Assert.Contains(view.GetProperty("audit").EnumerateArray(),
                item => item.GetProperty("kind").GetString() == "non_payment_report");
            Assert.Contains(view.GetProperty("audit").EnumerateArray(),
                item => item.GetProperty("kind").GetString() == "payment_posting" &&
                        (item.GetProperty("outcome").GetString() ?? "").Contains("action=non_payment_correction"));

            using (var replay = await op.PostAsJsonAsync($"/api/payments/{id}/non-payment", body))
                Assert.Equal("corrected", (await D06Json(replay)).GetProperty("reconciliationStatus").GetString());
            for (var i = 0; i < 3; i++) await pilot.ProcessPostingQueue(default);
            var stable = pilot.Snapshot();
            Assert.Single(stable.NonPaymentReports);
            Assert.Equal(2, stable.Postings.Count);
            Assert.Single(stable.Postings, item => item.OriginalKey is not null);
            Assert.Equal(0, Assert.Single(stable.Orders).StoredPaidIrr);
            using var journal = D06Journal(sandbox, clock);
            Assert.Equal(2, PostedPairs(journal).Length);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(0, db.Orders.Single().PaidIrr);
            using var projection = JsonDocument.Parse(db.Checkpoints.Single().SecurityProjection!);
            var storedReport = Assert.Single(projection.RootElement.GetProperty("nonPaymentReports").EnumerateArray());
            Assert.Equal("یادداشت هم‌ترازی", storedReport.GetProperty("reconciliationNote").GetString());
            Assert.Equal("corrected", storedReport.GetProperty("reconciliationStatus").GetString());
            Assert.True(storedReport.GetProperty("onTime").GetBoolean());
            Assert.False(storedReport.GetProperty("lateFlag").GetBoolean());
            Assert.Equal(id.ToString("D"), storedReport.GetProperty("paymentId").GetString());
        }
    }
}
