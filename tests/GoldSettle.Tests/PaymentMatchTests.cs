using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly PaymentMatchingSettings MatchPolicy = new(true, "synthetic-1",
        [
            new("Test A", "PAYA", "transfer", "v2", "tracking", "tracking", "AB-[0-9]{4}"),
            new("Test A", "SATNA", "transfer", "v2", "tracking", "tracking", "[0-9]{2}"),
            new("Test B", "SATNA", "transfer", "v2", "tracking", "tracking", "[0-9]{2}"),
            new("Test A", "OTHER", "transfer", "v2", "tracking", "tracking", "AB-[0-9]{4}")
        ]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S17ExactAppAndTelegramCopiesShareOneDurableClaim(bool appFirst)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, seed: 1, app: appFirst, instruction: appFirst ? "GS-1" : null);
            var second = await MatchReceipt(pilot, 972, 711, seed: 1, app: !appFirst);
            first = ActMatch(pilot, first, "claim");
            second = ActMatch(pilot, second, "claim");
            // Start the competing requests in reverse arrival order. The later upload
            // can be held pending evidence until its earlier exact copy is claimed.
            var results = await Task.WhenAll(Task.Run(() => ActMatch(pilot, second, "recheck")),
                Task.Run(() => ActMatch(pilot, first, "recheck")));
            var accepted = results[1];
            id = Assert.IsType<Guid>(accepted.Match!.PaymentId);
            Assert.Equal("matched", accepted.Status);
            Assert.Equal("AB-0007", accepted.Tracking);
            Assert.Equal("pending_credited", accepted.Match.BankStatus);
            Assert.Equal("unknown", accepted.Match.CollectionStatus);
            var duplicate = results[0].Status == "duplicate_payment" ? results[0] : ActMatch(pilot, results[0], "recheck");
            Assert.Equal("duplicate_payment", duplicate.Status);
            Assert.Equal(id, duplicate.Match!.PaymentId);
            Assert.Equal(first.MessageId, duplicate.Match.Comparison!.MessageId);
            Assert.Equal(2, pilot.Snapshot().Messages.Count(message => message.ReceiptReadings?.Length > 0));
            Assert.Equal(id, Assert.Single(pilot.Snapshot().PaymentClaims).Id);
            Assert.Empty(pilot.Snapshot().Entries);
            Assert.Equal(0, Assert.Single(pilot.Snapshot().Orders).Paid);
            Assert.DoesNotContain(mock.GetChanges(0).Items, change => change.Pair is not null);
        }
        using (var restarted = new Pilot(settings, clock, mock))
            Assert.Equal(id, restarted.CurrentPaymentClaim(id)?.Id);
        using var held = new Pilot(settings with { PaymentMatching = new() }, clock, mock);
        Assert.Null(held.CurrentPaymentClaim(id));
        Assert.Equal(id, Assert.Single(held.Snapshot().PaymentClaims).Id);
    }

    [Fact]
    public async Task S17BankScopedShortCodeDoesNotRejectButChangedRequestCannotReuseTransfer()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        await MatchInstruction(pilot, clock, 921, 712);
        await MatchInstruction(pilot, clock, 922, 713);
        var a = await MatchReceipt(pilot, 971, 711, 1, "Test A", "SATNA", "04");
        var b = await MatchReceipt(pilot, 972, 712, 2, "Test B", "SATNA", "04");
        var crossRequest = await MatchReceipt(pilot, 973, 713, 9, "Test A", "SATNA", "04");
        a = ActMatch(pilot, ActMatch(pilot, a, "claim"), "recheck");
        b = ActMatch(pilot, ActMatch(pilot, b, "claim"), "recheck");
        crossRequest = ActMatch(pilot, ActMatch(pilot, crossRequest, "claim"), "recheck");
        Assert.Equal("matched", a.Status);
        Assert.Equal("matched", b.Status);
        Assert.Equal("pending_credited", b.Match!.BankStatus);
        Assert.Equal("unknown", b.Match.CollectionStatus);
        Assert.NotEqual(a.Match!.PaymentId, b.Match.PaymentId);
        Assert.Equal("possible_duplicate", Assert.Single(crossRequest.Match!.Reasons));
        Assert.Equal(a.MessageId, crossRequest.Match.Comparison?.MessageId);
        Assert.Equal(2, pilot.Snapshot().PaymentClaims.Count);
    }

    [Theory]
    [InlineData("PAYA", "pending", "AB-00", "incomplete", "identifier")]
    [InlineData("PAYA", "pending", "AB-00??", "incomplete", "identifier")]
    [InlineData("PAYA", "pending", null, "incomplete", "identifier")]
    [InlineData("OTHER", "pending", "AB-0007", "bank_status", null)]
    [InlineData("PAYA", "failed", "AB-0007", "bank_status", null)]
    [InlineData("PAYA", "unknown", "AB-0007", "bank_status", null)]
    public async Task S17IncompleteIdentifiersAndIneligibleStatusNeverClaim(string method, string status,
        string? tracking, string reason, string? missing)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, method: method, tracking: tracking, status: status);
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal(reason, Assert.Single(item.Match!.Reasons));
        S25Evidence("after_ineligible_receipt", pilot, mock);
        if (missing is not null) Assert.Contains(missing, item.Match.Missing);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
    }

    [Fact]
    public async Task S17ManualNameAndConflictingAccountOwnerRerunAllChecks()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, depositor: null, owner: "صاحب حساب دیگری");
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Contains("depositor", item.Match!.Missing);
        S25Evidence("before_depositor_completion", pilot, mock);
        item = ActMatch(pilot, item, "save_field", "depositor", "نام واریزکنندهٔ مصنوعی");
        Assert.Contains("depositor", item.Match!.Missing);
        item = ActMatch(pilot, item, "confirm_depositor", value: "نام واریزکنندهٔ مصنوعی");
        Assert.Equal("allocation_required", Assert.Single(item.Match!.Reasons));
        item = ActMatch(pilot, item, "save_field", "accountOwner", SyntheticOwner);
        Assert.Empty(item.Match!.Reasons);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
        item = ActMatch(pilot, item, "recheck");
        var id = Assert.IsType<Guid>(item.Match!.PaymentId);
        Assert.NotNull(pilot.CurrentPaymentClaim(id));
        Assert.Null(item.OriginalDepositor);
        Assert.Empty(PostedPairs(mock));
        S25Evidence("after_validated_depositor", pilot, mock);
        item = ActMatch(pilot, item, "save_field", "tracking", "AB-0008", "tracking");
        Assert.Equal("claim_evidence_changed", Assert.Single(item.Match!.Reasons));
        Assert.Null(pilot.CurrentPaymentClaim(id));
    }

    [Fact]
    public async Task S17OnlyApprovedCompleteSubstituteOnThisSlipAndRevisionIsAccepted()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var a = await MatchReceipt(pilot, 971, 711, 1, tracking: null, form: "unmapped", reference: "001234");
        var b = await MatchReceipt(pilot, 972, 711, 2, app: true, instruction: "GS-1",
            tracking: null, form: "unmapped", reference: "001234");
        var mapped = await MatchReceipt(pilot, 973, 711, 3, tracking: null, reference: "001234");
        a = ActMatch(pilot, a, "claim");
        b = ActMatch(pilot, b, "claim");
        mapped = ActMatch(pilot, mapped, "claim");
        Assert.Throws<PilotException>(() => ActMatch(pilot, mapped, "approve_substitute", "reference", "001234", "bank_reference"));
        Assert.Throws<PilotException>(() => ActMatch(pilot, a, "approve_substitute", "reference", "00123?", "bank_reference"));
        S25Evidence("before_substitute_approval", pilot, mock);
        a = ActMatch(pilot, a, "approve_substitute", "reference", "001234", "bank_reference");
        Assert.Equal("001234", a.Match!.Identifier);
        Assert.Equal("reference", a.Match.IdentifierLabel);
        Assert.Equal(clock.Now, a.Substitute!.Evidence.At);
        Assert.DoesNotContain("identifier", a.Match.Missing);
        Assert.Contains("identifier", b.Match!.Missing);
        Assert.Null(b.Substitute);
        a = ActMatch(pilot, a, "save_field", "amount", "117");
        Assert.Null(a.Substitute);
        Assert.Contains("identifier", a.Match!.Missing);
        a = ActMatch(pilot, a, "approve_substitute", "reference", "001234", "bank_reference");
        a = ActMatch(pilot, a, "recheck");
        Assert.Equal("matched", a.Status);
        Assert.Equal("001234", Assert.Single(pilot.Snapshot().PaymentClaims).Identity.Identifier);
        Assert.Contains("identifier", ActMatch(pilot, b, "recheck").Match!.Missing);
        Assert.Empty(PostedPairs(mock));
        S25Evidence("after_one_slip_substitute", pilot, mock);
    }

    [Fact]
    public async Task S17PartialDestinationConflictingInstructionAndBoundaryCannotBypassMatch()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        await MatchInstruction(pilot, clock, 921, 712);
        var partial = await MatchReceipt(pilot, 971, 711, 1, destination: IbanOne[..^4]);
        Assert.Equal("allocation_required", Assert.Single(ActMatch(pilot, ActMatch(pilot, partial, "claim"), "recheck").Match!.Reasons));
        var conflict = await MatchReceipt(pilot, 972, 711, 2, instruction: "GS-2");
        Assert.Equal("allocation_required", Assert.Single(ActMatch(pilot, ActMatch(pilot, conflict, "claim"), "recheck").Match!.Reasons));
        var boundary = await MatchReceipt(pilot, 973, 711, 3, time: "18:00:00");
        Assert.Equal("BoundaryPending", Assert.Single(ActMatch(pilot, ActMatch(pilot, boundary, "claim"), "recheck").Match!.Reasons));
        Assert.Equal("BoundaryPending", Assert.Single(pilot.Snapshot().TimingCases, c => c.MessageId == boundary.MessageId).Timing.Reason);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
    }

    [Fact]
    public async Task S17CroppedAppCopyAndDifferentBankDateAreComparedToEarlierTelegramEvidence()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var original = MatchImage(1);
        var first = await MatchReceipt(pilot, 971, 711, 1, image: original);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        Assert.Equal("matched", first.Status);

        var nextDay = PolicyDay.AddDays(1);
        clock.Now = clock.Now.AddDays(1);
        mock.SetCashBalance("21", nextDay, 3 * InstructionAmount);
        AddAllocationRequest(pilot, clock, 921, InstructionAmount, d => d with { Due = nextDay.ToString("yyyy-MM-dd") });
        var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 2, new(), default));
        await pilot.ReserveAllocations(OwnerAccount, 2, ReservationInput(proposal), default);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(712L), default));

        var (crop, _) = original.Rectify(new(0, 0, original.Width * 3 / 4, original.Height * 3 / 4));
        var suspect = await MatchReceipt(pilot, 972, 712, 4, app: true, instruction: "GS-2",
            image: crop, tracking: "AB-0044", date: nextDay.ToString("yyyy-MM-dd"),
            sentAt: AtSettlement("17:20:00").AddDays(1));
        suspect = ActMatch(pilot, ActMatch(pilot, suspect, "claim"), "recheck");
        Assert.Equal("possible_duplicate", Assert.Single(suspect.Match!.Reasons));
        Assert.Equal(first.MessageId, suspect.Match.Comparison?.MessageId);
        Assert.True(suspect.Match.Comparison?.CropAvailable);
        Assert.Single(pilot.Snapshot().PaymentClaims);
    }

    [Fact]
    public async Task S17TimingCreditRechecksCurrentCaseAndReturnsStableNonFinancialClaim()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var boundary = await MatchReceipt(pilot, 973, 711, 3, time: "18:00:00", sentAt: AtSettlement("18:04:00"));
        boundary = ActMatch(pilot, ActMatch(pilot, boundary, "claim"), "recheck");
        var item = Assert.Single(pilot.Snapshot().TimingCases, c => c.MessageId == boundary.MessageId);
        Assert.Null(pilot.ClaimTimingPayment(item.Id));
        pilot.ChangeTimingCase(OwnerAccount, item.Id, new(item.Version, "assign", "synthetic", Target: StoreUnits.Id(Owner)));
        pilot.ChangeTimingCase(PolicyManager, item.Id, new(item.Version + 1, "decide", "synthetic", Outcome: "credit"));
        Assert.Null(pilot.ClaimTimingPayment(item.Id));
        pilot.ChangeTimingCase(PolicyManager, item.Id, new(item.Version + 2, "close", "synthetic",
            Proof: "synthetic proof", FinalReference: "000777"));
        var result = pilot.ClaimTimingPayment(item.Id);
        var paymentId = Assert.IsType<Guid>(result?.PaymentId);
        Assert.Equal(item.Id, pilot.CurrentPaymentClaim(paymentId)?.TimingCaseId);
        Assert.Equal(paymentId, pilot.ClaimTimingPayment(item.Id)?.PaymentId);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.DoesNotContain(mock.GetChanges(0).Items, change => change.Pair is not null);
        ActMatch(pilot, boundary, "save_field", "tracking", "AB-0017", "tracking");
        Assert.Null(pilot.ClaimTimingPayment(item.Id));
        Assert.Null(pilot.CurrentPaymentClaim(paymentId));
    }

    [Fact]
    public async Task S17ShareHoldIncludesGrossAndRemainingForSplitConsumer()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, amount: 1400);
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal("OverShare", Assert.Single(item.Match!.Reasons));
        Assert.Equal("1400", item.Match.GrossIrr);
        Assert.Equal("1231", item.Match.RemainingIrr);
        Assert.Equal("AB-0007", item.Match.Identifier);
        Assert.Empty(pilot.Snapshot().PaymentClaims);
    }

    [Fact]
    public async Task S17AmbiguousReplyCannotBeResolvedByPickingAnOrder()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        await MatchInstruction(pilot, clock, 921, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, instruction: "GS-1");
        item = ActMatch(pilot, ActMatch(pilot, item, "claim"), "recheck");
        Assert.Equal("ambiguous_allocation", Assert.Single(item.Match!.Reasons));
        Assert.Empty(pilot.Snapshot().PaymentClaims);
    }

    [Fact]
    public async Task S17SubstituteDoesNotRequireOtherMappingsForThatBank()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, mock);
        await MatchInstruction(pilot, clock, 920, 711);
        var item = await MatchReceipt(pilot, 971, 711, 1, bank: "Test unmapped bank", form: "unmapped",
            tracking: null, reference: "001234");
        item = ActMatch(pilot, item, "claim");
        item = ActMatch(pilot, item, "approve_substitute", "reference", "001234", "bank_reference");
        item = ActMatch(pilot, item, "recheck");
        Assert.Equal("matched", item.Status);
        Assert.Equal("001234", item.Match!.Identifier);
    }

    [Fact]
    public async Task S17LaterBankSuccessAndExhaustedShareStillReturnOriginalPaymentId()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        Guid id;
        using (var pilot = new Pilot(settings, clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: InstructionAmount);
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            id = Assert.IsType<Guid>(first.Match!.PaymentId);
        }

        // Model S18's future projection of a verified full application without
        // adding a posting operation to S17 or changing a real balance.
        var path = Path.Combine(sandbox.DataPath, "store.json");
        var state = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(path), AllocationJson)!;
        var reservation = Assert.Single(state.Allocations);
        var share = Assert.Single(reservation.Shares);
        state.Allocations[0] = reservation with { Shares =
            [share with { RemainingIrr = 0, Verified = [new(id.ToString("N"), InstructionAmount)] }] };
        File.WriteAllText(path, JsonSerializer.Serialize(state, AllocationJson));

        using var restarted = new Pilot(settings, clock, mock);
        var confirmed = await MatchReceipt(restarted, 972, 711, 2, status: "success", amount: InstructionAmount);
        confirmed = ActMatch(restarted, ActMatch(restarted, confirmed, "claim"), "recheck");
        Assert.Equal("duplicate_payment", confirmed.Status);
        Assert.Equal(id, confirmed.Match!.PaymentId);
        Assert.Equal("unknown", confirmed.Match.CollectionStatus);
        Assert.Single(restarted.Snapshot().PaymentClaims);
        Assert.Empty(restarted.Snapshot().Entries);
    }

    [Fact]
    public async Task S17LegacyReviewEndpointUsesTheSameMatchGuard()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using (var mock = InstructionBalances(sandbox, clock))
        using (var pilot = new Pilot(LoadPolicySettings(), clock, mock))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            await MatchReceipt(pilot, 971, 711, 1, tracking: "AB-00?");
            await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0007");
        }

        var transport = new FakeTelegram();
        using var host = sandbox.Host(transport, new FakeModel(), clock: clock);
        using var client = Client(host);
        var items = (await Queue(client)).OrderBy(item => item.MessageId).ToArray();
        Assert.Equal(2, items.Length);
        using var blocked = await LegacyReview(client, await Change(client, items[0], "claim"));
        blocked.EnsureSuccessStatusCode();
        Assert.Contains("identifier", (await blocked.Content.ReadFromJsonAsync<ReviewItem>())!.Match!.Missing);
        using var accepted = await LegacyReview(client, await Change(client, items[1], "claim"));
        accepted.EnsureSuccessStatusCode();
        Assert.NotNull((await accepted.Content.ReadFromJsonAsync<ReviewItem>())!.Match!.PaymentId);
        Assert.Empty((await State(client)).GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(transport.Sent);
    }

    [StageFact]
    public async Task S17V8UpgradeAndRecoveryPreserveClaimEvidenceAndNoNewEntries()
    {
        using var sandbox = MatchSandbox();
        using var store = new StageTests.StageSandbox();
        sandbox.Activate(store.Connection);
        var clock = PolicyClock();
        using var mock = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        using (var seed = new Pilot(settings, clock, mock))
            await MatchInstruction(seed, clock, 920, 711);

        using (var db = new StoreDb(store.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 8,
                    "SecurityProjection" = ("SecurityProjection"::jsonb - 'paymentClaims')::text;
                """);

        Guid id;
        int inboxCount;
        var recovery = Path.Combine(store.Root, "s17-recovery");
        using (var upgraded = new Pilot(settings, clock, mock))
        {
            var a = await MatchReceipt(upgraded, 971, 711, 1);
            id = Assert.IsType<Guid>(ActMatch(upgraded, ActMatch(upgraded, a, "claim"), "recheck").Match!.PaymentId);
            inboxCount = upgraded.Snapshot().Messages.Count;
        }
        using (var restarted = new Pilot(settings, clock, mock))
        {
            Assert.NotNull(restarted.CurrentPaymentClaim(id));
            using var db = new StoreDb(store.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(inboxCount, db.Inbox.Count());
            Assert.Equal(0, Assert.Single(db.Orders).PaidIrr);
            Assert.Empty(db.Entries);
            restarted.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery, PaymentMatching = new() }, clock, mock);
        Assert.Equal(id, Assert.Single(recovered.Snapshot().PaymentClaims).Id);
        Assert.Null(recovered.CurrentPaymentClaim(id));
        Assert.Equal(inboxCount, recovered.Snapshot().Messages.Count);
        Assert.Empty(recovered.Snapshot().Entries);
    }

    private static Sandbox MatchSandbox() => new(additionalStaff: [PolicyManager, ReceiveOperators()[0]],
        receiveApprovals: true, managerPolicy: PolicySettings, allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }), paymentMatching: MatchPolicy,
        settlementDays: new(CaseDecisionsEnabled: true));

    private static async Task MatchInstruction(Pilot pilot, TestClock clock, long message, long telegram)
    {
        await ReserveInstruction(pilot, clock, message);
        var order = pilot.Snapshot().Orders[^1];
        pilot.QueueInstruction(OwnerAccount, order.Id);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(telegram), default));
    }

    private static ReviewItem ActMatch(Pilot pilot, ReviewItem review, string action, string? field = null, string? value = null,
        string? label = null) => pilot.ChangeReview(OwnerAccount, review.MessageId, new(review.SlipId, review.Version, action,
            field, value, "synthetic receipt evidence", "synthetic reason", Label: label, CompleteUnmappedReference: action == "approve_substitute"));

    private static async Task<ReviewItem> MatchReceipt(Pilot pilot, long message, long reply, int seed, string bank = "Test A",
        string method = "PAYA", string? tracking = "AB-0007", string status = "pending", bool app = false,
        string? depositor = "واریزکنندهٔ مصنوعی", string owner = SyntheticOwner, string? instruction = null,
        string form = "transfer", string? reference = null, string destination = IbanOne, string time = "17:15:12",
        ReceiptRaster? image = null, string date = Day, long amount = 100, DateTimeOffset? sentAt = null, long payerChat = Group21, AppAccount? appAccount = null)
    {
        var original = Encoding.ASCII.GetBytes($"%PDF-S17-synthetic-{seed}");
        var sent = sentAt ?? AtSettlement("17:20:00");
        var fields = new List<string> { $"bank: {bank}", $"method: {method}", $"amount: {amount} IRR", $"status: {status}",
            $"account owner: {owner}", $"destination: {destination}", $"date: {date}", $"time: {time}",
            $"form type: {form}", "template: v2", "form: 001234" };
        if (tracking is not null) fields.Add($"tracking: {tracking}");
        if (depositor is not null) fields.Add($"depositor: {depositor}");
        if (instruction is not null) fields.Add($"instruction id: {instruction}");
        if (reference is not null) fields.Add($"reference: {reference}");
        var reader = new ReceiptReader(new(), new FixtureDocument(image ?? MatchImage(seed)),
            new FixtureVision(fields.Select((line, i) => new ReceiptObservation(line, new(5, 5 + i * 7, 100, 6), "fixture", 99)).ToArray()));
        Incoming row;
        if (app || appAccount is not null)
        {
            if (appAccount is null)
                row = pilot.Import(OwnerAccount, new(Group21, "21", "synthetic app", null, sent, Convert.ToBase64String(original), "application/pdf"));
            else
            {
                var response = AllocationView(pilot.AppAttach(appAccount, 1, new(Guid.NewGuid(), "application/pdf", Convert.ToBase64String(original))));
                row = pilot.Snapshot().Messages.Single(m => m.Id == response.GetProperty("id").GetInt32());
            }
            var analysis = pilot.ReceiptForAnalysis(OwnerAccount, row.Id);
            var reading = await reader.Read(analysis.Bytes, row.Mime, row.Digest!, row.Revision, default, row.Id);
            pilot.SaveReceiptAnalysis(OwnerAccount, analysis.Row, reading);
        }
        else
        {
            row = pilot.AddIncoming(payerChat, message, CustomerSender, "document", "", sent, reply,
                "synthetic", ".pdf", null, mime: "application/pdf")!;
            var stored = pilot.Originals.Store(row.Id, ".pdf", original);
            var reading = await reader.Read(original, row.Mime, stored.Digest, row.Revision, default, row.Id);
            Assert.True(pilot.CompleteTelegram(pilot.NextTelegramJob(true)!, "receipt", "synthetic", stored, null, reading: reading));
        }
        return Assert.Single(pilot.Queue(OwnerAccount, AllReviews), item => item.MessageId == row.Id);
    }

    private static ReceiptRaster MatchImage(int seed)
    {
        const int width = 216, height = 192;
        var rgb = new byte[width * height * 3];
        var random = new Random(seed);
        var tiles = Enumerable.Range(0, 144).Select(_ => random.Next(3) == 0 ? (byte)40 : (byte)255).ToArray();
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var outline = x == 0 || x == width - 1 || y == 0 || y == height - 1 ||
                    x == width * 3 / 4 - 1 && y == height * 3 / 4 - 1;
                rgb.AsSpan((y * width + x) * 3, 3).Fill(outline ? (byte)255 : tiles[y / 16 * 12 + x / 18]);
            }
        return new(width, height, rgb);
    }
}
