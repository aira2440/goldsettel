using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    private static void SeedRuntimeKimia(Sandbox sandbox, TestClock clock)
    {
        using var seed = new FakeKimia(sandbox.DataPath, "S13", clock);
        seed.SetCashBalance("21", PolicyDay, 3 * InstructionAmount);
    }

    [Fact]
    public async Task S17FixRuntimeProviderMustReleaseInvalidatedUnpostedClaim()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var runtimeBalances = new PolicyFakeBalances(settings, clock);
        using var pilot = new Pilot(settings, clock, runtimeBalances);
        await MatchInstruction(pilot, clock, 920, 711);
        var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
        first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        var originalClaimId = Assert.IsType<Guid>(first.Match!.PaymentId);
        Assert.NotNull(pilot.CurrentPaymentClaim(originalClaimId));
        first = ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
        Assert.Null(pilot.CurrentPaymentClaim(originalClaimId));
        var second = await MatchReceipt(pilot, 972, 711, 2, amount: 100, tracking: "AB-0010", time: "17:17:00");
        second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
        Assert.Equal("matched", second.Status);
        Assert.Empty(second.Match!.Reasons);
        var old = pilot.Snapshot().PaymentClaims.Single(c => c.Id == originalClaimId);
        Assert.True(old.Invalidation!.CapacityReleased);
        Assert.Equal("unposted", old.FinancialState);
        Assert.Equal(KimiaOutcome.NotFound, runtimeBalances.Lookup(old.OperationKey).Outcome);
        var excess = await MatchReceipt(pilot, 973, 711, 3, amount: 1132, tracking: "AB-0011");
        excess = ActMatch(pilot, ActMatch(pilot, excess, "claim"), "recheck");
        Assert.Contains("OverShare", excess.Match!.Reasons);
        Assert.Equal("1131", excess.Match.RemainingIrr);
        Assert.Empty(pilot.Snapshot().Entries);
        using var ledger = new FakeKimia(sandbox.DataPath, "S13", clock);
        AssertMatchInvariants(pilot, ledger);
    }

    [Fact]
    public async Task S17FixRuntimeActualApplicationDiAndReviewApi()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        // Prepopulate synthetic evidence only; all claim/correction/recheck actions
        // below use the genuine application service graph and review endpoints.
        using (var seed = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock)))
        {
            await MatchInstruction(seed, clock, 920, 711);
            await MatchReceipt(seed, 971, 711, 1, amount: 1231);
            await MatchReceipt(seed, 972, 711, 2, amount: 100, tracking: "AB-0010");
            await MatchReceipt(seed, 973, 711, 3, amount: 1132, tracking: "AB-0011");
        }
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var client = Client(host);
        var balances = host.Services.GetRequiredService<IKimiaBalances>();
        Assert.IsType<PolicyFakeBalances>(balances);
        var lookup = Assert.IsAssignableFrom<IKimiaLookup>(balances);
        Assert.Same(lookup, host.Services.GetRequiredService<IKimiaLookup>());
        Assert.Equal(3 * InstructionAmount, balances.GetSnapshot("21", new(PolicyDay, KimiaAsset.Cash))!.CashIrr);
        var items = (await Queue(client)).OrderBy(i => i.MessageId).ToArray();
        Assert.Equal(3, items.Length);
        var first = await Change(client, await Change(client, items[0], "claim"), "recheck");
        Assert.Equal("matched", first.Status);
        var id = Assert.IsType<Guid>(first.Match!.PaymentId);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var original = Assert.IsType<PaymentClaim>(pilot.CurrentPaymentClaim(id));
        Assert.Equal(KimiaOutcome.NotFound, lookup.Lookup(original.OperationKey).Outcome);
        using var response = await client.PostAsJsonAsync("/api/review/queue/" + first.MessageId,
            new ReviewCommand(first.SlipId, first.Version, "save_field", "tracking", "AB-0008",
                "synthetic evidence", "synthetic correction", Label: "tracking"));
        response.EnsureSuccessStatusCode();
        var corrected = (await response.Content.ReadFromJsonAsync<ReviewItem>())!;
        Assert.Contains("claim_evidence_changed", corrected.Match!.Reasons);
        Assert.Null(pilot.CurrentPaymentClaim(id));
        var invalidated = Assert.Single(pilot.Snapshot().PaymentClaims);
        Assert.True(invalidated.Invalidation!.CapacityReleased);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(invalidated with { Invalidation = null }));
        var second = await Change(client, await Change(client, items[1], "claim"), "recheck");
        Assert.Equal("matched", second.Status);
        Assert.Empty(second.Match!.Reasons);
        var excess = await Change(client, await Change(client, items[2], "claim"), "recheck");
        Assert.Equal("1131", excess.Match!.RemainingIrr);
        Assert.Contains("OverShare", excess.Match.Reasons);
        Assert.Empty((await State(client)).GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(pilot.Snapshot().Entries);
        using var journal = new FakeKimia(sandbox.DataPath, "S13", clock);
        AssertMatchInvariants(pilot, journal);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing_directory")]
    [InlineData("corrupt")]
    [InlineData("empty")]
    [InlineData("inconsistent")]
    [InlineData("inconsistent_snapshot")]
    [InlineData("foreign_pair")]
    [InlineData("inaccessible")]
    [InlineData("leased")]
    [InlineData("verified")]
    public async Task S17FixRuntimeUnavailableOrVerifiedJournalCannotReleaseCapacity(string condition)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var provider = new PolicyFakeBalances(settings, clock);
        Guid id;
        PaymentClaim original;
        var directory = Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13");
        var path = Path.Combine(directory, "journal.json");
        using (var pilot = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            id = first.Match!.PaymentId!.Value;
            original = Assert.Single(pilot.Snapshot().PaymentClaims);
            Assert.Equal("unposted", original.FinancialState);
            FakeKimia? lease = null;
            var prior = File.ReadAllBytes(path);
            try
            {
                switch (condition)
                {
                    case "missing": File.Delete(path); break;
                    case "missing_directory": Directory.Move(directory, directory + ".held"); break;
                    case "corrupt": File.WriteAllText(path, "{invalid journal"); break;
                    case "empty": File.WriteAllText(path, "[]"); break;
                    case "inconsistent": File.WriteAllText(path, "[{\"version\":2}]"); break;
                    case "inconsistent_snapshot": File.WriteAllText(path, "[{\"version\":1,\"snapshot\":{\"version\":1}}]"); break;
                    case "foreign_pair":
                        using (var foreign = new FakeKimia(sandbox.DataPath, "S15", clock))
                            foreign.Submit("synthetic-foreign", 100, "21", "12");
                        File.Copy(Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S15", "journal.json"), path, true);
                        break;
                    case "inaccessible": File.Move(path, path + ".held"); Directory.CreateDirectory(path); break;
                    case "leased": lease = new FakeKimia(sandbox.DataPath, "S13", clock); break;
                    case "verified":
                        using (var writer = new FakeKimia(sandbox.DataPath, "S13", clock))
                        {
                            var verified = writer.Submit(original.OperationKey, 1231, "21", "12");
                            Assert.Equal(KimiaOutcome.VerifiedPair, verified.Outcome);
                        }
                        break;
                }
                var before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                var lookup = provider.Lookup(original.OperationKey);
                Assert.Equal(condition == "verified" ? KimiaOutcome.VerifiedPair : KimiaOutcome.Conflict, lookup.Outcome);
                var action = Task.Run(() => ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking"));
                await action.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
                Assert.Null(pilot.CurrentPaymentClaim(id));
                Assert.Equal(before, File.Exists(path) ? File.ReadAllBytes(path) : null);
                var second = await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0010");
                second = ActMatch(pilot, ActMatch(pilot, second, "claim"), "recheck");
                Assert.Contains("OverShare", second.Match!.Reasons);
                Assert.Equal("0", second.Match.RemainingIrr);
                Assert.Empty(pilot.Snapshot().Entries);
            }
            finally
            {
                lease?.Dispose();
                if (condition == "missing_directory") Directory.Move(directory + ".held", directory);
                else if (condition == "inaccessible") { Directory.Delete(path); File.Move(path + ".held", path); }
                else if (condition != "verified") File.WriteAllBytes(path, prior);
            }
        }
        using var restarted = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock));
        var historical = Assert.Single(restarted.Snapshot().PaymentClaims);
        Assert.Equal(id, historical.Id);
        Assert.False(historical.Invalidation!.CapacityReleased);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(historical with { Invalidation = null }));
        var blocked = restarted.Queue(OwnerAccount, AllReviews).OrderBy(i => i.MessageId).Last();
        blocked = ActMatch(restarted, blocked, "recheck");
        Assert.Contains("OverShare", blocked.Match!.Reasons);
        Assert.Equal("0", blocked.Match.RemainingIrr);
        Assert.Empty(restarted.Snapshot().Entries);
        Assert.Equal(condition == "verified" ? KimiaOutcome.VerifiedPair : KimiaOutcome.NotFound, provider.Lookup(original.OperationKey).Outcome);
    }

    [Fact]
    public void S17FixRuntimeLookupSharesAuthoritativeNamespaceAndNeverCreatesJournal()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        var provider = new PolicyFakeBalances(LoadPolicySettings(), clock);
        Assert.Equal(KimiaOutcome.Conflict, provider.Lookup("missing").Outcome);
        Assert.False(Directory.Exists(Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13")));
        Assert.Null(provider.GetSnapshot("21", new(PolicyDay, KimiaAsset.Cash)));
        Assert.Equal(KimiaOutcome.Conflict, provider.LookupReference("missing").Outcome);
        SeedRuntimeKimia(sandbox, clock);
        KimiaDocumentPair pair, correction;
        using (var writer = new FakeKimia(sandbox.DataPath, "S13", clock))
        {
            pair = writer.Submit("synthetic-operation", 100, "21", "12").Pair!;
            writer.SetCashBalance("21", PolicyDay, 3 * InstructionAmount, [pair.OperationKey]);
            writer.SetGoldBalance("21", PolicyDay, 1.25m, "fixture-unit");
            correction = writer.Correct("synthetic-correction", pair.OperationKey).Pair!;
        }
        using (var other = new FakeKimia(sandbox.DataPath, "S15", clock))
            other.Submit("other-namespace", 200, "21", "12");
        Assert.Equal(pair, provider.Lookup(pair.OperationKey).Pair);
        Assert.Equal(pair, provider.LookupReference(pair.RefA).Pair);
        Assert.Equal(pair, provider.LookupReference(pair.RefB).Pair);
        Assert.Equal(correction, provider.Lookup(correction.OperationKey).Pair);
        Assert.Equal(KimiaOutcome.NotFound, provider.Lookup("other-namespace").Outcome);
        Assert.Equal(KimiaOutcome.NotFound, provider.LookupReference("unknown-reference").Outcome);
        Assert.Equal(3 * InstructionAmount, provider.GetSnapshot("21", new(PolicyDay, KimiaAsset.Cash))!.CashIrr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S17FixRuntimeUnavailableJournalDoesNotPreventApplicationIntake(bool corrupt)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        if (corrupt)
        {
            SeedRuntimeKimia(sandbox, clock);
            File.WriteAllText(Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13", "journal.json"), "invalid");
        }
        var transport = new FakeTelegram();
        using var host = sandbox.Host(transport, new FakeModel(), clock: clock);
        using var client = Client(host);
        Assert.Equal(KimiaOutcome.Conflict, host.Services.GetRequiredService<IKimiaLookup>().Lookup("missing").Outcome);
        transport.Enqueue(Update(1, Group12, 73, "synthetic new"));
        var state = await Until(client, s => Rows(s).Any(x => x.GetProperty("messageId").GetInt64() == 73 && x.GetProperty("status").GetString() == "review"));
        Assert.Empty(state.GetProperty("state").GetProperty("entries").EnumerateArray());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("partially_posted")]
    [InlineData("verified")]
    [InlineData("submitted")]
    public async Task S17FixRuntimeUncertainFinancialStatePersistsProtection(string state)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var provider = new PolicyFakeBalances(settings, clock);
        using (var pilot = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
        }
        MutateMatchStore(sandbox, s => s.PaymentClaims[0] = s.PaymentClaims[0] with { FinancialState = state });
        using (var pilot = new Pilot(settings, clock, provider))
        {
            var first = Assert.Single(pilot.Queue(OwnerAccount, AllReviews));
            ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
            Assert.False(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        }
        using var restarted = new Pilot(settings, clock, provider);
        var historical = Assert.Single(restarted.Snapshot().PaymentClaims);
        Assert.Equal(state, historical.FinancialState);
        Assert.False(historical.Invalidation!.CapacityReleased);
        var second = await MatchReceipt(restarted, 972, 711, 2, tracking: "AB-0010");
        second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
        Assert.Contains("OverShare", second.Match!.Reasons);
        Assert.Equal("0", second.Match.RemainingIrr);
        Assert.Empty(restarted.Snapshot().Entries);
    }

    [Fact]
    public async Task S17FixRuntimeTimeoutAndMissingCapabilityPersistProtection()
    {
        foreach (var timeout in new[] { true, false })
        {
            using var sandbox = MatchSandbox();
            var clock = PolicyClock();
            SeedRuntimeKimia(sandbox, clock);
            var settings = LoadPolicySettings();
            var provider = new PolicyFakeBalances(settings, clock);
            using (var pilot = new Pilot(settings, clock, provider))
            {
                await MatchInstruction(pilot, clock, 920, 711);
                var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
                ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            }
            using (var writer = new FakeKimia(sandbox.DataPath, "S13", clock))
            using (var held = new Pilot(settings, clock, timeout ? new ClaimLookupFixture(writer, "timeout") : null))
            {
                ActMatch(held, Assert.Single(held.Queue(OwnerAccount, AllReviews)), "save_field", "tracking", "AB-0008", "tracking");
                Assert.False(Assert.Single(held.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
            }
            using var restarted = new Pilot(settings, clock, provider);
            Assert.False(Assert.Single(restarted.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
            var second = await MatchReceipt(restarted, 972, 711, 2, tracking: "AB-0010");
            second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
            Assert.Equal("0", second.Match!.RemainingIrr);
            Assert.Contains("OverShare", second.Match.Reasons);
            Assert.Empty(restarted.Snapshot().Entries);
        }
    }

    [Fact]
    public async Task S17FixRuntimeRepeatedConcurrentCorrectionAndRevalidationSurviveRestart()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var provider = new PolicyFakeBalances(settings, clock);
        Guid originalId;
        PaymentClaimInvalidation invalidation;
        using (var pilot = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            clock.Now = AtSettlement("17:55:30");
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231, time: "17:55:00", sentAt: AtSettlement("17:55:10"));
            clock.Now = AtSettlement("18:02:00");
            pilot.CloseSettlementDay(OwnerAccount, new(PolicyDay, "Synthetic closure"));
            clock.Now = AtSettlement("18:03:00");
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            Assert.Equal("matched", first.Status);
            Assert.Equal("OrdinaryEligible", first.TimingEvidence!.Reason);
            originalId = first.Match!.PaymentId!.Value;
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyStop));
            Assert.Null(pilot.CurrentPaymentClaim(originalId));
            Assert.Null(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation);
            SetPolicy(pilot, Emergency(clock, PolicyAction.EmergencyResume));
            // Temporary policy restrictions alone must never invalidate a claim.
            var until = clock.Now.AddSeconds(3);
            SetPolicy(pilot, Rule(clock, PolicyAction.StopAllocation) with { ExpiresAt = until });
            Assert.Null(pilot.CurrentPaymentClaim(originalId));
            Assert.Null(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation);
            clock.Now = until.AddSeconds(1);
            var second = await MatchReceipt(pilot, 972, 711, 2, tracking: "AB-0010");
            second = ActMatch(pilot, second, "claim");
            var results = await Task.WhenAll(Task.Run(() => ActMatch(pilot, first, "save_field", "amount", "900")),
                Task.Run(() => ActMatch(pilot, second, "recheck")));
            invalidation = Assert.Single(pilot.Snapshot().PaymentClaims, c => c.Id == originalId).Invalidation!;
            Assert.True(invalidation.CapacityReleased);
            first = ActMatch(pilot, results[0], "save_field", "amount", "900");
            Assert.Equal(invalidation, pilot.Snapshot().PaymentClaims.Single(c => c.Id == originalId).Invalidation);
        }
        using var restarted = new Pilot(settings, clock, provider);
        Assert.Equal(invalidation, restarted.Snapshot().PaymentClaims.Single(c => c.Id == originalId).Invalidation);
        var items = restarted.Queue(OwnerAccount, AllReviews).OrderBy(i => i.MessageId).ToArray();
        var corrected = ActMatch(restarted, items[0], "recheck");
        var subsequent = ActMatch(restarted, items[1], "recheck");
        Assert.Equal("matched", corrected.Status);
        Assert.Equal("matched", subsequent.Status);
        Assert.Equal(corrected.Match!.PaymentId, ActMatch(restarted, corrected, "recheck").Match!.PaymentId);
        Assert.Equal(3, restarted.Snapshot().PaymentClaims.Count);
        var excess = await MatchReceipt(restarted, 973, 711, 3, amount: 232, tracking: "AB-0011");
        excess = ActMatch(restarted, ActMatch(restarted, excess, "claim"), "recheck");
        Assert.Equal("231", excess.Match!.RemainingIrr);
        Assert.Contains("OverShare", excess.Match.Reasons);
        using var journal = new FakeKimia(sandbox.DataPath, "S13", clock);
        AssertMatchInvariants(restarted, journal);
    }

    [StageFact]
    public async Task S17FixRuntimePostgresRestartAndRecoveryPreserveReleasedCapacity()
    {
        using var sandbox = MatchSandbox();
        using var db = new StageTests.StageSandbox();
        sandbox.Activate(db.Connection);
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var provider = new PolicyFakeBalances(settings, clock);
        Guid originalId;
        using (var pilot = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            originalId = first.Match!.PaymentId!.Value;
            ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
            Assert.True(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
        }
        var recovery = Path.Combine(db.Root, "s17-fix-02-recovery");
        Guid secondId;
        using (var restarted = new Pilot(settings, clock, new PolicyFakeBalances(settings, clock)))
        {
            Assert.True(Assert.Single(restarted.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
            var second = await MatchReceipt(restarted, 972, 711, 2, tracking: "AB-0010");
            second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
            Assert.Equal("matched", second.Status);
            secondId = second.Match!.PaymentId!.Value;
            var excess = await MatchReceipt(restarted, 973, 711, 3, amount: 1132, tracking: "AB-0011");
            excess = ActMatch(restarted, ActMatch(restarted, excess, "claim"), "recheck");
            Assert.Equal("1131", excess.Match!.RemainingIrr);
            using var store = new StoreDb(db.Connection);
            Assert.Equal(RuntimeStore.CurrentSchemaVersion, store.Checkpoints.Single().SchemaVersion);
            Assert.Empty(store.Entries);
            Assert.Equal(0, Assert.Single(store.Orders).PaidIrr);
            restarted.RollbackTo(recovery);
        }
        // Runtime recovery's data path changes: copy the authoritative synthetic
        // journal as a coordinated backup, never initialize empty financial evidence.
        var journalDir = Path.Combine(recovery, "KIMIA-FAKE-S13");
        Directory.CreateDirectory(journalDir);
        File.Copy(Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13", "journal.json"), Path.Combine(journalDir, "journal.json"));
        var recoverySettings = settings with { DataPath = recovery, StoreConnection = null };
        using var recovered = new Pilot(recoverySettings, clock, new PolicyFakeBalances(recoverySettings, clock));
        Assert.True(recovered.Snapshot().PaymentClaims.Single(c => c.Id == originalId).Invalidation!.CapacityReleased);
        Assert.Null(recovered.CurrentPaymentClaim(originalId));
        Assert.NotNull(recovered.CurrentPaymentClaim(secondId));
        Assert.Empty(recovered.Snapshot().Entries);
        using var journal = new FakeKimia(recovery, "S13", clock);
        AssertMatchInvariants(recovered, journal);
    }


    [StageFact]
    public async Task S17FixRuntimePostgresMissingJournalRetainsProtectionAfterRecovery()
    {
        using var sandbox = MatchSandbox();
        using var db = new StageTests.StageSandbox();
        sandbox.Activate(db.Connection);
        var clock = PolicyClock();
        SeedRuntimeKimia(sandbox, clock);
        var settings = LoadPolicySettings();
        var provider = new PolicyFakeBalances(settings, clock);
        var journal = Path.Combine(sandbox.DataPath, "KIMIA-FAKE-S13", "journal.json");
        Guid originalId;
        using (var pilot = new Pilot(settings, clock, provider))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var first = await MatchReceipt(pilot, 971, 711, 1, amount: 1231);
            first = ActMatch(pilot, ActMatch(pilot, first, "claim"), "recheck");
            originalId = first.Match!.PaymentId!.Value;
            File.Move(journal, journal + ".held");
            try
            {
                ActMatch(pilot, first, "save_field", "tracking", "AB-0008", "tracking");
                Assert.False(Assert.Single(pilot.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
                Assert.False(File.Exists(journal));
            }
            finally { File.Move(journal + ".held", journal); }
        }
        var recovery = Path.Combine(db.Root, "s17-fix-02-held-recovery");
        using (var restarted = new Pilot(settings, clock, provider))
        {
            Assert.False(Assert.Single(restarted.Snapshot().PaymentClaims).Invalidation!.CapacityReleased);
            var second = await MatchReceipt(restarted, 972, 711, 2, tracking: "AB-0010");
            second = ActMatch(restarted, ActMatch(restarted, second, "claim"), "recheck");
            Assert.Contains("OverShare", second.Match!.Reasons);
            Assert.Equal("0", second.Match.RemainingIrr);
            restarted.RollbackTo(recovery);
        }
        var recoverySettings = settings with { DataPath = recovery, StoreConnection = null };
        using var recovered = new Pilot(recoverySettings, clock, new PolicyFakeBalances(recoverySettings, clock));
        var historical = Assert.Single(recovered.Snapshot().PaymentClaims);
        Assert.Equal(originalId, historical.Id);
        Assert.False(historical.Invalidation!.CapacityReleased);
        Assert.Null(recovered.CurrentPaymentClaim(originalId));
        Assert.Empty(recovered.Snapshot().Entries);
    }
}
