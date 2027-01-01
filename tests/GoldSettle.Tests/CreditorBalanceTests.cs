using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D06B1 — customer creditor balance backend (Q-10 APPROVED 2026-12-25, OWNER-DECISIONS §J).
// Actual E2E (L2 real host/HTTP API + disposable PostgreSQL + FakeKimia posting adapter + TestClock
// + FakeTelegram): the existing split approval creates the pending creditor balance for the
// overpayment surplus; only the Accountant (with the existing sensitive panel approval and
// independence) approves the exact surplus or rejects with a reason (no creditor balance created).
// No automatic netting, no refund/disposition options or routes, no credit-ceiling/MinimumCreditIrr
// change and no second financial effect; the original SurplusCase stays record-only; obligation
// rows and audit/history stay preserved. Synthetic data only; no real Kimia/Telegram/bank traffic.
public sealed partial class BaselineTests
{
    private static readonly string D06B1SupportToken = new('q', 64);
    private static readonly StaffAccount D06B1Support = Account(106, StaffRole.Support, D06B1SupportToken);
    private const long D06B1Ordinary = 500_000_000L;
    private const long D06B1Surplus = 50_000_000L;
    private const long D06B1Gross = D06B1Ordinary + D06B1Surplus;
    private const string D06B1OrdinaryIrr = "500000000";
    private const string D06B1SurplusIrr = "50000000";
    private const string D06B1ConfirmLabel = "تأیید مانده بستانکار مشتری";
    private static readonly JsonSerializerOptions D06B1Json = new(JsonSerializerDefaults.Web);

