using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly JsonSerializerOptions AllocationJson = new(JsonSerializerDefaults.Web);
    private const long MillionToman = 10_000_000;
    private const long Group35 = -3501;
    private const long Group41 = -4101;

    [StageFact]
    public async Task S14PageThreeAtomicallyPersistsThreeBilateralHoldsAndReplaysAfterRestart()
    {
        using var sandbox = PolicySandbox();
        using var store = new StageTests.StageSandbox();
        var clock = PolicyClock();
        var sourcePath = Path.Combine(sandbox.DataPath, "store.json");
        var sourceBytes = File.ReadAllBytes(sourcePath);
        LegacyStage.Import(store.Connection, sourcePath);
        using (var v4 = new StoreDb(store.Connection))
            v4.Database.ExecuteSqlRaw("""
                ALTER TABLE goldsettle."Orders" DROP COLUMN "AllocationPlanId";
                DROP INDEX goldsettle."IX_Orders_SourceInboxId";
                CREATE UNIQUE INDEX "IX_Orders_InboxId" ON goldsettle."Orders" ("InboxId");
                UPDATE goldsettle."Checkpoints" SET "SchemaVersion" = 4;
                """);
        var settings = AllocationSettings() with { StoreConnection = store.Connection };
        using var fake = new FakeKimia(sandbox.DataPath, "S14", clock);
        fake.SetCashBalance("21", PolicyDay, 800 * MillionToman);
        fake.SetCashBalance("35", PolicyDay, 700 * MillionToman);
        fake.SetCashBalance("41", PolicyDay, 900 * MillionToman);
        AllocationReserveInput input;
        JsonElement receipt;
        using (var pilot = new Pilot(settings with { ActivateStagedStore = true }, clock, fake))
        {
            BindAllocationPayers(pilot);
            AddAllocationRequest(pilot, clock, 920, 2000 * MillionToman);
            var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
            Assert.Equal(new[] { "21", "35", "41" }, proposal.GetProperty("shares").EnumerateArray().Select(share => share.GetProperty("payer").GetString()));
            Assert.Equal(new long[] { 800, 700, 500 }, proposal.GetProperty("shares").EnumerateArray().Select(share =>
                long.Parse(share.GetProperty("amountIrr").GetString()!) / MillionToman));
            Assert.Equal("400000000", proposal.GetProperty("shares")[2].GetProperty("remainingToman").GetString());
            Assert.Empty(pilot.Snapshot().Orders);
            S25Evidence("before_three_reservations", pilot, fake);
            input = ReservationInput(proposal);
            receipt = AllocationView(await pilot.ReserveAllocations(OwnerAccount, 1, input, default));
            Assert.Equal(receipt.GetRawText(), AllocationView(await pilot.ReserveAllocations(OwnerAccount, 1, input, default)).GetRawText());
            Assert.Empty(pilot.Snapshot().Entries);
            Assert.All(pilot.Snapshot().Orders, order => Assert.Equal("queued", order.InstructionStatus));
            Assert.False(await pilot.DispatchNextInstruction((_, _, _) => throw new InvalidOperationException("dispatch disabled"), default));
            S25Evidence("after_three_reservations", pilot, fake);
        }
        using (var db = new StoreDb(store.Connection))
        {
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, db.Checkpoints.Single().SchemaVersion);
            Assert.Equal(2000 * MillionToman, db.Orders.Sum(row => row.AmountIrr));
            Assert.All(db.Orders, row => Assert.Equal(input.PlanId, row.AllocationPlanId));
            Assert.Equal(3, db.Outbox.Count());
            Assert.All(db.Outbox, row => Assert.Equal("queued", row.Status));
        }
        var recovery = Path.Combine(store.Root, "s14-recovery");
        using (var pilot = new Pilot(settings, clock, fake))
        {
            Assert.Equal(3, Assert.Single(pilot.Snapshot().Allocations).Shares.Length);
            Assert.Equal(receipt.GetRawText(), AllocationView(await pilot.ReserveAllocations(OwnerAccount, 1, input, default)).GetRawText());
            await Assert.ThrowsAsync<AllocationConflict>(() => pilot.ReserveAllocations(OwnerAccount, 1,
                input with { Versions = input.Versions with { PolicyVersion = 2 } }, default));
            pilot.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery, AllocationEnabled = false }, clock, fake);
        Assert.Equal(3, recovered.Snapshot().Orders.Count);
        Assert.Equal(3, Assert.Single(recovered.Snapshot().Allocations).Shares.Length);
        await Assert.ThrowsAsync<PilotException>(() => recovered.ProposeAllocations(OwnerAccount, 1, new(), default));
        Assert.Equal(sourceBytes, File.ReadAllBytes(sourcePath));
        Assert.DoesNotContain(fake.GetChanges(0).Items, change => change.Pair is not null);
    }

    [StageFact]
    public async Task S14PostgresRaceForSamePayerAllowsExactlyOneLastShare()
    {
        using var sandbox = PolicySandbox();
        using var store = new StageTests.StageSandbox();
        var clock = PolicyClock();
        LegacyStage.Import(store.Connection, Path.Combine(sandbox.DataPath, "store.json"));
        var settings = AllocationSettings() with { StoreConnection = store.Connection, ActivateStagedStore = true };
        using var fake = new FakeKimia(sandbox.DataPath, "S14-race", clock);
        fake.SetCashBalance("21", PolicyDay, 500 * MillionToman);
        using var concurrent = new ConcurrentAllocationBalances(fake);
        using var pilot = new Pilot(settings, clock, concurrent);
        AddAllocationRequest(pilot, clock, 920, 500 * MillionToman);
        AddAllocationRequest(pilot, clock, 921, 500 * MillionToman);
        var first = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default)));
        var second = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 2, new(), default)));
        S25Evidence("before_reservation_race", pilot, fake);
        concurrent.Racing = true;
        var outcomes = await Task.WhenAll(Reserve(1, first), Reserve(2, second));
        Assert.Single(outcomes, result => result);
        Assert.Equal(2, concurrent.RacingReads);
        Assert.Single(pilot.Snapshot().Allocations);
        using var db = new StoreDb(store.Connection);
        Assert.Equal(500 * MillionToman, Assert.Single(db.Orders).AmountIrr);
        Assert.Equal("order:1", Assert.Single(db.Outbox).BusinessKey);
        S25Evidence("after_reservation_race", pilot, fake);
        Assert.Empty(db.Entries);

        async Task<bool> Reserve(int id, AllocationReserveInput command)
        {
            try { await pilot.ReserveAllocations(OwnerAccount, id, command, default); return true; }
            catch (AllocationConflict) { return false; }
        }
    }

    [StageFact]
    public async Task S14FailedTransactionWritesZeroOrdersHoldsOutboxAndPreservesExactIrrOnRetry()
    {
        using var sandbox = PolicySandbox();
        using var store = new StageTests.StageSandbox();
        var clock = PolicyClock();
        LegacyStage.Import(store.Connection, Path.Combine(sandbox.DataPath, "store.json"));
        var settings = AllocationSettings() with { StoreConnection = store.Connection };
        using var fake = new FakeKimia(sandbox.DataPath, "S14-abort", clock);
        fake.SetCashBalance("21", PolicyDay, 1231);
        Guid key;
        using (var pilot = new Pilot(settings with { ActivateStagedStore = true }, clock, fake))
        {
            AddAllocationRequest(pilot, clock, 920, 1231);
            using var db = new StoreDb(store.Connection);
            db.Database.ExecuteSqlRaw("""
                CREATE FUNCTION goldsettle.fail_test_allocation() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'synthetic rollback at allocation commit'; END; $$;
                CREATE CONSTRAINT TRIGGER fail_test_allocation
                AFTER INSERT ON goldsettle."Outbox" DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                EXECUTE FUNCTION goldsettle.fail_test_allocation();
                """);
            var input = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default)));
            key = input.Key;
            await Assert.ThrowsAsync<IOException>(() => pilot.ReserveAllocations(OwnerAccount, 1, input, default));
            Assert.Empty(pilot.Snapshot().Orders);
            Assert.Empty(pilot.Snapshot().Allocations);
            Assert.Empty(db.Orders.AsNoTracking());
            Assert.Empty(db.Outbox.AsNoTracking());
            Assert.Empty(db.Entries.AsNoTracking());
            db.Database.ExecuteSqlRaw("""DROP TRIGGER fail_test_allocation ON goldsettle."Outbox";""");
        }
        using (var pilot = new Pilot(settings, clock, fake))
        {
            Assert.Empty(pilot.Snapshot().Allocations);
            var plan = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default)));
            await pilot.ReserveAllocations(OwnerAccount, 1, plan with { Key = key }, default);
        }
        using (var db = new StoreDb(store.Connection))
        {
            Assert.Equal(1231L, Assert.Single(db.Orders).AmountIrr);
            Assert.Single(db.Outbox);
        }
        using var restarted = new Pilot(settings, clock, fake);
        Assert.Equal("123.1", Assert.Single(restarted.Snapshot().Orders).AllocationToman);
        Assert.Equal(1231L, Assert.Single(Assert.Single(restarted.Snapshot().Allocations).Shares).AmountIrr);
    }

    [Fact]
    public async Task S14PageSevenAndReflectionsSeparateVerifiedAndOpenAmounts()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        var settings = AllocationSettings();
        using var fake = new FakeKimia(sandbox.DataPath, "S14-reflected", clock);
        var original = fake.SetCashBalance("21", PolicyDay, 4000 * MillionToman, []);
        PilotState seed;
        using (var pilot = new Pilot(settings, clock, fake))
        {
            AddAllocationRequest(pilot, clock, 920, 5000 * MillionToman);
            var command = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default)));
            await pilot.ReserveAllocations(OwnerAccount, 1, command, default);
            seed = pilot.Snapshot();
        }
        // S18 contract fixture. The external fake verifies the operation. Only this fixture
        // records the application because there is no S18 posting consumer in S14.
        var pair = fake.Submit("S14-page-seven-application", 3000 * MillionToman, "21", "12").Pair!;
        var reservation = Assert.Single(seed.Allocations);
        var share = Assert.Single(reservation.Shares);
        seed.Allocations[0] = reservation with
        {
            Shares = [share with { Verified = [new(pair.OperationKey, pair.AmountIrr)] }]
        };
        File.WriteAllText(Path.Combine(sandbox.DataPath, "store.json"), JsonSerializer.Serialize(seed, AllocationJson));
        fake.SetCashBalance("21", PolicyDay, 2000 * MillionToman, [pair.OperationKey]);
        using var reopened = new Pilot(settings, clock, fake);
        var current = AllocationView(await reopened.ProposeAllocations(OwnerAccount, 1, new(), default));
        Assert.Equal((1000 * MillionToman).ToString(CultureInfo.InvariantCulture), current.GetProperty("freeIrr").GetString());
        Assert.Equal("1000000000", current.GetProperty("shares")[0].GetProperty("amountToman").GetString());
        Assert.Equal("0", current.GetProperty("shares")[0].GetProperty("remainingToman").GetString());

        fake.SetCashBalance("21", PolicyDay, 5000 * MillionToman, []);
        var unreflected = AllocationView(await reopened.ProposeAllocations(OwnerAccount, 1, new(), default));
        Assert.Equal("1000000000", unreflected.GetProperty("shares")[0].GetProperty("amountToman").GetString());
        fake.SetCashBalance("21", PolicyDay, 5000 * MillionToman);
        var unknown = AllocationView(await reopened.ProposeAllocations(OwnerAccount, 1, new(), default));
        Assert.Equal("reflection_unknown", unknown.GetProperty("candidates")[0].GetProperty("reason").GetString());
        Assert.Empty(unknown.GetProperty("shares").EnumerateArray());
        await Assert.ThrowsAsync<AllocationConflict>(() => reopened.ProposeAllocations(OwnerAccount, 1,
            new(SnapshotVersions: new() { ["21"] = original.Version }), default));
    }

    [Fact]
    public async Task S14MethodCountFloorSplitStaleWatermarkAndDeadlineAreRechecked()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var fake = new FakeKimia(sandbox.DataPath, "S14-limits", clock);
        using var pilot = new Pilot(AllocationSettings(), clock, fake);
        BindAllocationPayers(pilot);
        fake.SetCashBalance("21", PolicyDay, 80);
        fake.SetCashBalance("35", PolicyDay, 65);
        fake.SetCashBalance("41", PolicyDay, 40);
        AddAllocationRequest(pilot, clock, 920, 100, draft => draft with { Minimum = "45", Maximum = "70", Method = "روش نمونه", Count = 2 });
        await Assert.ThrowsAsync<PilotException>(() => pilot.ProposeAllocations(OwnerAccount, 1, new("روش دیگر"), default));
        var limited = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new("روش نمونه"), default));
        Assert.Equal(new[] { "55", "45" }, limited.GetProperty("shares").EnumerateArray().Select(row => row.GetProperty("amountIrr").GetString()));
        Assert.Equal("balance_insufficient", limited.GetProperty("candidates")[2].GetProperty("reason").GetString());
        fake.SetCashBalance("21", PolicyDay, 80);
        await Assert.ThrowsAsync<AllocationConflict>(() => pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(limited), default));
        var renewed = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new("روش نمونه"), default));
        await pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(renewed), default);

        AddAllocationRequest(pilot, clock, 921, 80, draft => draft with { Split = false });
        var unsplit = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 2, new(), default));
        Assert.Empty(unsplit.GetProperty("shares").EnumerateArray());
        AddAllocationRequest(pilot, clock, 922, 50, draft => draft with { Count = 1 });
        var partial = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 3, new(), default));
        Assert.Equal("40", partial.GetProperty("shares")[0].GetProperty("amountIrr").GetString());
        Assert.Equal("1", partial.GetProperty("remainingToman").GetString());
        await pilot.ReserveAllocations(OwnerAccount, 3, ReservationInput(partial), default);
        var noSlots = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 3, new(), default));
        Assert.Empty(noSlots.GetProperty("shares").EnumerateArray());

        AddAllocationRequest(pilot, clock, 923, 10);
        var cutoff = new DateTimeOffset(2026, 1, 15, 18, 0, 0, TimeSpan.FromMinutes(210));
        clock.Now = cutoff.AddSeconds(-1);
        fake.SetCashBalance("21", PolicyDay, 80);
        fake.SetCashBalance("35", PolicyDay, 65);
        fake.SetCashBalance("41", PolicyDay, 40);
        var before = ReservationInput(AllocationView(await pilot.ProposeAllocations(OwnerAccount, 4, new(), default)));
        clock.Now = cutoff;
        await Assert.ThrowsAsync<AllocationConflict>(() => pilot.ReserveAllocations(OwnerAccount, 4, before, default));
        Assert.DoesNotContain(pilot.Snapshot().Allocations, reservation => reservation.RequestId == 4);
        var expired = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 4, new(), default));
        Assert.All(expired.GetProperty("candidates").EnumerateArray(), row => Assert.Equal("deadline", row.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task S14ApiUsesIndependentApprovalQueriesOutboxAndRejectsChangedPolicy()
    {
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, ReceiveOperators()[0]], receiveApprovals: true,
            managerPolicy: PolicySettings, allocationEnabled: true);
        var settings = LoadPolicySettings();
        var clock = PolicyClock();
        using (var pilot = new Pilot(settings, clock))
            AddAllocationRequest(pilot, clock, 920, 500 * MillionToman);
        using (var fake = new FakeKimia(sandbox.DataPath, "S13", clock))
            fake.SetCashBalance("21", PolicyDay, 500 * MillionToman);
        const string proposalPath = "/api/receive-requests/1/allocation-proposal";
        const string reservePath = "/api/receive-requests/1/allocation-reservation";
        var telegram = new FakeTelegram();
        AllocationReserveInput input;
        using (var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock))
        using (var client = Client(host))
        {
            var proposal = await client.PostAsJsonAsync(proposalPath, new AllocationProposalInput());
            Assert.Equal(HttpStatusCode.OK, proposal.StatusCode);
            input = ReservationInput(await proposal.Content.ReadFromJsonAsync<JsonElement>());
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(reservePath, input)).StatusCode);
        }
        using (var host = sandbox.Host(telegram, new FakeModel(), clock: clock))
        using (var client = Client(host))
        {
            var proposal = await client.PostAsJsonAsync(proposalPath, new AllocationProposalInput());
            input = ReservationInput(await proposal.Content.ReadFromJsonAsync<JsonElement>());
            var pilot = host.Services.GetService(typeof(Pilot)) as Pilot ?? throw new InvalidOperationException();
            SetPolicy(pilot, Rule(clock, PolicyAction.StopPosting));
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(reservePath, input)).StatusCode);
            proposal = await client.PostAsJsonAsync(proposalPath, new AllocationProposalInput());
            input = ReservationInput(await proposal.Content.ReadFromJsonAsync<JsonElement>());
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(reservePath, input)).StatusCode);
            using var queued = await client.PostAsJsonAsync("/api/order/1/send", new { });
            Assert.Equal(HttpStatusCode.OK, queued.StatusCode);
            Assert.Equal("queued", (await queued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            Assert.Empty(telegram.Sent);
            Assert.Single(pilot.Snapshot().Orders);
            Assert.Empty(pilot.Snapshot().Entries);
        }
    }

    private static PilotSettings AllocationSettings() => LoadPolicySettings() with
    {
        AllocationEnabled = true, AllocationCustomers = ["35", "41"]
    };
    // D02A: the allocation preview stops/reports when no approved criteria settings exist. These S14
    // regression fixtures seed the approved order through the real preview/confirm domain methods so the
    // existing allocation behaviour under test is unchanged.
    private static readonly string[] DefaultAllocationCriteria = ["EarlierDueDate", "Urgency", "MinimumNumberOfPayments"];
    private static void EnsureAllocationCriteria(Pilot pilot, string[]? order = null)
    {
        if (pilot.Snapshot().AllocationCriteriaSettings.Count > 0) return;
        var preview = pilot.PreviewAllocationCriteriaSettings(OwnerAccount, new(order ?? DefaultAllocationCriteria, 0));
        pilot.ConfirmAllocationCriteriaSettings(OwnerAccount, preview.Preview);
    }
    private static void BindAllocationPayers(Pilot pilot)
    {
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "35", Group35)));
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "41", Group41)));
    }

    private static void AddAllocationRequest(Pilot pilot, TestClock clock, long message, long amount,
        Func<ReceiveDraft, ReceiveDraft>? limits = null)
    {
        EnsureAllocationCriteria(pilot);
        var account = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group12, account.TelegramId, StaffRole.Operator);
        var source = ReceiveSourceFixture(pilot, message, clock.Now);
        var draft = Draft(source.Id) with
        {
            Amount = amount.ToString(CultureInfo.InvariantCulture), Unit = "irr",
            Minimum = null, Maximum = null, Count = null, Method = null
        };
        var created = AllocationView(pilot.CreateReceiveRequest(account, limits?.Invoke(draft) ?? draft));
        pilot.ChangeReceiveRequest(OwnerAccount, created.GetProperty("id").GetInt32(), Approve(1));
    }

    private static JsonElement AllocationView(object value) => JsonSerializer.SerializeToElement(value, AllocationJson);
    private static AllocationReserveInput ReservationInput(JsonElement proposal) => new(proposal.GetProperty("planId").GetGuid(),
        proposal.GetProperty("versions").Deserialize<AllocationVersions>(AllocationJson)!, Guid.NewGuid());

    private sealed class ConcurrentAllocationBalances(IKimiaBalances source) : IKimiaBalances, IDisposable
    {
        private readonly ManualResetEventSlim bothReads = new();
        private int racingReads;
        internal int RacingReads => Volatile.Read(ref racingReads);
        internal bool Racing { get; set; }
        public KimiaSnapshot? GetSnapshot(string customer, KimiaDue due)
        {
            var snapshot = source.GetSnapshot(customer, due);
            if (!Racing) return snapshot;
            if (Interlocked.Increment(ref racingReads) == 2) bothReads.Set();
            if (!bothReads.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return snapshot;
        }
        public void Dispose() => bothReads.Dispose();
    }
}
