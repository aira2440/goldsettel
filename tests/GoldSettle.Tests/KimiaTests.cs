using Xunit;

public sealed class KimiaTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 1, 16);
    private readonly string sandbox = Path.Combine(Path.GetTempPath(), "gs-kimia-" + Guid.NewGuid().ToString("N"));
    private readonly FixtureClock clock = new(new(2026, 1, 15, 21, 0, 0, TimeSpan.Zero));

    [Fact]
    public void S03SnapshotsKeepDueAssetFreshnessAndManualChangesSeparate()
    {
        using var fake = Open();
        IKimiaBalances balances = fake;
        IKimiaChanges changes = fake;
        Assert.Null(balances.GetSnapshot("12", new(Today, KimiaAsset.Cash)));
        var today = SeedBalances(fake);
        var tomorrow = fake.SetCashBalance("21", Today.AddDays(1), 123_000);
        var gold = fake.SetGoldBalance("21", Today, 1.25m, "fixture-unit");
        var unknown = fake.SetCashBalance("0012", Today, null);
        Assert.Equal(20_000_000_000L, today[0].CashIrr);
        Assert.Equal(7_000_000_000L, today[2].CashIrr);
        Assert.Equal(9_000_000_000L, today[3].CashIrr);
        Assert.Equal(8_000_000_000L, balances.GetSnapshot("21", new(Today, KimiaAsset.Cash))!.CashIrr);
        Assert.Equal(tomorrow, balances.GetSnapshot("21", new(Today.AddDays(1), KimiaAsset.Cash)));
        Assert.Equal(gold, balances.GetSnapshot("21", new(Today, KimiaAsset.Gold)));
        Assert.Null(gold.CashIrr);
        Assert.Equal(1.25m, gold.GoldQuantity);
        Assert.Equal("fixture-unit", gold.GoldUnit);
        Assert.Equal(unknown, balances.GetSnapshot("0012", new(Today, KimiaAsset.Cash)));
        Assert.Null(unknown.CashIrr);

        var initial = changes.GetChanges(0);
        Assert.Equal(7, initial.Cursor);
        Assert.Equal(Enumerable.Range(1, 7).Select(x => (long)x), initial.Items.Select(x => x.Version));
        clock.UtcNow = clock.UtcNow.AddMinutes(15);
        var current = fake.SetCashBalance("21", Today, 0);
        Assert.True(current.AsOf > today[1].AsOf);
        Assert.Equal(clock.UtcNow, current.AsOf);
        Assert.Equal(0L, current.CashIrr);
        Assert.Equal(current, balances.GetSnapshot("21", new(Today, KimiaAsset.Cash)));
        Assert.Equal(tomorrow, balances.GetSnapshot("21", new(Today.AddDays(1), KimiaAsset.Cash)));
        Assert.Equal(gold, balances.GetSnapshot("21", new(Today, KimiaAsset.Gold)));
        var next = changes.GetChanges(initial.Cursor);
        Assert.Equal(current, Assert.Single(next.Items).Snapshot);
        Assert.Equal(8, next.Cursor);
        Assert.Empty(changes.GetChanges(next.Cursor).Items);
        Assert.Throws<ArgumentOutOfRangeException>(() => changes.GetChanges(next.Cursor + 1));

        fake.Dispose();
        using var reopened = Open();
        Assert.Equal(current, reopened.GetSnapshot("21", new(Today, KimiaAsset.Cash)));
        Assert.Equal(today[1], reopened.GetChanges(1).Items[0].Snapshot);
    }

    [Fact]
    public void S03TimeoutBeforeCommitIsAbsentAndExactRetryHasOnlyOnePair()
    {
        using var fake = Open();
        IKimiaDocuments documents = fake;
        IKimiaLookup lookup = fake;
        fake.InjectTimeout(FakeKimiaTimeout.BeforeCommit);
        Assert.Throws<TimeoutException>(() => documents.Submit("00042", 10, "0012", "12"));
        Assert.Equal(KimiaOutcome.NotFound, lookup.Lookup("00042").Outcome);
        Assert.Empty(fake.GetChanges(0).Items);
        var result = documents.Submit("00042", 10, "0012", "12");
        var pair = Assert.IsType<KimiaDocumentPair>(result.Pair);
        Assert.Equal(KimiaOutcome.VerifiedPair, result.Outcome);
        Assert.Equal("00042", pair.OperationKey);
        Assert.Equal("0012", pair.Payer);
        Assert.Equal(result, documents.Submit("00042", 10, "0012", "12"));
        Assert.Equal(KimiaOutcome.Conflict, documents.Submit("00042", 11, "0012", "12").Outcome);
        Assert.Equal(KimiaOutcome.Conflict, documents.Submit("00042", 10, "21", "12").Outcome);
        Assert.Equal(KimiaOutcome.Conflict, documents.Submit("00042", 10, "0012", "21").Outcome);
        Assert.Equal(KimiaOutcome.NotFound, lookup.Lookup("42").Outcome);
        Assert.Equal(pair, Assert.Single(fake.GetChanges(0).Items).Pair);
    }

    [Fact]
    public void S03TimeoutAfterCommitRecoversBothReferencesFromFixedKey()
    {
        const string key = "fixture-payment-101-205";
        using (var first = Open())
        {
            first.InjectTimeout(FakeKimiaTimeout.AfterCommit);
            Assert.Throws<TimeoutException>(() => first.Submit(key, 5_000_000_000L, "101", "205"));
        }
        using var restarted = Open();
        Assert.Throws<IOException>(() => Open());
        IKimiaLookup lookup = restarted;
        var found = lookup.Lookup(key);
        var pair = Assert.IsType<KimiaDocumentPair>(found.Pair);
        Assert.Equal(KimiaOutcome.VerifiedPair, found.Outcome);
        Assert.Equal(("101", "205", 5_000_000_000L, 1L), (pair.Payer, pair.Receiver, pair.AmountIrr, pair.Version));
        Assert.NotEmpty(pair.RefA);
        Assert.NotEmpty(pair.RefB);
        Assert.NotEqual(pair.RefA, pair.RefB);
        Assert.Equal(found, lookup.LookupReference(pair.RefA));
        Assert.Equal(found, lookup.LookupReference(pair.RefB));
        Assert.Equal(found, restarted.Submit(key, 5_000_000_000L, "101", "205"));
        Assert.Equal(pair, Assert.Single(restarted.GetChanges(0).Items).Pair);
    }

    [Fact]
    public async Task S03ConcurrentExactSubmissionsShareOnePairAndCorrectionKeepsHistory()
    {
        using var fake = Open();
        var competing = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => fake.Submit("payment", 1500, "21", "12"))));
        var original = Assert.Single(competing.Distinct());
        Assert.Equal(original.Pair, Assert.Single(fake.GetChanges(0).Items).Pair);
        Assert.Equal(KimiaOutcome.NotFound, fake.Correct("adjust-1", "missing").Outcome);
        fake.InjectTimeout(FakeKimiaTimeout.AfterCommit);
        Assert.Throws<TimeoutException>(() => fake.Correct("adjust-1", "payment"));
        fake.Dispose();
        using var restarted = Open();
        var correction = restarted.Lookup("adjust-1");
        Assert.Equal(KimiaOutcome.VerifiedPair, correction.Outcome);
        var pair = Assert.IsType<KimiaDocumentPair>(correction.Pair);
        Assert.Equal("payment", pair.OriginalKey);
        Assert.Equal(1500L, pair.AmountIrr);
        Assert.Equal(2, pair.Version);
        Assert.Equal(correction, restarted.Correct("adjust-1", "payment"));
        Assert.Equal(KimiaOutcome.Conflict, restarted.Correct("adjust-1", "missing").Outcome);
        Assert.Equal(KimiaOutcome.Conflict, restarted.Correct("adjust-2", "payment").Outcome);
        Assert.Equal(KimiaOutcome.Conflict, restarted.Correct("adjust-3", "adjust-1").Outcome);
        Assert.Equal(original, restarted.Lookup("payment"));
        Assert.Equal(new[] { original.Pair, correction.Pair }, restarted.GetChanges(0).Items.Select(x => x.Pair));
    }

    [Fact]
    public void S03LegacyReferencesAreReadOnlyAndRollbackLeavesJournalInItsNamespace()
    {
        var historical = new Entry(2, 1, "TESTBANK", "MOCK", "00041", "2026-01-16", 300_000_000,
            "DEMO-4821", "M-00002-D", "M-00002-C", "21", "12");
        var sample = LegacyKimiaSample.Read(historical);
        Assert.Equal(new LegacyKimiaEvidence(3_000_000_000L, "M-00002-D", "M-00002-C"), sample);
        KimiaResult result;
        using (var fake = Open())
        {
            Assert.Equal(KimiaOutcome.NotFound, fake.LookupReference(sample.RefA).Outcome);
            Assert.Equal(KimiaOutcome.NotFound, fake.LookupReference(sample.RefB).Outcome);
            result = fake.Submit("00041", sample.AmountIrr, "21", "12");
        }
        using (var empty = Open("rollback"))
        {
            Assert.Equal(KimiaOutcome.NotFound, empty.Lookup("00041").Outcome);
            Assert.Empty(empty.GetChanges(0).Items);
            Assert.Equal(sample, LegacyKimiaSample.Read(historical));
        }
        using var reconciliation = Open();
        Assert.Equal(result, reconciliation.Lookup("00041"));
        Assert.Equal(sample, LegacyKimiaSample.Read(historical));
    }

    [Fact]
    public void S03IncompletePairInJournalCannotBeReopenedAsVerified()
    {
        using (var fake = Open())
            fake.Submit("incomplete", 10, "21", "12");
        var path = Path.Combine(sandbox, "KIMIA-FAKE-S03", "journal.json");
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        record[0]!["pair"]!["refB"] = null;
        File.WriteAllText(path, record.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Open());
    }

    private static KimiaSnapshot[] SeedBalances(FakeKimia fake) =>
    [
        fake.SetCashBalance("12", Today, 20_000_000_000L),
        fake.SetCashBalance("21", Today, 8_000_000_000L),
        fake.SetCashBalance("35", Today, 7_000_000_000L),
        fake.SetCashBalance("41", Today, 9_000_000_000L)
    ];

    private FakeKimia Open(string fixture = "s03") => new(sandbox, fixture, clock);
    public void Dispose() => Directory.Delete(sandbox, recursive: true);

    private sealed class FixtureClock(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
