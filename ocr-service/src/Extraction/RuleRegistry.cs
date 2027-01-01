using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoldSettle.Ocr.Extraction;

// OCR-05C - bank-agnostic rule-registry contract, explicit-only canonicalization and fail-closed loader.
//
// Scope: generic registry container + loader only. It embeds no real bank-specific rules, widths,
// labels or templates; approved bank-specific records arrive separately under OCR-05B and require
// owner G0 approval. A registry entry is matching/evidence metadata only: it never approves a
// payment and autoPassEligible is fixed to false. Canonicalization resolves bank/form/version/label
// only through exact declared canonical keys or explicit aliases (never guessed, trimmed,
// case-folded or Unicode-normalized). Unverified/unknown entries and unknown families stay
// review-only; malformed, duplicate and conflicting records fail closed (RuleRegistryException).

/// <summary>Shared constants of the generic rule-registry contract (schemaVersion 1).</summary>
public static class RuleRegistryContract
{
    public const int SchemaVersion = 1;
    public const string SchemaId = "https://schemas.goldsettle.invalid/ocr/rule-registry.schema.json";
    public const string AliasPolicy = "explicit-only";

    public const string VerificationVerified = "verified";
    public const string VerificationUnverified = "unverified";
    public const string VerificationUnknown = "unknown";

    public const string FieldTracking = "tracking";
    public const string FieldReference = "reference";
    public const string FieldTransaction = "transaction";

    public const int MaxTrackingWidth = 64;
    public const int MaxRawLiteralLength = 512;
    public const int MaxVersionLength = 128;
    public const int MaxRegistryBytes = 4 * 1024 * 1024;

    public const string CanonicalStateResolved = "resolved";
    public const string CanonicalStateUnknown = "unknown";
    public const string MatchedByCanonical = "canonical";
    public const string MatchedByAlias = "alias";
    public const string MatchedByDeclaredRaw = "declared-raw";

    public const string ResolutionVerifiedMatch = "verified-match";
    public const string ResolutionReviewRequired = "review-required";
    public const string ResolutionUnsupported = "unsupported";

    public const string TokenStateCounted = "counted";
    public const string TokenStateReviewRequired = ResolutionReviewRequired;
    public const string TokenStateUnsupported = ResolutionUnsupported;
}

/// <summary>Result of explicit-only canonicalization; <see cref="Raw"/> is preserved exactly.</summary>
public sealed record CanonicalValue(string Raw, string? Canonical, string State, string? MatchedBy)
{
    public bool Resolved => State == RuleRegistryContract.CanonicalStateResolved;
}

