using System.Text.Json;

// Synthetic filesystem namespace. It is intentionally independent of PilotState,
// the live worker and the transactional store. One writer owns a namespace.
sealed class FakeKimia : IKimiaBalances, IKimiaDocuments, IKimiaLookup, IKimiaChanges, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object gate = new();
    private readonly FileStream lease;
    private readonly TimeProvider clock;
    private readonly string journalPath;
    private readonly string referencePrefix;
    private List<KimiaChange> journal;
    private bool disposed;
    private FakeKimiaTimeout nextTimeout;

    internal FakeKimia(string sandbox, string fixtureNamespace, TimeProvider clock, bool requireExistingJournal = false)
    {
        if (string.IsNullOrEmpty(fixtureNamespace) || !fixtureNamespace.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ArgumentException("Use an alphanumeric fake namespace.", nameof(fixtureNamespace));
        this.clock = clock;
        referencePrefix = $"KIMIA-FAKE-{fixtureNamespace.ToUpperInvariant()}";
        var directory = Path.Combine(sandbox, referencePrefix);
        if (!requireExistingJournal) Directory.CreateDirectory(directory);
        journalPath = Path.Combine(directory, "journal.json");
        lease = new FileStream(Path.Combine(directory, "journal.writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            // Authoritative lookup must open the committed journal under the same
            // exclusive lease; never substitute an empty list for missing evidence.
            journal = requireExistingJournal || File.Exists(journalPath)
                ? JsonSerializer.Deserialize<List<KimiaChange>>(File.ReadAllText(journalPath), Json)
                    ?? throw new InvalidDataException("Fake Kimia journal is empty.")
                : [];
            if (requireExistingJournal && journal.Count == 0)
                throw new InvalidDataException("Fake Kimia has no committed journal changes.");
            ValidateJournal();
            if (requireExistingJournal) ValidateAuthoritativeJournal();
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public KimiaSnapshot? GetSnapshot(string customer, KimiaDue due)
    {
        RequireId(customer, nameof(customer));
        lock (gate)
        {
            EnsureOpen();
            return journal.FindLast(x => x.Snapshot is { } snapshot && snapshot.Customer == customer && snapshot.Due == due)?.Snapshot;
        }
    }

    internal KimiaSnapshot SetCashBalance(string customer, DateOnly tehranDate, long? amountIrr, string[]? reflectedOperationKeys = null) =>
        SetBalance(customer, new(tehranDate, KimiaAsset.Cash), amountIrr, null, null, reflectedOperationKeys);

    internal KimiaSnapshot SetGoldBalance(string customer, DateOnly tehranDate, decimal? quantity, string unit)
    {
        RequireId(unit, nameof(unit));
        return SetBalance(customer, new(tehranDate, KimiaAsset.Gold), null, quantity, unit);
    }

    private KimiaSnapshot SetBalance(string customer, KimiaDue due, long? cashIrr, decimal? goldQuantity, string? goldUnit, string[]? reflectedOperationKeys = null)
    {
        RequireId(customer, nameof(customer));
        lock (gate)
        {
            EnsureOpen();
            if (reflectedOperationKeys?.Any(key => FindOperation(key) is not { OriginalKey: null } pair || pair.Payer != customer) == true)
                throw new InvalidDataException("A reflected operation must be verified for this payer.");
            var snapshot = new KimiaSnapshot(customer, due, cashIrr, goldQuantity, goldUnit, clock.GetUtcNow(), NextVersion, reflectedOperationKeys?.ToArray());
            Append(new(snapshot.Version, snapshot, null));
            return snapshot;
        }
    }

    public KimiaResult Submit(string paymentKey, long amountIrr, string payer, string receiver)
    {
        RequireId(paymentKey, nameof(paymentKey));
        RequireId(payer, nameof(payer));
        RequireId(receiver, nameof(receiver));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amountIrr);
        lock (gate)
        {
            EnsureOpen();
            if (FindOperation(paymentKey) is { } prior)
                return prior.OriginalKey is null && prior.AmountIrr == amountIrr && prior.Payer == payer && prior.Receiver == receiver
                    ? Found(prior) : new(KimiaOutcome.Conflict);
            return CommitPair(paymentKey, amountIrr, payer, receiver, null);
        }
    }

    public KimiaResult Correct(string correctionKey, string originalKey)
    {
        RequireId(correctionKey, nameof(correctionKey));
        RequireId(originalKey, nameof(originalKey));
        lock (gate)
        {
            EnsureOpen();
            if (FindOperation(correctionKey) is { } prior)
                return prior.OriginalKey == originalKey ? Found(prior) : new(KimiaOutcome.Conflict);
            if (FindOperation(originalKey) is not { } original) return new(KimiaOutcome.NotFound);
            if (original.OriginalKey is not null || journal.Exists(x => x.Pair?.OriginalKey == originalKey))
                return new(KimiaOutcome.Conflict);
            // Correlate with the original normalized input. No vendor direction is inferred.
            return CommitPair(correctionKey, original.AmountIrr, original.Payer, original.Receiver, originalKey);
        }
    }

    public KimiaResult Lookup(string operationKey)
    {
        RequireId(operationKey, nameof(operationKey));
        lock (gate)
        {
            EnsureOpen();
            return Found(FindOperation(operationKey));
        }
    }

    public KimiaResult LookupReference(string reference)
    {
        RequireId(reference, nameof(reference));
        lock (gate)
        {
            EnsureOpen();
            return Found(journal.Find(x => x.Pair is { } pair && (pair.RefA == reference || pair.RefB == reference))?.Pair);
        }
    }

    public KimiaChangePage GetChanges(long cursor)
    {
        lock (gate)
        {
            EnsureOpen();
            if (cursor < 0 || cursor > journal.Count) throw new ArgumentOutOfRangeException(nameof(cursor));
            return new(journal.Count, journal.Skip((int)cursor).ToArray());
        }
    }

    // Faults are one-shot and only consumed by a new operation at its commit boundary.
    internal void InjectTimeout(FakeKimiaTimeout timeout)
    {
        lock (gate)
        {
            EnsureOpen();
            nextTimeout = timeout;
        }
    }

    private long NextVersion => journal.Count + 1L;
    private KimiaDocumentPair? FindOperation(string key) => journal.Find(x => x.Pair?.OperationKey == key)?.Pair;
    private static KimiaResult Found(KimiaDocumentPair? pair) =>
        pair is null ? new(KimiaOutcome.NotFound) : new(KimiaOutcome.VerifiedPair, pair);

    private KimiaResult CommitPair(string key, long amountIrr, string payer, string receiver, string? originalKey)
    {
        var timeout = nextTimeout;
        nextTimeout = FakeKimiaTimeout.None;
        if (timeout == FakeKimiaTimeout.BeforeCommit) throw new TimeoutException("Fake Kimia acknowledgement timed out.");
        var version = NextVersion;
        var reference = FormattableString.Invariant($"{referencePrefix}-{version:D8}");
        var pair = new KimiaDocumentPair(key, amountIrr, payer, receiver, $"{reference}-A", $"{reference}-B", version, originalKey);
        Append(new(version, null, pair));
        if (timeout == FakeKimiaTimeout.AfterCommit) throw new TimeoutException("Fake Kimia acknowledgement timed out.");
        return Found(pair);
    }

    private void ValidateJournal()
    {
        HashSet<string> operationKeys = new(StringComparer.Ordinal);
        HashSet<string> references = new(StringComparer.Ordinal);
        for (var index = 0; index < journal.Count; index++)
        {
            var change = journal[index];
            if (change is null || change.Version != index + 1L || (change.Snapshot is null) == (change.Pair is null))
                throw new InvalidDataException("Invalid fake Kimia change.");
            if (change.Snapshot is { } snapshot && snapshot.Version != change.Version)
                throw new InvalidDataException("Invalid fake Kimia snapshot version.");
            if (change.Pair is { } pair && (pair.Version != change.Version || pair.AmountIrr <= 0 ||
                string.IsNullOrWhiteSpace(pair.OperationKey) || string.IsNullOrWhiteSpace(pair.Payer) || string.IsNullOrWhiteSpace(pair.Receiver) ||
                string.IsNullOrWhiteSpace(pair.RefA) || string.IsNullOrWhiteSpace(pair.RefB) ||
                !operationKeys.Add(pair.OperationKey) || !references.Add(pair.RefA) || !references.Add(pair.RefB)))
                throw new InvalidDataException("Invalid fake Kimia document pair.");
        }
    }

    // A readable JSON array alone is not authoritative. Check the persisted
    // synthetic contract, including namespace-bound opaque references and links.
    private void ValidateAuthoritativeJournal()
    {
        var prior = new Dictionary<string, KimiaDocumentPair>(StringComparer.Ordinal);
        var corrected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in journal)
        {
            if (change.Snapshot is { } snapshot)
            {
                if (string.IsNullOrWhiteSpace(snapshot.Customer) || !Enum.IsDefined(snapshot.Due.Asset) ||
                    (snapshot.Due.Asset == KimiaAsset.Cash && (snapshot.GoldQuantity is not null || snapshot.GoldUnit is not null)) ||
                    (snapshot.Due.Asset == KimiaAsset.Gold && (snapshot.CashIrr is not null || string.IsNullOrWhiteSpace(snapshot.GoldUnit) ||
                        snapshot.ReflectedOperationKeys is not null)) ||
                    snapshot.ReflectedOperationKeys?.Any(key => string.IsNullOrWhiteSpace(key) ||
                        !prior.TryGetValue(key, out var payment) || payment.OriginalKey is not null || payment.Payer != snapshot.Customer) == true)
                    throw new InvalidDataException("Invalid authoritative fake Kimia snapshot.");
                continue;
            }
            var pair = change.Pair!; // The structural check already validated presence and uniqueness.
            var reference = FormattableString.Invariant($"{referencePrefix}-{pair.Version:D8}");
            if (pair.RefA != reference + "-A" || pair.RefB != reference + "-B" ||
                pair.OriginalKey is { } original && (!prior.TryGetValue(original, out var payment) ||
                    payment.OriginalKey is not null || !corrected.Add(original) || payment.AmountIrr != pair.AmountIrr ||
                    payment.Payer != pair.Payer || payment.Receiver != pair.Receiver))
                throw new InvalidDataException("Invalid authoritative fake Kimia pair.");
            prior.Add(pair.OperationKey, pair);
        }
    }

    private void Append(KimiaChange change)
    {
        List<KimiaChange> replacement = [.. journal, change];
        var stage = journalPath + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // A killed writer can leave a staged snapshot, which never represents a commit.
        File.Delete(stage);
        using (var stream = new FileStream(stage, options))
        {
            JsonSerializer.Serialize(stream, replacement, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(stage, journalPath, overwrite: true);
        journal = replacement;
    }

    private static void RequireId(string value, string name) => ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
    private void EnsureOpen() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            lease.Dispose();
        }
    }
}

enum FakeKimiaTimeout { None, BeforeCommit, AfterCommit }