    private static Sandbox D06B1Sandbox() => new(
        additionalStaff: [PolicyManager, TradeOperator, TradeAccountant, D06B1Support],
        receiveApprovals: true, managerPolicy: PolicySettings,
        allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }),
        paymentMatching: MatchPolicy with { SplitsEnabled = true, SplitApprovers = [Owner] },
        settlementDays: new(CaseDecisionsEnabled: true),
        mockPostingEnabled: true);

    private static HttpClient D06B1Client(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static async Task<Guid> D06B1CustomerId(HttpClient owner, string code)
    {
        var list = await owner.GetFromJsonAsync<JsonElement>("/api/customers?pageSize=100");
        return list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("kimiaCode").GetString() == code).GetProperty("id").GetGuid();
    }

    private static async Task<SplitView> D06B1ProposeOverShare(HttpClient owner, Pilot pilot, int inbox,
        string ordinary = D06B1OrdinaryIrr, string extra = D06B1SurplusIrr)
    {
        var review = await ReviewReceiptViaApi(owner, inbox);
        Assert.Equal("reviewed_pending_validation", review.Status);
        Assert.Equal("OverShare", Assert.Single(review.Match!.Reasons));
        Assert.Null(review.Match.PaymentId);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.Empty(pilot.Snapshot().CreditorBalances);
        var propose = new SplitCommand("propose", Guid.NewGuid(), 0, "synthetic split proposal", review.SlipId,
            review.Version, ordinary, extra);
        using var response = await owner.PostAsJsonAsync($"/api/review/queue/{inbox}/split", propose);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var proposed = (await response.Content.ReadFromJsonAsync<SplitView>())!;
        Assert.Equal("split_proposed", proposed.Status);
        Assert.Equal(ordinary, proposed.OrdinaryIrr);
        Assert.Equal(extra, proposed.ExtraIrr);
        Assert.Null(proposed.Surplus);
        Assert.Null(proposed.CreditorBalance);
        Assert.Empty(pilot.Snapshot().CreditorBalances);
        return proposed;
    }

    private static async Task<SplitView> D06B1ApproveSplit(HttpClient owner, SplitView proposed)
    {
        var approve = new SplitCommand("approve", Guid.NewGuid(), proposed.Version, "synthetic approve", Evidence: "bank case");
        using var response = await owner.PostAsJsonAsync($"/api/payment-splits/{proposed.PaymentId}", approve);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SplitView>())!;
    }

    private static async Task D06B1Post(Pilot pilot, Guid claimId, long amountIrr)
    {
        // D05A2 mock posting: pass 1 submits, pass 2 completes/verifies the single Kimia pair.
        await pilot.ProcessPosting(claimId, default);
        await pilot.ProcessPosting(claimId, default);
        var posting = Assert.Single(pilot.Snapshot().Postings, p => p.PaymentId == claimId);
        Assert.Equal("verified", posting.State);
        Assert.Equal(amountIrr, posting.AmountIrr);
    }

    // E2E-D06B1-1 (+ E2E-D06B1-5 duplicate/restart idempotency): 500M obligation + 550M payment ->
    // existing split/posting applies exactly 500M; the 50M surplus becomes a customer creditor
    // balance only after Accountant preview/confirm (with audit). Double confirm, duplicate upload
    // and host restart keep one record and one financial effect.
    [StageFact]
    public async Task D06B1_OverpaymentCreditorBalanceApprovedByAccountantWithAuditAndRestart()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8601, 42, D06B1Gross, "AB-6101");
        var duplicateInbox = await SeedReceipt(clock, 8602, 42, D06B1Gross, "AB-6101");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        Guid claimId;
        Guid customerId;
        var confirmPath = "";
        var customerPath = "";
        CreditorBalanceInput body;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D06B1-1-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);

            var proposed = await D06B1ProposeOverShare(owner, pilot, inbox);
            claimId = proposed.PaymentId;
            Assert.Equal("12", Assert.Single(pilot.Snapshot().PaymentClaims).ObligationCustomer);
            var pendingShare = Assert.Single(pilot.Snapshot().PaymentShares);
            Assert.Equal(o500, pendingShare.ObligationId);
            Assert.Equal(D06B1Ordinary, pendingShare.AmountIrr);
            Assert.Equal("pending", pendingShare.Status);

            // The existing split approval creates the pending creditor balance (no approval yet).
            var approved = await D06B1ApproveSplit(owner, proposed);
            Assert.Equal("split_approved", approved.Status);
            Assert.Equal("split_approved", approved.Ordinary!.Status);
            Assert.Equal("split_approved", approved.Surplus!.Status);
            Assert.Equal(D06B1OrdinaryIrr, approved.Ordinary.AmountIrr);
            Assert.Equal(D06B1SurplusIrr, approved.Surplus.AmountIrr);
            var pending = Assert.Single(pilot.Snapshot().CreditorBalances);
            Assert.Equal(claimId, pending.PaymentId);
            Assert.Equal("12", pending.Customer);
            Assert.Equal(D06B1Surplus, pending.AmountIrr);
            Assert.Equal("pending", pending.Status);
            Assert.Equal(1, pending.Version);
            Assert.Equal(Owner, pending.CreatedBy);
            Assert.Equal(clock.Now, pending.CreatedAt);
            Assert.Null(pending.ApprovedBy);
            Assert.Null(pending.ApprovedAt);
            Assert.Null(pending.Reason);
            var pendingView = approved.CreditorBalance!;
            Assert.Equal("50000000", pendingView.AmountIrr);
            Assert.Equal("pending", pendingView.Status);
            Assert.Equal(1, pendingView.Version);
            Assert.Equal("101", pendingView.CreatedBy);
            Assert.Null(pendingView.ApprovedBy);
            Assert.Equal($"surplus:{claimId:D}:creditor", pendingView.OperationKey);
            var pendingAudit = Assert.Single(pendingView.History);
            Assert.Equal("pending", pendingAudit.Action);
            Assert.Equal("pending", pendingAudit.Status);
            Assert.Equal("101", pendingAudit.Actor);
            Assert.Equal("50000000", pendingAudit.AmountIrr);

            // D05A2 posting applies only the ordinary 500M (one Kimia pair); surplus stays record-only.
            await pilot.ProcessPosting(claimId, default);
            await pilot.ProcessPosting(claimId, default);
            var posted = Assert.Single(pilot.Snapshot().Postings);
            Assert.Equal("verified", posted.State);
            Assert.Equal(D06B1Ordinary, posted.AmountIrr);
            Assert.Equal(approved.Ordinary.Id, posted.PortionId);
            var pair = Assert.Single(PostedPairs(fake));
            Assert.Equal(claimId.ToString("N"), pair.OperationKey);
            Assert.Equal(D06B1Ordinary, pair.AmountIrr);
            Assert.Equal(1, probe.Submissions);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal(2, pilot.Snapshot().Obligations.Single(o => o.Id == o500).Version);
            Assert.Equal("applied", Assert.Single(pilot.Snapshot().PaymentShares).Status);
            Assert.Equal("split_approved",
                (await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}"))!.Surplus!.Status);

            // No creditor balance exists before Accountant approval.
            customerId = await D06B1CustomerId(owner, "12");
            customerPath = $"/api/customers/{customerId}/creditor-balance";
            var before = await owner.GetFromJsonAsync<JsonElement>(customerPath);
            Assert.Equal(customerId, before.GetProperty("customerId").GetGuid());
            Assert.Equal("12", before.GetProperty("customer").GetString());
            Assert.Equal("0", before.GetProperty("approvedTotalIrr").GetString());
            var beforeView = Assert.Single(before.GetProperty("balances").EnumerateArray());
            Assert.Equal("pending", beforeView.GetProperty("status").GetString());
            Assert.Equal("50000000", beforeView.GetProperty("amountIrr").GetString());
            Assert.Equal(JsonValueKind.Null, beforeView.GetProperty("approvedBy").ValueKind);

            // Accountant preview is read-only; confirm approves the exact 50M surplus.
            var previewPath = $"/api/payment-splits/{claimId}/creditor-balance/preview";
            confirmPath = $"/api/payment-splits/{claimId}/creditor-balance/confirm";
            body = new CreditorBalanceInput(D06B1Surplus, 1, "synthetic accountant approval");
            using (var preview = await accountant.PostAsJsonAsync(previewPath, body))
            {
                Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
                var previewJson = await preview.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(claimId, previewJson.GetProperty("paymentId").GetGuid());
                Assert.Equal("12", previewJson.GetProperty("customer").GetString());
                Assert.Equal("50000000", previewJson.GetProperty("amountIrr").GetString());
                Assert.Equal("pending", previewJson.GetProperty("currentStatus").GetString());
                Assert.Equal("approve", previewJson.GetProperty("decision").GetString());
                Assert.Equal("approved", previewJson.GetProperty("nextStatus").GetString());
                Assert.Equal("synthetic accountant approval", previewJson.GetProperty("reason").GetString());
                Assert.Equal(1, previewJson.GetProperty("version").GetInt64());
                Assert.Equal($"surplus:{claimId:D}:creditor", previewJson.GetProperty("operationKey").GetString());
            }
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Single(pilot.Snapshot().Activity, a => a.Kind == "creditor_balance");

            using (var confirm = await accountant.PostAsJsonAsync(confirmPath, body))
            {
                Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
                var confirmed = await confirm.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(claimId, confirmed.GetProperty("paymentId").GetGuid());
                Assert.Equal("12", confirmed.GetProperty("customer").GetString());
                Assert.Equal("50000000", confirmed.GetProperty("amountIrr").GetString());
                Assert.Equal("approved", confirmed.GetProperty("status").GetString());
                Assert.Equal(2, confirmed.GetProperty("version").GetInt64());
                Assert.Equal("101", confirmed.GetProperty("createdBy").GetString());
                Assert.Equal("103", confirmed.GetProperty("approvedBy").GetString());
                Assert.Equal(clock.Now, confirmed.GetProperty("approvedAt").GetDateTimeOffset());
                Assert.Equal("synthetic accountant approval", confirmed.GetProperty("reason").GetString());
                Assert.Equal($"surplus:{claimId:D}:creditor", confirmed.GetProperty("operationKey").GetString());
                var history = confirmed.GetProperty("history").EnumerateArray().ToArray();
                Assert.Equal(2, history.Length);
                Assert.Equal("pending", history[0].GetProperty("action").GetString());
                Assert.Equal("101", history[0].GetProperty("actor").GetString());
                Assert.Equal("approve", history[1].GetProperty("action").GetString());
                Assert.Equal("approved", history[1].GetProperty("status").GetString());
                Assert.Equal("103", history[1].GetProperty("actor").GetString());
                Assert.Equal("50000000", history[1].GetProperty("amountIrr").GetString());
            }
            var state = pilot.Snapshot();
            var decided = Assert.Single(state.CreditorBalances);
            Assert.Equal("approved", decided.Status);
            Assert.Equal(2, decided.Version);
            Assert.Equal(TradeAccountant.TelegramId, decided.ApprovedBy);
            Assert.Equal(clock.Now, decided.ApprovedAt);
            Assert.Equal("synthetic accountant approval", decided.Reason);
            var audit = state.Activity.Where(a => a.Kind == "creditor_balance").ToArray();
            Assert.Equal(2, audit.Length);
            Assert.Contains($"action=pending;status=pending;payment={claimId:D};customer=12;amountIrr=50000000;version=1;actor={Owner};operationKey=surplus:{claimId:D}:creditor", audit[0].Outcome);
            Assert.Contains($"action=approve;status=approved;payment={claimId:D};customer=12;amountIrr=50000000;version=2;actor={TradeAccountant.TelegramId};operationKey=surplus:{claimId:D}:creditor", audit[1].Outcome);
            Assert.DoesNotContain("synthetic accountant approval", audit[1].Outcome);

            // Approved creditor balance is readable; obligations/surplus/posting are preserved once.
            var after = await owner.GetFromJsonAsync<JsonElement>(customerPath);
            Assert.Equal("50000000", after.GetProperty("approvedTotalIrr").GetString());
            var afterView = Assert.Single(after.GetProperty("balances").EnumerateArray());
            Assert.Equal("approved", afterView.GetProperty("status").GetString());
            Assert.Equal(2, afterView.GetProperty("version").GetInt64());
            Assert.Equal("103", afterView.GetProperty("approvedBy").GetString());
            Assert.Equal(clock.Now, afterView.GetProperty("approvedAt").GetDateTimeOffset());
            var afterSplit = await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}");
            Assert.Equal("split_approved", afterSplit!.Surplus!.Status);
            Assert.Equal("approved", afterSplit.CreditorBalance!.Status);
            Assert.Equal(D06B1Ordinary, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OriginalIrr);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Single(pilot.Snapshot().Postings);
            Assert.Equal(1, probe.Submissions);
            Assert.Single(PostedPairs(fake));
            Assert.Empty(pilot.Snapshot().Entries);
            Assert.Empty(pilot.Snapshot().Orders);

            // Double confirm of the exact decision is idempotent: no second effect/version/audit.
            using (var replay = await accountant.PostAsJsonAsync(confirmPath, body))
            {
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                var replayed = await replay.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("approved", replayed.GetProperty("status").GetString());
                Assert.Equal(2, replayed.GetProperty("version").GetInt64());
                Assert.Equal(clock.Now, replayed.GetProperty("approvedAt").GetDateTimeOffset());
            }
            Assert.Equal(2, pilot.Snapshot().Activity.Count(a => a.Kind == "creditor_balance"));
            Assert.Equal("approved", Assert.Single(pilot.Snapshot().CreditorBalances).Status);

            // A different decision/reason/preview after the decision is a conflict (409); no change.
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 2, "different approval reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, 2, "synthetic rejection reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, 1, "synthetic rejection reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 2, "synthetic accountant approval")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Equal("approved", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Equal(2, pilot.Snapshot().Activity.Count(a => a.Kind == "creditor_balance"));

            // Duplicate upload resolves to the same claim; no second creditor balance or split.
            var duplicate = await ReviewReceiptViaApi(owner, duplicateInbox);
            Assert.Equal("duplicate_payment", duplicate.Status);
            Assert.Equal(claimId, duplicate.Match!.PaymentId);
            Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Single(pilot.Snapshot().CreditorBalances);
            Assert.Single(pilot.Snapshot().PaymentShares);
        }

        // Restart on the same PostgreSQL: the approved creditor balance survives; retries are inert.
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            var persisted = Assert.Single(pilot.Snapshot().CreditorBalances);
            Assert.Equal(claimId, persisted.PaymentId);
            Assert.Equal("approved", persisted.Status);
            Assert.Equal(2, persisted.Version);
            Assert.Equal(TradeAccountant.TelegramId, persisted.ApprovedBy);
            Assert.Equal(clock.Now, persisted.ApprovedAt);
            var balance = await owner.GetFromJsonAsync<JsonElement>(customerPath);
            Assert.Equal("50000000", balance.GetProperty("approvedTotalIrr").GetString());
            Assert.Equal("approved", Assert.Single(balance.GetProperty("balances").EnumerateArray()).GetProperty("status").GetString());
            Assert.Equal("approved", (await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}"))!.CreditorBalance!.Status);
            await pilot.ProcessPosting(claimId, default);
            await pilot.ProcessPostingQueue(default);
            Assert.Equal(1, probe.Submissions);
            Assert.Single(PostedPairs(fake));
            Assert.Single(pilot.Snapshot().Postings);
            Assert.Equal(0, Assert.Single(pilot.Snapshot().Obligations).OpenIrr);
            using (var replay = await accountant.PostAsJsonAsync(confirmPath, body))
            {
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                Assert.Equal("approved", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            }
            Assert.Equal(2, pilot.Snapshot().Activity.Count(a => a.Kind == "creditor_balance"));
            Assert.Equal("approved", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
        }

        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
            var projection = db.Checkpoints.Single().SecurityProjection!;
            Assert.Contains("\"creditorBalances\"", projection);
            var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^6..]);
        }
    }

    // E2E-D06B1-2: unauthorized roles (Operator/Owner/Manager/Support/anonymous) are rejected and
    // the Accountant's confirm requires the existing sensitive panel approval/independence
    // (Telegram private /approve bound to the exact body); no change before the approval.
    [StageFact]
    public async Task D06B1_UnauthorizedRolesAndAccountantIndependentApprovalRequired()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8611, 43, D06B1Gross, "AB-6111");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        Guid claimId;
        Guid customerId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            await CreateObligationViaApi(op, accountant, "500000000", "D06B1-2-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);
            var proposed = await D06B1ProposeOverShare(owner, pilot, inbox);
            claimId = proposed.PaymentId;
            var approved = await D06B1ApproveSplit(owner, proposed);
            Assert.Equal("pending", approved.CreditorBalance!.Status);
            await D06B1Post(pilot, claimId, D06B1Ordinary);
            customerId = await D06B1CustomerId(owner, "12");
        }

        var previewPath = $"/api/payment-splits/{claimId}/creditor-balance/preview";
        var confirmPath = $"/api/payment-splits/{claimId}/creditor-balance/confirm";
        var customerPath = $"/api/customers/{customerId}/creditor-balance";
        var body = JsonSerializer.Serialize(new CreditorBalanceInput(D06B1Surplus, 1, "synthetic accountant approval"), D06B1Json);
        var telegram = new FakeTelegram();
        using (var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var manager = TradeClient(host, ManagerToken))
        using (var accountant = TradeClient(host, new string('c', 64)))
        using (var support = D06B1Client(host, D06B1SupportToken))
        using (var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") }))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.IsType<TelegramSensitiveApproval>(host.Services.GetRequiredService<ISensitiveApproval>());

            // Reader role matrix: Owner/Manager/Operator/Accountant 200; Support 403; anonymous 401.
            foreach (var reader in new[] { owner, op, manager, accountant })
                using (var r = await reader.GetAsync(customerPath)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            using (var r = await support.GetAsync(customerPath)) Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(customerPath)).StatusCode);

            // Preview is Accountant-only: Owner/Operator/Manager/Support 403, anonymous 401.
            foreach (var denied in new[] { owner, op, manager, support })
                using (var r = await denied.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic")))
                    Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await anonymous.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic")))
                Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            foreach (var denied in new[] { owner, op, manager, support })
                using (var r = await denied.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic")))
                    Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await anonymous.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic")))
                Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);

            // Accountant preview works; confirm without the independent Telegram approval is 403
            // approvalRequired with the operation label and changes nothing.
            using (var preview = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic accountant approval")))
                Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            var approvalId = Guid.Empty;
            using (var missing = await CMApprovalRequest(accountant, confirmPath, body))
            {
                Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
                var missingJson = await missing.Content.ReadFromJsonAsync<JsonElement>();
                Assert.True(missingJson.GetProperty("approvalRequired").GetBoolean());
                Assert.Equal(D06B1ConfirmLabel, missingJson.GetProperty("approval").GetProperty("action").GetString());
                approvalId = missingJson.GetProperty("approval").GetProperty("id").GetGuid();
            }
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Single(pilot.Snapshot().Activity, a => a.Kind == "creditor_balance");
            Assert.Equal("0", (await owner.GetFromJsonAsync<JsonElement>(customerPath)).GetProperty("approvedTotalIrr").GetString());

            // Independent Telegram approval from the Accountant's private chat (same actor, exact body).
            var start = await CMApprovalStart(accountant, confirmPath, body);
            var challengeId = start.Id;
            telegram.Enqueue(Update(1, TradeAccountant.TelegramId, 30001, start.Command, "private", TradeAccountant.TelegramId));
            await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
                activity.GetProperty("kind").GetString() == "sensitive_approval" &&
                activity.GetProperty("outcome").GetString()!.Contains(challengeId.ToString()) &&
                activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
            // A changed body never reuses the approved challenge.
            Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(accountant, confirmPath, body + " ", challengeId)).StatusCode);
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            using (var applied = await CMApprovalRequest(accountant, confirmPath, body, challengeId))
            {
                Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
                var confirmed = await applied.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("approved", confirmed.GetProperty("status").GetString());
                Assert.Equal(2, confirmed.GetProperty("version").GetInt64());
                Assert.Equal("103", confirmed.GetProperty("approvedBy").GetString());
            }
            // The consumed approval cannot be replayed; the idempotent confirm still returns the record once.
            Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(accountant, confirmPath, body, challengeId)).StatusCode);
            Assert.Equal("approved", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Equal(2, pilot.Snapshot().Activity.Count(a => a.Kind == "creditor_balance"));
            Assert.Equal(TradeAccountant.TelegramId, Assert.Single(pilot.Snapshot().CreditorBalances).ApprovedBy);
            Assert.Equal("50000000", (await owner.GetFromJsonAsync<JsonElement>(customerPath)).GetProperty("approvedTotalIrr").GetString());
            Assert.Equal(1, probe.Submissions);
            Assert.Single(PostedPairs(fake));
            Assert.Single(pilot.Snapshot().Postings);
        }
    }

    // E2E-D06B1-3: no automatic netting against a later 100M obligation, no refund/disposition
    // options or routes, no credit-ceiling/MinimumCreditIrr change and no second financial effect;
    // the original SurplusCase stays record-only.
    [StageFact]
    public async Task D06B1_NoAutomaticNettingRefundDispositionOrCreditCeilingChange()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        using (var cash = new FakeKimia(sandbox.DataPath, "S13", clock))
            cash.SetCashBalance("12", PolicyDay, 120_000_000L);
        var inbox = await SeedReceipt(clock, 8621, 44, D06B1Gross, "AB-6121");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D06B1-3-500");
            var customerId = await D06B1CustomerId(owner, "12");
            var creditPath = $"/api/customers/{customerId}/credit";

            // Set an approved credit ceiling before the creditor balance work (Owner + panel approval).
            using (var previewResponse = await owner.PostAsJsonAsync($"/api/customers/{customerId}/credit-ceiling/preview",
                new { amountIrr = 900_000_000L, expectedVersion = 0L, reason = "synthetic ceiling" }))
            {
                Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
                var previewId = (await previewResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("preview").GetGuid();
                using var confirmed = await owner.PostAsJsonAsync($"/api/customers/{customerId}/credit-ceiling/confirm", new { preview = previewId });
                Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            }
            var creditBefore = await owner.GetFromJsonAsync<JsonElement>(creditPath);
            Assert.Equal(900_000_000L, creditBefore.GetProperty("ceilingIrr").GetInt64());
            Assert.Equal(1, creditBefore.GetProperty("version").GetInt64());
            Assert.Equal(1, creditBefore.GetProperty("history").GetArrayLength());
            var policiesBefore = JsonSerializer.Serialize(pilot.Snapshot().Policies);
            Assert.Empty(pilot.Snapshot().CreditReconciliations);

            clock.Now = Tehran(2026, 1, 15, 17, 55);
            var proposed = await D06B1ProposeOverShare(owner, pilot, inbox);
            var claimId = proposed.PaymentId;
            var approved = await D06B1ApproveSplit(owner, proposed);
            Assert.Equal("pending", approved.CreditorBalance!.Status);
            await D06B1Post(pilot, claimId, D06B1Ordinary);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal("50000000", approved.Surplus!.AmountIrr);
            Assert.Equal("split_approved", (await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}"))!.Surplus!.Status);

            // Accountant approves the creditor balance; nothing is netted or disposed.
            using (var confirm = await accountant.PostAsJsonAsync($"/api/payment-splits/{claimId}/creditor-balance/confirm",
                new CreditorBalanceInput(D06B1Surplus, 1, "synthetic accountant approval")))
            {
                Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
                Assert.Equal("approved", (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            }
            Assert.Equal("approved", Assert.Single(pilot.Snapshot().CreditorBalances).Status);

            // A later 100M obligation is never auto-offset by the approved 50M creditor balance.
            clock.Now = Tehran(2026, 1, 16, 9, 0);
            var o100 = await CreateObligationViaApi(op, accountant, "100000000", "D06B1-3-100");
            await pilot.ProcessPostingQueue(default);
            var state = pilot.Snapshot();
            var untouched = state.Obligations.Single(o => o.Id == o100);
            Assert.Equal(100_000_000L, untouched.OriginalIrr);
            Assert.Equal(100_000_000L, untouched.OpenIrr);
            Assert.Equal(1, untouched.Version);
            Assert.Equal(0, state.Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Single(state.CreditorBalances);
            Assert.Equal("approved", state.CreditorBalances[0].Status);
            Assert.Equal(D06B1Surplus, state.CreditorBalances[0].AmountIrr);
            Assert.Single(state.PaymentClaims);
            Assert.Single(state.PaymentShares);
            Assert.Equal("applied", state.PaymentShares[0].Status);
            Assert.Single(state.Postings);
            Assert.Equal(D06B1Ordinary, state.Postings[0].AmountIrr);
            Assert.Single(PostedPairs(fake));
            Assert.Equal(1, probe.Submissions);
            Assert.Empty(state.Entries);
            Assert.Empty(state.Orders);

            // Credit ceiling / MinimumCreditIrr / policy rows are unchanged before and after.
            var creditAfter = await owner.GetFromJsonAsync<JsonElement>(creditPath);
            Assert.Equal(900_000_000L, creditAfter.GetProperty("ceilingIrr").GetInt64());
            Assert.Equal(1, creditAfter.GetProperty("version").GetInt64());
            Assert.Equal(1, creditAfter.GetProperty("history").GetArrayLength());
            Assert.Equal(creditBefore.GetProperty("reconciliations").GetRawText(), creditAfter.GetProperty("reconciliations").GetRawText());
            Assert.Equal("Kimia", creditAfter.GetProperty("source").GetString());
            Assert.Equal(JsonSerializer.Serialize(pilot.Snapshot().Policies), policiesBefore);
            Assert.Empty(pilot.Snapshot().CreditReconciliations);

            // No disposition/refund/netting execution routes exist (Q-10 excludes them).
            foreach (var suffix in new[] { "refund", "transfer", "assign", "apply", "net", "offset", "disposition", "settle" })
            {
                using var post = await owner.PostAsJsonAsync($"/api/payment-splits/{claimId}/creditor-balance/{suffix}",
                    new { amountIrr = D06B1Surplus });
                Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
                using var get = await owner.GetAsync($"/api/payment-splits/{claimId}/creditor-balance/{suffix}");
                Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            }
            // The approved creditor balance is readable separately from the obligation rows.
            var balance = await owner.GetFromJsonAsync<JsonElement>($"/api/customers/{customerId}/creditor-balance");
            Assert.Equal("50000000", balance.GetProperty("approvedTotalIrr").GetString());
            Assert.Equal("approved", Assert.Single(balance.GetProperty("balances").EnumerateArray()).GetProperty("status").GetString());
            Assert.Equal("100000000", pilot.Snapshot().Obligations.Single(o => o.Id == o100).OpenIrr.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    // E2E-D06B1-4: a partial payment (300M on a 500M obligation) applies the accepted 300M and
    // creates no creditor balance and no surplus split.
    [StageFact]
    public async Task D06B1_PartialPaymentCreatesNoCreditorBalance()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8631, 45, 300_000_000L, "AB-6131");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D06B1-4-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);
            var review = await ReviewReceiptViaApi(owner, inbox);
            Assert.Equal("matched", review.Status);
            Assert.Empty(review.Match!.Reasons);
            Assert.Null(review.Match.AllocationId);
            var share = Assert.Single(review.Match.ObligationShares!);
            Assert.Equal(o500, share.ObligationId);
            Assert.Equal(300_000_000L, share.ShareIrr);
            Assert.Equal(500_000_000L, share.OpenIrr);
            Assert.Equal(0, share.RemainingAfterIrr);
            var claimId = Assert.IsType<Guid>(review.Match.PaymentId);
            Assert.Null(Assert.Single(pilot.Snapshot().PaymentClaims).Split);
            Assert.Empty(review.Splits ?? []);
            Assert.Null(review.SplitRemainingIrr);

            await D06B1Post(pilot, claimId, 300_000_000L);
            var state = pilot.Snapshot();
            Assert.Equal(200_000_000L, state.Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Equal(2, state.Obligations.Single(o => o.Id == o500).Version);
            Assert.Empty(state.CreditorBalances);
            Assert.DoesNotContain(state.Activity, a => a.Kind == "creditor_balance");
            Assert.Single(PostedPairs(fake));
            Assert.Equal(1, probe.Submissions);
            var customerId = await D06B1CustomerId(owner, "12");
            var balance = await owner.GetFromJsonAsync<JsonElement>($"/api/customers/{customerId}/creditor-balance");
            Assert.Equal("0", balance.GetProperty("approvedTotalIrr").GetString());
            Assert.Empty(balance.GetProperty("balances").EnumerateArray());
            var previewPath = $"/api/payment-splits/{claimId}/creditor-balance/preview";
            using (var preview = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(50_000_000L, 1, "synthetic")))
                Assert.Equal(HttpStatusCode.Conflict, preview.StatusCode);
        }
    }

    // E2E-D06B1-1/2/3 boundary: Accountant reject with reason creates no creditor balance (the
    // rejected record is kept flagged for review), stale/conflicting decisions are 409, invalid
    // amounts/reasons are 400, reject replay is idempotent and no re-approval is possible.
    [StageFact]
    public async Task D06B1_AccountantRejectReasonStaleConflictAndNoReapproval()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8641, 46, D06B1Gross, "AB-6141");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        using var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false);
        using var owner = Client(host);
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            var o500 = await CreateObligationViaApi(op, accountant, "500000000", "D06B1-5-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);
            var proposed = await D06B1ProposeOverShare(owner, pilot, inbox);
            var claimId = proposed.PaymentId;
            await D06B1ApproveSplit(owner, proposed);
            await D06B1Post(pilot, claimId, D06B1Ordinary);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            var customerId = await D06B1CustomerId(owner, "12");
            var customerPath = $"/api/customers/{customerId}/creditor-balance";
            var previewPath = $"/api/payment-splits/{claimId}/creditor-balance/preview";
            var confirmPath = $"/api/payment-splits/{claimId}/creditor-balance/confirm";

            // Stale versions are 409; invalid amounts/reject-without-reason are 400; state unchanged.
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 0, "synthetic")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(D06B1Surplus, 2, "synthetic")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(0, 1, null)))
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(30_000_000L, 1, "synthetic")))
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, 1, null)))
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(30_000_000L, 1, "synthetic")))
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 0, "synthetic")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 2, "synthetic")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Single(pilot.Snapshot().Activity, a => a.Kind == "creditor_balance");
            Assert.Equal("0", (await owner.GetFromJsonAsync<JsonElement>(customerPath)).GetProperty("approvedTotalIrr").GetString());

            // Accountant rejects with a reason: pending -> rejected, no creditor balance created.
            var reject = new CreditorBalanceInput(0, 1, "synthetic rejection reason");
            using (var preview = await accountant.PostAsJsonAsync(previewPath, reject))
            {
                Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
                var previewJson = await preview.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("reject", previewJson.GetProperty("decision").GetString());
                Assert.Equal("rejected", previewJson.GetProperty("nextStatus").GetString());
                Assert.Equal("synthetic rejection reason", previewJson.GetProperty("reason").GetString());
                Assert.Equal("50000000", previewJson.GetProperty("amountIrr").GetString());
            }
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);

            using (var confirm = await accountant.PostAsJsonAsync(confirmPath, reject))
            {
                Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
                var rejected = await confirm.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("rejected", rejected.GetProperty("status").GetString());
                Assert.Equal(2, rejected.GetProperty("version").GetInt64());
                Assert.Equal("50000000", rejected.GetProperty("amountIrr").GetString());
                Assert.Equal("103", rejected.GetProperty("approvedBy").GetString());
                Assert.Equal(clock.Now, rejected.GetProperty("approvedAt").GetDateTimeOffset());
                Assert.Equal("synthetic rejection reason", rejected.GetProperty("reason").GetString());
                var history = rejected.GetProperty("history").EnumerateArray().ToArray();
                Assert.Equal(2, history.Length);
                Assert.Equal("pending", history[0].GetProperty("action").GetString());
                Assert.Equal("reject", history[1].GetProperty("action").GetString());
                Assert.Equal("rejected", history[1].GetProperty("status").GetString());
                Assert.Equal("103", history[1].GetProperty("actor").GetString());
            }
            // Rejected record is flagged for review with its reason; no creditor balance is credited.
            var rejectedRecord = Assert.Single(pilot.Snapshot().CreditorBalances);
            Assert.Equal("rejected", rejectedRecord.Status);
            Assert.Equal(2, rejectedRecord.Version);
            Assert.Equal(D06B1Surplus, rejectedRecord.AmountIrr);
            Assert.Equal("synthetic rejection reason", rejectedRecord.Reason);
            Assert.Equal(TradeAccountant.TelegramId, rejectedRecord.ApprovedBy);
            Assert.Equal(clock.Now, rejectedRecord.ApprovedAt);
            var balance = await owner.GetFromJsonAsync<JsonElement>(customerPath);
            Assert.Equal("0", balance.GetProperty("approvedTotalIrr").GetString());
            var view = Assert.Single(balance.GetProperty("balances").EnumerateArray());
            Assert.Equal("rejected", view.GetProperty("status").GetString());
            Assert.Equal("synthetic rejection reason", view.GetProperty("reason").GetString());
            Assert.Equal("50000000", view.GetProperty("amountIrr").GetString());
            Assert.Equal("rejected", (await owner.GetFromJsonAsync<SplitView>($"/api/payment-splits/{claimId}"))!.CreditorBalance!.Status);
            Assert.Equal(0, pilot.Snapshot().Obligations.Single(o => o.Id == o500).OpenIrr);
            Assert.Single(pilot.Snapshot().Postings);
            Assert.Single(pilot.Snapshot().PaymentShares);
            Assert.Equal("applied", pilot.Snapshot().PaymentShares[0].Status);

            // Replaying the exact reject (either expected version) is idempotent; no re-approval.
            foreach (var version in new[] { 1L, 2L })
            using (var replay = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, version, "synthetic rejection reason")))
            {
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                var replayed = await replay.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("rejected", replayed.GetProperty("status").GetString());
                Assert.Equal(2, replayed.GetProperty("version").GetInt64());
                Assert.Equal("synthetic rejection reason", replayed.GetProperty("reason").GetString());
            }
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 1, "synthetic accountant approval")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(D06B1Surplus, 2, "synthetic accountant approval")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, 1, "different reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(confirmPath, new CreditorBalanceInput(0, 2, "different reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            using (var r = await accountant.PostAsJsonAsync(previewPath, new CreditorBalanceInput(0, 2, "synthetic rejection reason")))
                Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Equal("rejected", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
            Assert.Equal(2, pilot.Snapshot().Activity.Count(a => a.Kind == "creditor_balance"));
            Assert.Equal("0", (await owner.GetFromJsonAsync<JsonElement>(customerPath)).GetProperty("approvedTotalIrr").GetString());
        }
    }

    // Schema compatibility: the additive trailing CreditorBalances projection member loads as an
    // empty list from a pre-D06B1 v23 projection (existing claim/split/obligation state preserved),
    // and stays 23 without DDL; nothing is fabricated or migrated on the application database.
    [StageFact]
    public async Task D06B1_ProjectionTrailingKeyAndLegacyV23LoadCompatibility()
    {
        using var sandbox = D06B1Sandbox();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        var clock = PolicyClock();
        var inbox = await SeedReceipt(clock, 8651, 48, D06B1Gross, "AB-6151");
        using var fake = PostingJournal(sandbox, clock);
        var probe = new TradePostingProbe(fake);
        Guid claimId;
        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var op = TradeClient(host, new string('b', 64)))
        using (var accountant = TradeClient(host, new string('c', 64)))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            clock.Now = Tehran(2026, 1, 15, 9, 0);
            await CreateObligationViaApi(op, accountant, "500000000", "D06B1-6-500");
            clock.Now = Tehran(2026, 1, 15, 17, 55);
            var proposed = await D06B1ProposeOverShare(owner, pilot, inbox);
            claimId = proposed.PaymentId;
            await D06B1ApproveSplit(owner, proposed);
            Assert.Equal("pending", Assert.Single(pilot.Snapshot().CreditorBalances).Status);
        }

        using (var db = new StoreDb(database.Connection))
        {
            Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
            Assert.Equal(23, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
            var projection = db.Checkpoints.AsNoTracking().Single().SecurityProjection!;
            var names = JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "carryOvers", "nextDayExecutions", "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, names[^6..]);
            // Simulate a pre-D06B1 (revision 4.11, schema 23) SecurityProjection without the new member.
            db.Database.ExecuteSqlRaw("""UPDATE goldsettle."Checkpoints" SET "SecurityProjection" = ("SecurityProjection"::jsonb - 'creditorBalances')::text;""");
        }

        using (var host = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, posting: probe, backgroundWorkers: false))
        using (var owner = Client(host))
        {
            var pilot = host.Services.GetRequiredService<Pilot>();
            Assert.Empty(pilot.Snapshot().CreditorBalances);
            var claim = Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal(claimId, claim.Id);
            Assert.NotNull(claim.Split!.Approval);
            Assert.Equal(D06B1Surplus, claim.Split!.Approval!.Surplus.AmountIrr);
            var obligation = Assert.Single(pilot.Snapshot().Obligations);
            Assert.Equal(D06B1Ordinary, obligation.OpenIrr);
            Assert.Equal(1, obligation.Version);
            Assert.Empty(pilot.Snapshot().Postings);
            using var db = new StoreDb(database.Connection);
            Assert.Equal(23, db.Checkpoints.Single().SchemaVersion);
        }
    }
}