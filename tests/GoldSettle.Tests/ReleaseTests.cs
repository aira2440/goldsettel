using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions ReleaseJsonOptions = new(JsonSerializerDefaults.Web);
    private static JsonElement ReleaseJson(object value) => JsonSerializer.SerializeToElement(value, ReleaseJsonOptions);

    private static Guid RequestReleaseFlag(Pilot pilot, StaffAccount actor, long chat, string stage, string state, string reason = "synthetic release rehearsal")
    {
        var view = ReleaseJson(pilot.RequestReleaseFlag(actor, new(chat, stage, state, reason)));
        Assert.Equal("pending", view.GetProperty("status").GetString());
        return view.GetProperty("id").GetGuid();
    }

    private static Guid ApprovedReleaseFlag(Pilot pilot, StaffAccount requester, StaffAccount manager, long chat, string stage, string state)
    {
        var id = RequestReleaseFlag(pilot, requester, chat, stage, state);
        var approved = ReleaseJson(pilot.ApproveReleaseFlag(manager, id, new("explicit manager approval")));
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        Assert.Equal(manager.TelegramId, approved.GetProperty("approvedBy").GetInt64());
        return id;
    }

    [Fact]
    public async Task S26PerGroupReleaseFlagsRequireExplicitManagerApprovalAndGateEachStage()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var settings = PostingSettings() with { SummaryRecipients = [Group12] };
        using var pilot = new Pilot(settings, clock, fake, fake);
        var op = ReceiveOperators()[0];

        // A fresh store has no automatic activation: no flags, no shadow decisions, no release decision.
        var initial = ReleaseJson(pilot.ReleaseStatus(OwnerAccount));
        Assert.Equal("running", initial.GetProperty("mode").GetString());
        Assert.False(initial.GetProperty("stopActive").GetBoolean());
        Assert.False(initial.GetProperty("ready").GetBoolean());
        Assert.Equal(0, initial.GetProperty("flags").GetArrayLength());
        Assert.Equal(0, initial.GetProperty("shadow").GetProperty("total").GetInt32());

        // A pending intake flag is not effective; only an in-scope manager can approve it.
        var intakeOff = RequestReleaseFlag(pilot, OwnerAccount, Group21, "intake", "disabled", "rehearsal intake hold");
        Assert.NotNull(pilot.AddIncoming(Group21, 901, CustomerSender, "text", "pending flag", clock.Now, null, null, "", null));
        Assert.Throws<ScopeDenied>(() => pilot.ApproveReleaseFlag(op, intakeOff, new("operator cannot approve")));
        var outOfScope = Account(106, StaffRole.Manager, new string('f', 64));
        Assert.Throws<ScopeDenied>(() => pilot.ApproveReleaseFlag(outOfScope, intakeOff, new("no customer scope")));
        var intakeApproved = ReleaseJson(pilot.ApproveReleaseFlag(PolicyManager, intakeOff, new("manager approved intake hold")));
        Assert.Equal("approved", intakeApproved.GetProperty("status").GetString());
        Assert.Equal("intake", intakeApproved.GetProperty("stage").GetString());
        Assert.Null(pilot.AddIncoming(Group21, 902, CustomerSender, "text", "blocked intake", clock.Now, null, null, "", null));
        Assert.DoesNotContain(pilot.Snapshot().Messages, row => row.MessageId == 902);
        Assert.NotNull(pilot.AddIncoming(Group12, 903, CustomerSender, "text", "other group intake", clock.Now, null, null, "", null));
        Assert.Contains(pilot.Snapshot().Activity, item => item.Kind == "release_intake_blocked");

        // Re-enabling intake is an activation: it requires an explicit manager decision first.
        var intakeOn = RequestReleaseFlag(pilot, PolicyManager, Group21, "intake", "enabled");
        Assert.Throws<ReleaseConflict>(() => pilot.ApproveReleaseFlag(PolicyManager, intakeOn, new("activate too early")));
        pilot.RecordReleaseDecision(PolicyManager, new("go", "synthetic manager release decision"));
        var intakeActive = ReleaseJson(pilot.ApproveReleaseFlag(PolicyManager, intakeOn, new("activate intake after review")));
        Assert.Equal("approved", intakeActive.GetProperty("status").GetString());
        Assert.NotNull(pilot.AddIncoming(Group21, 904, CustomerSender, "text", "resumed intake", clock.Now, null, null, "", null));

        // matching disabled blocks recheck before any claim is created.
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        await MatchInstruction(pilot, clock, 920, 711);
        var receipt = await MatchReceipt(pilot, 971, 711, 1);
        ApprovedReleaseFlag(pilot, OwnerAccount, PolicyManager, Group21, "matching", "disabled");
        var claimed = ActMatch(pilot, receipt, "claim");
        var heldMatch = ActMatch(pilot, claimed, "recheck");
        Assert.Equal("reviewed_pending_validation", heldMatch.Status);
        Assert.Contains("release_matching_disabled", heldMatch.Match?.Reasons ?? []);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        Assert.NotNull(pilot.AddIncoming(Group21, 905, CustomerSender, "text", "intake continues while matching disabled", clock.Now, null, null, "", null));

        // Re-enable matching (go decision already recorded, zero unexplained discrepancies), then claim.
        ApprovedReleaseFlag(pilot, PolicyManager, PolicyManager, Group21, "matching", "enabled");
        var matched = ActMatch(pilot, heldMatch, "recheck");
        var paymentId = PostingId(matched);
        Assert.Single(pilot.Snapshot().PaymentClaims);

        // posting disabled holds the claim with no posting row, no pair and no balance change.
        ApprovedReleaseFlag(pilot, PolicyManager, PolicyManager, Group21, "posting", "disabled");
        await pilot.ProcessPosting(paymentId, default);
        Assert.Empty(pilot.Snapshot().Postings);
        Assert.Empty(PostedPairs(fake));
        Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);

        // Re-enable posting and verify both references through the mock adapter.
        ApprovedReleaseFlag(pilot, PolicyManager, PolicyManager, Group21, "posting", "enabled");
        await pilot.ProcessPosting(paymentId, default);
        await pilot.ProcessPosting(paymentId, default);
        Assert.Single(PostedPairs(fake));
        Assert.Equal(100, Assert.Single(pilot.Snapshot().Orders).StoredPaidIrr);
        Assert.Equal("pending", pilot.Snapshot().Postings.Single().Delivery?.State);

        // summary disabled holds the summary without any send call.
        ApprovedReleaseFlag(pilot, PolicyManager, PolicyManager, Group12, "summary", "disabled");
        var sends = 0;
        await pilot.DispatchSummary((_, _, _) => { sends++; return Task.FromResult(1L); }, default);
        Assert.Equal(0, sends);
        Assert.Equal("held", pilot.Snapshot().Postings.Single().Delivery?.State);
        Assert.Empty(pilot.Snapshot().Postings.Single().Delivery!.Attempts);
    }

    [Fact]
    public async Task S26ShadowRehearsalRecordsDecisionsWithoutWritesOrSendsAndComparesByReason()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var settings = PostingSettings() with { SummaryRecipients = [Group12] };
        using var pilot = new Pilot(settings, clock, fake, fake);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);

        // Shadow flags are approved by the manager for posting (payer group) and summary (receiver group).
        ApprovedReleaseFlag(pilot, OwnerAccount, PolicyManager, Group21, "posting", "shadow");
        ApprovedReleaseFlag(pilot, OwnerAccount, PolicyManager, Group12, "summary", "shadow");

        await MatchInstruction(pilot, clock, 920, 711);
        var paymentId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1)));
        Assert.Empty(pilot.Snapshot().Postings);
        await pilot.ProcessPosting(paymentId, default);
        await pilot.ProcessPosting(paymentId, default);

        // No financial writes, no documents, no customer sends in shadow.
        var state = pilot.Snapshot();
        Assert.Empty(state.Postings);
        Assert.Equal(0, Assert.Single(state.Orders).StoredPaidIrr);
        Assert.Empty(state.Entries);
        Assert.Empty(PostedPairs(fake));
        var sends = 0;
        Assert.False(await pilot.DispatchSummary((_, _, _) => { sends++; return Task.FromResult(1L); }, default));
        Assert.Equal(0, sends);

        var status = ReleaseJson(pilot.ReleaseStatus(OwnerAccount));
        var shadow = status.GetProperty("shadow");
        Assert.Equal(2, shadow.GetProperty("total").GetInt32());
        var decisions = shadow.GetProperty("decisions").EnumerateArray().ToArray();
        var postingDecision = Assert.Single(decisions, item => item.GetProperty("path").GetString() == "posting");
        Assert.Equal("would_post", postingDecision.GetProperty("output").GetString());
        Assert.Equal("eligible", postingDecision.GetProperty("reason").GetString());
        Assert.Equal("pending", postingDecision.GetProperty("comparison").GetString());
        var summaryDecision = Assert.Single(decisions, item => item.GetProperty("path").GetString() == "summary");
        Assert.Equal("would_send", summaryDecision.GetProperty("output").GetString());
        Assert.Equal("summary_authorized", summaryDecision.GetProperty("reason").GetString());
        Assert.Equal(1, shadow.GetProperty("byPath").GetProperty("posting").GetProperty("total").GetInt32());
        Assert.Equal(1, shadow.GetProperty("byPath").GetProperty("summary").GetProperty("total").GetInt32());

        // Staff compare the human reference by outcome and reason.
        var postingId = postingDecision.GetProperty("id").GetGuid();
        var wrong = ReleaseJson(pilot.CompareShadowDecision(op, postingId, new("hold", "balance_insufficient", "operator-1")));
        Assert.Equal("discrepancy", wrong.GetProperty("comparison").GetString());
        Assert.Equal("operator-1", wrong.GetProperty("discrepancyOwner").GetString());
        var summaryId = summaryDecision.GetProperty("id").GetGuid();
        var matches = ReleaseJson(pilot.CompareShadowDecision(OwnerAccount, summaryId, new("WOULD_SEND", "summary_authorized")));
        Assert.Equal("match", matches.GetProperty("comparison").GetString());
        Assert.Throws<ReleaseConflict>(() => pilot.CompareShadowDecision(OwnerAccount, summaryId, new("would_send", "summary_authorized")));

        // An unexplained discrepancy blocks the go decision and activation.
        Assert.Throws<ReleaseConflict>(() => pilot.RecordReleaseDecision(PolicyManager, new("go", "premature")));
        var postingEnable = RequestReleaseFlag(pilot, PolicyManager, Group21, "posting", "enabled");
        Assert.Throws<ReleaseConflict>(() => pilot.ApproveReleaseFlag(PolicyManager, postingEnable, new("activate too early")));
        Assert.Throws<ScopeDenied>(() => pilot.ResolveShadowDiscrepancy(op, postingId, new("x", "y")));

        // Resolve with an owner and recorded explanation, then record the manager go decision.
        var resolved = ReleaseJson(pilot.ResolveShadowDiscrepancy(PolicyManager, postingId,
            new("operator-1", "human reference used the wrong balance snapshot; shadow reason confirmed")));
        Assert.Equal("explained", resolved.GetProperty("comparison").GetString());
        var go = ReleaseJson(pilot.RecordReleaseDecision(PolicyManager, new("go", "zero unexplained differences")));
        Assert.Equal("go", go.GetProperty("decision").GetString());
        var ready = ReleaseJson(pilot.ReleaseStatus(PolicyManager));
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Equal(0, ready.GetProperty("shadow").GetProperty("unexplained").GetInt32());
        Assert.Equal(1, ready.GetProperty("shadow").GetProperty("matched").GetInt32());
        Assert.Equal(1, ready.GetProperty("shadow").GetProperty("discrepancies").GetInt32());

        // Activation now succeeds and releases the held posting; summary remains shadow and still does not send.
        var active = ReleaseJson(pilot.ApproveReleaseFlag(PolicyManager, postingEnable, new("activate after comparison")));
        Assert.Equal("approved", active.GetProperty("status").GetString());
        await pilot.ProcessPosting(paymentId, default);
        await pilot.ProcessPosting(paymentId, default);
        Assert.Single(PostedPairs(fake));
        Assert.Equal(100, pilot.Snapshot().Orders.Single().StoredPaidIrr);
        var calls = 0;
        Assert.True(await pilot.DispatchSummary((_, _, _) => { calls++; return Task.FromResult(9L); }, default));
        Assert.Equal(0, calls);
        Assert.Equal("held", pilot.Snapshot().Postings.Single().Delivery?.State);
    }

    [Fact]
    public async Task S26StagedDrillPartialPostingNonPaymentStopResumeRollbackKeepsHistory()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        fake.SetCashBalance("21", PolicyDay, 10 * InstructionAmount, []);
        var settings = PostingSettings() with { SummaryRecipients = [Group12] };
        using var pilot = new Pilot(settings, clock, fake, fake);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        pilot.Allow(OwnerAccount, Group12, op.TelegramId, StaffRole.Operator);

        // Payment A: verified then operator non-payment triggers automatic correction.
        await MatchInstruction(pilot, clock, 920, 711);
        var firstId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, tracking: "AB-0001", amount: InstructionAmount)));
        await pilot.ProcessPosting(firstId, default);
        await pilot.ProcessPosting(firstId, default);
        Assert.Single(PostedPairs(fake));
        var firstOrder = pilot.Snapshot().PaymentClaims.Single(item => item.Id == firstId).OrderId;
        Assert.Equal(InstructionAmount, pilot.Snapshot().Orders.Single(order => order.Id == firstOrder).StoredPaidIrr);
        var claim = pilot.Snapshot().PaymentClaims.Single(item => item.Id == firstId);
        var report = new NonPaymentInput(Guid.NewGuid(), "unpaid drill", claim.ReviewVersion, "synthetic bank case");
        Assert.Equal("reported_unpaid", pilot.ReportNonPayment(op, firstId, report).CollectionStatus);
        for (var cycle = 0; cycle < 3; cycle++) await pilot.ProcessPostingQueue(default);
        Assert.Equal(2, PostedPairs(fake).Length);
        Assert.Equal(0, pilot.Snapshot().Orders.Single(order => order.Id == firstOrder).StoredPaidIrr);

        // Payment C: verified with a pending summary delivery.
        await MatchInstruction(pilot, clock, 922, 713);
        var thirdId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 973, 713, 3, tracking: "AB-0003", amount: InstructionAmount)));
        await pilot.ProcessPosting(thirdId, default);
        await pilot.ProcessPosting(thirdId, default);
        Assert.Equal("pending", pilot.Snapshot().Postings.Single(item => item.PaymentId == thirdId).Delivery?.State);

        // Payment B: intentional partial posting after the first reference times out.
        await MatchInstruction(pilot, clock, 921, 712);
        var secondId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 972, 712, 2, tracking: "AB-0002", amount: InstructionAmount)));
        var secondOrder = pilot.Snapshot().PaymentClaims.Single(item => item.Id == secondId).OrderId;
        fake.InjectTimeout(FakeKimiaTimeout.AfterFirstReference);
        await pilot.ProcessPosting(secondId, default);
        Assert.Equal("unknown", pilot.Snapshot().Postings.Single(item => item.PaymentId == secondId).State);
        Assert.Equal(0, pilot.Snapshot().Orders.Single(order => order.Id == secondOrder).StoredPaidIrr);
        Assert.NotNull(fake.Lookup(secondId.ToString("N")).Pair?.RefA);
        var pairsBeforeStop = PostedPairs(fake).Length;
        Assert.Equal(3, pairsBeforeStop);

        // Controlled stop: intake continues; posting and summary stop.
        var stop = ReleaseJson(pilot.StopRelease(OwnerAccount, new("drill: stop posting and summary, keep intake")));
        Assert.Equal("stopped", stop.GetProperty("mode").GetString());
        Assert.True(stop.GetProperty("stopped").GetBoolean());
        var stoppedFingerprint = stop.GetProperty("fingerprint").GetString()!;
        Assert.NotNull(pilot.AddIncoming(Group21, 990, CustomerSender, "text", "synthetic intake while stopped", clock.Now, null, null, "", null));
        await pilot.ProcessPosting(secondId, default);
        var stoppedState = pilot.Snapshot();
        Assert.Equal("partial", stoppedState.Postings.Single(item => item.PaymentId == secondId).State);
        Assert.Equal("release_stopped", stoppedState.Postings.Single(item => item.PaymentId == secondId).Reason);
        Assert.Equal(pairsBeforeStop, PostedPairs(fake).Length);
        Assert.Equal(0, stoppedState.Orders.Single(order => order.Id == secondOrder).StoredPaidIrr);
        var sends = 0;
        await pilot.DispatchSummary((_, _, _) => { sends++; return Task.FromResult(77L); }, default);
        Assert.Equal(0, sends);
        Assert.Equal("held", pilot.Snapshot().Postings.Single(item => item.PaymentId == thirdId).Delivery?.State);

        // Resume requires an in-scope manager and the current reconciliation fingerprint.
        Assert.Throws<ScopeDenied>(() => pilot.ResumeRelease(OwnerAccount, new(stoppedFingerprint, Guid.NewGuid(), "owner cannot resume")));
        Assert.Throws<ReleaseConflict>(() => pilot.ResumeRelease(PolicyManager, new("deadbeef", Guid.NewGuid(), "wrong fingerprint")));
        Assert.Throws<ReleaseConflict>(() => pilot.ResumeRelease(PolicyManager, new(stoppedFingerprint, Guid.Empty, "missing case")));
        var currentFingerprint = ReleaseJson(pilot.ReleaseStatus(PolicyManager)).GetProperty("fingerprint").GetString()!;
        Assert.NotEqual(stoppedFingerprint, currentFingerprint);
        Assert.Throws<ReleaseConflict>(() => pilot.ResumeRelease(PolicyManager, new(stoppedFingerprint, Guid.NewGuid(), "stale fingerprint")));
        var resumed = ReleaseJson(pilot.ResumeRelease(PolicyManager, new(currentFingerprint, Guid.NewGuid(), "reconciled active operations")));
        Assert.Equal("running", resumed.GetProperty("mode").GetString());
        await pilot.ProcessPosting(secondId, default);
        await pilot.ProcessPosting(secondId, default);
        var completed = pilot.Snapshot().Postings.Single(item => item.PaymentId == secondId);
        Assert.Equal("verified", completed.State);
        Assert.Equal(InstructionAmount, pilot.Snapshot().Orders.Single(order => order.Id == secondOrder).StoredPaidIrr);
        Assert.Contains(PostedPairs(fake), pair => pair.OperationKey == secondId.ToString("N"));

        // Payment D stays unposted after the rollback.
        await MatchInstruction(pilot, clock, 923, 714);
        var fourthId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 974, 714, 4, tracking: "AB-0004", amount: 100)));

        var history = pilot.Snapshot();
        var pairsBeforeRollback = PostedPairs(fake).Length;
        Assert.Throws<ScopeDenied>(() => pilot.RollbackRelease(OwnerAccount, new("rollback", "owner", "keep intake")));
        var rollback = ReleaseJson(pilot.RollbackRelease(PolicyManager,
            new("rollback drill", "ops-lead", "keep intake, disable posting and summary, reconcile active operations")));
        Assert.Equal("rolled_back", rollback.GetProperty("mode").GetString());
        Assert.True(rollback.GetProperty("stopped").GetBoolean());

        // Posted history is never erased and the unposted payment stays unposted.
        var after = pilot.Snapshot();
        Assert.Equal(pairsBeforeRollback, PostedPairs(fake).Length);
        Assert.Equal(history.Postings.Where(item => item.State == "verified").Select(item => (item.Key, item.RefA, item.RefB)).ToArray(),
            after.Postings.Where(item => item.State == "verified").Select(item => (item.Key, item.RefA, item.RefB)).ToArray());
        Assert.Equal(history.Orders.Select(order => (order.Id, order.StoredAmountIrr, order.StoredPaidIrr)).ToArray(),
            after.Orders.Select(order => (order.Id, order.StoredAmountIrr, order.StoredPaidIrr)).ToArray());
        await pilot.ProcessPosting(fourthId, default);
        Assert.DoesNotContain(pilot.Snapshot().Postings, item => item.PaymentId == fourthId);
        Assert.NotNull(pilot.AddIncoming(Group21, 991, CustomerSender, "text", "intake during rollback", clock.Now, null, null, "", null));
        var rollbackSends = 0;
        await pilot.DispatchSummary((_, _, _) => { rollbackSends++; return Task.FromResult(88L); }, default);
        Assert.Equal(0, rollbackSends);

        // Decision log records the discrepancies/owners, reconciliation fingerprints and release decision.
        var status = ReleaseJson(pilot.ReleaseStatus(PolicyManager));
        Assert.False(status.GetProperty("ready").GetBoolean());
        var log = status.GetProperty("decisionLog").EnumerateArray().ToArray();
        Assert.Contains(log, item => item.GetProperty("kind").GetString() == "stopped" &&
            item.GetProperty("reason").GetString()!.Contains("drill") && item.GetProperty("fingerprint").GetString()!.Length == 64);
        Assert.Contains(log, item => item.GetProperty("kind").GetString() == "resumed" &&
            item.GetProperty("details").GetString()!.Contains("case="));
        var rolled = Assert.Single(log, item => item.GetProperty("kind").GetString() == "rolled_back");
        Assert.Equal("ops-lead", rolled.GetProperty("owner").GetString());
        Assert.Contains("keep intake", rolled.GetProperty("details").GetString());
        Assert.True(status.GetProperty("counts").GetProperty("verifiedPostings").GetInt32() >= 3);
        Assert.Equal(1, status.GetProperty("counts").GetProperty("nonPaymentReports").GetInt32());
    }

    [Fact]
    public async Task S26ReleaseApiRequiresManagerRoleForApprovalAndDecision()
    {
        using var sandbox = MatchSandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel());
        using var owner = Client(host);
        using var manager = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        manager.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);

        var request = await owner.PostAsJsonAsync("/api/release/flags",
            new { chatId = Group21, stage = "posting", state = "shadow", reason = "api rehearsal shadow" });
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        var id = (await request.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Owner cannot approve or record the manager decision; activation also needs a go decision.
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/release/flags/{id}/approve",
            new { reason = "owner attempt" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/release/flags/{id}/approve",
            new { reason = "manager approves shadow" })).StatusCode);

        var enable = await manager.PostAsJsonAsync("/api/release/flags",
            new { chatId = Group21, stage = "posting", state = "enabled", reason = "activate" });
        var enableId = (await enable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await manager.PostAsJsonAsync($"/api/release/flags/{enableId}/approve",
            new { reason = "no go decision yet" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/release/decisions",
            new { decision = "go", reason = "owner cannot decide" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync("/api/release/decisions",
            new { decision = "go", reason = "synthetic go" })).StatusCode);
        var status = await manager.GetFromJsonAsync<JsonElement>("/api/release/status");
        Assert.Equal("running", status.GetProperty("mode").GetString());
        Assert.Equal(1, status.GetProperty("pendingApprovals").GetInt32());
    }
}
