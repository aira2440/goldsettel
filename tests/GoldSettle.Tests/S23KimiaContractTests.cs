using Xunit;

// Inherit the same cases in a separate sandbox class once an approved
// test adapter and an isolated scenario control plane are available.
public abstract class S23KimiaContractTests
{
    internal const string Payer = "0012";
    internal const string Receiver = "12";
    internal const string PaymentKey = "000042";
    internal const string CorrectionKey = "000043";
    internal const long AmountIrr = 5_000_000_007;
    internal static readonly DateOnly DueDate = new(2026, 1, 16);

    // Every test owns a fresh scope. Scenario controls are separate from the
    // normalized adapter, including seeding, fault injection and reopening.
    private protected abstract IS23KimiaFixture OpenFixture();

    [Fact]
    public void SnapshotsAndChangesKeepDueAssetUnitsAndFreshness()
    {
        using var fixture = OpenFixture();
        var due = new KimiaDue(DueDate, KimiaAsset.Cash);
        var laterDue = new KimiaDue(DueDate.AddDays(1), KimiaAsset.Cash);
        var goldDue = new KimiaDue(DueDate, KimiaAsset.Gold);
        fixture.SeedBalances();
        var balances = fixture.Balances;
        var initial = Assert.IsType<KimiaSnapshot>(balances.GetSnapshot(Payer, due));
        Assert.Equal(Payer, initial.Customer);
        Assert.Equal(due, initial.Due);
        Assert.Equal(AmountIrr, initial.CashIrr);
        Assert.Null(initial.GoldQuantity);
        Assert.Null(initial.GoldUnit);
        Assert.Equal(90L, balances.GetSnapshot(Payer, laterDue)?.CashIrr);
        var gold = Assert.IsType<KimiaSnapshot>(balances.GetSnapshot(Payer, goldDue));
        Assert.Equal(goldDue, gold.Due);
        Assert.Null(gold.CashIrr);
        Assert.Equal(1.25m, gold.GoldQuantity);
        Assert.Equal(fixture.GoldUnit, gold.GoldUnit);
        Assert.Null(Assert.IsType<KimiaSnapshot>(balances.GetSnapshot(Receiver, due)).CashIrr);
        Assert.Null(balances.GetSnapshot(Receiver, laterDue));

        var prior = fixture.Changes.GetChanges(0);
        fixture.ReviseCashToZero();
        var current = Assert.IsType<KimiaSnapshot>(balances.GetSnapshot(Payer, due));
        Assert.Equal((Payer, due, 0L), (current.Customer, current.Due, current.CashIrr!.Value));
        Assert.True(current.AsOf > initial.AsOf);
        Assert.True(current.Version > initial.Version);
        Assert.Equal(90L, balances.GetSnapshot(Payer, laterDue)?.CashIrr);
        Assert.Equal(gold, balances.GetSnapshot(Payer, goldDue));
        var page = fixture.Changes.GetChanges(prior.Cursor);
        Assert.NotEqual(prior.Cursor, page.Cursor);
        var change = Assert.Single(page.Items);
        Assert.Equal(current, change.Snapshot);
        Assert.Equal(current.Version, change.Version);
        Assert.Empty(fixture.Changes.GetChanges(page.Cursor).Items);
        fixture.Reopen();
        Assert.Equal(current, fixture.Balances.GetSnapshot(Payer, due));
    }

    [Fact]
    public void PartialRecoveryCompletesOnlyTheMissingReference()
    {
        using var fixture = OpenFixture();
        var before = fixture.Changes.GetChanges(0).Cursor;
        fixture.LoseNextAcknowledgement(afterFirstReference: true);
        SubmitWithoutVerifiedAcknowledgement(fixture);
        fixture.Reopen();

        var result = fixture.Posting.Lookup(PaymentKey);
        Assert.Equal(KimiaOutcome.Partial, result.Outcome);
        var partial = Assert.IsType<KimiaDocumentPair>(result.Pair);
        AssertPayment(partial);
        Assert.False(string.IsNullOrWhiteSpace(partial.RefA));
        Assert.Empty(partial.RefB);
        Assert.Equal(result, fixture.Posting.LookupReference(partial.RefA));
        Assert.Equal(partial, Assert.Single(fixture.Changes.GetChanges(before).Items).PartialPair);

        fixture.Posting.Complete(partial);
        var pair = ReadVerifiedPair(fixture.Posting, PaymentKey);
        AssertPayment(pair);
        Assert.Equal(partial.RefA, pair.RefA);
        Assert.True(pair.Version > partial.Version);
        var recovered = fixture.Changes.GetChanges(before);
        Assert.Collection(recovered.Items,
            first => Assert.Equal(partial, first.PartialPair),
            second => Assert.Equal(pair, second.Pair));
        Assert.Equal(pair, ReadVerifiedPair(fixture.Posting, PaymentKey));
        Assert.Empty(fixture.Changes.GetChanges(recovered.Cursor).Items);
    }

    [Fact]
    public void LostAcknowledgementRecoversThroughKeyAndBothReferenceReads()
    {
        using var fixture = OpenFixture();
        var before = fixture.Changes.GetChanges(0).Cursor;
        fixture.LoseNextAcknowledgement(afterFirstReference: false);
        SubmitWithoutVerifiedAcknowledgement(fixture);
        fixture.Reopen();

        var pair = ReadVerifiedPair(fixture.Posting, PaymentKey);
        AssertPayment(pair);
        Assert.Equal(new KimiaResult(KimiaOutcome.NotFound), fixture.Posting.Lookup("42"));
        Assert.Equal(pair, Assert.Single(fixture.Changes.GetChanges(before).Items).Pair);
    }

