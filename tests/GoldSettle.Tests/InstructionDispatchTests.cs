using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    private const long InstructionAmount = 1231;
    private static InstructionCancellationInput CancelInstruction => new("request", Reason: "دلیل مصنوعی");
    private static InstructionCancellationInput VerifyCancellation =>
        new("confirm", Evidence: "مرجع مصنوعی بررسی بانک", NoPaymentInFlight: true);

    [Fact]
    public async Task S15ApiAndWorkerSendOneStandaloneInstructionAndMatchTheReply()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using (var pilot = new Pilot(LoadPolicySettings(), clock, balances))
        {
            await ReserveInstruction(pilot, clock);
            pilot.AddIncoming(Group12, 932, CustomerSender, "text", "متن گروه مصنوعی",
                clock.Now, null, null, "", null, title: "اطلاعات گروه محرمانهٔ مصنوعی");
        }
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var client = Client(host);
        var responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => client.PostAsJsonAsync("/api/order/1/send", new { })));
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString(),
                    new[] { "queued", "sending", "confirmed" });
            }
        }
        var state = await Until(client, value => InstructionOrder(value).GetProperty("instructionStatus").GetString() == "confirmed");
        var sent = Assert.Single(telegram.Sent);
        Assert.Equal(new[] { "chat_id", "text" }, sent.EnumerateObject().Select(property => property.Name));
        Assert.Equal(Group21, sent.GetProperty("chat_id").GetInt64());
        var text = sent.GetProperty("text").GetString()!;
        foreach (var token in new[] { "GS-1", "123.1 تومان", "نسخه مقصد: 1", IbanOne, SyntheticBank, SyntheticOwner, Day, "۱۸ تهران" })
            Assert.Contains(token, text);
        Assert.DoesNotContain("اطلاعات گروه محرمانهٔ مصنوعی", text);
        Assert.DoesNotContain(Group12.ToString(), text);
        var thread = InstructionOrder(state).GetProperty("telegramMessage").GetInt64();
        telegram.Enqueue(new
        {
            update_id = 81,
            message = new
            {
                message_id = 82, date = Sent, text = "پیام آزمایشی در پاسخ",
                from = new { id = CustomerSender, is_bot = false },
                chat = new { id = Group21, type = "supergroup", title = "پرداخت‌کنندهٔ مصنوعی" },
                reply_to_message = new { chat = new { id = Group21 }, message_id = thread }
            }
        });
        var reply = await Until(client, value => Rows(value).Any(row => row.GetProperty("messageId").GetInt64() == 82));
        Assert.Equal(1, Row(reply, 82).GetProperty("orderId").GetInt32());
        Assert.Empty(reply.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Single(telegram.Sent);
        using var cancel = await client.PostAsJsonAsync("/api/order/1/cancellation", CancelInstruction);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        await Until(client, value => InstructionOrder(value).GetProperty("cancellation").GetProperty("noticeStatus").GetString() == "confirmed");
        using var denied = await client.PostAsJsonAsync("/api/order/1/cancellation", VerifyCancellation);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.Equal(2, telegram.Sent.Count);
    }

    [Fact]
    public async Task S15TimeoutAfterTelegramAcceptedIsUnknownAcrossRestartAndPossiblePaymentKeepsHold()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using (var pilot = new Pilot(LoadPolicySettings(), clock, balances)) await ReserveInstruction(pilot, clock);
        var telegram = new FakeTelegram { SendOutcome = _ => throw new OperationCanceledException("synthetic response timeout") };
        using (var host = sandbox.Host(telegram, new FakeModel(), clock: clock))
        using (var client = Client(host))
        {
            var snapshot = await Until(client, value => InstructionOrder(value).GetProperty("instructionStatus").GetString() == "unknown");
            Assert.Equal(JsonValueKind.Null, InstructionOrder(snapshot).GetProperty("telegramMessage").ValueKind);
            for (var index = 0; index < 3; index++)
            {
                using var replay = await client.PostAsJsonAsync("/api/order/1/send", new { });
                Assert.Equal("unknown", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            }
            Assert.Single(telegram.Sent);
        }
        using var restarted = new Pilot(LoadPolicySettings(), clock, balances);
        Assert.Equal("unknown", Assert.Single(restarted.Snapshot().Orders).InstructionStatus);
        Assert.False(await restarted.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("unexpected resend"), default));
        Assert.Equal(0L, InstructionShare(restarted).ReleasedIrr);

        var pending = AllocationView(restarted.ChangeInstructionCancellation(OwnerAccount, 1, CancelInstruction));
        Assert.Equal("cancellationPending", pending.GetProperty("status").GetString());
        Assert.Throws<PilotException>(() => restarted.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
        var noticeCount = 0;
        Assert.True(await restarted.DispatchNextInstruction((chat, text, _) =>
        {
            noticeCount++;
            Assert.Equal(Group21, chat);
            Assert.Contains("GS-1", text);
            Assert.Contains("پرداخت نکنید", text);
            Assert.DoesNotContain(IbanOne, text);
            return Task.FromResult(713L);
        }, default));
        var reply = restarted.AddIncoming(Group21, 714, CustomerSender, "photo", "فیش مصنوعی در جریان",
            clock.Now, 713, null, "", null);
        Assert.Equal(1, reply?.OrderId);
        Assert.Throws<PilotException>(() => restarted.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
        Assert.Equal(0L, InstructionShare(restarted).ReleasedIrr);
        Assert.Equal("cancellationPending", Assert.Single(restarted.Snapshot().Orders).InstructionStatus);
        Assert.False(await restarted.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("unexpected resend"), default));
        Assert.Equal(1, noticeCount);
    }

    [Fact]
    public async Task S15DestinationChangePreservesOriginalRecipientAndBlocksOldQueuedInstruction()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock, 920);
        await ReserveInstruction(pilot, clock, 921);
        var sendReply = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = pilot.DispatchNextInstruction((chat, _, _) =>
        {
            Assert.Equal(Group21, chat);
            return sendReply.Task;
        }, default);
        var editor = ReceiveOperators()[0];
        var change = new ReceiveChange("destination", 2, Kind: "iban", Identifier: IbanTwo,
            ActualOwner: SyntheticOwner, OwnerSource: "مدرک جدید", IdentifierSource: "مدرک جدید", Bank: SyntheticBank);
        pilot.ChangeReceiveRequest(editor, 1, change);
        pilot.ChangeReceiveRequest(editor, 2, change);
        sendReply.SetResult(715);
        Assert.True(await send);
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("stale send"), default));
        Assert.Throws<ScopeDenied>(() => pilot.ChangeReceiveRequest(editor, 2, Approve(3, IbanTwo)));
        pilot.ChangeReceiveRequest(OwnerAccount, 2, Approve(3, IbanTwo));
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("stale send"), default));
        var snapshot = pilot.Snapshot();
        var previous = Assert.Single(snapshot.ReceiveRequests[0].Notifications);
        Assert.Equal(1, previous.AccountVersion);
        Assert.Equal(715, previous.TelegramMessage);
        Assert.Equal(StoreUnits.Id(Group21), previous.Recipient);
        Assert.Equal("confirmed", previous.Status);
        Assert.Equal(new[] { "••••0007", "••••0008" }, snapshot.ReceiveRequests[0].Accounts.Select(account => account.Mask));
        Assert.Equal("queued", snapshot.Orders[1].InstructionStatus);
        Assert.All(snapshot.Allocations.SelectMany(allocation => allocation.Shares), share => Assert.Equal(0L, share.ReleasedIrr));
        pilot.ChangeInstructionCancellation(OwnerAccount, 1, CancelInstruction);
        Assert.True(await pilot.DispatchNextInstruction((chat, text, _) =>
        {
            Assert.Equal(Group21, chat);
            Assert.Contains("نسخه مقصد 1", text);
            Assert.DoesNotContain(IbanTwo, text);
            return Task.FromResult(716L);
        }, default));
        Assert.Equal(715, pilot.Snapshot().Orders[0].TelegramMessage);
        Assert.Equal(716, pilot.Snapshot().Orders[0].Cancellation!.NoticeMessage);
    }

    [Theory]
    [InlineData("deadline")]
    [InlineData("stop")]
    [InlineData("emergency")]
    [InlineData("rebind")]
    [InlineData("freeze")]
    public async Task S15DispatchRechecksCurrentDeadlinePolicyFreezeAndBinding(string condition)
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        switch (condition)
        {
            case "deadline": clock.Now = new DateTimeOffset(2026, 1, 15, 14, 30, 0, TimeSpan.Zero); break;
            case "stop":
                var preview = pilot.PreviewPolicy(PolicyManager, Rule(clock, PolicyAction.StopAllocation));
                Assert.Equal(1, preview.PendingOrderCount);
                pilot.ConfirmPolicy(PolicyManager, preview.Preview);
                break;
            case "emergency": SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop)); break;
            case "rebind":
                pilot.Revoke(OwnerAccount, Group21);
                Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "21", Group21)));
                break;
            case "freeze": pilot.ChangeReceiveRequest(OwnerAccount, 1, new("freeze", 2, Reason: "توقف مصنوعی")); break;
        }
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("unexpected send"), default));
        Assert.Equal("queued", Assert.Single(pilot.Snapshot().Orders).InstructionStatus);
        Assert.Equal(0L, InstructionShare(pilot).ReleasedIrr);
    }

    [Fact]
    public async Task S15DoesNotSendIfTheDurableAttemptCrossesTheCutoff()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        var settings = LoadPolicySettings();
        using (var pilot = new Pilot(settings, clock, balances)) await ReserveInstruction(pilot, clock);
        var cutoff = new DateTimeOffset(2026, 1, 15, 14, 30, 0, TimeSpan.Zero);
        var checkpointClock = new InstructionCutoffClock(cutoff);
        using var restarted = new Pilot(settings, checkpointClock, balances);
        Assert.False(await restarted.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("past cutoff"), default));
        Assert.True(checkpointClock.Reads > 2);
        Assert.Equal("queued", Assert.Single(restarted.Snapshot().Orders).InstructionStatus);
        Assert.Equal(0L, InstructionShare(restarted).ReleasedIrr);
    }

    private sealed class InstructionCutoffClock(DateTimeOffset cutoff) : TimeProvider
    {
        public int Reads { get; private set; }

        public override DateTimeOffset GetUtcNow() => ++Reads <= 2 ? cutoff.AddTicks(-1) : cutoff;
    }

    [Fact]
    public async Task S15DefiniteRejectionAndUncertainTransportUseSeparateTerminalStates()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock, 920);
        await ReserveInstruction(pilot, clock, 921);
        var telegram = new FakeTelegram { SendOutcome = _ => new(HttpStatusCode.Forbidden) };
        using var http = new HttpClient(telegram);
        var transport = new Telegram(LoadPolicySettings(), http);
        Assert.True(await pilot.DispatchNextInstruction(transport.SendInstruction, default));
        Assert.Single(telegram.Sent);
        Assert.True(await pilot.DispatchNextInstruction((_, _, _) => throw new IOException("synthetic transport loss"), default));
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("unexpected retry"), default));
        Assert.Equal(new[] { "failed", "unknown" }, pilot.Snapshot().Orders.Select(order => order.InstructionStatus));
        Assert.All(pilot.Snapshot().Allocations.SelectMany(allocation => allocation.Shares), share => Assert.Equal(0L, share.ReleasedIrr));
    }

    [Fact]
    public async Task S15CancellationBeforeSendingStopsTheQueuedInstructionWithoutANotice()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using var pilot = new Pilot(LoadPolicySettings(), clock, balances);
        await ReserveInstruction(pilot, clock);
        var pending = AllocationView(pilot.ChangeInstructionCancellation(OwnerAccount, 1, CancelInstruction));
        Assert.Equal("unneeded", pending.GetProperty("cancellationNoticeStatus").GetString());
        Assert.Equal("cancellationPending", AllocationView(pilot.QueueInstruction(OwnerAccount, 1)).GetProperty("status").GetString());
        Assert.Equal(0L, InstructionShare(pilot).ReleasedIrr);
        Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("cancelled queue sent"), default));
        Assert.Equal("cancelled", AllocationView(pilot.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation))
            .GetProperty("status").GetString());
        Assert.Equal(InstructionAmount, InstructionShare(pilot).ReleasedIrr);
    }

    [Fact]
    public async Task S15CancellationNeverReleasesWhileInstructionOrNoticeOutcomeIsUncertain()
    {
        using var sandbox = InstructionSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        using (var pilot = new Pilot(LoadPolicySettings(), clock, balances))
        {
            await ReserveInstruction(pilot, clock);
            var outcome = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sending = pilot.DispatchNextInstruction((_, _, _) => outcome.Task, default);
            pilot.ChangeInstructionCancellation(OwnerAccount, 1, CancelInstruction);
            Assert.Throws<PilotException>(() => pilot.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
            Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("instruction in flight"), default));
            outcome.SetResult(724);
            Assert.True(await sending);
            Assert.True(await pilot.DispatchNextInstruction((_, _, _) => throw new TimeoutException("notice response current status unknown"), default));
            Assert.Equal(0L, InstructionShare(pilot).ReleasedIrr);
        }
        using var restarted = new Pilot(LoadPolicySettings(), clock, balances);
        var order = Assert.Single(restarted.Snapshot().Orders);
        Assert.Equal("cancellationPending", order.InstructionStatus);
        Assert.Equal("unknown", order.Cancellation!.NoticeStatus);
        Assert.Equal(724, order.TelegramMessage);
        Assert.Throws<PilotException>(() => restarted.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
        Assert.False(await restarted.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("unexpected resend"), default));
        Assert.Equal(0L, InstructionShare(restarted).ReleasedIrr);
    }

    [StageFact]
    public async Task S15PostgresUpgradesV5AndVerifiedCancellationReleasesExactlyOnceAfterConfirmedNotice()
    {
        using var sandbox = InstructionSandbox();
        using var store = new StageTests.StageSandbox();
        var clock = PolicyClock();
        using var balances = InstructionBalances(sandbox, clock);
        var source = Path.Combine(sandbox.DataPath, "store.json");
        var sourceBytes = File.ReadAllBytes(source);
        sandbox.Activate(store.Connection);
        var settings = LoadPolicySettings();
        using (var v5 = new Pilot(settings with { InstructionDispatchEnabled = false }, clock, balances))
            await ReserveInstruction(v5, clock);
        using (var schema = new StoreDb(store.Connection))
        {
            // Recreate the v5 order projection and checkpoint on the isolated active copy.
            schema.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Orders" SET "Evidence" =
                    (("Evidence"::jsonb - 'queuedBy' - 'instructionStatus' - 'cancellation')
                    || jsonb_build_object('sendStatus', 'pending'))::text;
                UPDATE goldsettle."Outbox" SET "Status" = 'pending';
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 5;
                """);
        }
        using (var pilot = new Pilot(settings, clock, balances))
        {
            var previous = Assert.Single(pilot.Snapshot().Orders);
            Assert.Equal(InstructionAmount, previous.StoredAmountIrr);
            Assert.Equal("pending", previous.InstructionStatus);
            Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("migration sent a legacy row"), default));
            var queued = AllocationView(pilot.QueueInstruction(OwnerAccount, 1));
            Assert.Equal("queued", queued.GetProperty("status").GetString());
            Assert.Equal(queued.GetRawText(), AllocationView(pilot.QueueInstruction(OwnerAccount, 1)).GetRawText());

            Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(721L), default));
            Assert.Throws<ScopeDenied>(() => pilot.ChangeInstructionCancellation(ReceiveOperators()[0], 1, CancelInstruction));
            pilot.ChangeInstructionCancellation(OwnerAccount, 1, CancelInstruction);
            Assert.Throws<PilotException>(() => pilot.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
            Assert.True(await pilot.DispatchNextInstruction((_, _, _) => Task.FromResult(722L), default));
            Assert.Throws<PilotException>(() => pilot.ChangeInstructionCancellation(OwnerAccount, 1,
                VerifyCancellation with { NoPaymentInFlight = false }));

            var before = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
            Assert.Equal("0", before.GetProperty("freeIrr").GetString());
            Assert.Equal("246.2", before.GetProperty("candidates")[0].GetProperty("remainingToman").GetString());
            var cancelled = AllocationView(pilot.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation));
            Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
            Assert.Equal(cancelled.GetRawText(), AllocationView(pilot.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation)).GetRawText());
            var after = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
            Assert.Equal(InstructionAmount.ToString(), after.GetProperty("freeIrr").GetString());
            Assert.Equal("369.3", after.GetProperty("candidates")[0].GetProperty("remainingToman").GetString());
            Assert.Equal(InstructionAmount.ToString(), after.GetProperty("shares")[0].GetProperty("amountIrr").GetString());
            var operatorOrder = Assert.Single(pilot.ScopedSnapshot(ReceiveOperators()[0]).Orders);
            Assert.Null(operatorOrder.QueuedBy);
            Assert.Null(operatorOrder.Cancellation!.Evidence);
            Assert.Null(operatorOrder.Cancellation.VerifiedBy);
            Assert.Equal(0, operatorOrder.Cancellation.RequestedBy);
            Assert.Empty(pilot.Snapshot().Entries);
        }
        var recovery = Path.Combine(store.Root, "s15-recovery");
        using (var restarted = new Pilot(settings, clock, balances))
        {
            var order = Assert.Single(restarted.Snapshot().Orders);
            Assert.Equal((721L, 722L), (order.TelegramMessage!.Value, order.Cancellation!.NoticeMessage!.Value));
            Assert.Equal("cancelled", order.InstructionStatus);
            Assert.Equal("cancelled", AllocationView(restarted.ChangeInstructionCancellation(OwnerAccount, 1, VerifyCancellation)).GetProperty("status").GetString());
            Assert.Equal(InstructionAmount, InstructionShare(restarted).ReleasedIrr);
            Assert.Single(restarted.Snapshot().Activity, row => row.Kind == "instruction_cancellation" && row.Outcome == "cancelled");
            using var db = new StoreDb(store.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(InstructionAmount, Assert.Single(db.Orders).AmountIrr);
            Assert.Equal(new[] { "cancelled", "confirmed" }, db.Outbox.OrderBy(item => item.BusinessKey).Select(item => item.Status));
            Assert.Equal(0, db.Entries.Count());
            restarted.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery, InstructionDispatchEnabled = false }, clock, balances);
        Assert.Equal("cancelled", Assert.Single(recovered.Snapshot().Orders).InstructionStatus);
        Assert.Equal(InstructionAmount, InstructionShare(recovered).ReleasedIrr);
        Assert.False(await recovered.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("rollback dispatched"), default));
        Assert.Equal(sourceBytes, File.ReadAllBytes(source));
        Assert.DoesNotContain(balances.GetChanges(0).Items, change => change.Pair is not null);
    }

    private static Sandbox InstructionSandbox() => new(additionalStaff: [PolicyManager, ReceiveOperators()[0]],
        receiveApprovals: true, managerPolicy: PolicySettings, allocationEnabled: true, instructionDispatchEnabled: true);

    private static FakeKimia InstructionBalances(Sandbox sandbox, TestClock clock)
    {
        var balances = new FakeKimia(sandbox.DataPath, "S15", clock);
        balances.SetCashBalance("21", PolicyDay, 3 * InstructionAmount);
        return balances;
    }

    private static async Task ReserveInstruction(Pilot pilot, TestClock clock, long message = 920)
    {
        AddAllocationRequest(pilot, clock, message, InstructionAmount);
        var id = pilot.Snapshot().ReceiveRequests.Count;
        var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, id, new(), default));
        await pilot.ReserveAllocations(OwnerAccount, id, ReservationInput(proposal), default);
    }

    private static JsonElement InstructionOrder(JsonElement state) => state.GetProperty("state").GetProperty("orders")[0];
    private static AllocationShare InstructionShare(Pilot pilot) => Assert.Single(Assert.Single(pilot.Snapshot().Allocations).Shares);
}