/// <summary>One validated registry record: bank/form/version family with explicit width and verification state.</summary>
public sealed record RuleRegistryEntry(
    string RuleId,
    string Bank,
    string Form,
    string Version,
    string Field,
    string LabelRaw,
    string LabelCanonical,
    int TrackingWidth,
    string Verification,
    bool AutoPassEligible,
    IReadOnlyList<string> BankAliases,
    IReadOnlyList<string> FormAliases,
    IReadOnlyList<string> VersionAliases,
    IReadOnlyList<string> LabelAliases)
{
    public bool Equals(RuleRegistryEntry? other) =>
        other is not null &&
        string.Equals(RuleId, other.RuleId, StringComparison.Ordinal) &&
        string.Equals(Bank, other.Bank, StringComparison.Ordinal) &&
        string.Equals(Form, other.Form, StringComparison.Ordinal) &&
        string.Equals(Version, other.Version, StringComparison.Ordinal) &&
        string.Equals(Field, other.Field, StringComparison.Ordinal) &&
        string.Equals(LabelRaw, other.LabelRaw, StringComparison.Ordinal) &&
        string.Equals(LabelCanonical, other.LabelCanonical, StringComparison.Ordinal) &&
        TrackingWidth == other.TrackingWidth &&
        string.Equals(Verification, other.Verification, StringComparison.Ordinal) &&
        AutoPassEligible == other.AutoPassEligible &&
        BankAliases.SequenceEqual(other.BankAliases, StringComparer.Ordinal) &&
        FormAliases.SequenceEqual(other.FormAliases, StringComparer.Ordinal) &&
        VersionAliases.SequenceEqual(other.VersionAliases, StringComparer.Ordinal) &&
        LabelAliases.SequenceEqual(other.LabelAliases, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RuleId, StringComparer.Ordinal);
        hash.Add(Bank, StringComparer.Ordinal);
        hash.Add(Form, StringComparer.Ordinal);
        hash.Add(Version, StringComparer.Ordinal);
        hash.Add(Field, StringComparer.Ordinal);
        hash.Add(LabelRaw, StringComparer.Ordinal);
        hash.Add(LabelCanonical, StringComparer.Ordinal);
        hash.Add(TrackingWidth);
        hash.Add(Verification, StringComparer.Ordinal);
        hash.Add(AutoPassEligible);
        AddAliases(ref hash, BankAliases);
        AddAliases(ref hash, FormAliases);
        AddAliases(ref hash, VersionAliases);
        AddAliases(ref hash, LabelAliases);
        return hash.ToHashCode();
    }

    private static void AddAliases(ref HashCode hash, IReadOnlyList<string> aliases)
    {
        hash.Add(aliases.Count);
        foreach (var alias in aliases)
        {
            hash.Add(alias, StringComparer.Ordinal);
        }
    }
}

/// <summary>Resolution of a bank/form/version (and optional field/label) lookup. AutoPassEligible is always false.</summary>
public sealed record RegistryResolution(
    string State,
    string Reason,
    bool ReviewRequired,
    bool AutoPassEligible,
    CanonicalValue Bank,
    CanonicalValue Form,
    CanonicalValue Version,
    CanonicalValue? Label,
    RuleRegistryEntry? Rule,
    int? TrackingWidth)
{
    public bool VerifiedMatch => State == RuleRegistryContract.ResolutionVerifiedMatch;
}

/// <summary>Result of checking a caller-normalized identifier token against a resolved rule's explicit width.</summary>
public sealed record IdentifierCheck(
    string State,
    string Reason,
    bool CountableAsTracking,
    bool ReviewRequired,
    bool AutoPassEligible,
    int? ExpectedWidth,
    int? ActualLength);

/// <summary>Fail-closed registry error; <see cref="Code"/> is a stable, value-free reason code.</summary>
public sealed class RuleRegistryException : Exception
{
    public RuleRegistryException(string code, string message, Exception? inner = null) : base(message, inner)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Immutable, loaded registry with explicit-only canonicalization and fail-closed resolution.</summary>
public sealed class RuleRegistry
{
    private readonly HashSet<string> _bankCanonicals;
    private readonly HashSet<string> _formCanonicals;
    private readonly HashSet<string> _versionCanonicals;
    private readonly Dictionary<string, string> _bankAliases;
    private readonly Dictionary<string, string> _formAliases;
    private readonly Dictionary<string, string> _versionAliases;
    private readonly Dictionary<string, string> _labelRawToCanonical;
    private readonly Dictionary<string, string> _labelAliasToCanonical;
    private readonly Dictionary<(string Bank, string Form, string Version), RuleRegistryEntry> _rulesByFamily;

    internal RuleRegistry(
        int schemaVersion,
        string registryId,
        string registryVersion,
        string aliasPolicy,
        IReadOnlyList<RuleRegistryEntry> entries)
    {
        SchemaVersion = schemaVersion;
        RegistryId = registryId;
        RegistryVersion = registryVersion;
        AliasPolicy = aliasPolicy;
        Entries = entries;

        _bankCanonicals = new HashSet<string>(StringComparer.Ordinal);
        _formCanonicals = new HashSet<string>(StringComparer.Ordinal);
        _versionCanonicals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            _bankCanonicals.Add(entry.Bank);
            _formCanonicals.Add(entry.Form);
            _versionCanonicals.Add(entry.Version);
        }