    [Fact]
    public void CorrectionReadbackPreservesOriginalAndUsesItsOwnStableKey()
    {
        using var fixture = OpenFixture();
        fixture.Posting.Submit(PaymentKey, AmountIrr, Payer, Receiver);
        var payment = ReadVerifiedPair(fixture.Posting, PaymentKey);
        AssertPayment(payment);
        var before = fixture.Changes.GetChanges(0).Cursor;
        fixture.Posting.Correct(CorrectionKey, PaymentKey);
        fixture.Reopen();

        var correction = ReadVerifiedPair(fixture.Posting, CorrectionKey);
        Assert.Equal((PaymentKey, AmountIrr, Payer, Receiver),
            (correction.OriginalKey, correction.AmountIrr, correction.Payer, correction.Receiver));
        Assert.Empty(new[] { payment.RefA, payment.RefB }.Intersect([correction.RefA, correction.RefB]));
        Assert.Equal(payment, ReadVerifiedPair(fixture.Posting, PaymentKey));
        var corrected = fixture.Changes.GetChanges(before);
        Assert.Equal(correction, Assert.Single(corrected.Items).Pair);
        fixture.Posting.Correct(CorrectionKey, PaymentKey);
        Assert.Equal(correction, ReadVerifiedPair(fixture.Posting, CorrectionKey));
        Assert.Empty(fixture.Changes.GetChanges(corrected.Cursor).Items);
    }

    private static void SubmitWithoutVerifiedAcknowledgement(IS23KimiaFixture fixture)
    {
        try
        {
            var result = fixture.Posting.Submit(PaymentKey, AmountIrr, Payer, Receiver);
            Assert.Equal(KimiaOutcome.Unknown, result.Outcome);
            Assert.Null(result.Pair);
        }
        catch (TimeoutException)
        {
            // The caller must query even when the adapter surfaces a timeout.
        }
    }

    private static void AssertPayment(KimiaDocumentPair payment)
    {
        Assert.Equal((PaymentKey, AmountIrr, Payer, Receiver),
            (payment.OperationKey, payment.AmountIrr, payment.Payer, payment.Receiver));
        Assert.Null(payment.OriginalKey);
    }

    private static KimiaDocumentPair ReadVerifiedPair(IKimiaLookup lookup, string key)
    {
        var result = lookup.Lookup(key);
        Assert.Equal(KimiaOutcome.VerifiedPair, result.Outcome);
        var pair = Assert.IsType<KimiaDocumentPair>(result.Pair);
        Assert.Equal(key, pair.OperationKey);
        Assert.False(string.IsNullOrWhiteSpace(pair.RefA));
        Assert.False(string.IsNullOrWhiteSpace(pair.RefB));
        Assert.NotEqual(pair.RefA, pair.RefB);
        Assert.Equal(result, lookup.LookupReference(pair.RefA));
        Assert.Equal(result, lookup.LookupReference(pair.RefB));
        return pair;
    }
}

internal interface IS23KimiaFixture : IDisposable
{
    IKimiaBalances Balances { get; }
    IKimiaPosting Posting { get; }
    IKimiaChanges Changes { get; }
    string GoldUnit { get; }
    void SeedBalances();
    void ReviseCashToZero();
    void LoseNextAcknowledgement(bool afterFirstReference);
    void Reopen();
}

public sealed class S23KimiaFakeContractTests : S23KimiaContractTests
{
    private protected override IS23KimiaFixture OpenFixture() => new FakeFixture();

    private sealed class FakeFixture : IS23KimiaFixture
    {
        private readonly string directory = Directory.CreateTempSubdirectory("gs-s23-").FullName;
        private readonly FixtureClock clock = new();
        private FakeKimia adapter;

        internal FakeFixture() => adapter = new(directory, "s23", clock);

        public IKimiaBalances Balances => adapter;
        public IKimiaPosting Posting => adapter;
        public IKimiaChanges Changes => adapter;
        public string GoldUnit => "fixture-unit";

        public void SeedBalances()
        {
            adapter.SetCashBalance(Payer, DueDate, AmountIrr);
            adapter.SetCashBalance(Payer, DueDate.AddDays(1), 90);
            adapter.SetGoldBalance(Payer, DueDate, 1.25m, GoldUnit);
            adapter.SetCashBalance(Receiver, DueDate, null);
        }

        public void ReviseCashToZero()
        {
            clock.UtcNow = clock.UtcNow.AddMinutes(15);
            adapter.SetCashBalance(Payer, DueDate, 0);
        }

        public void LoseNextAcknowledgement(bool afterFirstReference) =>
            adapter.InjectTimeout(afterFirstReference ? FakeKimiaTimeout.AfterFirstReference : FakeKimiaTimeout.AfterCommit);

        public void Reopen()
        {
            adapter.Dispose();
            adapter = new(directory, "s23", clock, requireExistingJournal: true);
        }

        public void Dispose()
        {
            adapter.Dispose();
            Directory.Delete(directory, recursive: true);
        }

        private sealed class FixtureClock : TimeProvider
        {
            internal DateTimeOffset UtcNow { get; set; } = new(2026, 1, 15, 21, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => UtcNow;
        }
    }
}
