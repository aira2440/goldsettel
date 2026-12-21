using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    private static readonly string ManagerToken = new('d', 64);
    private static readonly StaffAccount PolicyManager = Account(104, StaffRole.Manager, ManagerToken);
    private static readonly ManagerPolicySettings PolicySettings = new(20, 60, 2, new()
    {
        [104] = new(["12", "21"], GlobalEmergency: true)
    });
    private static readonly DateOnly PolicyDay = DateOnly.Parse(Day);
    private const long LargeAmount = 21_000_000_000L;
    private static readonly PolicyCandidate Allocation = new(PolicyStage.Allocation, 1, 2, "21", Group21, 1, LargeAmount);
    private static readonly PolicyCandidate Posting = Allocation with { Stage = PolicyStage.Posting };
    private static readonly PolicyExecutionChecks ClearChecks =
        new(null, LargeAmount, PolicyCheck.Passed, PolicyCheck.Passed, PolicyCheck.Passed);

    [Fact]
    public async Task S13LargeAmountAndNullableCreditUseFreshIndependentSnapshot()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var fake = new FakeKimia(sandbox.DataPath, "S13-test", clock);
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock, fake);
        var watermark = fake.SetCashBalance("21", PolicyDay, LargeAmount);
        var decision = await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default);
        Assert.Equal(PolicyDisposition.Eligible, decision.Disposition);
        Assert.Null(decision.CreditIrr);
        Assert.Equal(watermark.Version, decision.SnapshotVersion);
        Assert.Equal(watermark.AsOf, decision.SnapshotAsOf);

        SetPolicy(pilot, Rule(clock, PolicyAction.Restrictions) with { MinimumCreditIrr = "0" });
        var unknown = await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default);
        var zero = await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks with { CreditIrr = 0 }, default);
        Assert.Equal("explicit_restriction", unknown.Reason);
        Assert.Null(unknown.CreditIrr);
        Assert.Equal(PolicyDisposition.Eligible, zero.Disposition);
        Assert.Equal(0L, zero.CreditIrr);
        fake.SetCashBalance("21", PolicyDay, null);
        Assert.Equal("balance_unknown", (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks with { CreditIrr = 0 }, default)).Reason);
        fake.SetCashBalance("21", PolicyDay, 0);
        Assert.Equal("balance_insufficient", (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks with { CreditIrr = 0 }, default)).Reason);
        Assert.DoesNotContain(fake.GetChanges(0).Items, change => change.Pair is not null);
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Empty(pilot.Snapshot().Orders);
    }

    [Fact]
    public async Task S13StaleBalanceBlocksBothStagesAndPriorityCannotOverrideExplicitOrRequestCaps()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var fake = new FakeKimia(sandbox.DataPath, "S13-test", clock);
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock, fake);
        fake.SetCashBalance("21", PolicyDay, LargeAmount + 1);
        SetPolicy(pilot, Rule(clock, PolicyAction.Priority) with { Payer = "21" });
        Assert.True((await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default)).Priority);
        Assert.Equal("request_limits", (await pilot.EvaluatePolicy(Allocation with { AmountIrr = LargeAmount + 1 },
            (_, _) => ClearChecks with { RemainingIrr = LargeAmount + 1 }, default)).Reason);
        SetPolicy(pilot, Rule(clock, PolicyAction.Restrictions) with { MaximumIrr = "100" });
        Assert.Equal("explicit_restriction", (await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default)).Reason);
        clock.Now = clock.Now.AddSeconds(61);
        foreach (var candidate in new[] { Allocation, Posting })
        {
            var decision = await pilot.EvaluatePolicy(candidate with { AmountIrr = 100 }, (_, _) => ClearChecks, default,
                _ => throw new InvalidOperationException("Stale snapshot authorized an operation."));
            Assert.Equal("snapshot_stale", decision.Reason);
        }
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        Assert.Equal(PolicyDisposition.Eligible, (await pilot.EvaluatePolicy(Posting with { AmountIrr = 100 },
            (_, _) => ClearChecks, default)).Disposition);
    }

    [Fact]
    public async Task S13StopStagesExpireIndependentlyAndExclusivePayerAndExtensionStayScoped()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var fake = new FakeKimia(sandbox.DataPath, "S13-test", clock);
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock, fake);
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        SetPolicy(pilot, Rule(clock, PolicyAction.StopPosting) with { ExpiresAt = clock.Now.AddSeconds(10) });
        Assert.Equal(PolicyDisposition.Stopped, (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Disposition);
        Assert.Equal(PolicyDisposition.Eligible, (await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default)).Disposition);
        SetPolicy(pilot, Rule(clock, PolicyAction.StopAllocation) with { ExpiresAt = clock.Now.AddSeconds(20) });
        clock.Now = clock.Now.AddSeconds(10);
        Assert.Equal(PolicyDisposition.Eligible, (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Disposition);
        Assert.Equal(PolicyDisposition.Stopped, (await pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default)).Disposition);
        clock.Now = clock.Now.AddSeconds(10);
        SetPolicy(pilot, Rule(clock, PolicyAction.ExclusivePayer) with { Payer = "21" });
        Assert.Equal("exclusive_payer", (await pilot.EvaluatePolicy(Allocation with { Payer = "12", PayerChat = Group12 },
            (_, _) => ClearChecks, default)).Reason);
        var extendedDay = PolicyDay.AddDays(1);
        var extension = Rule(clock, PolicyAction.Extension) with { Scope = new("12", PolicyDay, 1), ExtendedDue = extendedDay };
        SetPolicy(pilot, extension);
        Assert.Equal("snapshot_missing", (await pilot.EvaluatePolicy(Posting, (_, due) =>
        {
            Assert.Equal(extendedDay, due);
            return ClearChecks;
        }, default)).Reason);
        fake.SetCashBalance("21", extendedDay, LargeAmount);
        Assert.Equal(PolicyDisposition.Eligible, (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Disposition);
        SetPolicy(pilot, Rule(clock, PolicyAction.StopPosting) with { Scope = new("12", extendedDay), ExpiresAt = clock.Now.AddSeconds(1) });
        Assert.Equal(PolicyDisposition.Stopped, (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Disposition);
        clock.Now = clock.Now.AddSeconds(1);
        SetPolicy(pilot, Rule(clock, PolicyAction.Priority) with { Scope = new("12", extendedDay), Payer = "12" });
        Assert.Equal("policy_conflict", (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Reason);
        pilot.ChangeReceiveRequest(OwnerAccount, 1, new("freeze", 2, Reason: "انصراف آزمایشی"));
        Assert.Throws<PolicyConflict>(() => pilot.PreviewPolicy(PolicyManager, extension));
        Assert.Equal("request_unavailable", (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Reason);
        Assert.Equal("cancelled", Assert.Single(pilot.Snapshot().ReceiveRequests).Status);
    }

    [Fact]
    public async Task S13NewerShortPolicyDoesNotHideOlderActiveStopPolicy()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var fake = new FakeKimia(sandbox.DataPath, "S13-test", clock);
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock, fake);
        var start = clock.Now;
        SetPolicy(pilot, new PolicyDraft(new("12", PolicyDay), PolicyAction.StopPosting, start, start.AddDays(10)));
        clock.Now = start.AddDays(1);
        SetPolicy(pilot, new PolicyDraft(new("12", PolicyDay), PolicyAction.StopPosting, clock.Now, clock.Now.AddDays(1)));
        int[] ActiveVersions() => JsonSerializer.SerializeToElement(pilot.PolicyStatus(PolicyManager, "12", PolicyDay))
            .GetProperty("activeVersions").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        // While both are active the newer policy wins.
        clock.Now = start.AddDays(1).AddHours(1);
        Assert.Equal([2], ActiveVersions());
        Assert.Equal("policy_stop", (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Reason);
        // After the newer policy expires, the older still-active policy remains effective.
        clock.Now = start.AddDays(3).AddHours(1);
        Assert.Equal([1], ActiveVersions());
        var held = await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default);
        Assert.Equal(PolicyDisposition.Stopped, held.Disposition);
        Assert.Equal("policy_stop", held.Reason);
        // Once the older policy also expires, posting becomes eligible again.
        clock.Now = start.AddDays(10).AddHours(1);
        Assert.Empty(ActiveVersions());
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        Assert.Equal(PolicyDisposition.Eligible, (await pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default)).Disposition);
    }

    [Fact]
    public async Task S13EmergencyStopSurvivesRestartAndResumeRerunsTimeDuplicateAndBalance()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        var settings = LoadPolicySettings();
        using var fake = new FakeKimia(sandbox.DataPath, "S13-test", clock);
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        using (var pilot = PreparePolicyRequest(settings, clock, fake))
        {
            var request = Assert.Single(pilot.Snapshot().ReceiveRequests);
            LegacyOrderFixture.Add(pilot, new(1, "12", "21", Day, 10, 0, IbanOne, request.MessageId, Group12, Group21,
                ReceiveRequestId: request.Id, AccountVersion: 1));
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
            Assert.Throws<PilotException>(() => pilot.QueueInstruction(BaselineTests.OwnerAccount, 1));
            Assert.NotNull(pilot.AddIncoming(Group21, 913, CustomerSender, "text", "ورودی آزمایشی در حال توقف",
                clock.Now, null, null, "", null));
        }
        using var restarted = new Pilot(settings, clock, fake);
        Assert.Equal(2, restarted.Snapshot().Messages.Count);
        Assert.Equal("pending", Assert.Single(restarted.Snapshot().Orders).SendStatus);
        int starts = 0;
        void Begin(PolicyDecision decision) => starts++;
        Assert.Equal("emergency_stop", (await restarted.EvaluatePolicy(Posting, (_, _) => ClearChecks, default, Begin)).Reason);
        SetPolicy(restarted, Emergency(clock, PolicyAction.EmergencyResume));
        Assert.Equal("execution_checks", (await restarted.EvaluatePolicy(Posting, (_, _) =>
            ClearChecks with { TimeCheck = PolicyCheck.Failed }, default, Begin)).Reason);
        Assert.Equal("execution_checks", (await restarted.EvaluatePolicy(Posting, (_, _) =>
            ClearChecks with { DuplicateCheck = PolicyCheck.Failed }, default, Begin)).Reason);
        fake.SetCashBalance("21", PolicyDay, 0);
        Assert.Equal("balance_insufficient", (await restarted.EvaluatePolicy(Posting, (_, _) => ClearChecks, default, Begin)).Reason);
        Assert.Equal(0, starts);
        fake.SetCashBalance("21", PolicyDay, LargeAmount);
        Assert.Equal(PolicyDisposition.Eligible, (await restarted.EvaluatePolicy(Posting, (_, _) => ClearChecks, default, Begin)).Disposition);
        Assert.Equal(1, starts);
        Assert.Empty(restarted.Snapshot().Entries);
    }

    [Fact]
    public async Task S13TimeoutAndConcurrentStopDoNotBlockIntakeOrBeginWork()
    {
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        using var timeout = new BlockingBalances(clock);
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock, timeout);
        var working = pilot.EvaluatePolicy(Allocation, (_, _) => ClearChecks, default, _ =>
            throw new InvalidOperationException("Timed-out snapshot authorized an operation."));
        await timeout.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(pilot.AddIncoming(Group21, 914, CustomerSender, "text", "ورودی هم‌زمان آزمایشی",
            clock.Now, null, null, "", null));
        Assert.Equal("snapshot_unavailable", (await working.WaitAsync(TimeSpan.FromSeconds(5))).Reason);
        timeout.Release.Set();
        using var waiting = new BlockingBalances(clock);
        timeout.Next = waiting;
        var queued = pilot.EvaluatePolicy(Posting, (_, _) => ClearChecks, default, _ =>
            throw new InvalidOperationException("Concurrent emergency stop authorized an operation."));
        await waiting.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
        waiting.Release.Set();
        Assert.Equal("emergency_stop", (await queued).Reason);
        Assert.Empty(pilot.Snapshot().Entries);
    }

    [Fact]
    public async Task S13ApiRequiresManagerAndIndependentApprovalAndKeepsBalanceScope()
    {
        var staff = new[] { PolicyManager, ReceiveOperators()[0], Account(105, StaffRole.Support, new string('e', 64)) };
        using var sandbox = new Sandbox(additionalStaff: staff, managerPolicy: PolicySettings);
        var clock = PolicyClock();
        using (var pilot = new Pilot(LoadPolicySettings(), clock))
            pilot.Allow(OwnerAccount, Group12, staff[1].TelegramId, StaffRole.Operator);
        using (var fake = new FakeKimia(sandbox.DataPath, "S13", clock))
        {
            fake.SetCashBalance("12", PolicyDay, null);
            fake.SetCashBalance("21", PolicyDay, 0);
        }
        var balancePath = "/api/balances?due=" + Day + "&asset=Cash&customer=";
        var previewPath = "/api/policies/preview";
        var confirmPath = "/api/policies/confirm";
        var command = Emergency(clock, PolicyAction.EmergencyStop);
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false, clock: clock))
        {
            using var client = Client(host);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(previewPath, command)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
            var unknown = await client.GetFromJsonAsync<JsonElement>(balancePath + "12");
            Assert.Equal(JsonValueKind.Null, unknown.GetProperty("cashIrr").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(balancePath + "21")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", new string('e', 64));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(balancePath + "12")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
            var zero = await client.GetFromJsonAsync<JsonElement>(balancePath + "21");
            Assert.Equal("0", zero.GetProperty("cashIrr").GetString());
            Assert.Equal(2, zero.GetProperty("version").GetInt64());
            var preview = await (await client.PostAsJsonAsync(previewPath, command)).Content.ReadFromJsonAsync<PolicyPreview>();
            Assert.Equal(2, preview!.Groups.Length);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(confirmPath, new PolicyConfirmation(preview.Preview))).StatusCode);
        }
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock))
        {
            using var client = Client(host);
            client.DefaultRequestHeaders.Authorization = new("Bearer", ManagerToken);
            var response = await client.PostAsJsonAsync(previewPath, command);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var preview = await response.Content.ReadFromJsonAsync<PolicyPreview>();
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(confirmPath, new PolicyConfirmation(Guid.NewGuid()))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(confirmPath, new PolicyConfirmation(preview!.Preview))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(confirmPath, new PolicyConfirmation(preview.Preview))).StatusCode);
            var status = await client.GetFromJsonAsync<JsonElement>("/api/policies?customer=12&due=" + Day);
            Assert.True(status.GetProperty("emergencyStopped").GetBoolean());
            Assert.Equal("104", status.GetProperty("policies")[0].GetProperty("actor").GetString());
        }
    }

    [Fact]
    public void S13PreviewExpiryConcurrentVersionAndAffectedRequestReview()
    {
        var otherManager = Account(106, StaffRole.Manager, new string('f', 64));
        var limitedSettings = PolicySettings with { Scopes = new(PolicySettings.Scopes!) { [106] = new(["12"]) } };
        using var sandbox = new Sandbox(additionalStaff: [PolicyManager, otherManager, ReceiveOperators()[0]],
            receiveApprovals: true, managerPolicy: limitedSettings);
        var clock = PolicyClock();
        using var pilot = PreparePolicyRequest(LoadPolicySettings(), clock);
        Assert.Throws<ScopeDenied>(() => pilot.PolicyStatus(otherManager, "21", PolicyDay));
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(otherManager, Emergency(clock, PolicyAction.EmergencyStop)));
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(otherManager, Rule(clock, PolicyAction.StopPosting) with { Scope = new("21", PolicyDay) }));
        SetPolicy(pilot, Rule(clock, PolicyAction.ExclusivePayer) with { Payer = "21" });
        Assert.Throws<ScopeDenied>(() => pilot.PreviewPolicy(otherManager, Rule(clock, PolicyAction.ExclusivePayer) with { Payer = "21" }));
        var scoped = JsonSerializer.SerializeToElement(pilot.PolicyStatus(otherManager, "12", PolicyDay), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(JsonValueKind.Null, scoped.GetProperty("policies")[0].GetProperty("rule").GetProperty("payer").ValueKind);
        Assert.Throws<PolicyConflict>(() => pilot.PreviewPolicy(otherManager, Rule(clock, PolicyAction.Priority) with { Payer = "12" }));
        var stop = Rule(clock, PolicyAction.StopPosting);
        var old = pilot.PreviewPolicy(PolicyManager, stop);
        var other = pilot.PreviewPolicy(otherManager, stop);
        Assert.Equal(2L, pilot.ConfirmPolicy(otherManager, other.Preview).Version);
        Assert.Throws<PolicyConflict>(() => pilot.ConfirmPolicy(PolicyManager, old.Preview));
        var expired = pilot.PreviewPolicy(PolicyManager, stop);
        clock.Now = expired.ConfirmBefore;
        Assert.Throws<PolicyConflict>(() => pilot.ConfirmPolicy(PolicyManager, expired.Preview));
        var changed = pilot.PreviewPolicy(PolicyManager, stop);
        pilot.ChangeReceiveRequest(OwnerAccount, 1, new("increase", 2, DeltaIrr: "1", Key: "S13-test-increase", Evidence: "آزمایشی"));
        Assert.Throws<PolicyConflict>(() => pilot.ConfirmPolicy(PolicyManager, changed.Preview));
        Assert.Equal(2, pilot.Snapshot().Policies.Count);
    }

    [StageFact]
    public void S13PostgresProjectionUpgradeRestartAndRecoveryPreserveStopAndOriginalCounts()
    {
        using var store = new StageTests.StageSandbox();
        using var sandbox = PolicySandbox();
        var clock = PolicyClock();
        var source = Path.Combine(sandbox.DataPath, "store.json");
        var before = File.ReadAllBytes(source);
        LegacyStage.Import(store.Connection, source);
        var settings = LoadPolicySettings() with { StoreConnection = store.Connection };
        using (var pilot = new Pilot(settings with { ActivateStagedStore = true }, clock))
        {
            Assert.Empty(pilot.Snapshot().Policies);
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
            Assert.Equal(2, pilot.Snapshot().Bindings.Count);
            Assert.Empty(pilot.Snapshot().Messages);
        }
        var recovery = Path.Combine(store.Root, "s13-recovery");
        using (var restarted = new Pilot(settings, clock))
        {
            Assert.Equal(1L, Assert.Single(restarted.Snapshot().Policies).Version);
            Assert.Empty(restarted.Snapshot().Orders);
            Assert.Empty(restarted.Snapshot().Entries);
            restarted.RollbackTo(recovery);
        }
        using var recovered = new Pilot(settings with { StoreConnection = null, DataPath = recovery }, clock);
        Assert.Equal(PolicyAction.EmergencyStop, Assert.Single(recovered.Snapshot().Policies).Rule.Action);
        Assert.Equal(2, recovered.Snapshot().Bindings.Count);
        Assert.Equal(before, File.ReadAllBytes(source));
    }

    private static Sandbox PolicySandbox() => new(additionalStaff: [PolicyManager, ReceiveOperators()[0]],
        receiveApprovals: true, managerPolicy: PolicySettings);
    private static TestClock PolicyClock() => new() { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
    private static PilotSettings LoadPolicySettings() => PilotSettings.Load(AppContext.BaseDirectory);
    private static PolicyDraft Rule(TestClock clock, PolicyAction action) =>
        new(new("12", PolicyDay), action, clock.Now, clock.Now.AddHours(1));
    private static PolicyDraft Emergency(TestClock clock, PolicyAction action) => new(null, action, clock.Now, null);
    private static void SetPolicy(Pilot pilot, PolicyDraft rule) =>
        pilot.ConfirmPolicy(PolicyManager, pilot.PreviewPolicy(PolicyManager, rule).Preview);

    private static Pilot PreparePolicyRequest(PilotSettings settings, TestClock clock, IKimiaBalances? balances = null)
    {
        var pilot = new Pilot(settings, clock, balances);
        var operatorAccount = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group12, operatorAccount.TelegramId, StaffRole.Operator);
        var source = ReceiveSourceFixture(pilot, 910, clock.Now);
        pilot.CreateReceiveRequest(operatorAccount, Draft(source.Id) with
        {
            Amount = "21000000000", Unit = "irr", Minimum = null, Maximum = null
        });
        pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1));
        return pilot;
    }

    private sealed class BlockingBalances(TestClock clock) : IKimiaBalances, IDisposable
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEventSlim Release { get; } = new();
        private ManualResetEventSlim Finished { get; } = new();
        internal BlockingBalances? Next { get; set; }
        public KimiaSnapshot GetSnapshot(string customer, KimiaDue due)
        {
            if (Next is not null) return Next.GetSnapshot(customer, due);
            Started.TrySetResult();
            try
            {
                if (!Release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
                return new(customer, due, LargeAmount, null, null, clock.Now, 1);
            }
            finally { Finished.Set(); }
        }
        public void Dispose()
        {
            Release.Set();
            if (Started.Task.IsCompleted) Finished.Wait(TimeSpan.FromSeconds(8));
            Release.Dispose();
            Finished.Dispose();
        }
    }
}
