#:project ../../ocr-service/src/Extraction/GoldSettle.Ocr.Extraction.csproj

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Extraction;

// OCR-05C runnable synthetic executable E2E (no database, provider, bank rules, approval or real data).
// Single owned file: run with `dotnet run tests/ocr/RuleRegistryTests.cs`.
// Optional: `dotnet run tests/ocr/RuleRegistryTests.cs -- --fixtures-dir <dir>` keeps the generated
// synthetic registry JSON files on disk for independent schema validation evidence.
return await RuleRegistryE2E.RunAsync(args);

internal sealed class CheckFailure : Exception
{
    public CheckFailure(string message) : base(message)
    {
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailure(message);
        }
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailure($"{message}: expected '{expected}' got '{actual}'");
        }
    }

    public static void NotNull<T>(T? value, string message) where T : class
    {
        if (value is null)
        {
            throw new CheckFailure($"{message}: value is null");
        }
    }
}

internal sealed class CheckRunner
{
    private int _passed;
    private int _failed;

    public int Passed => _passed;
    public int Failed => _failed;

    public async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }
}

internal static class RuleRegistryE2E
{
    private const string ShomarehPeygiri = "\u0634\u0645\u0627\u0631\u0647 \u067E\u06CC\u06AF\u06CC\u0631\u06CC"; // Persian synthetic label (tracking number, no colon)
    private const string KodRahgiri = "\u06A9\u062F \u0631\u0647\u06AF\u06CC\u0631\u06CC"; // Persian synthetic label (tracking code)
    private const string PersianSixDigits = "\u06F1\u06F2\u06F3\u06F4\u06F5\u06F6"; // Persian-Indic digits 1..6

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args)
    {
        var repoRoot = FindRepoRoot();
        var schemaPath = Path.Combine(repoRoot, "ocr-service", "contracts", "rule-registry.schema.json");
        var projectPath = Path.Combine(repoRoot, "ocr-service", "src", "Extraction", "GoldSettle.Ocr.Extraction.csproj");
        if (!File.Exists(schemaPath))
        {
            Console.WriteLine($"FAIL contract: schema file missing at {schemaPath}");
            return 1;
        }

        if (!File.Exists(projectPath))
        {
            Console.WriteLine($"FAIL contract: Extraction project missing at {projectPath}");
            return 1;
        }

        var fixturesIndex = Array.IndexOf(args, "--fixtures-dir");
        string tempDir;
        bool deleteTempDir;
        if (fixturesIndex >= 0 && fixturesIndex + 1 < args.Length && !string.IsNullOrWhiteSpace(args[fixturesIndex + 1]))
        {
            tempDir = Path.GetFullPath(args[fixturesIndex + 1]);
            Directory.CreateDirectory(tempDir);
            deleteTempDir = false;
        }
        else
        {
            tempDir = Path.Combine(Path.GetTempPath(), "gs-ocr-rule-registry-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            deleteTempDir = true;
        }

        Console.WriteLine($"RuleRegistryE2E fixtures: {tempDir}");
        try
        {
            return await RunChecksAsync(repoRoot, schemaPath, tempDir);
        }
        finally
        {
            if (deleteTempDir)
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    private static async Task<int> RunChecksAsync(string repoRoot, string schemaPath, string tempDir)
    {
        var validJson = ValidRegistryJson();
        var validPath = WriteJson(tempDir, "synthetic-valid-registry.json", validJson);
        var runner = new CheckRunner();

        await runner.RunAsync("E2E-OCR05C-1-schema-contract", async () =>
        {
            var schemaText = File.ReadAllText(schemaPath, new UTF8Encoding(false));
            var schema = JsonNode.Parse(schemaText)?.AsObject() ?? throw new CheckFailure("schema is not a JSON object");
            Check.Equal("https://json-schema.org/draft/2020-12/schema", schema["$schema"]!.GetValue<string>(), "schema $schema");
            Check.Equal(RuleRegistryContract.SchemaId, schema["$id"]!.GetValue<string>(), "schema $id");
            Check.Equal("OcrRuleRegistry", schema["title"]!.GetValue<string>(), "schema title");
            Check.Equal(false, schema["additionalProperties"]!.GetValue<bool>(), "root additionalProperties");
            var rootProperties = schema["properties"]!.AsObject();
            Check.Equal(RuleRegistryContract.SchemaVersion, rootProperties["schemaVersion"]!["const"]!.GetValue<int>(), "schemaVersion const");
            Check.Equal(RuleRegistryContract.AliasPolicy, rootProperties["aliasPolicy"]!["const"]!.GetValue<string>(), "aliasPolicy const");
            var rootRequired = Names(schema["required"]!.AsArray(), "root.required");
            foreach (var name in new[] { "schemaVersion", "registryId", "registryVersion", "aliasPolicy", "entries" })
            {
                Check.True(rootRequired.Contains(name), $"root requires {name}");
            }

            var entryDef = schema["$defs"]!["entry"]!.AsObject();
            Check.Equal(false, entryDef["additionalProperties"]!.GetValue<bool>(), "entry additionalProperties");
            var entryRequired = Names(entryDef["required"]!.AsArray(), "entry.required");
            foreach (var name in new[]
                     {
                         "ruleId", "bank", "form", "version", "field", "labelRaw", "labelCanonical", "trackingWidth", "verification", "autoPassEligible"
                     })
            {
                Check.True(entryRequired.Contains(name), $"entry requires {name}");
            }

            var props = entryDef["properties"]!.AsObject();
            Check.Equal("integer", props["trackingWidth"]!["type"]!.GetValue<string>(), "trackingWidth type");
            Check.Equal(1, props["trackingWidth"]!["minimum"]!.GetValue<int>(), "trackingWidth minimum");
            Check.Equal(RuleRegistryContract.MaxTrackingWidth, props["trackingWidth"]!["maximum"]!.GetValue<int>(), "trackingWidth maximum");
            Check.Equal(
                "verified,unverified,unknown",
                string.Join(",", props["verification"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>())),
                "verification enum");
            Check.Equal(
                "tracking,reference,transaction",
                string.Join(",", props["field"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>())),
                "field enum");
            Check.Equal(false, props["autoPassEligible"]!["const"]!.GetValue<bool>(), "autoPassEligible const");
            Check.Equal("#/$defs/rawLiteral", props["labelRaw"]!["$ref"]!.GetValue<string>(), "labelRaw ref");
            Check.Equal("#/$defs/canonicalKey", props["labelCanonical"]!["$ref"]!.GetValue<string>(), "labelCanonical ref");
            Check.True(schemaText.Contains("explicit-only", StringComparison.Ordinal), "schema records explicit-only canonicalization policy");
            Check.False(Regex.IsMatch(schemaText, @"\[0-9\]\{"), "schema embeds no fixed digit-width pattern rules");
            Check.False(Regex.IsMatch(schemaText, "[A-Fa-f0-9]{64}"), "schema carries no private digest literals");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-1a-synthetic-registry-loads", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);
            Check.Equal(RuleRegistryContract.SchemaVersion, registry.SchemaVersion, "schemaVersion");
            Check.Equal("rrg:synthetic-01", registry.RegistryId, "registryId");
            Check.Equal("synthetic-registry-1", registry.RegistryVersion, "registryVersion");
            Check.Equal(RuleRegistryContract.AliasPolicy, registry.AliasPolicy, "aliasPolicy");
            Check.Equal(4, registry.Entries.Count, "entry count");

            var first = registry.Entries[0];
            Check.Equal("SYNTHETIC-RULE-001", first.RuleId, "ruleId");
            Check.Equal("SYNTHETIC_BANK_A", first.Bank, "bank");
            Check.Equal("SYNTHETIC_FORM_A", first.Form, "form");
            Check.Equal("1", first.Version, "version");
            Check.Equal("tracking", first.Field, "field");
            Check.Equal("Tracking No.:", first.LabelRaw, "exact Latin raw literal preserved");
            Check.Equal(13, first.LabelRaw.Length, "exact Latin raw literal length");
            Check.Equal("tracking-no-en", first.LabelCanonical, "labelCanonical");
            Check.Equal(6, first.TrackingWidth, "explicit width");
            Check.Equal(RuleRegistryContract.VerificationVerified, first.Verification, "verification");
            Check.False(first.AutoPassEligible, "autoPassEligible false");
            Check.Equal("SYNTHETIC BANK A|synthetic bank a", string.Join("|", first.BankAliases), "bank aliases");
            Check.Equal("SYNTHETIC FORM A", string.Join("|", first.FormAliases), "form aliases");
            Check.Equal("v1", string.Join("|", first.VersionAliases), "version aliases");
            Check.Equal("Tracking No:|TRACKING NO.:", string.Join("|", first.LabelAliases), "label aliases");

            var second = registry.Entries[1];
            Check.Equal("SYNTHETIC-RULE-002", second.RuleId, "ruleId 2");
            Check.Equal(ShomarehPeygiri, second.LabelRaw, "exact Persian raw literal preserved");
            Check.Equal(12, second.LabelRaw.Length, "Persian literal code point length");
            Check.Equal(8, second.TrackingWidth, "explicit width 2");
            Check.Equal(RuleRegistryContract.VerificationUnverified, second.Verification, "verification 2");
            Check.False(second.AutoPassEligible, "autoPassEligible false 2");

            var third = registry.Entries[2];
            Check.Equal(KodRahgiri, third.LabelRaw, "exact Persian raw literal 3");
            Check.Equal(10, third.TrackingWidth, "explicit width 3");
            Check.Equal(RuleRegistryContract.VerificationUnknown, third.Verification, "verification 3");
            Check.False(third.AutoPassEligible, "autoPassEligible false 3");

            var fourth = registry.Entries[3];
            Check.Equal(first.Bank, fourth.Bank, "same bank for versioned family");
            Check.Equal(first.Form, fourth.Form, "same form for versioned family");
            Check.Equal("2", fourth.Version, "version 2 of family");
            Check.Equal(9, fourth.TrackingWidth, "explicit width per bank/form/version (9, not inherited 6)");
            Check.False(fourth.AutoPassEligible, "autoPassEligible false 4");
            foreach (var entry in registry.Entries)
            {
                Check.False(entry.AutoPassEligible, "no entry may allow auto-pass");
                Check.True(entry.RuleId.StartsWith("SYNTHETIC-", StringComparison.Ordinal), "synthetic rule id only");
                Check.True(entry.TrackingWidth is >= 1 and <= RuleRegistryContract.MaxTrackingWidth, "explicit width in range");
            }

            // UTF-8 BOM file loads identically through the fail-closed loader.
            var bomPath = Path.Combine(tempDir, "synthetic-valid-registry-bom.json");
            var payload = File.ReadAllBytes(validPath);
            var withBom = new byte[payload.Length + 3];
            withBom[0] = 0xEF;
            withBom[1] = 0xBB;
            withBom[2] = 0xBF;
            Buffer.BlockCopy(payload, 0, withBom, 3, payload.Length);
            File.WriteAllBytes(bomPath, withBom);
            var bomRegistry = RuleRegistryLoader.LoadFile(bomPath);
            Check.Equal(registry.Entries.Count, bomRegistry.Entries.Count, "BOM registry loads same entries");
            Check.Equal(first.LabelRaw, bomRegistry.Entries[0].LabelRaw, "BOM registry preserves exact literal");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-1b-canonicalization-explicit-only", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);

            var byAlias = registry.CanonicalizeBank("SYNTHETIC BANK A");
            Check.True(byAlias.Resolved, "declared bank alias resolves");
            Check.Equal("SYNTHETIC BANK A", byAlias.Raw, "raw alias preserved exactly");
            Check.Equal("SYNTHETIC_BANK_A", byAlias.Canonical, "alias canonical");
            Check.Equal(RuleRegistryContract.MatchedByAlias, byAlias.MatchedBy, "alias matchedBy");

            var byCanonical = registry.CanonicalizeBank("SYNTHETIC_BANK_A");
            Check.True(byCanonical.Resolved, "canonical bank key resolves");
            Check.Equal(RuleRegistryContract.MatchedByCanonical, byCanonical.MatchedBy, "canonical matchedBy");

            var explicitLower = registry.CanonicalizeBank("synthetic bank a");
            Check.True(explicitLower.Resolved, "explicit lower-case alias resolves");
            Check.Equal("synthetic bank a", explicitLower.Raw, "lower-case raw alias preserved exactly");
            Check.Equal("SYNTHETIC_BANK_A", explicitLower.Canonical, "lower-case alias canonical");

            var unknownBank = registry.CanonicalizeBank("SYNTHETIC_BANK_Z");
            Check.False(unknownBank.Resolved, "unknown bank stays unknown");
            Check.Equal(RuleRegistryContract.CanonicalStateUnknown, unknownBank.State, "unknown bank state");
            Check.Equal<string?>(null, unknownBank.Canonical, "unknown bank canonical null");
            Check.Equal("SYNTHETIC_BANK_Z", unknownBank.Raw, "unknown bank raw preserved");

            var padded = registry.CanonicalizeBank(" SYNTHETIC_BANK_A ");
            Check.False(padded.Resolved, "padded value is not trimmed/guessed");
            Check.Equal(" SYNTHETIC_BANK_A ", padded.Raw, "padded raw preserved exactly");

            var unguessedCase = registry.CanonicalizeBank("synthetic_bank_a");
            Check.False(unguessedCase.Resolved, "undeclared case variant is not guessed");

            var formAlias = registry.CanonicalizeForm("SYNTHETIC FORM A");
            Check.True(formAlias.Resolved, "declared form alias resolves");
            Check.Equal("SYNTHETIC_FORM_A", formAlias.Canonical, "form alias canonical");
            var formCase = registry.CanonicalizeForm("synthetic form a");
            Check.False(formCase.Resolved, "undeclared form case variant stays unknown");

            var versionAlias = registry.CanonicalizeVersion("v1");
            Check.Equal("1", versionAlias.Canonical, "declared version alias canonical");
            Check.Equal("v1", versionAlias.Raw, "version alias raw preserved");
            var versionCanonical = registry.CanonicalizeVersion("1");
            Check.Equal("1", versionCanonical.Canonical, "version canonical key resolves");
            var versionLike = registry.CanonicalizeVersion("01");
            Check.False(versionLike.Resolved, "zero-padded version is not numerically guessed");

            var labelDeclared = registry.CanonicalizeLabel("Tracking No.:");
            Check.True(labelDeclared.Resolved, "declared raw label resolves");
            Check.Equal("Tracking No.:", labelDeclared.Raw, "Latin raw literal preserved exactly");
            Check.Equal("tracking-no-en", labelDeclared.Canonical, "declared raw label canonical");
            Check.Equal(RuleRegistryContract.MatchedByDeclaredRaw, labelDeclared.MatchedBy, "declared raw matchedBy");

            var labelAlias = registry.CanonicalizeLabel("Tracking No:");
            Check.Equal("tracking-no-en", labelAlias.Canonical, "declared label alias canonical");
            Check.Equal("Tracking No:", labelAlias.Raw, "label alias raw preserved");
            Check.Equal(RuleRegistryContract.MatchedByAlias, labelAlias.MatchedBy, "label alias matchedBy");

            var labelUpper = registry.CanonicalizeLabel("TRACKING NO.:");
            Check.Equal("tracking-no-en", labelUpper.Canonical, "explicit upper-case alias resolves");
            Check.Equal("TRACKING NO.:", labelUpper.Raw, "upper-case raw preserved exactly");

            var labelUnsupportedCase = registry.CanonicalizeLabel("tracking no.:");
            Check.False(labelUnsupportedCase.Resolved, "undeclared case variant label is not guessed");
            Check.Equal("tracking no.:", labelUnsupportedCase.Raw, "unresolved raw label preserved exactly");

            var labelPersian = registry.CanonicalizeLabel(ShomarehPeygiri);
            Check.True(labelPersian.Resolved, "declared Persian raw label resolves");
            Check.Equal(ShomarehPeygiri, labelPersian.Raw, "Persian raw literal preserved code point for code point");
            Check.Equal("tracking-no-fa", labelPersian.Canonical, "Persian label canonical");

            var labelPersianAlias = registry.CanonicalizeLabel(ShomarehPeygiri + ":");
            Check.Equal("tracking-no-fa", labelPersianAlias.Canonical, "Persian label alias canonical");
            Check.Equal(ShomarehPeygiri + ":", labelPersianAlias.Raw, "Persian alias raw preserved");

            var labelPersianTrailing = registry.CanonicalizeLabel(ShomarehPeygiri + " ");
            Check.False(labelPersianTrailing.Resolved, "undeclared trailing-space Persian label stays unknown");
            Check.Equal(ShomarehPeygiri + " ", labelPersianTrailing.Raw, "trailing-space raw preserved exactly");

            var labelKod = registry.CanonicalizeLabel(KodRahgiri);
            Check.Equal("tracking-code-fa", labelKod.Canonical, "third family label canonical");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-1c-canonicalization-determinism", async () =>
        {
            var first = RuleRegistryLoader.LoadFile(validPath);
            var second = RuleRegistryLoader.LoadFile(validPath);
            var raws = new[]
            {
                "SYNTHETIC_BANK_A", "SYNTHETIC BANK A", "synthetic bank a", "SYNTHETIC_BANK_Z", " SYNTHETIC_BANK_A ",
                "SYNTHETIC_FORM_A", "SYNTHETIC FORM A", "synthetic form a", "SYNTHETIC_FORM_B", "1", "2", "3", "v1", "v2", "01",
                "Tracking No.:", "Tracking No:", "TRACKING NO.:", "tracking no.:", ShomarehPeygiri, ShomarehPeygiri + ":",
                ShomarehPeygiri + " ", KodRahgiri
            };
            foreach (var raw in raws)
            {
                Check.Equal(first.CanonicalizeBank(raw), first.CanonicalizeBank(raw), "bank canonicalization repeatable");
                Check.Equal(first.CanonicalizeBank(raw), second.CanonicalizeBank(raw), "bank canonicalization identical across loads");
                Check.Equal(first.CanonicalizeForm(raw), second.CanonicalizeForm(raw), "form canonicalization identical across loads");
                Check.Equal(first.CanonicalizeVersion(raw), second.CanonicalizeVersion(raw), "version canonicalization identical across loads");
                Check.Equal(first.CanonicalizeLabel(raw), second.CanonicalizeLabel(raw), "label canonicalization identical across loads");
                Check.Equal(raw, first.CanonicalizeLabel(raw).Raw, "label raw never mutated");
                Check.Equal(raw, first.CanonicalizeBank(raw).Raw, "bank raw never mutated");
            }

            var r1 = first.Resolve("SYNTHETIC BANK A", "SYNTHETIC FORM A", "v1", "Tracking No.:", "tracking");
            var r1Again = first.Resolve("SYNTHETIC BANK A", "SYNTHETIC FORM A", "v1", "Tracking No.:", "tracking");
            var r1OtherLoad = second.Resolve("SYNTHETIC BANK A", "SYNTHETIC FORM A", "v1", "Tracking No.:", "tracking");
            Check.Equal(r1, r1Again, "resolution repeatable");
            Check.Equal(r1, r1OtherLoad, "resolution identical across loads");
            Check.Equal(RuleRegistryContract.ResolutionVerifiedMatch, r1.State, "deterministic state");
            Check.False(r1.AutoPassEligible, "resolution never auto-pass eligible");
            Check.Equal(RuleRegistryContract.SchemaVersion, first.SchemaVersion, "contract schema version constant");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-1d-verified-family-and-explicit-width", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);
            var v1 = registry.Resolve("SYNTHETIC BANK A", "SYNTHETIC FORM A", "v1", "Tracking No.:", "tracking");
            Check.Equal(RuleRegistryContract.ResolutionVerifiedMatch, v1.State, "verified family state");
            Check.Equal("verified-rule", v1.Reason, "verified family reason");
            Check.False(v1.ReviewRequired, "verified family reviewRequired false");
            Check.False(v1.AutoPassEligible, "verified family never auto-pass eligible");
            Check.Equal(6, v1.TrackingWidth, "explicit width for version 1");
            Check.Equal("SYNTHETIC-RULE-001", v1.Rule?.RuleId, "matched rule 1");
            Check.Equal("SYNTHETIC BANK A", v1.Bank.Raw, "bank raw preserved in resolution");
            Check.Equal("SYNTHETIC_BANK_A", v1.Bank.Canonical, "bank canonical in resolution");
            Check.Equal("tracking-no-en", v1.Label?.Canonical, "label canonical in resolution");
            Check.Equal("Tracking No.:", v1.Label?.Raw, "label raw preserved in resolution");
            Check.Equal(RuleRegistryContract.ResolutionVerifiedMatch, registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "1").State, "canonical keys resolve verified family");

            var v2 = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "v2", "Tracking No:", "tracking");
            Check.Equal(RuleRegistryContract.ResolutionVerifiedMatch, v2.State, "verified version 2 family");
            Check.Equal(9, v2.TrackingWidth, "explicit width for version 2 (not inferred from version 1)");
            Check.Equal("SYNTHETIC-RULE-004", v2.Rule?.RuleId, "matched rule 4");
            Check.Equal("tracking-no-en", v2.Label?.Canonical, "declared label alias resolves for version 2");

            var counted = RuleRegistry.EvaluateIdentifier(v1, "123456");
            Check.Equal(RuleRegistryContract.TokenStateCounted, counted.State, "six-digit token counted");
            Check.Equal("verified-width-match", counted.Reason, "counted reason");
            Check.True(counted.CountableAsTracking, "verified token countable as tracking");
            Check.False(counted.ReviewRequired, "counted token reviewRequired false");
            Check.False(counted.AutoPassEligible, "counted token still never auto-pass eligible");
            Check.Equal<int?>(6, counted.ExpectedWidth, "counted expected width");
            Check.Equal<int?>(6, counted.ActualLength, "counted actual length");

            var shortToken = RuleRegistry.EvaluateIdentifier(v1, "12345");
            Check.Equal(RuleRegistryContract.TokenStateReviewRequired, shortToken.State, "short token review");
            Check.Equal("width-mismatch", shortToken.Reason, "short token reason");
            Check.False(shortToken.CountableAsTracking, "short token not countable");
            Check.True(shortToken.ReviewRequired, "short token review required");
            Check.False(shortToken.AutoPassEligible, "short token never auto-pass eligible");
            Check.Equal<int?>(6, shortToken.ExpectedWidth, "short expected width");
            Check.Equal<int?>(5, shortToken.ActualLength, "short actual length");

            var longToken = RuleRegistry.EvaluateIdentifier(v1, "123456789");
            Check.Equal("width-mismatch", longToken.Reason, "nine digits do not match version-1 width");
            Check.Equal<int?>(9, longToken.ActualLength, "long actual length");

            var tooLongToken = RuleRegistry.EvaluateIdentifier(v1, "1234567");
            Check.Equal("width-mismatch", tooLongToken.Reason, "seven-digit token mismatch");

            var persianDigits = RuleRegistry.EvaluateIdentifier(v1, PersianSixDigits);
            Check.Equal(RuleRegistryContract.TokenStateReviewRequired, persianDigits.State, "Persian digits are not guessed/normalized here");
            Check.Equal("non-ascii-digits", persianDigits.Reason, "Persian digit reason");
            Check.False(persianDigits.CountableAsTracking, "Persian digit token not countable");

            var letterToken = RuleRegistry.EvaluateIdentifier(v1, "12345A");
            Check.Equal("non-ascii-digits", letterToken.Reason, "letter token rejected");

            var emptyToken = RuleRegistry.EvaluateIdentifier(v1, "");
            Check.Equal("empty-token", emptyToken.Reason, "empty token review");
            var missingToken = RuleRegistry.EvaluateIdentifier(v1, null);
            Check.Equal("missing-token", missingToken.Reason, "missing token review");
            Check.False(missingToken.CountableAsTracking, "missing token not countable");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-2a-unverified-and-unknown-review-only", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);
            var unverified = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_B", "2", ShomarehPeygiri, "tracking");
            Check.Equal(RuleRegistryContract.ResolutionReviewRequired, unverified.State, "unverified rule review state");
            Check.Equal("unverified-rule", unverified.Reason, "unverified rule reason");
            Check.True(unverified.ReviewRequired, "unverified rule reviewRequired");
            Check.False(unverified.AutoPassEligible, "unverified rule never auto-pass eligible");
            Check.Equal(8, unverified.TrackingWidth, "unverified explicit width exposed");
            Check.Equal("SYNTHETIC-RULE-002", unverified.Rule?.RuleId, "unverified rule id");
            Check.Equal(ShomarehPeygiri, unverified.Label?.Raw, "Persian raw label preserved in resolution");

            var unverifiedToken = RuleRegistry.EvaluateIdentifier(unverified, "12345678");
            Check.Equal(RuleRegistryContract.TokenStateReviewRequired, unverifiedToken.State, "unverified token review");
            Check.Equal("unverified-rule", unverifiedToken.Reason, "unverified token reason");
            Check.False(unverifiedToken.CountableAsTracking, "unverified token never countable");
            Check.True(unverifiedToken.ReviewRequired, "unverified token reviewRequired");
            Check.False(unverifiedToken.AutoPassEligible, "unverified token never auto-pass eligible");
            Check.Equal<int?>(8, unverifiedToken.ExpectedWidth, "unverified expected width");

            var unverifiedAlias = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC FORM B", "v2", ShomarehPeygiri + ":", "tracking");
            Check.Equal("unverified-rule", unverifiedAlias.Reason, "unverified alias label still review-only");
            Check.Equal("tracking-no-fa", unverifiedAlias.Label?.Canonical, "Persian alias canonical in resolution");

            var unknownVerification = registry.Resolve("SYNTHETIC_BANK_C", "SYNTHETIC_FORM_C", "3", KodRahgiri, "tracking");
            Check.Equal(RuleRegistryContract.ResolutionReviewRequired, unknownVerification.State, "unknown verification review state");
            Check.Equal("unknown-verification", unknownVerification.Reason, "unknown verification reason");
            Check.True(unknownVerification.ReviewRequired, "unknown verification reviewRequired");
            Check.False(unknownVerification.AutoPassEligible, "unknown verification never auto-pass eligible");
            Check.Equal(10, unknownVerification.TrackingWidth, "unknown verification explicit width 10");
            var unknownVerificationToken = RuleRegistry.EvaluateIdentifier(unknownVerification, "1234567890");
            Check.Equal(RuleRegistryContract.TokenStateReviewRequired, unknownVerificationToken.State, "unknown verification token review");
            Check.Equal("unknown-verification", unknownVerificationToken.Reason, "unknown verification token reason");
            Check.False(unknownVerificationToken.CountableAsTracking, "unknown verification token never countable");
            Check.False(unknownVerificationToken.AutoPassEligible, "unknown verification token never auto-pass eligible");

            var fieldMismatch = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "1", null, "reference");
            Check.Equal(RuleRegistryContract.ResolutionReviewRequired, fieldMismatch.State, "field mismatch review");
            Check.Equal("field-mismatch", fieldMismatch.Reason, "field mismatch reason");
            Check.False(fieldMismatch.AutoPassEligible, "field mismatch never auto-pass eligible");

            var labelMismatch = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "1", KodRahgiri, "tracking");
            Check.Equal(RuleRegistryContract.ResolutionReviewRequired, labelMismatch.State, "label mismatch review");
            Check.Equal("label-mismatch", labelMismatch.Reason, "label mismatch reason");
            Check.Equal("tracking-code-fa", labelMismatch.Label?.Canonical, "other family label canonical preserved");
            Check.False(labelMismatch.AutoPassEligible, "label mismatch never auto-pass eligible");

            var unknownLabel = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "1", "Tracking No.: ", "tracking");
            Check.Equal(RuleRegistryContract.ResolutionReviewRequired, unknownLabel.State, "unknown label review");
            Check.Equal("unknown-label", unknownLabel.Reason, "unknown label reason");
            Check.Equal("Tracking No.: ", unknownLabel.Label?.Raw, "unknown label raw preserved exactly");
            Check.False(unknownLabel.Label?.Resolved ?? true, "unknown label not resolved");
            Check.False(unknownLabel.AutoPassEligible, "unknown label never auto-pass eligible");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-2b-unknown-family-unsupported-review", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);

            var unknownBank = registry.Resolve("SYNTHETIC_BANK_Z", "SYNTHETIC_FORM_A", "1");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, unknownBank.State, "unknown bank unsupported");
            Check.Equal("unknown-bank", unknownBank.Reason, "unknown bank reason");
            Check.True(unknownBank.ReviewRequired, "unknown bank reviewRequired");
            Check.False(unknownBank.AutoPassEligible, "unknown bank never auto-pass eligible");
            Check.True(unknownBank.Rule is null, "unknown bank has no rule");
            Check.True(unknownBank.TrackingWidth is null, "unknown bank has unknown width (fail closed)");
            var unknownBankToken = RuleRegistry.EvaluateIdentifier(unknownBank, "123456");
            Check.Equal(RuleRegistryContract.TokenStateUnsupported, unknownBankToken.State, "unknown bank token unsupported");
            Check.Equal("unknown-bank", unknownBankToken.Reason, "unknown bank token reason");
            Check.False(unknownBankToken.CountableAsTracking, "unknown family token never countable");
            Check.True(unknownBankToken.ReviewRequired, "unknown family token reviewRequired");
            Check.False(unknownBankToken.AutoPassEligible, "unknown family token never auto-pass eligible");
            Check.True(unknownBankToken.ExpectedWidth is null, "unknown family has no expected width");

            var unknownForm = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_X", "1");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, unknownForm.State, "unknown form unsupported");
            Check.Equal("unknown-form", unknownForm.Reason, "unknown form reason");
            Check.False(unknownForm.AutoPassEligible, "unknown form never auto-pass eligible");

            var unguessedForm = registry.Resolve("SYNTHETIC_BANK_A", "synthetic form a", "1");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, unguessedForm.State, "undeclared form case variant unsupported");
            Check.Equal("unknown-form", unguessedForm.Reason, "undeclared form variant reason");

            var unknownVersion = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "9");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, unknownVersion.State, "unknown version unsupported");
            Check.Equal("unknown-version", unknownVersion.Reason, "unknown version reason");
            Check.True(unknownVersion.TrackingWidth is null, "unknown version has no width");

            var unguessedVersion = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_A", "01");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, unguessedVersion.State, "zero-padded version unsupported");
            Check.Equal("unknown-version", unguessedVersion.Reason, "zero-padded version reason");

            var familyMissing = registry.Resolve("SYNTHETIC_BANK_A", "SYNTHETIC_FORM_B", "3");
            Check.Equal(RuleRegistryContract.ResolutionUnsupported, familyMissing.State, "unlisted family unsupported");
            Check.Equal("no-rule-for-family", familyMissing.Reason, "unlisted family reason");
            Check.True(familyMissing.ReviewRequired, "unlisted family reviewRequired");
            Check.False(familyMissing.AutoPassEligible, "unlisted family never auto-pass eligible");
            Check.True(familyMissing.Rule is null, "unlisted family has no rule");
            Check.True(familyMissing.TrackingWidth is null, "unlisted family has no width");
            Check.Equal("SYNTHETIC_FORM_B", familyMissing.Form.Canonical, "known form canonical still reported");
            Check.Equal("3", familyMissing.Version.Canonical, "known version canonical still reported");
            var familyMissingToken = RuleRegistry.EvaluateIdentifier(familyMissing, "12345678");
            Check.Equal(RuleRegistryContract.TokenStateUnsupported, familyMissingToken.State, "unlisted family token unsupported");
            Check.False(familyMissingToken.CountableAsTracking, "unlisted family token never countable");
            Check.False(familyMissingToken.AutoPassEligible, "unlisted family token never auto-pass eligible");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-2c-malformed-and-duplicate-fail-closed", async () =>
        {
            var baseRegistry = ValidRegistryJson();
            string Variant(string name, Action<JsonObject> mutate)
            {
                var copy = (JsonObject)baseRegistry.DeepClone();
                mutate(copy);
                return WriteJson(tempDir, name, copy);
            }

            JsonObject Entry(JsonObject root, int index) => root["entries"]!.AsArray()[index]!.AsObject();

            ExpectFailure(WriteText(tempDir, "malformed-json.json", "{\"schemaVersion\": 1,"), "malformed-json", "malformed JSON");
            ExpectFailure(WriteText(tempDir, "malformed-trailing-comma.json", "{\"schemaVersion\": 1,}"), "malformed-json", "trailing comma");
            ExpectFailure(WriteText(tempDir, "malformed-empty-file.json", string.Empty), "malformed-json", "empty file");
            ExpectFailure(WriteText(tempDir, "malformed-root-array.json", "[]"), "malformed-structure", "root array");
            ExpectFailure(WriteText(tempDir, "malformed-comment.json", "{\"schemaVersion\": 1 /* no */}"), "malformed-json", "comment disallowed");
            var invalidUtf8Path = Path.Combine(tempDir, "malformed-utf8.json");
            File.WriteAllBytes(invalidUtf8Path, [0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x7D]);
            ExpectFailure(invalidUtf8Path, "malformed-encoding", "invalid UTF-8");
            ExpectFailure(Path.Combine(tempDir, "does-not-exist.json"), "file-not-found", "missing file");

            var validText = Serialize(ValidRegistryJson());
            var dupPropertyText = validText.Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"schemaVersion\": 1,", StringComparison.Ordinal);
            Check.True(dupPropertyText != validText, "duplicate-property fixture constructed");
            ExpectFailure(WriteText(tempDir, "duplicate-json-property.json", dupPropertyText), "duplicate-property", "duplicate JSON property");

            ExpectFailure(Variant("missing-width.json", root => Entry(root, 0).Remove("trackingWidth")), "malformed-structure", "missing width (unknown width fails closed)");
            ExpectFailure(Variant("missing-label.json", root => Entry(root, 0).Remove("labelRaw")), "malformed-structure", "missing raw label");
            ExpectFailure(Variant("missing-autopass.json", root => Entry(root, 0).Remove("autoPassEligible")), "malformed-structure", "missing autoPassEligible");
            ExpectFailure(Variant("width-zero.json", root => Entry(root, 0)["trackingWidth"] = 0), "malformed-width", "width zero");
            ExpectFailure(Variant("width-too-wide.json", root => Entry(root, 0)["trackingWidth"] = 65), "malformed-width", "width exceeds bound");
            ExpectFailure(Variant("width-string.json", root => Entry(root, 0)["trackingWidth"] = "6"), "malformed-structure", "width string");
            ExpectFailure(Variant("width-fraction.json", root => Entry(root, 0)["trackingWidth"] = 6.5), "malformed-structure", "width fraction");
            ExpectFailure(Variant("autopass-true.json", root => Entry(root, 0)["autoPassEligible"] = true), "autopass-forbidden", "autoPassEligible true");
            ExpectFailure(Variant("autopass-string.json", root => Entry(root, 0)["autoPassEligible"] = "false"), "malformed-structure", "autoPassEligible string");
            ExpectFailure(Variant("bad-verification.json", root => Entry(root, 0)["verification"] = "approved"), "malformed-verification", "invalid verification");
            ExpectFailure(Variant("bad-field.json", root => Entry(root, 0)["field"] = "amount"), "malformed-structure", "invalid field");
            ExpectFailure(Variant("bad-schema-version.json", root => root["schemaVersion"] = 2), "unsupported-schema-version", "unsupported schemaVersion");
            ExpectFailure(Variant("bad-alias-policy.json", root => root["aliasPolicy"] = "guess-unknown"), "unsupported-alias-policy", "non explicit-only alias policy");
            ExpectFailure(Variant("empty-entries.json", root => root["entries"] = new JsonArray()), "malformed-structure", "empty entries");
            ExpectFailure(Variant("entry-not-object.json", root => root["entries"]!.AsArray()[0] = "entry"), "malformed-structure", "entry not object");
            ExpectFailure(Variant("unknown-entry-property.json", root => Entry(root, 0)["pattern"] = "[0-9]{6}"), "unknown-property", "unknown entry property");
            ExpectFailure(Variant("unknown-root-property.json", root => root["rules"] = new JsonArray()), "unknown-property", "unknown root property");
            ExpectFailure(Variant("unknown-alias-concept.json", root => Entry(root, 0)["aliases"]!["method"] = Strings("x")), "unknown-property", "unknown alias concept");
            ExpectFailure(Variant("aliases-not-object.json", root => Entry(root, 0)["aliases"] = new JsonArray()), "malformed-structure", "aliases not object");
            ExpectFailure(Variant("alias-not-array.json", root => Entry(root, 0)["aliases"]!["bank"] = "SYNTHETIC BANK A"), "malformed-structure", "alias list not array");
            ExpectFailure(Variant("bad-rule-id.json", root => Entry(root, 0)["ruleId"] = "bad rule id"), "malformed-structure", "invalid ruleId");
            ExpectFailure(Variant("bad-canonical-bank.json", root => Entry(root, 0)["bank"] = "SYNTHETIC BANK A"), "malformed-structure", "canonical bank with space");
            ExpectFailure(Variant("bad-label-canonical.json", root => Entry(root, 0)["labelCanonical"] = "tracking no"), "malformed-structure", "invalid canonical label");
            ExpectFailure(Variant("bad-registry-id.json", root => root["registryId"] = "registry-01"), "malformed-structure", "invalid registryId");
            ExpectFailure(Variant("bad-registry-version.json", root => root["registryVersion"] = "  "), "malformed-structure", "invalid registryVersion");
            ExpectFailure(Variant("whitespace-label.json", root => Entry(root, 0)["labelRaw"] = "   "), "malformed-structure", "whitespace-only raw label");
            ExpectFailure(Variant("control-label.json", root => Entry(root, 0)["labelRaw"] = "Tracking\nNo"), "malformed-structure", "control char raw label");
            ExpectFailure(Variant("empty-alias.json", root => Entry(root, 0)["aliases"]!["label"] = Strings("")), "malformed-structure", "empty alias");
            ExpectFailure(Variant("duplicate-alias.json", root => Entry(root, 0)["aliases"]!["bank"] = Strings("B-ALIAS", "B-ALIAS")), "duplicate-alias", "duplicate alias in list");

            ExpectFailure(Variant("duplicate-rule-id.json", root => Entry(root, 1)["ruleId"] = "SYNTHETIC-RULE-001"), "duplicate-rule-id", "duplicate ruleId");
            ExpectFailure(Variant("duplicate-family.json", root => Entry(root, 1)["form"] = "SYNTHETIC_FORM_A"), "duplicate-family", "duplicate bank/form/version family");
            ExpectFailure(Variant("alias-conflict-canonical.json", root => Entry(root, 1)["aliases"]!["form"] = Strings("SYNTHETIC FORM B", "SYNTHETIC_FORM_A")), "alias-conflict", "alias collides with canonical key");
            ExpectFailure(Variant("alias-conflict-cross-entry.json", root =>
            {
                Entry(root, 0)["aliases"]!["bank"] = Strings("SYNTHETIC BANK A", "synthetic bank a", "B-ALIAS");
                Entry(root, 2)["aliases"] = new JsonObject { ["bank"] = Strings("B-ALIAS") };
            }), "alias-conflict", "same alias mapped to two banks");
            ExpectFailure(Variant("label-conflict-raw.json", root => Entry(root, 1)["labelRaw"] = "Tracking No.:"), "alias-conflict", "raw label conflict");
            ExpectFailure(Variant("label-conflict-alias.json", root => Entry(root, 1)["aliases"]!["label"] = Strings(ShomarehPeygiri + ":", "Tracking No:")), "alias-conflict", "label alias conflict");
            ExpectFailure(Variant("version-conflict-canonical.json", root => Entry(root, 0)["aliases"]!["version"] = Strings("v1", "2")), "alias-conflict", "version alias collides with canonical key");

            var controlMessage = ExpectFailure(Variant("control-label-message.json", root => Entry(root, 0)["labelRaw"] = "Tracking\tNo"), "malformed-structure", "control char message");
            Check.False(controlMessage.Message.Contains("Tracking", StringComparison.Ordinal), "fail-closed error message does not echo raw literal");
            await Task.CompletedTask;
        });

        await runner.RunAsync("E2E-OCR05C-2d-synthetic-only-safety", async () =>
        {
            var registry = RuleRegistryLoader.LoadFile(validPath);
            Check.True(registry.Entries.All(entry => entry.RuleId.StartsWith("SYNTHETIC-", StringComparison.Ordinal)), "synthetic rule ids only");
            Check.True(registry.Entries.All(entry => !entry.AutoPassEligible), "registry never auto-pass eligible");
            Check.True(registry.Entries.All(entry =>
                entry.Bank.StartsWith("SYNTHETIC_", StringComparison.Ordinal) &&
                entry.Form.StartsWith("SYNTHETIC_", StringComparison.Ordinal)), "synthetic bank/form keys only");
            Check.True(RuleRegistryContract.SchemaId.EndsWith("schemas.goldsettle.invalid/ocr/rule-registry.schema.json", StringComparison.Ordinal), "schema on reserved .invalid domain");
            Check.False(File.ReadAllText(validPath, new UTF8Encoding(false)).Contains("sha256:", StringComparison.Ordinal), "fixture has no digest material");
            Check.False(Regex.IsMatch(File.ReadAllText(validPath, new UTF8Encoding(false)), "[A-Fa-f0-9]{64}"), "fixture has no 64-hex material");
            Check.False(File.ReadAllText(schemaPath, new UTF8Encoding(false)).Contains("sha256:", StringComparison.Ordinal), "schema has no digest material");
            await Task.CompletedTask;
        });

        Console.WriteLine($"RULE_REGISTRY_E2E: {(runner.Failed == 0 ? "PASS" : "FAIL")} passed={runner.Passed} failed={runner.Failed} skipped=0");
        return runner.Failed == 0 ? 0 : 1;
    }

    private static JsonObject ValidRegistryJson() => new()
    {
        ["schemaVersion"] = 1,
        ["registryId"] = "rrg:synthetic-01",
        ["registryVersion"] = "synthetic-registry-1",
        ["aliasPolicy"] = RuleRegistryContract.AliasPolicy,
        ["entries"] = new JsonArray(
            new JsonObject
            {
                ["ruleId"] = "SYNTHETIC-RULE-001",
                ["bank"] = "SYNTHETIC_BANK_A",
                ["form"] = "SYNTHETIC_FORM_A",
                ["version"] = "1",
                ["field"] = "tracking",
                ["labelRaw"] = "Tracking No.:",
                ["labelCanonical"] = "tracking-no-en",
                ["trackingWidth"] = 6,
                ["verification"] = "verified",
                ["autoPassEligible"] = false,
                ["aliases"] = new JsonObject
                {
                    ["bank"] = Strings("SYNTHETIC BANK A", "synthetic bank a"),
                    ["form"] = Strings("SYNTHETIC FORM A"),
                    ["version"] = Strings("v1"),
                    ["label"] = Strings("Tracking No:", "TRACKING NO.:")
                }
            },
            new JsonObject
            {
                ["ruleId"] = "SYNTHETIC-RULE-002",
                ["bank"] = "SYNTHETIC_BANK_A",
                ["form"] = "SYNTHETIC_FORM_B",
                ["version"] = "2",
                ["field"] = "tracking",
                ["labelRaw"] = ShomarehPeygiri,
                ["labelCanonical"] = "tracking-no-fa",
                ["trackingWidth"] = 8,
                ["verification"] = "unverified",
                ["autoPassEligible"] = false,
                ["aliases"] = new JsonObject
                {
                    ["form"] = Strings("SYNTHETIC FORM B"),
                    ["version"] = Strings("v2"),
                    ["label"] = Strings(ShomarehPeygiri + ":", ShomarehPeygiri + " :")
                }
            },
            new JsonObject
            {
                ["ruleId"] = "SYNTHETIC-RULE-003",
                ["bank"] = "SYNTHETIC_BANK_C",
                ["form"] = "SYNTHETIC_FORM_C",
                ["version"] = "3",
                ["field"] = "tracking",
                ["labelRaw"] = KodRahgiri,
                ["labelCanonical"] = "tracking-code-fa",
                ["trackingWidth"] = 10,
                ["verification"] = "unknown",
                ["autoPassEligible"] = false
            },
            new JsonObject
            {
                ["ruleId"] = "SYNTHETIC-RULE-004",
                ["bank"] = "SYNTHETIC_BANK_A",
                ["form"] = "SYNTHETIC_FORM_A",
                ["version"] = "2",
                ["field"] = "tracking",
                ["labelRaw"] = "Tracking No.:",
                ["labelCanonical"] = "tracking-no-en",
                ["trackingWidth"] = 9,
                ["verification"] = "verified",
                ["autoPassEligible"] = false
            }
        )
    };

    private static JsonArray Strings(params string[] values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            JsonNode? node = JsonValue.Create(value);
            array.Add(node);
        }

        return array;
    }

    private static HashSet<string> Names(JsonArray array, string label)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array)
        {
            var name = item?.GetValue<string>() ?? throw new CheckFailure($"{label} contains a non-string item");
            if (!names.Add(name))
            {
                throw new CheckFailure($"{label} contains duplicate '{name}'");
            }
        }

        return names;
    }

    private static string Serialize(JsonNode node) => node.ToJsonString(Indented);

    private static string WriteJson(string dir, string name, JsonNode node) => WriteText(dir, name, Serialize(node));

    private static string WriteText(string dir, string name, string text)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static RuleRegistryException ExpectFailure(string path, string expectedCode, string label)
    {
        try
        {
            RuleRegistryLoader.LoadFile(path);
        }
        catch (RuleRegistryException exception)
        {
            Check.Equal(expectedCode, exception.Code, $"{label}: fail-closed error code");
            Check.True(exception.Message.Length > 0, $"{label}: fail-closed error message present");
            return exception;
        }
        catch (Exception exception)
        {
            throw new CheckFailure($"{label}: expected RuleRegistryException({expectedCode}) but got {exception.GetType().Name}");
        }

        throw new CheckFailure($"{label}: expected RuleRegistryException({expectedCode}) but load succeeded");
    }

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile) ?? throw new CheckFailure("Cannot resolve source directory.");
        var root = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        if (!File.Exists(Path.Combine(root, "ocr-service", "contracts", "rule-registry.schema.json")))
        {
            throw new CheckFailure($"Cannot locate repository root from '{directory}'.");
        }

        return root;
    }
}