        _bankAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        _formAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        _versionAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        _labelRawToCanonical = new Dictionary<string, string>(StringComparer.Ordinal);
        _labelAliasToCanonical = new Dictionary<string, string>(StringComparer.Ordinal);
        _rulesByFamily = new Dictionary<(string Bank, string Form, string Version), RuleRegistryEntry>();

        foreach (var entry in entries)
        {
            _rulesByFamily.Add((entry.Bank, entry.Form, entry.Version), entry);
            AddLiteralMapping(_labelRawToCanonical, entry.LabelRaw, entry.LabelCanonical, "label raw literal");
        }

        foreach (var entry in entries)
        {
            foreach (var alias in entry.BankAliases)
            {
                AddAliasMapping(_bankAliases, _bankCanonicals, alias, entry.Bank, "bank");
            }

            foreach (var alias in entry.FormAliases)
            {
                AddAliasMapping(_formAliases, _formCanonicals, alias, entry.Form, "form");
            }

            foreach (var alias in entry.VersionAliases)
            {
                AddAliasMapping(_versionAliases, _versionCanonicals, alias, entry.Version, "version");
            }

            foreach (var alias in entry.LabelAliases)
            {
                AddLabelAliasMapping(alias, entry.LabelCanonical);
            }
        }
    }

    public int SchemaVersion { get; }

    public string RegistryId { get; }

    public string RegistryVersion { get; }

    public string AliasPolicy { get; }

    public IReadOnlyList<RuleRegistryEntry> Entries { get; }

    public CanonicalValue CanonicalizeBank(string? raw) => CanonicalizeKey(raw, _bankCanonicals, _bankAliases);

    public CanonicalValue CanonicalizeForm(string? raw) => CanonicalizeKey(raw, _formCanonicals, _formAliases);

    public CanonicalValue CanonicalizeVersion(string? raw) => CanonicalizeKey(raw, _versionCanonicals, _versionAliases);

    public CanonicalValue CanonicalizeLabel(string? raw)
    {
        var exact = raw ?? string.Empty;
        if (exact.Length > 0)
        {
            if (_labelRawToCanonical.TryGetValue(exact, out var declared))
            {
                return new CanonicalValue(exact, declared, RuleRegistryContract.CanonicalStateResolved, RuleRegistryContract.MatchedByDeclaredRaw);
            }

            if (_labelAliasToCanonical.TryGetValue(exact, out var aliased))
            {
                return new CanonicalValue(exact, aliased, RuleRegistryContract.CanonicalStateResolved, RuleRegistryContract.MatchedByAlias);
            }
        }

        return new CanonicalValue(exact, null, RuleRegistryContract.CanonicalStateUnknown, null);
    }

