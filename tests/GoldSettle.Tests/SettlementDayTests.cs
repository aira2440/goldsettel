using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    [Theory]
    [InlineData("17:55", "17:55:59", "OrdinaryEligible", false)]
    [InlineData("17:59:59", "17:59:59", "OrdinaryEligible", false)]
    [InlineData("18:05", "18:06:00", "PostCloseExtra", true)]
    [InlineData("18:01:00", "18:01:45", "AfterCutoffReview", false)]
    [InlineData("17:55", "18:10:00", "LateSubmission", false)]
    [InlineData(null, "17:55:59", "UnknownTime", false)]
    [InlineData("18:00", "18:00:15", "BoundaryPrecision", false)]
    [InlineData("18:00:00", "18:00:15", "BoundaryPending", false)]
    public async Task S16SeparatesBankSentIngestedAndActualClose(string? bank, string sent, string reason, bool extra)
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        S25Evidence("before_cutoff_receipt", pilot, balances);
        clock.Now = AtSettlement("18:02:00");
        var closed = pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "بستن آزمایشی"));
        var received = AtSettlement(sent).AddMinutes(1);
        clock.Now = received;
        var source = SettlementIntake(pilot, 971, bank, sent, reply: 716);
        clock.Now = AtSettlement(reason == "OrdinaryEligible" ? "18:03:00" : "18:13:00");
        FinishSettlementReceipt(pilot, source, bank);
        var timing = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null))).TimingEvidence!;
        Assert.Equal(reason, timing.Reason);
        Assert.Equal(AtSettlement(sent), timing.SentAt);
        Assert.Equal(received, timing.IngestedAt);
        Assert.Equal(closed.ClosedAt, timing.ClosedAt);
        Assert.Equal(PolicyDay, timing.Due);
        Assert.Equal(bank is null ? null : bank.Length == 5 ? "minute" : "second", timing.Precision);
        var state = pilot.Snapshot();
        Assert.Equal(reason == "OrdinaryEligible" ? 0 : 1, state.TimingCases.Count);
        Assert.Equal(extra ? 1 : 0, state.ExtraLedger.Count);
        S25Evidence("after_cutoff_receipt", pilot, balances);
        Assert.Empty(state.Entries);
        Assert.Equal(0, Assert.Single(state.Orders).Paid);
        Assert.DoesNotContain(balances.GetChanges(0).Items, change => change.Pair is not null);
    }

    [Fact]
    public async Task S16OverShareRemainsHeldAndTemporalRestrictionsTakePrecedence()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        clock.Now = AtSettlement("18:03:00");
        var first = SettlementIntake(pilot, 971, "17:55", "17:55:59", 716);
        FinishSettlementReceipt(pilot, first, "17:55", InstructionAmount + 1);
        var second = SettlementIntake(pilot, 972, "18:00:00", "18:01:00", 716);
        FinishSettlementReceipt(pilot, second, "18:00:00", InstructionAmount + 1);
        var state = pilot.Snapshot();
        Assert.Equal(new[] { "OverShare", "BoundaryPending" }, state.TimingCases.Select(item => item.Timing.Reason));
        Assert.All(state.TimingCases, item =>
        {
            Assert.Equal(1, item.OrderId);
            Assert.Equal(InstructionAmount + 1, item.HeldIrr);
            Assert.Equal(StaffRole.Operator, item.ResponsibleRole);
            Assert.Equal("pending", item.Status);
            Assert.Equal("21", item.Payer);
            Assert.Equal("12", item.Receiver);
        });
        Assert.Empty(state.ExtraLedger);
        Assert.Empty(state.Entries);
        Assert.Equal(0, Assert.Single(state.Orders).Paid);
    }

    [Fact]
    public async Task S16TimeEvidenceTransitionsDoNotDoubleCountOrReleaseExactBoundary()
    {
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, ReceiveOperators()[0]],
            receiveApprovals: true, managerPolicy: PolicySettings, allocationEnabled: true, instructionDispatchEnabled: true,
            reviewPolicy: new(true, 600, new() { [Owner] = 4 }));
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        clock.Now = AtSettlement("18:03:00");
        var source = SettlementIntake(pilot, 971, null, "18:01:00", 716);
        FinishSettlementReceipt(pilot, source, null);
        var item = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
        Assert.Equal("UnknownTime", Assert.Single(pilot.Snapshot().TimingCases).Timing.Reason);
        var claimed = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, item.Version, "claim"));
        var boundary = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, claimed.Version,
            "save_field", "time", "18:00:00", "مدرک مصنوعی دقیق", "تکمیل ساعت"));
        var closed = pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "بستن مصنوعی"));
        var edited = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, boundary.Version,
            "save_field", "time", "17:59:59", "مدرک مصنوعی متعارض", "بررسی اختلاف"));
        Assert.Equal("BoundaryPending", edited.TimingEvidence!.Reason);
        var held = Assert.Single(pilot.Snapshot().TimingCases);
        Assert.Equal("BoundaryPending", held.Timing.Reason);
        Assert.Equal(closed.ClosedAt, held.Timing.ClosedAt);
        Assert.Equal(InstructionAmount, held.HeldIrr);
        Assert.Equal(new[] { "UnknownTime", "BoundaryPending", "LateSubmission" },
            held.History!.Select(item => item.Timing.Reason));
        Assert.Empty(pilot.Snapshot().Entries);
    }

    [Fact]
    public void S16ExtraLedgerFollowsManualEvidenceAndPreservesEarlierObservations()
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 600, new() { [Owner] = 4 }));
        var clock = PolicyClock();
        using var pilot = new Pilot(LoadPolicySettings(), clock);
        clock.Now = AtSettlement("18:03:00");
        pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "بستن مصنوعی"));
        clock.Now = AtSettlement("18:11:00");
        var source = SettlementIntake(pilot, 971, "18:05:00", "18:10:00", null);
        FinishSettlementReceipt(pilot, source, "18:05:00", null);
        Assert.Null(Assert.Single(pilot.Snapshot().ExtraLedger).AmountIrr);
        var item = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
        var claimed = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, item.Version, "claim"));
        var amount = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, claimed.Version,
            "save_field", "amount", "1231", "مدرک مصنوعی", "تکمیل مبلغ"));
        Assert.Equal(1231L, Assert.Single(pilot.Snapshot().ExtraLedger).AmountIrr);
        var corrected = pilot.ChangeReview(OwnerAccount, source.Id, new(item.SlipId, amount.Version,
            "save_field", "time", "18:00:00", "مدرک دقیق مصنوعی", "اصلاح ساعت"));
        Assert.Equal("BoundaryPending", corrected.TimingEvidence!.Reason);
        Assert.Empty(AllocationView(pilot.SettlementDayView(OwnerAccount)).GetProperty("extraLedger").EnumerateArray());
        var held = Assert.Single(pilot.Snapshot().TimingCases);
        Assert.Equal(1231L, held.HeldIrr);
        Assert.Equal(new[] { "PostCloseExtra", "PostCloseExtra", "BoundaryPending" },
            held.History!.Select(item => item.Timing.Reason));
        Assert.Single(pilot.Snapshot().ExtraLedger);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    [Fact]
    public async Task S16UnknownNoticeAndRevokedRecipientAreNeverSentAgain()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings() with { SettlementDays = new(Notify: true) };
        var calls = 0;
        using (var pilot = new Pilot(settings, clock, balances))
        {
            await ReserveInstruction(pilot, clock);
            Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
            clock.Now = AtSettlement("18:00:00");
            pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "بستن مصنوعی"));
            Assert.True(await pilot.DispatchDayNotice((_, _, _) =>
            {
                calls++;
                throw new TimeoutException();
            }, default));
            pilot.Revoke(OwnerAccount, Group12);
        }
        using var restarted = new Pilot(settings, clock, balances);
        Assert.True(await restarted.DispatchDayNotice((_, _, _) => throw new InvalidOperationException("revoked recipient"), default));
        Assert.False(await restarted.DispatchDayNotice((_, _, _) => throw new InvalidOperationException("unknown resend"), default));
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "unknown", "held" }, restarted.Snapshot().DayNotices.Select(notice => notice.Status));
    }

    [StageFact]
    public async Task S16V6UpgradeCloseSnapshotsNoticesAndBoundarySurviveRestartAndRecovery()
    {
        using var sandbox = InstructionSandbox();
        using var store = new StageTests.StageSandbox();
        var clock = PolicyClock();
        clock.Now = AtSettlement("21:00:00").AddDays(-1);
        using var balances = InstructionBalances(sandbox, clock);
        sandbox.Activate(store.Connection);
        var settings = LoadPolicySettings();
        using (var old = new Pilot(settings, clock, balances))
        {
            await ReserveInstruction(old, clock);
            Assert.True(await old.DispatchNextInstruction((_, _, _) => Task.FromResult(716L), default));
        }
        using (var db = new StoreDb(store.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 6, "SecurityProjection" =
                    ("SecurityProjection"::jsonb - 'dayClosures' - 'dayNotices' - 'reminderDays' - 'timingCases' - 'extraLedger')::text;
                """);

        settings = settings with { SettlementDays = new(new(17, 30), [PolicyDay], true) };
        var deliveries = new List<(long Chat, string Text)>();
        Task<long> Send(long chat, string text, CancellationToken _)
        {
            deliveries.Add((chat, text));
            return Task.FromResult(700L + deliveries.Count);
        }
        using (var pilot = new Pilot(settings, clock, balances))
        {
            Assert.Equal(InstructionAmount, Assert.Single(pilot.Snapshot().Orders).StoredAmountIrr);
            Assert.Throws<ScopeDenied>(() => pilot.CloseSettlementDay(ReceiveOperators()[0], new(PolicyDay, "synthetic")));
            Assert.Throws<PilotException>(() => pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "synthetic")));
            clock.Now = AtSettlement("17:31:00");
            pilot.RunSettlementSchedule();
            pilot.RunSettlementSchedule();
            while (await pilot.DispatchDayNotice(Send, default)) { }
            Assert.Equal(2, deliveries.Count);
            Assert.Equal(new[] { Group21, Group12 }, deliveries.Select(item => item.Chat));
            Assert.All(deliveries, delivery => Assert.Contains("یادآوری", delivery.Text));

            clock.Now = AtSettlement("18:00:00");
            pilot.RunSettlementSchedule();
            var closing = new CloseDayInput(PolicyDay, "بستن مصنوعی");
            var repeats = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => pilot.CloseSettlementDay(OwnerAccount, closing))));
            Assert.All(repeats, item => Assert.Equal(clock.Now, item.ClosedAt));
            Assert.Equal(InstructionAmount, Assert.Single(repeats[0].Outstanding).OutstandingIrr);
            Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("closed day sent"), default));
            while (await pilot.DispatchDayNotice(Send, default)) { }
            Assert.Equal(new[] { Group21, Group12 }, deliveries.Skip(2).Select(item => item.Chat));
            Assert.All(deliveries.Skip(2), delivery => Assert.Contains("بسته شد", delivery.Text));

            clock.Now = AtSettlement("18:08:00");
            var source = SettlementIntake(pilot, 971, "18:00:00", "18:03:00", 716);
            FinishSettlementReceipt(pilot, source, "18:00:00");
            var extra = SettlementIntake(pilot, 972, "18:05:00", "18:07:00", 716);
            FinishSettlementReceipt(pilot, extra, "18:05:00");
            Assert.Single(pilot.Snapshot().ExtraLedger);
        }

        var recovery = Path.Combine(store.Root, "s16-recovery");
        clock.Now = clock.Now.AddDays(1);
        using (var restarted = new Pilot(settings, clock, balances))
        {
            restarted.RunSettlementSchedule();
            Assert.False(await restarted.DispatchDayNotice(Send, default));
            Assert.Equal(4, deliveries.Count);
            var view = AllocationView(restarted.SettlementDayView(OwnerAccount));
            Assert.Equal(2, view.GetProperty("cases").GetArrayLength());
            var state = restarted.Snapshot();
            var held = Assert.Single(state.TimingCases, item => item.Timing.Reason == "BoundaryPending");
            Assert.Equal(InstructionAmount, held.HeldIrr);
            Assert.Equal(PolicyDay, held.Timing.BankDay);
            Assert.Equal("pending", held.Status);
            Assert.Null(held.FinalReference);
            Assert.Single(state.DayClosures);
            Assert.Single(state.ReminderDays);
            Assert.Empty(state.Entries);
            Assert.Equal(0, Assert.Single(state.Orders).Paid);
            using var db = new StoreDb(store.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(5, db.Outbox.Count());
            Assert.Equal(4, db.Outbox.Count(row => row.BusinessKey.StartsWith("day:") && row.Status == "confirmed"));
            Assert.Equal(InstructionAmount, db.Orders.Single().AmountIrr);
            restarted.RollbackTo(recovery);
        }
        using var writer = new Pilot(settings with { StoreConnection = null, DataPath = recovery, SettlementDays = new() }, clock, balances);
        Assert.Equal(2, writer.Snapshot().TimingCases.Count);
        Assert.Equal(4, writer.Snapshot().DayNotices.Count);
        Assert.Single(writer.Snapshot().ExtraLedger);
        Assert.Empty(writer.Snapshot().Entries);
        Assert.False(await writer.DispatchDayNotice(Send, default));
    }

    [Fact]
    public async Task S16CloseEndpointRequiresOwnerAndDoesNotInventCalendarDays()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        clock.Now = AtSettlement("18:05:00");
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var owner = Client(host);
        using var anonymous = host.CreateClient();
        var command = new CloseDayInput(PolicyDay, "ارجاع مصنوعی");
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day")).GetProperty("closedDays").EnumerateArray());
        using var denied = await anonymous.PostAsJsonAsync("/api/settlement-day/close", command);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var response = await owner.PostAsJsonAsync("/api/settlement-day/close", command);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = await owner.GetFromJsonAsync<JsonElement>("/api/settlement-day");
        Assert.Equal("operator_review", result.GetProperty("holidayRules").GetString());
        Assert.Single(result.GetProperty("closedDays").EnumerateArray());
    }

    private static DateTimeOffset AtSettlement(string time) =>
        TehranClock.At(PolicyDay, TimeOnly.ParseExact(time, "HH:mm:ss", CultureInfo.InvariantCulture));

    private static Incoming SettlementIntake(Pilot pilot, long message, string? bank, string sent, long? reply)
    {
        Incoming? source = null;
        pilot.SetBot(990);
        pilot.CaptureTelegram(message, JsonSerializer.Serialize(new { message, bank }), () =>
        {
            source = pilot.AddIncoming(Group21, message, CustomerSender, "document", "", AtSettlement(sent),
                reply, "synthetic", ".pdf", null, mime: "application/pdf");
            return ("received", null);
        });
        return Assert.IsType<Incoming>(source);
    }

    private static void FinishSettlementReceipt(Pilot pilot, Incoming row, string? bank, long? amount = InstructionAmount,
        bool fullFields = false, string? depositor = "واریزکنندهٔ مصنوعی")
    {
        var original = pilot.Originals.Store(row.Id, ".pdf", Encoding.ASCII.GetBytes($"%PDF-S16-{row.MessageId}"));
        var fields = new Dictionary<string, string?> { ["date"] = Day, ["time"] = bank, ["amount"] = amount?.ToString(CultureInfo.InvariantCulture) };
        if (fullFields)
        {
            fields["method"] = "PAYA";
            fields["destination"] = "000123";
            fields["tracking"] = "00123456";
        }
        var slip = new Slip($"slip-{row.Id}", 1, new(0, 0, 30, 30), [], 0, 30, 30, [],
            fields, [], "TESTBANK", null, null, amount, null, depositor);
        var reading = new ReceiptReading(row.Id, original.Digest, row.Revision, 1, "fixture", "review",
            [new(1, 30, 30, [slip])], []);
        var job = pilot.NextTelegramJob(true);
        Assert.Equal(row.Id, job?.Message.Id);
        Assert.True(pilot.CompleteTelegram(job!, "receipt", "synthetic", original, null, reading: reading));
    }
}
