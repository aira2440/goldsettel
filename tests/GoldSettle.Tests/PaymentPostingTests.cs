using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    private static PilotSettings PostingSettings() => LoadPolicySettings() with { MockPostingEnabled = true };

    private static async Task PostingInstruction(Pilot pilot, TestClock clock, long amount)
    {
        AddAllocationRequest(pilot, clock, 920, amount);
        var plan = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
        await pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(plan), default);
        pilot.QueueInstruction(OwnerAccount, 1);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(711L), default));
    }

    private static ReviewItem MatchForPosting(Pilot pilot, ReviewItem review) =>
        ActMatch(pilot, ActMatch(pilot, review, "claim"), "recheck");

    private static Guid PostingId(ReviewItem review) => Assert.IsType<Guid>(review.Match?.PaymentId);
    private static KimiaDocumentPair[] PostedPairs(FakeKimia fake) => fake.GetChanges(0).Items.Select(change => change.Pair)
        .OfType<KimiaDocumentPair>().ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S18AppTelegramDuplicateAndLaterBankSuccessCountOnePair(bool paya)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        using var pilot = new Pilot(PostingSettings(), clock, fake, adapter);
        await MatchInstruction(pilot, clock, 920, 711);
        S25Evidence("before_pending_receipts", pilot, fake);
        var method = paya ? "PAYA" : "SATNA";
        var tracking = paya ? "AB-0007" : "04";
        var app = await MatchReceipt(pilot, 971, 711, 1, method: method, tracking: tracking, app: true, instruction: "GS-1");
        var telegram = await MatchReceipt(pilot, 972, 711, 1, method: method, tracking: tracking);
        var id = PostingId(MatchForPosting(pilot, app));
        Assert.Equal(id, PostingId(MatchForPosting(pilot, telegram)));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => pilot.ProcessPosting(id, default))));
        Assert.Equal("واریزکنندهٔ مصنوعی", telegram.OriginalDepositor);
        Assert.NotEqual(SyntheticOwner, telegram.OriginalDepositor);
        var confirmed = await MatchReceipt(pilot, 973, 711, 1, method: method, tracking: tracking, status: "success");
        Assert.Equal(id, PostingId(MatchForPosting(pilot, confirmed)));
        await pilot.ProcessPostingQueue(default);
        var state = pilot.Snapshot();
        var pair = Assert.Single(PostedPairs(fake));
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(id.ToString("N"), pair.OperationKey);
        foreach (var profile in state.CustomerProfiles.Where(x=>x.KimiaCode is "12" or "21"))
        {
            var totals=JsonSerializer.SerializeToElement(await pilot.CustomerBalances(OwnerAccount,profile.Id,PolicyDay,default));
            Assert.Equal("0",totals.GetProperty("pendingIrr").GetString());
            Assert.Equal("100",totals.GetProperty("verifiedIrr").GetString());
            var history=JsonSerializer.SerializeToElement(pilot.CustomerHistory(OwnerAccount,profile.Id,new()));
            Assert.Contains(history.GetProperty("items").EnumerateArray(),r=>r.GetProperty("Kind").GetString()=="document");
        }
        Assert.Equal(100, state.Orders.Single().StoredPaidIrr);
        Assert.Equal(100, state.Allocations.Single().Shares.Single().Verified!.Single().AmountIrr);
        Assert.Equal("pending_credited", state.PaymentClaims.Single().BankStatus);
        Assert.Equal(3, state.Messages.Count(row => row.ReceiptReadings?.Length > 0));
        Assert.Equal(("21", "12"), (pair.Payer, pair.Receiver));
        Assert.Equal(SyntheticOwner, state.ReceiveRequests.Single().Accounts.Single().ActualOwner);
        var summary = Assert.IsType<PostingSummary>(pilot.PostingSummaryFor(id, Group12));
        Assert.Null(pilot.PostingSummaryFor(id, Group21));
        Assert.Equal(tracking, summary.Identifier);
        Assert.Equal("credited_pending_bank_collection", summary.Status);
        Assert.Equal(8, JsonSerializer.SerializeToElement(summary).EnumerateObject().Count());
        Assert.Empty(state.Entries);
        S25Evidence("after_bank_success_replay", pilot, fake);
    }

    [Fact]
    public async Task S18PageThreeOutstandingAndPageTwelveTurnover()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        const long total = 800 * MillionToman;
        fake.SetCashBalance("21", PolicyDay, total, []);
        using var pilot = new Pilot(PostingSettings(), clock, fake, fake);
        await PostingInstruction(pilot, clock, total);
        S25Evidence("before_partial_payments", pilot, fake);
        var receipts = new[] { (300 * MillionToman, "AB-0007"), (500 * MillionToman, "AB-0008") };
        long posted = 0;
        for (var index = 0; index < receipts.Length; index++)
        {
            var (amount, tracking) = receipts[index];
            var reviewed = MatchForPosting(pilot, await MatchReceipt(pilot, 971 + index, 711, index + 1,
                tracking: tracking, amount: amount));
            var id = PostingId(reviewed);
            await pilot.ProcessPosting(id, default);
            Assert.Null(pilot.PostingSummaryFor(id, Group12));
            await pilot.ProcessPosting(id, default);
            await pilot.ProcessPosting(id, default);
            posted += amount;
            var order = Assert.Single(pilot.Snapshot().Orders);
            Assert.Equal(posted, order.StoredPaidIrr);
            var view = Assert.Single(pilot.Queue(OwnerAccount, AllReviews).Single(item => item.MessageId == reviewed.MessageId).Postings!);
            Assert.Equal((total - posted).ToString(), view.OpenIrr);
            Assert.Equal("unknown", view.CollectionStatus);
            S25Evidence($"after_partial_payment_{index + 1}", pilot, fake);
        }
        var pairs = PostedPairs(fake);
        Assert.Equal(2, pairs.Length);
        Assert.Equal(500 * MillionToman, Assert.Single(pairs, pair => pair.AmountIrr == 500 * MillionToman).AmountIrr);
        Assert.Equal(4, pairs.SelectMany(pair => new[] { pair.RefA, pair.RefB }).Distinct().Count());
    }

    [Theory]
    [InlineData((int)FakeKimiaTimeout.AfterFirstReference)]
    [InlineData((int)FakeKimiaTimeout.AfterCommit)]
    [InlineData((int)FakeKimiaTimeout.BeforeCommit)]
    public async Task S18CrashRecoversOnlyMissingExternalReferences(int faultValue)
    {
        var fault = (FakeKimiaTimeout)faultValue;
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        var settings = PostingSettings();
        Guid id;
        string? firstRef;
        using (var original = new FakeKimia(sandbox.DataPath, "S18", clock))
        using (var pilot = new Pilot(settings, clock, original, original))
        {
            original.SetCashBalance("21", PolicyDay, 3 * InstructionAmount, []);
            await MatchInstruction(pilot, clock, 920, 711);
            id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount)));
            S25Evidence("before_adapter_timeout", pilot, original);
            original.InjectTimeout(fault);
            await pilot.ProcessPosting(id, default);
            Assert.Equal("unknown", pilot.Snapshot().Postings.Single().State);
            Assert.Equal(0, pilot.Snapshot().Orders.Single().StoredPaidIrr);
            Assert.Empty(RuntimeStore.PostingOutbox(pilot.Snapshot()));
            firstRef = original.Lookup(id.ToString("N")).Pair?.RefA;
            S25Evidence("after_adapter_timeout", pilot, original);
        }
        using var restartedFake = new FakeKimia(sandbox.DataPath, "S18", clock, requireExistingJournal: true);
        var adapter = new PostingProbe(restartedFake);
        using var restarted = new Pilot(settings, clock, restartedFake, adapter);
        await restarted.ProcessPosting(id, default);
        if (fault == FakeKimiaTimeout.AfterFirstReference)
        {
            Assert.Equal(firstRef, restarted.Snapshot().Postings.Single().RefA);
            Assert.Equal("partial", restarted.Snapshot().Postings.Single().State);
            Assert.Equal(0, restarted.Snapshot().Orders.Single().StoredPaidIrr);
            Assert.Empty(RuntimeStore.PostingOutbox(restarted.Snapshot()));
        }
        await restarted.ProcessPosting(id, default);
        Assert.Equal(fault == FakeKimiaTimeout.AfterFirstReference ? 1 : 0, adapter.Completions);
        Assert.Equal(fault == FakeKimiaTimeout.BeforeCommit ? 1 : 0, adapter.Submissions);
        Assert.StartsWith("lookup:", adapter.Calls[0]);
        var pair = Assert.Single(PostedPairs(restartedFake));
        Assert.Equal(firstRef ?? pair.RefA, pair.RefA);
        Assert.Equal(InstructionAmount, restarted.Snapshot().Orders.Single().StoredPaidIrr);
        Assert.Single(RuntimeStore.PostingOutbox(restarted.Snapshot()));
        var payment = restarted.Snapshot().Postings.Single();
        Assert.Equal((pair.RefA, pair.RefB, "verified"), (payment.RefA, payment.RefB, payment.State));
        S25Evidence("after_adapter_restart", restarted, restartedFake);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("wrong_party")]
    [InlineData("wrong_amount")]
    [InlineData("unreadable")]
    public async Task S18UncertainAndMismatchedReadbackLeaveFullHold(string fault)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        using var pilot = new Pilot(PostingSettings(), clock, fake, adapter);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount));
        var id = PostingId(item);
        fake.InjectTimeout(FakeKimiaTimeout.AfterCommit);
        await pilot.ProcessPosting(id, default);
        var pair = Assert.Single(PostedPairs(fake));
        switch (fault)
        {
            case "unknown": adapter.Read = _ => new(KimiaOutcome.Unknown); break;
            case "wrong_party": adapter.Read = _ => new(KimiaOutcome.VerifiedPair, pair with { Payer = "0011" }); break;
            case "wrong_amount": adapter.Read = _ => new(KimiaOutcome.VerifiedPair, pair with { AmountIrr = 1 }); break;
            case "unreadable": adapter.ReadRef = reference => reference == pair.RefB ? new(KimiaOutcome.Unknown) : fake.LookupReference(reference); break;
        }
        for (var cycle = 0; cycle < 3; cycle++) await pilot.ProcessPosting(id, default);
        var snapshot = pilot.Snapshot();
        Assert.Equal(fault == "unknown" ? "unknown" : "correctiveReview", snapshot.Postings.Single().State);
        Assert.Equal(0, snapshot.Orders.Single().StoredPaidIrr);
        Assert.Null(snapshot.Allocations.Single().Shares.Single().Verified);
        Assert.Empty(RuntimeStore.PostingOutbox(snapshot));
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(0, adapter.Completions);
        Assert.Single(PostedPairs(fake));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("balance")]
    [InlineData("evidence")]
    public async Task S18PartialRecoveryRevalidatesStopBalanceAndEvidence(string change)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        using var pilot = new Pilot(PostingSettings(), clock, fake, adapter);
        await MatchInstruction(pilot, clock, 920, 711);
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount)));
        fake.InjectTimeout(FakeKimiaTimeout.AfterFirstReference);
        await pilot.ProcessPosting(id, default);
        switch (change)
        {
            case "stop":
                SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
                Assert.NotNull(pilot.AddIncoming(Group21, 977, CustomerSender, "text", "synthetic intake", clock.Now, null, null, "", null));
                break;
            case "balance": fake.SetCashBalance("21", PolicyDay, 0); break;
            case "evidence": Assert.True(pilot.MarkEdited(Group21, 971, CustomerSender, evidence: "synthetic")); break;
        }

        await pilot.ProcessPosting(id, default);
        var state = pilot.Snapshot();
        Assert.Equal("partial", state.Postings.Single().State);
        Assert.Empty(RuntimeStore.PostingOutbox(state));
        Assert.Equal(0, state.Orders.Single().StoredPaidIrr);
        Assert.NotNull(state.Postings.Single().RefA);
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(0, adapter.Completions);
        Assert.Empty(PostedPairs(fake));
        if (change == "evidence")
        {
            Assert.False(state.PaymentClaims.Single().Invalidation!.CapacityReleased);
            return;
        }

        if (change == "stop") SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyResume));
        else fake.SetCashBalance("21", PolicyDay, InstructionAmount, []);
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(1, adapter.Completions);
        Assert.Single(PostedPairs(fake));
        Assert.Single(RuntimeStore.PostingOutbox(pilot.Snapshot()));
    }

    [Fact]
    public async Task S18OnlyApprovedOrdinaryPostsAndSplitReportStartsCorrection()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        fake.SetCashBalance("21", PolicyDay, SplitOrdinary, []);
        var op = ReceiveOperators()[0];
        using var pilot = new Pilot(SplitSettings(Owner) with { MockPostingEnabled = true }, clock, fake, fake);
        await SplitInstruction(pilot, clock);
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        var receipt = await SplitReceipt(pilot);
        var proposed = pilot.ProposeSplit(OwnerAccount, receipt.MessageId, SuggestSplit(receipt));
        await pilot.ProcessPosting(proposed.PaymentId, default);
        Assert.Empty(pilot.Snapshot().Postings);
        var approved = pilot.ChangeSplit(OwnerAccount, proposed.PaymentId, DecideSplit(proposed));
        await pilot.ProcessPosting(approved.Surplus!.Id, default);
        await pilot.ProcessPosting(proposed.PaymentId, default);
        await pilot.ProcessPosting(proposed.PaymentId, default);
        var pair = Assert.Single(PostedPairs(fake));
        Assert.Equal(SplitOrdinary, pair.AmountIrr);
        Assert.Equal(approved.Ordinary!.Id, pilot.Snapshot().Postings.Single().PortionId);
        pilot.ChangeSplit(op, approved.PaymentId, DecideSplit(approved, "report_non_payment"));
        Assert.Null(pilot.PostingSummaryFor(approved.PaymentId, Group12));
        var job = Assert.Single(pilot.Snapshot().Postings, operation => operation.OriginalKey == pair.OperationKey);
        Assert.Equal("ready", job.State);
        await pilot.ProcessPosting(proposed.PaymentId, default);
        await pilot.ProcessPosting(proposed.PaymentId, default);
        Assert.Equal(0, pilot.Snapshot().Orders.Single().StoredPaidIrr);
        Assert.Equal(2, PostedPairs(fake).Length);
        Assert.Equal("held", RuntimeStore.PostingOutbox(pilot.Snapshot()).Single().Status);
    }

    [Fact]
    public async Task S18LargeAmountNeedsNoGeneralCeilingAndStopRetainsClaim()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        const long large = 2100 * MillionToman;
        fake.SetCashBalance("21", PolicyDay, large, []);
        using var pilot = new Pilot(PostingSettings(), clock, fake, fake);
        await PostingInstruction(pilot, clock, large);
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: large)));
        var stop = Rule(clock, PolicyAction.StopPosting) with { ExpiresAt = clock.Now.AddSeconds(1) };
        SetPolicy(pilot, stop);
        await pilot.ProcessPosting(id, default);
        Assert.Equal("posting_stopped", pilot.Snapshot().Postings.Single().Reason);
        Assert.Empty(PostedPairs(fake));
        clock.Now = stop.ExpiresAt!.Value.AddSeconds(1);
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        Assert.Equal(large, Assert.Single(PostedPairs(fake)).AmountIrr);
        Assert.Equal(large, pilot.Snapshot().Orders.Single().StoredPaidIrr);
    }

    [Fact]
    public async Task S18V11UpgradeAtomicCorrectionAndRollbackPreserveNetAndHistory()
    {
        using var sandbox = MatchSandbox();
        using var postgres = new StageTests.StageSandbox();
        sandbox.Activate(postgres.Connection);
        var clock = PolicyClock();
        var settings = PostingSettings();
        using (var mock = new FakeKimia(sandbox.DataPath, "S13", clock))
            mock.SetCashBalance("21", PolicyDay, InstructionAmount, []);
        var provider = new PolicyFakeBalances(settings, clock);
        var op = ReceiveOperators()[0];
        Guid id;
        using (var seed = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(seed, clock, 920, 711);
            seed.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            id = PostingId(MatchForPosting(seed, await MatchReceipt(seed, 971, 711, 1, amount: InstructionAmount)));
        }
        using (var db = new StoreDb(postgres.Connection))
            db.Database.ExecuteSqlRaw("""UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 11;""");
        using (var pilot = new Pilot(settings, clock, provider, provider))
        {
            await pilot.ProcessPosting(id, default);
            using (var before = new StoreDb(postgres.Connection))
            {
                Assert.Equal(RuntimeStore.CurrentSchemaVersion, before.Checkpoints.Single().SchemaVersion);
                Assert.Equal(2, before.Inbox.Count());
                Assert.Equal(0, before.Orders.Single().PaidIrr);
                Assert.DoesNotContain(before.Outbox, item => item.BusinessKey.StartsWith("payment:"));
            }
            await pilot.ProcessPosting(id, default);
            using (var verified = new StoreDb(postgres.Connection))
            {
                Assert.Equal(InstructionAmount, verified.Orders.Single().PaidIrr);
                Assert.Single(verified.Outbox.Where(item => item.BusinessKey.StartsWith("payment:")));
                Assert.Empty(verified.Entries);
            }

            var report = new NonPaymentInput(Guid.NewGuid(), "synthetic non-payment", pilot.Snapshot().PaymentClaims.Single().ReviewVersion, "bank case");
            Assert.Throws<ScopeDenied>(() => pilot.ReportNonPayment(OwnerAccount, id, report));
            Assert.Equal("ready", pilot.ReportNonPayment(op, id, report).CorrectionState);
            Assert.Equal("ready", pilot.ReportNonPayment(op, id, report).CorrectionState);
            Assert.Throws<ReviewConflict>(() => pilot.ReportNonPayment(op, id, report with { Key = Guid.NewGuid() }));
            Assert.Equal(InstructionAmount, pilot.Snapshot().Orders.Single().StoredPaidIrr);
        }

        var recovery = Path.Combine(postgres.Root, "s18-recovery");
        using (var pilot = new Pilot(settings, clock, provider, provider))
        {
            var adapter = Assert.IsType<PolicyFakeBalances>(provider);
            var original = pilot.Snapshot().Postings.Single(item => item.OriginalKey is null);
            var correction = pilot.Snapshot().Postings.Single(item => item.OriginalKey == original.Key);
            Assert.Single(pilot.Snapshot().NonPaymentReports);
            await pilot.ProcessPosting(id, default);
            Assert.Equal(InstructionAmount, pilot.Snapshot().Orders.Single().StoredPaidIrr);
            Assert.Equal(original.Key, adapter.Lookup(correction.Key).Pair?.OriginalKey);
            await pilot.ProcessPosting(id, default);
            await pilot.ProcessPosting(id, default);
            Assert.Equal(0, pilot.Snapshot().Orders.Single().StoredPaidIrr);
            using (var reconciled = new StoreDb(postgres.Connection))
            {
                Assert.Equal(0, reconciled.Orders.Single().PaidIrr);
                Assert.Equal("held", reconciled.Outbox.Single(item => item.BusinessKey.StartsWith("payment:")).Status);
            }
            pilot.RollbackTo(recovery);
        }
        using var restored = new Pilot(settings with { StoreConnection = null, DataPath = recovery, MockPostingEnabled = false }, clock);
        Assert.Equal(0, restored.Snapshot().Orders.Single().StoredPaidIrr);
        Assert.Equal(2, restored.Snapshot().Postings.Count(item => item.State == "verified"));
        var history = Assert.Single(restored.Snapshot().Allocations.Single().Shares.Single().Verified!);
        Assert.NotNull(history.CorrectionKey);
        Assert.Equal(InstructionAmount, history.AmountIrr);
        Assert.Null(restored.PostingSummaryFor(id, Group12));
        using var journal = new FakeKimia(sandbox.DataPath, "S13", clock, requireExistingJournal: true);
        Assert.Equal(2, PostedPairs(journal).Length);
    }

    [Fact]
    public async Task S18UnknownCorrectionRetainsNetUntilAuthoritativeReadback()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        using var pilot = new Pilot(PostingSettings(), clock, fake, adapter);
        await MatchInstruction(pilot, clock, 920, 711);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount)));
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        pilot.ReportNonPayment(op, id, new(Guid.NewGuid(), "synthetic", pilot.Snapshot().PaymentClaims.Single().ReviewVersion, "bank case"));
        fake.InjectTimeout(FakeKimiaTimeout.AfterCommit);
        await pilot.ProcessPosting(id, default);
        adapter.Read = _ => new(KimiaOutcome.Unknown);
        await pilot.ProcessPosting(id, default);
        var held = pilot.Snapshot();
        Assert.Equal("unknown", held.Postings.Single(item => item.OriginalKey is not null).State);
        Assert.Equal(InstructionAmount, held.Orders.Single().StoredPaidIrr);
        Assert.Null(held.Allocations.Single().Shares.Single().Verified!.Single().CorrectionKey);
        Assert.Equal(2, PostedPairs(fake).Length);
        Assert.Equal(1, adapter.Corrections);
        Assert.Equal("held", RuntimeStore.PostingOutbox(held).Single().Status);
        adapter.Read = null;
        await pilot.ProcessPosting(id, default);
        Assert.Equal(0, pilot.Snapshot().Orders.Single().StoredPaidIrr);
        Assert.Equal(1, adapter.Corrections);
        Assert.Equal(2, PostedPairs(fake).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S23UnverifiableCorrectionStaysLockedWithoutAnotherWrite(bool conflict)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        using var pilot = new Pilot(PostingSettings(), clock, fake, adapter);
        await MatchInstruction(pilot, clock, 920, 711);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        var matched = MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount));
        var id = PostingId(matched);
        await pilot.ProcessPosting(id, default);
        await pilot.ProcessPosting(id, default);
        var before = pilot.Snapshot();
        var original = Assert.Single(PostedPairs(fake));
        var reportKey = Guid.NewGuid();
        pilot.ReportNonPayment(op, id, new(reportKey, "synthetic", before.PaymentClaims.Single().ReviewVersion, "bank case"));

        // An unavailable or unsupported correction cannot provide authoritative
        // absence. The test maps that uncertainty to the existing Unknown port outcome.
        var unavailable = new KimiaResult(conflict ? KimiaOutcome.Conflict : KimiaOutcome.Unknown);
        adapter.CorrectOperation = (_, _) => unavailable;
        await pilot.ProcessPosting(id, default);
        var correction = Assert.Single(pilot.Snapshot().Postings, item => item.OriginalKey == original.OperationKey);
        Assert.NotEqual(original.OperationKey, correction.Key);
        adapter.Read = key => key == correction.Key ? unavailable : fake.Lookup(key);
        for (var cycle = 0; cycle < 3; cycle++)
            await pilot.ProcessPosting(id, default);

        var held = pilot.Snapshot();
        var pending = Assert.Single(held.Postings, item => item.OriginalKey is not null);
        Assert.Equal((correction.Key, "unknown", "lookup_unresolved"), (pending.Key, pending.State, pending.Reason));
        Assert.Equal(before.Orders.Single().StoredPaidIrr, held.Orders.Single().StoredPaidIrr);
        Assert.Null(held.Allocations.Single().Shares.Single().Verified!.Single().CorrectionKey);
        Assert.Single(held.NonPaymentReports);
        Assert.Equal("held", Assert.Single(RuntimeStore.PostingOutbox(held)).Status);
        Assert.Equal(original, Assert.Single(PostedPairs(fake)));
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(1, adapter.Corrections);
        Assert.Equal(0, adapter.Completions);
    }

    [Fact]
    public async Task S18FailedLocalCommitRecoversVerifiedExternalPairWithoutNewWriteEvenWhileStopped()
    {
        using var sandbox = MatchSandbox();
        using var postgres = new StageTests.StageSandbox();
        sandbox.Activate(postgres.Connection);
        var clock = PolicyClock();
        var settings = PostingSettings();
        using var fake = InstructionBalances(sandbox, clock);
        var adapter = new PostingProbe(fake);
        Guid id;
        using (var pilot = new Pilot(settings, clock, fake, adapter))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount)));
            await pilot.ProcessPosting(id, default);
            using (var db = new StoreDb(postgres.Connection))
            {
                db.Database.ExecuteSqlRaw("""
                    ALTER TABLE goldsettle."Orders" ADD CONSTRAINT s18_test_block_paid CHECK ("PaidIrr" = 0);
                    """);
            }
            await Assert.ThrowsAsync<IOException>(() => pilot.ProcessPosting(id, default));
            using var afterFailure = new StoreDb(postgres.Connection);
            Assert.Equal(0, afterFailure.Orders.Single().PaidIrr);
            Assert.DoesNotContain(afterFailure.Outbox, item => item.BusinessKey.StartsWith("payment:"));
            Assert.Single(PostedPairs(fake));
            Assert.Equal("submitted", pilot.Snapshot().Postings.Single().State);
            afterFailure.Database.ExecuteSqlRaw("""ALTER TABLE goldsettle."Orders" DROP CONSTRAINT s18_test_block_paid;""");
        }
        using var restarted = new Pilot(settings, clock, fake, adapter);
        SetPolicy(restarted, Emergency(clock, PolicyAction.EmergencyStop));
        await restarted.ProcessPosting(id, default);
        await restarted.ProcessPosting(id, default);
        Assert.Single(PostedPairs(fake));
        Assert.Equal(1, adapter.Submissions);
        Assert.Equal(InstructionAmount, restarted.Snapshot().Orders.Single().StoredPaidIrr);
        Assert.Single(RuntimeStore.PostingOutbox(restarted.Snapshot()));
        Assert.Null(restarted.PostingSummaryFor(id, Group12));
    }

    [Fact]
    public async Task S18RuntimeApiLegacyDeliveryDeniedAndScopedPostingVisible()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        var settings = PostingSettings();
        using (var fake = new FakeKimia(sandbox.DataPath, "S13", clock))
            fake.SetCashBalance("21", PolicyDay, InstructionAmount, []);
        var provider = new PolicyFakeBalances(settings, clock);
        Guid id;
        using (var seed = new Pilot(settings, clock, provider, provider))
        {
            await MatchInstruction(seed, clock, 920, 711);
            id = PostingId(MatchForPosting(seed, await MatchReceipt(seed, 971, 711, 1, amount: InstructionAmount)));
            await seed.ProcessPosting(id, default);
            await seed.ProcessPosting(id, default);
        }

        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var client = Client(host);
        Assert.Same(host.Services.GetRequiredService<IKimiaLookup>(), host.Services.GetRequiredService<IKimiaPosting>());
        var item = Assert.Single(await Queue(client), item => item.Postings?.Any(operation => operation.PaymentId == id) == true);
        Assert.Equal("verified", Assert.Single(item.Postings!).State);
        Assert.Equal("booked", item.Booking);
        using var delivery = await client.PostAsJsonAsync("/api/deliver", new { item.MessageId });
        Assert.Equal(HttpStatusCode.Conflict, delivery.StatusCode);
        using var report = await client.PostAsJsonAsync($"/api/payments/{id}/non-payment", new NonPaymentInput(Guid.NewGuid(), "synthetic", 1, "bank case"));
        Assert.Equal(HttpStatusCode.Forbidden, report.StatusCode);
        var state = (await State(client)).GetProperty("state");
        Assert.False(state.TryGetProperty("postings", out _));
        Assert.Empty(state.GetProperty("entries").EnumerateArray());
    }

    private sealed class PostingProbe(FakeKimia fake) : IKimiaPosting
    {
        internal Func<string, KimiaResult>? Read { get; set; }
        internal Func<string, KimiaResult>? ReadRef { get; set; }
        internal Func<string, string, KimiaResult>? CorrectOperation { get; set; }
        internal List<string> Calls { get; } = [];
        internal int Submissions;
        internal int Completions;
        internal int Corrections;

        public KimiaResult Lookup(string key)
        {
            Calls.Add("lookup:" + key);
            return Read?.Invoke(key) ?? fake.Lookup(key);
        }
        public KimiaResult LookupReference(string reference) => ReadRef?.Invoke(reference) ?? fake.LookupReference(reference);
        public KimiaResult Submit(string key, long amount, string payer, string receiver)
        {
            Submissions++;
            Assert.Equal("lookup:" + key, Calls[^1]);
            Calls.Add("submit:" + key);
            return fake.Submit(key, amount, payer, receiver);
        }
        public KimiaResult Complete(KimiaDocumentPair partial)
        {
            Completions++;
            Assert.Equal("lookup:" + partial.OperationKey, Calls[^1]);
            Calls.Add("complete:" + partial.OperationKey);
            return fake.Complete(partial);
        }
        public KimiaResult Correct(string key, string original)
        {
            Corrections++;
            Assert.Equal("lookup:" + key, Calls[^1]);
            Calls.Add("correct:" + key);
            return CorrectOperation?.Invoke(key, original) ?? fake.Correct(key, original);
        }
    }
}