    /// <summary>
    /// Resolve a bank/form/version (and optional field/label) lookup. Unknown families are
    /// unsupported/review; unverified or unknown-verification rules are review-only; a verified
    /// match is still never an automatic payment approval (AutoPassEligible is always false).
    /// </summary>
    public RegistryResolution Resolve(string? bankRaw, string? formRaw, string? versionRaw, string? labelRaw = null, string? field = null)
    {
        var bank = CanonicalizeBank(bankRaw);
        var form = CanonicalizeForm(formRaw);
        var version = CanonicalizeVersion(versionRaw);
        var label = labelRaw is null ? null : CanonicalizeLabel(labelRaw);

        RegistryResolution Unsupported(string reason) =>
            new(RuleRegistryContract.ResolutionUnsupported, reason, true, false, bank, form, version, label, null, null);

        RegistryResolution Review(string reason, RuleRegistryEntry rule) =>
            new(RuleRegistryContract.ResolutionReviewRequired, reason, true, false, bank, form, version, label, rule, rule.TrackingWidth);

        if (!bank.Resolved)
        {
            return Unsupported("unknown-bank");
        }

        if (!form.Resolved)
        {
            return Unsupported("unknown-form");
        }

        if (!version.Resolved)
        {
            return Unsupported("unknown-version");
        }

        if (!_rulesByFamily.TryGetValue((bank.Canonical!, form.Canonical!, version.Canonical!), out var entry))
        {
            return Unsupported("no-rule-for-family");
        }

        if (field is not null && !string.Equals(field, entry.Field, StringComparison.Ordinal))
        {
            return Review("field-mismatch", entry);
        }

        if (label is not null)
        {
            if (!label.Resolved)
            {
                return Review("unknown-label", entry);
            }

            if (!string.Equals(label.Canonical, entry.LabelCanonical, StringComparison.Ordinal))
            {
                return Review("label-mismatch", entry);
            }
        }

        if (entry.Verification == RuleRegistryContract.VerificationUnverified)
        {
            return Review("unverified-rule", entry);
        }

        if (entry.Verification == RuleRegistryContract.VerificationUnknown)
        {
            return Review("unknown-verification", entry);
        }

        return new RegistryResolution(
            RuleRegistryContract.ResolutionVerifiedMatch,
            "verified-rule",
            false,
            false,
            bank,
            form,
            version,
            label,
            entry,
            entry.TrackingWidth);
    }

