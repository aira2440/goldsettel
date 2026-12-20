// Internal contracts for a black-box accounting system. No transport or public API.
enum KimiaAsset { Cash, Gold }
readonly record struct KimiaDue(DateOnly TehranDate, KimiaAsset Asset);
sealed record KimiaSnapshot(string Customer, KimiaDue Due, long? CashIrr, decimal? GoldQuantity,
    string? GoldUnit, DateTimeOffset AsOf, long Version, string[]? ReflectedOperationKeys = null);

sealed record KimiaDocumentPair(string OperationKey, long AmountIrr, string Payer, string Receiver,
    string RefA, string RefB, long Version, string? OriginalKey = null);
enum KimiaOutcome { VerifiedPair, NotFound, Conflict, Partial, Unknown }
sealed record KimiaResult(KimiaOutcome Outcome, KimiaDocumentPair? Pair = null);
sealed record KimiaChange(long Version, KimiaSnapshot? Snapshot, KimiaDocumentPair? Pair, KimiaDocumentPair? PartialPair = null);
sealed record KimiaChangePage(long Cursor, IReadOnlyList<KimiaChange> Items);

interface IKimiaBalances
{
    KimiaSnapshot? GetSnapshot(string customer, KimiaDue due);
}

interface IKimiaDocuments
{
    KimiaResult Submit(string paymentKey, long amountIrr, string payer, string receiver);
    KimiaResult Correct(string correctionKey, string originalKey);
}

interface IKimiaLookup
{
    KimiaResult Lookup(string operationKey);
    KimiaResult LookupReference(string reference);
}

// Completion is optional. The adapter verifies its own evidence before adding a missing reference.
interface IKimiaPosting : IKimiaDocuments, IKimiaLookup
{
    KimiaResult Complete(KimiaDocumentPair partial);
}

interface IKimiaChanges
{
    KimiaChangePage GetChanges(long cursor);
}

// The legacy panel persists fake references in historical entries. This projection
// preserves them as evidence without registering them as verified operations.
sealed record LegacyKimiaEvidence(long AmountIrr, string RefA, string RefB);
static class LegacyKimiaSample
{
    internal static LegacyKimiaEvidence Read(Entry entry) =>
        new(StoreUnits.ToIrr(entry.Amount), entry.DebtDoc, entry.CreditDoc);
}