    /// <summary>
    /// Check a caller-normalized identifier token against the resolved rule's explicit width.
    /// Only a verified match with an exact ASCII-digit width is countable as tracking; everything
    /// else (unverified/unknown rule, unknown family, empty/missing token, non-ASCII digits,
    /// width mismatch) fails closed to review and is never auto-passed.
    /// </summary>
    public static IdentifierCheck EvaluateIdentifier(RegistryResolution resolution, string? normalizedToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        if (resolution.State == RuleRegistryContract.ResolutionUnsupported)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateUnsupported, resolution.Reason, false, true, false, resolution.TrackingWidth, null);
        }

        if (resolution.State != RuleRegistryContract.ResolutionVerifiedMatch)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, resolution.Reason, false, true, false, resolution.TrackingWidth, null);
        }

        if (resolution.TrackingWidth is not { } width)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, "unknown-width", false, true, false, null, normalizedToken?.Length);
        }

        if (normalizedToken is null)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, "missing-token", false, true, false, width, null);
        }

        if (normalizedToken.Length == 0)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, "empty-token", false, true, false, width, 0);
        }

        if (!IsAsciiDigits(normalizedToken))
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, "non-ascii-digits", false, true, false, width, normalizedToken.Length);
        }

        if (normalizedToken.Length != width)
        {
            return new IdentifierCheck(RuleRegistryContract.TokenStateReviewRequired, "width-mismatch", false, true, false, width, normalizedToken.Length);
        }

        return new IdentifierCheck(RuleRegistryContract.TokenStateCounted, "verified-width-match", true, false, false, width, normalizedToken.Length);
    }

    private static CanonicalValue CanonicalizeKey(string? raw, HashSet<string> canonicals, Dictionary<string, string> aliases)
    {
        var exact = raw ?? string.Empty;
        if (exact.Length > 0)
        {
            if (canonicals.Contains(exact))
            {
                return new CanonicalValue(exact, exact, RuleRegistryContract.CanonicalStateResolved, RuleRegistryContract.MatchedByCanonical);
            }

            if (aliases.TryGetValue(exact, out var canonical))
            {
                return new CanonicalValue(exact, canonical, RuleRegistryContract.CanonicalStateResolved, RuleRegistryContract.MatchedByAlias);
            }
        }

        return new CanonicalValue(exact, null, RuleRegistryContract.CanonicalStateUnknown, null);
    }

    private static void AddLiteralMapping(Dictionary<string, string> map, string literal, string canonical, string concept)
    {
        if (map.TryGetValue(literal, out var existing))
        {
            if (!string.Equals(existing, canonical, StringComparison.Ordinal))
            {
                throw new RuleRegistryException("alias-conflict", $"A {concept} maps to more than one canonical key.");
            }

            return;
        }

        map.Add(literal, canonical);
    }

    private void AddLabelAliasMapping(string alias, string canonical)
    {
        if (_labelRawToCanonical.TryGetValue(alias, out var declared) && !string.Equals(declared, canonical, StringComparison.Ordinal))
        {
            throw new RuleRegistryException("alias-conflict", "An explicit label alias collides with a different declared raw label.");
        }

        AddLiteralMapping(_labelAliasToCanonical, alias, canonical, "label alias");
    }

    private static void AddAliasMapping(Dictionary<string, string> aliases, HashSet<string> canonicals, string alias, string canonical, string concept)
    {
        if (canonicals.Contains(alias) && !string.Equals(alias, canonical, StringComparison.Ordinal))
        {
            throw new RuleRegistryException("alias-conflict", $"An explicit {concept} alias collides with a different canonical key.");
        }

        AddLiteralMapping(aliases, alias, canonical, $"{concept} alias");
    }

    private static bool IsAsciiDigits(string token)
    {
        foreach (var character in token)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Fail-closed registry loader (strict JSON, structural and uniqueness validation).</summary>
public static class RuleRegistryLoader
{
    private static readonly Regex RuleIdPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex RegistryIdPattern = new(@"\Arrg:[A-Za-z0-9][A-Za-z0-9._-]{0,123}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CanonicalKeyPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly string[] RootRequired = ["schemaVersion", "registryId", "registryVersion", "aliasPolicy", "entries"];
    private static readonly string[] RootOptional = [];
    private static readonly string[] EntryRequired =
    [
        "ruleId", "bank", "form", "version", "field", "labelRaw", "labelCanonical", "trackingWidth", "verification", "autoPassEligible"
    ];
    private static readonly string[] EntryOptional = ["aliases"];
    private static readonly string[] AliasOptional = ["bank", "form", "version", "label"];

    /// <summary>Load and validate a registry from an actual JSON file. Any I/O or validation error fails closed.</summary>
    public static RuleRegistry LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new RuleRegistryException("malformed-path", "Registry path is required.");
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new RuleRegistryException("file-not-found", "Registry file does not exist.");
            }

            if (info.Length > RuleRegistryContract.MaxRegistryBytes)
            {
                throw new RuleRegistryException("registry-too-large", "Registry file exceeds the bounded size.");
            }

            var bytes = File.ReadAllBytes(path);
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            string text;
            try
            {
                text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException inner)
            {
                throw new RuleRegistryException("malformed-encoding", "Registry file is not valid UTF-8.", inner);
            }

            return LoadJson(text);
        }
        catch (RuleRegistryException)
        {
            throw;
        }
        catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new RuleRegistryException("io-error", "Registry file could not be read.", inner);
        }
    }

    /// <summary>Load and validate a registry from JSON text. Malformed or duplicate input fails closed.</summary>
    public static RuleRegistry LoadJson(string json)
    {
        if (json is null)
        {
            throw new RuleRegistryException("malformed-json", "Registry JSON text is required.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8
            });
        }
        catch (JsonException inner)
        {
            throw new RuleRegistryException("malformed-json", "Registry is not valid JSON.", inner);
        }

        using (document)
        {
            return Build(document.RootElement);
        }
    }

    private static RuleRegistry Build(JsonElement root)
    {
        var fields = ReadObject(root, "registry", RootRequired, RootOptional);

        var schemaVersion = ReadInteger(fields["schemaVersion"], "registry.schemaVersion");
        if (schemaVersion != RuleRegistryContract.SchemaVersion)
        {
            throw new RuleRegistryException("unsupported-schema-version", $"registry.schemaVersion must be {RuleRegistryContract.SchemaVersion}.");
        }

        var registryId = ReadString(fields["registryId"], "registry.registryId");
        if (!RegistryIdPattern.IsMatch(registryId))
        {
            throw Malformed("registry.registryId is invalid.");
        }

        var registryVersion = ReadVersion(fields["registryVersion"], "registry.registryVersion");

        var aliasPolicy = ReadString(fields["aliasPolicy"], "registry.aliasPolicy");
        if (!string.Equals(aliasPolicy, RuleRegistryContract.AliasPolicy, StringComparison.Ordinal))
        {
            throw new RuleRegistryException("unsupported-alias-policy", "registry.aliasPolicy must be explicit-only.");
        }

        var entriesElement = fields["entries"];
        if (entriesElement.ValueKind != JsonValueKind.Array)
        {
            throw Malformed("registry.entries must be an array.");
        }

        var entries = new List<RuleRegistryEntry>();
        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        var families = new HashSet<(string Bank, string Form, string Version)>();
        var index = 0;
        foreach (var item in entriesElement.EnumerateArray())
        {
            var entry = ReadEntry(item, $"registry.entries[{index}]");
            if (!ruleIds.Add(entry.RuleId))
            {
                throw new RuleRegistryException("duplicate-rule-id", $"Duplicate ruleId '{entry.RuleId}'.");
            }

            if (!families.Add((entry.Bank, entry.Form, entry.Version)))
            {
                throw new RuleRegistryException("duplicate-family", $"Duplicate bank/form/version family at entries[{index}].");
            }

            entries.Add(entry);
            index++;
        }

        if (entries.Count == 0)
        {
            throw Malformed("registry.entries must contain at least one entry.");
        }

        return new RuleRegistry(schemaVersion, registryId, registryVersion, aliasPolicy, entries);
    }

    private static RuleRegistryEntry ReadEntry(JsonElement element, string where)
    {
        var fields = ReadObject(element, where, EntryRequired, EntryOptional);

        var ruleId = ReadString(fields["ruleId"], $"{where}.ruleId");
        if (!RuleIdPattern.IsMatch(ruleId))
        {
            throw Malformed($"{where}.ruleId is invalid.");
        }

        var bank = ReadCanonicalKey(fields["bank"], $"{where}.bank");
        var form = ReadCanonicalKey(fields["form"], $"{where}.form");
        var version = ReadCanonicalKey(fields["version"], $"{where}.version");

        var field = ReadString(fields["field"], $"{where}.field");
        if (field is not (RuleRegistryContract.FieldTracking or RuleRegistryContract.FieldReference or RuleRegistryContract.FieldTransaction))
        {
            throw Malformed($"{where}.field is invalid.");
        }

        var labelRaw = ReadRawLiteral(fields["labelRaw"], $"{where}.labelRaw");
        var labelCanonical = ReadCanonicalKey(fields["labelCanonical"], $"{where}.labelCanonical");

        var trackingWidth = ReadInteger(fields["trackingWidth"], $"{where}.trackingWidth");
        if (trackingWidth < 1 || trackingWidth > RuleRegistryContract.MaxTrackingWidth)
        {
            throw new RuleRegistryException("malformed-width", $"{where}.trackingWidth must be between 1 and {RuleRegistryContract.MaxTrackingWidth}.");
        }

        var verification = ReadString(fields["verification"], $"{where}.verification");
        if (verification is not (
            RuleRegistryContract.VerificationVerified or
            RuleRegistryContract.VerificationUnverified or
            RuleRegistryContract.VerificationUnknown))
        {
            throw new RuleRegistryException("malformed-verification", $"{where}.verification is invalid.");
        }

        ReadAutoPassFalse(fields["autoPassEligible"], $"{where}.autoPassEligible");

        var bankAliases = Array.Empty<string>();
        var formAliases = Array.Empty<string>();
        var versionAliases = Array.Empty<string>();
        var labelAliases = Array.Empty<string>();
        if (fields.TryGetValue("aliases", out var aliasesElement))
        {
            var aliases = ReadObject(aliasesElement, $"{where}.aliases", Array.Empty<string>(), AliasOptional);
            if (aliases.TryGetValue("bank", out var bankAliasesElement))
            {
                bankAliases = ReadAliasArray(bankAliasesElement, $"{where}.aliases.bank");
            }

            if (aliases.TryGetValue("form", out var formAliasesElement))
            {
                formAliases = ReadAliasArray(formAliasesElement, $"{where}.aliases.form");
            }

            if (aliases.TryGetValue("version", out var versionAliasesElement))
            {
                versionAliases = ReadAliasArray(versionAliasesElement, $"{where}.aliases.version");
            }

            if (aliases.TryGetValue("label", out var labelAliasesElement))
            {
                labelAliases = ReadAliasArray(labelAliasesElement, $"{where}.aliases.label");
            }
        }

        return new RuleRegistryEntry(
            ruleId,
            bank,
            form,
            version,
            field,
            labelRaw,
            labelCanonical,
            trackingWidth,
            verification,
            false,
            bankAliases,
            formAliases,
            versionAliases,
            labelAliases);
    }

    private static Dictionary<string, JsonElement> ReadObject(JsonElement element, string where, string[] required, string[] optional)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Malformed($"{where} must be an object.");
        }

        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!result.TryAdd(property.Name, property.Value))
            {
                throw new RuleRegistryException("duplicate-property", $"{where} contains a duplicate property.");
            }

            if (!required.Contains(property.Name, StringComparer.Ordinal) && !optional.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new RuleRegistryException("unknown-property", $"{where} contains an unknown property.");
            }
        }

        foreach (var name in required)
        {
            if (!result.ContainsKey(name))
            {
                throw Malformed($"{where} is missing required property '{name}'.");
            }
        }

        return result;
    }

    private static string[] ReadAliasArray(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Malformed($"{where} must be an array.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var values = new List<string>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var value = ReadRawLiteral(item, $"{where}[{index}]");
            if (!seen.Add(value))
            {
                throw new RuleRegistryException("duplicate-alias", $"{where} contains a duplicate alias literal.");
            }

            values.Add(value);
            index++;
        }

        return values.ToArray();
    }

    private static string ReadString(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw Malformed($"{where} must be a string.");
        }

        return element.GetString() ?? throw Malformed($"{where} must be a string.");
    }

    private static int ReadInteger(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw Malformed($"{where} must be an integer.");
        }

        return value;
    }

    private static string ReadCanonicalKey(JsonElement element, string where)
    {
        var value = ReadString(element, where);
        if (!CanonicalKeyPattern.IsMatch(value))
        {
            throw Malformed($"{where} is not a valid canonical key.");
        }

        return value;
    }

    private static string ReadRawLiteral(JsonElement element, string where)
    {
        var value = ReadString(element, where);
        if (value.Length is < 1 or > RuleRegistryContract.MaxRawLiteralLength)
        {
            throw Malformed($"{where} has an invalid length.");
        }

        var hasVisible = false;
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                throw Malformed($"{where} contains a control character.");
            }

            if (!char.IsWhiteSpace(character))
            {
                hasVisible = true;
            }
        }

        if (!hasVisible)
        {
            throw Malformed($"{where} must contain a non-whitespace character.");
        }

        return value;
    }

    private static string ReadVersion(JsonElement element, string where)
    {
        var value = ReadString(element, where);
        if (value.Length is < 1 or > RuleRegistryContract.MaxVersionLength)
        {
            throw Malformed($"{where} has an invalid length.");
        }

        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                throw Malformed($"{where} contains a control character.");
            }
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw Malformed($"{where} must contain a non-whitespace character.");
        }

        return value;
    }

    private static void ReadAutoPassFalse(JsonElement element, string where)
    {
        if (element.ValueKind == JsonValueKind.False)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.True)
        {
            throw new RuleRegistryException("autopass-forbidden", $"{where} must be false; auto-pass is never permitted.");
        }

        throw Malformed($"{where} must be the boolean false.");
    }

    private static RuleRegistryException Malformed(string message) => new("malformed-structure", message);
}