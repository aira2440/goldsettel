#:project ../../ocr-service/src/Parsing/GoldSettle.Ocr.Parsing.csproj
#:property PublishAot=false
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Parsing;

// OCR-10A runnable synthetic executable E2E (no database, network, provider, bank rules, approval or real data).
// Single owned file: run with `dotnet run tests/ocr/FieldParsingTests.cs`.
// The same compiled executable is re-invoked as a real child process with --emit-contract-json to verify the
// contract JSON shape over synthetic contract strings.
if (args.Contains("--emit-contract-json", StringComparer.Ordinal))
{
    Console.Write(FieldParsingE2E.BuildContractJson());
    return 0;
}

return FieldParsingE2E.Run();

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

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailure($"{message}: expected '{expected}' got '{actual}'");
        }
    }

    public static void Null(object? actual, string message)
    {
        if (actual is not null)
        {
            throw new CheckFailure($"{message}: expected null got '{actual}'");
        }
    }

    public static void NotNull(object? actual, string message)
    {
        if (actual is null)
        {
            throw new CheckFailure($"{message}: expected non-null");
        }
    }

    public static void Contains(string text, string expected, string message)
    {
        if (!text.Contains(expected, StringComparison.Ordinal))
        {
            throw new CheckFailure($"{message}: missing '{expected}'");
        }
    }

    public static void DoesNotContain(string text, string forbidden, string message)
    {
        if (text.Contains(forbidden, StringComparison.Ordinal))
        {
            throw new CheckFailure($"{message}: found forbidden '{forbidden}'");
        }
    }

    public static void Matches(Regex pattern, string actual, string label)
    {
        if (!pattern.IsMatch(actual))
        {
            throw new CheckFailure($"{label}: '{actual}' does not match {pattern}");
        }
    }
}

internal sealed class CheckRunner
{
    private int _passed;
    private int _failed;

    public int Passed => _passed;
    public int Failed => _failed;

    public void Run(string name, Action body)
    {
        try
        {
            body();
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

internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

internal static class FieldParsingE2E
{
    private static readonly Regex CanonicalIntegerIrr = new("^(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    private static readonly Regex ContractStatePattern = new("^(value|unknown|conflict|uncertain)$", RegexOptions.Compiled);
    private static readonly string[] ContractStates = { "value", "unknown", "conflict", "uncertain" };
    private static readonly SignedTransferClassification[] AllClassifications =
    {
        SignedTransferClassification.SuccessfulOutgoingTransfer,
        SignedTransferClassification.Refund,
        SignedTransferClassification.Reversal,
        SignedTransferClassification.Failed,
        SignedTransferClassification.Unknown,
        SignedTransferClassification.Ambiguous,
    };

    public static int Run()
    {
        var repoRoot = FindRepoRoot();
        var runner = new CheckRunner();

        runner.Run("E2E-OCR10A-1 parsing-project-build-own-project", () => CheckParsingBuild(repoRoot));
        runner.Run("E2E-OCR10A-1 digits-persian-arabic-latin-normalization", CheckDigitNormalization);
        runner.Run("E2E-OCR10A-1 digits-separators-and-grouping", CheckSeparatorGrouping);
        runner.Run("E2E-OCR10A-1 digits-unreadable-placeholder-not-normalized", CheckUnreadableDigits);
        runner.Run("E2E-OCR10A-1 exact-raw-literal-preserved", CheckExactRawLiteral);
        runner.Run("E2E-OCR10A-1 money-toman-rial-integer-irr", CheckMoneyNormalization);
        runner.Run("E2E-OCR10A-1 money-unit-ambiguity-withholds-value", CheckMoneyUnitAmbiguity);
        runner.Run("E2E-OCR10A-1 money-zero-large-and-fee-separate", CheckMoneyZeroLargeFeeSeparate);
        runner.Run("E2E-OCR10A-1 tracking-verified-by-width-only", CheckTrackingVerified);
        runner.Run("E2E-OCR10A-1 tracking-unknown-no-guessed-width", CheckTrackingUnknownNoGuessedWidth);
        runner.Run("E2E-OCR10A-1 tracking-latin-token-only-when-verified", CheckTrackingLatinToken);
        runner.Run("E2E-OCR10A-1 tracking-unreadable-and-shape-limits", CheckTrackingUnreadable);
        runner.Run("E2E-OCR10A-2 signed-successful-outgoing-positive-unsigned-negative", CheckSignedOutgoingPositiveNegative);
        runner.Run("E2E-OCR10A-2 signed-14-negative-outgoing-absolute-preserves-literal", CheckSignedOwnerReviewed14);
        runner.Run("E2E-OCR10A-2 signed-refund-reversal-failed-unknown-ambiguous-human-review", CheckSignedNonOutgoingReview);
        runner.Run("E2E-OCR10A-2 signed-ambiguous-sign-human-review", CheckSignedAmbiguous);
        runner.Run("E2E-OCR10A-2 signed-unnormalized-amount-human-review", CheckSignedUnnormalized);
        runner.Run("E2E-OCR10A-2 signed-rule-matrix-no-auto-pass", CheckSignedMatrixNoAutoPass);
        runner.Run("E2E-OCR10A-2 contract-json-shape-child-process", () => CheckContractJsonChildProcess(repoRoot));
        runner.Run("E2E-OCR10A-2 synthetic-safety-source-and-api-scan", () => CheckSyntheticSafety(repoRoot));

        Console.WriteLine($"FIELDPARSING_E2E: {(runner.Failed == 0 ? "PASS" : "FAIL")} passed={runner.Passed} failed={runner.Failed} skipped=0");
        return runner.Failed == 0 ? 0 : 1;
    }

    public static string BuildContractJson()
    {
        var money = new JsonArray();
        foreach (var (amount, unit) in new (string, string)[]
                 {
                     ("۱۲٬۵۰۰٬۰۰۰", "تومان"),
                     ("12,500,000", "ریال"),
                     ("1000", ""),
                     ("1000", "ریال تومان"),
                     ("12?", "ریال"),
                 })
        {
            var result = FieldNormalizer.NormalizeMoney(amount, unit);
            money.Add(new JsonObject
            {
                ["raw_amount"] = result.RawAmountLiteral,
                ["raw_unit"] = result.RawUnitLiteral,
                ["state"] = result.State.ToContractString(),
                ["value"] = result.State == FieldState.Value ? result.NormalizedAmountIrr : null,
                ["unit"] = result.State == FieldState.Value ? "IRR" : null,
                ["reason"] = result.Reason,
            });
        }

        var tracking = new JsonArray();
        foreach (var (raw, width, tokenVerified) in new (string, int?, bool)[]
                 {
                     ("001234567890123456", 18, false),
                     ("001234567890123456", null, false),
                     ("123456789", null, false),
                     ("ABC001234567890", 12, false),
                     ("ABC001234567890", 12, true),
                     ("0012?4567", 8, false),
                 })
        {
            var result = FieldNormalizer.ParseTracking(raw, width, tokenVerified);
            tracking.Add(new JsonObject
            {
                ["raw"] = result.RawLiteral,
                ["state"] = result.State.ToContractString(),
                ["value"] = result.State == FieldState.Value ? result.Value : null,
                ["verification"] = result.Verification == TrackingVerification.Verified ? "verified" : "unknown",
                ["observed_digit_width"] = result.ObservedDigitWidth,
                ["verified_width"] = result.VerifiedWidth,
                ["raw_latin_token"] = result.RawLatinToken,
                ["review_required"] = result.RequiresHumanReview,
            });
        }

        var signed = new JsonArray();
        foreach (var (raw, unit, classification) in new (string, string, SignedTransferClassification)[]
                 {
                     ("-۱۲٬۵۰۰٬۰۰۰", "تومان", SignedTransferClassification.SuccessfulOutgoingTransfer),
                     ("+1000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer),
                     ("1000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer),
                     ("-1000", "ریال", SignedTransferClassification.Refund),
                     ("-1000", "ریال", SignedTransferClassification.Failed),
                     ("--1000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer),
                     ("-1000", "", SignedTransferClassification.SuccessfulOutgoingTransfer),
                 })
        {
            var result = FieldNormalizer.ResolveSignedAmount(raw, unit, classification);
            signed.Add(new JsonObject
            {
                ["raw"] = result.RawLiteral,
                ["raw_sign_token"] = result.RawSignToken,
                ["literal_sign"] = SignName(result.LiteralSign),
                ["classification"] = ClassificationName(result.Classification),
                ["unit"] = result.Unit is null ? null : UnitName(result.Unit.Value),
                ["state"] = result.State.ToContractString(),
                ["value"] = result.State == FieldState.Value ? result.MatchingAmountIrr : null,
                ["matching_sign"] = result.MatchingSign is null ? null : SignName(result.MatchingSign.Value),
                ["review_required"] = result.RequiresHumanReview,
                ["reason"] = result.Reason,
            });
        }

        var document = new JsonObject
        {
            ["schema"] = "ocr-field-parsing-contract-probe-v1",
            ["syntheticOnly"] = true,
            ["money"] = money,
            ["tracking"] = tracking,
            ["signed"] = signed,
        };

        return document.ToJsonString();
    }

    private static void CheckParsingBuild(string repoRoot)
    {
        var projectPath = Path.Combine(repoRoot, "ocr-service", "src", "Parsing", "GoldSettle.Ocr.Parsing.csproj");
        var build = RunProcess("dotnet", new[] { "build", projectPath, "--nologo" }, repoRoot, 240);
        Check.Equal(0, build.ExitCode, $"parsing project build exit code; stdout={build.Stdout}; stderr={build.Stderr}");
        Check.Contains(build.Stdout, "0 Warning(s)", "parsing project build has zero warnings");
        Check.Contains(build.Stdout, "0 Error(s)", "parsing project build has zero errors");

        var dllPath = Path.Combine(repoRoot, "ocr-service", "src", "Parsing", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Parsing.dll");
        Check.True(File.Exists(dllPath), "parsing project assembly was produced");
        Console.WriteLine("Parsing build: exit=0 warnings=0 errors=0");
    }

    private static void CheckDigitNormalization()
    {
        var persian = FieldNormalizer.NormalizeDigits("۱۲۳۴۵۶۷۸۹۰");
        Check.Equal("1234567890", persian.AsciiDigits, "persian digits");
        Check.Equal(FieldState.Value, persian.State, "persian digits state");
        Check.Equal("۱۲۳۴۵۶۷۸۹۰", persian.RawLiteral, "persian digits raw literal");

        var arabic = FieldNormalizer.NormalizeDigits("١٢٣٤٥٦٧٨٩٠");
        Check.Equal("1234567890", arabic.AsciiDigits, "arabic-indic digits");
        Check.Equal("١٢٣٤٥٦٧٨٩٠", arabic.RawLiteral, "arabic-indic raw literal");

        var latin = FieldNormalizer.NormalizeDigits("1234567890");
        Check.Equal("1234567890", latin.AsciiDigits, "latin digits");
        Check.Equal(FieldState.Value, latin.State, "latin digits state");

        var mixed = FieldNormalizer.NormalizeDigits("1۲3٤5٦7٨9٠");
        Check.Equal("1234567890", mixed.AsciiDigits, "mixed digit scripts");
        Check.Equal("1۲3٤5٦7٨9٠", mixed.RawLiteral, "mixed digit scripts raw literal");

        var leadingZeros = FieldNormalizer.NormalizeDigits("001234");
        Check.Equal("001234", leadingZeros.AsciiDigits, "leading zeros retained by digit normalizer");
        Check.Equal(FieldState.Value, leadingZeros.State, "leading zeros state");

        var zero = FieldNormalizer.NormalizeDigits("۰");
        Check.Equal("0", zero.AsciiDigits, "persian zero");
        Check.Equal(FieldState.Value, zero.State, "persian zero state");

        var padded = FieldNormalizer.NormalizeDigits("  ۱۲۳  ");
        Check.Equal("123", padded.AsciiDigits, "outer whitespace trimmed for parsing");
        Check.Equal("  ۱۲۳  ", padded.RawLiteral, "outer whitespace exact raw literal");

        var empty = FieldNormalizer.NormalizeDigits("");
        Check.Equal(FieldState.Unknown, empty.State, "empty digits state");
        Check.Null(empty.AsciiDigits, "empty digits value");

        var missing = FieldNormalizer.NormalizeDigits(null);
        Check.Equal(FieldState.Unknown, missing.State, "null digits state");
        Check.Null(missing.AsciiDigits, "null digits value");
        Check.Equal(string.Empty, missing.RawLiteral, "null raw literal normalized to empty");
    }

    private static void CheckSeparatorGrouping()
    {
        var persianSeparator = FieldNormalizer.NormalizeDigits("۱۲٬۰۰۰٬۰۰۰");
        Check.Equal("12000000", persianSeparator.AsciiDigits, "persian thousands separator");
        Check.Equal(FieldState.Value, persianSeparator.State, "persian thousands separator state");

        var latinSeparator = FieldNormalizer.NormalizeDigits("12,000,000");
        Check.Equal("12000000", latinSeparator.AsciiDigits, "latin comma grouping");
        Check.Equal(FieldState.Value, latinSeparator.State, "latin comma grouping state");

        var spaceSeparator = FieldNormalizer.NormalizeDigits("12 000 000");
        Check.Equal("12000000", spaceSeparator.AsciiDigits, "space grouping");
        Check.Equal(FieldState.Value, spaceSeparator.State, "space grouping state");

        var nbspSeparator = FieldNormalizer.NormalizeDigits("۱۲\u00A0000\u00A0000");
        Check.Equal("12000000", nbspSeparator.AsciiDigits, "nbsp grouping with persian digits");
        Check.Equal(FieldState.Value, nbspSeparator.State, "nbsp grouping state");

        var nnbspSeparator = FieldNormalizer.NormalizeDigits("12\u202F345");
        Check.Equal("12345", nnbspSeparator.AsciiDigits, "narrow nbsp grouping");
        Check.Equal(FieldState.Value, nnbspSeparator.State, "narrow nbsp grouping state");

        var twoGroups = FieldNormalizer.NormalizeDigits("12,345");
        Check.Equal("12345", twoGroups.AsciiDigits, "two group separator");
        var threeGroups = FieldNormalizer.NormalizeDigits("1,234,567");
        Check.Equal("1234567", threeGroups.AsciiDigits, "three group separator");

        foreach (var malformed in new[] { "12,34", "1234,567", "12,,000", "12,000,", ",123", "0012 345" })
        {
            var result = FieldNormalizer.NormalizeDigits(malformed);
            Check.Equal(FieldState.Uncertain, result.State, $"malformed grouping '{malformed}' state");
            Check.Null(result.AsciiDigits, $"malformed grouping '{malformed}' value withheld");
            Check.Equal(malformed, result.RawLiteral, $"malformed grouping '{malformed}' raw preserved");
        }

        var mixedSeparator = FieldNormalizer.NormalizeDigits("12٬000,000");
        Check.Equal(FieldState.Uncertain, mixedSeparator.State, "mixed grouping separators state");
        Check.Null(mixedSeparator.AsciiDigits, "mixed grouping separators value withheld");

        var dotDecimal = FieldNormalizer.NormalizeDigits("12.5");
        Check.Equal(FieldState.Uncertain, dotDecimal.State, "dot decimal state");
        Check.Null(dotDecimal.AsciiDigits, "dot decimal value withheld");

        var arabicDecimal = FieldNormalizer.NormalizeDigits("۱۲٫۵");
        Check.Equal(FieldState.Uncertain, arabicDecimal.State, "arabic decimal separator state");
        Check.Null(arabicDecimal.AsciiDigits, "arabic decimal separator value withheld");
    }

    private static void CheckUnreadableDigits()
    {
        foreach (var raw in new[]
                 {
                     "12?3",
                     "12؟3",
                     "12\uFFFD3",
                     "12*3",
                     "12_3",
                     "12\u20263",
                     "12\u00073",
                     "1000 ریال",
                     "ABCDEF",
                     "12\u200C3",
                 })
        {
            var result = FieldNormalizer.NormalizeDigits(raw);
            Check.Equal(FieldState.Unknown, result.State, $"unreadable '{raw}' state");
            Check.Null(result.AsciiDigits, $"unreadable '{raw}' value withheld");
            Check.Equal(raw, result.RawLiteral, $"unreadable '{raw}' raw preserved");
        }

        foreach (var signLiteral in new[] { "-1000", "+1000", "−1000" })
        {
            var result = FieldNormalizer.NormalizeDigits(signLiteral);
            Check.Equal(FieldState.Uncertain, result.State, $"sign '{signLiteral}' not accepted by unsigned digit normalizer");
            Check.Null(result.AsciiDigits, $"sign '{signLiteral}' value withheld");
            Check.Equal(signLiteral, result.RawLiteral, $"sign '{signLiteral}' raw preserved");
        }
    }

    private static void CheckExactRawLiteral()
    {
        var digitSamples = new[] { "۱۲۳", "١٢٣", "12,345", " 0012 ", "12?3", "", "abc" };
        foreach (var raw in digitSamples)
        {
            Check.Equal(raw, FieldNormalizer.NormalizeDigits(raw).RawLiteral, $"digit raw literal '{raw}'");
        }

        var moneySamples = new (string Amount, string Unit)[]
        {
            ("۱۲٬۵۰۰٬۰۰۰", "تومان"),
            ("  12,500,000 ", " ریال "),
            ("12?3", "دلار"),
            ("", ""),
        };
        foreach (var (amount, unit) in moneySamples)
        {
            var result = FieldNormalizer.NormalizeMoney(amount, unit);
            Check.Equal(amount, result.RawAmountLiteral, $"money raw amount literal '{amount}'");
            Check.Equal(unit, result.RawUnitLiteral, $"money raw unit literal '{unit}'");
        }

        var trackingSamples = new[] { "001234567890123456", "  0012  ", "ABC001234567890", "00?12", "" };
        foreach (var raw in trackingSamples)
        {
            Check.Equal(raw, FieldNormalizer.ParseTracking(raw, 18, true).RawLiteral, $"tracking raw literal '{raw}'");
        }

        var signedSamples = new[] { "-۱۲٬۵۰۰٬۰۰۰", "  +12,500,000  ", "−1000", "--1000", "1000", "" };
        foreach (var raw in signedSamples)
        {
            var result = FieldNormalizer.ResolveSignedAmount(raw, "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
            Check.Equal(raw, result.RawLiteral, $"signed raw literal '{raw}'");
        }
    }

    private static void CheckMoneyNormalization()
    {
        var toman = FieldNormalizer.NormalizeMoney("۱۲٬۵۰۰٬۰۰۰", "تومان");
        Check.Equal("12500000", toman.AsciiDigits, "toman ascii digits");
        Check.Equal(FieldState.Value, toman.DigitsState, "toman digits state");
        Check.Equal(CurrencyUnit.Toman, toman.Unit, "toman unit");
        Check.Equal(FieldState.Value, toman.UnitState, "toman unit state");
        Check.Equal("125000000", toman.NormalizedAmountIrr, "toman x10 integer IRR");
        Check.Equal(FieldState.Value, toman.State, "toman state");
        Check.Equal("normalized-integer-irr", toman.Reason, "toman reason");

        var rial = FieldNormalizer.NormalizeMoney("12,500,000", "ریال");
        Check.Equal(CurrencyUnit.Irr, rial.Unit, "rial unit");
        Check.Equal("12500000", rial.NormalizedAmountIrr, "rial x1 integer IRR");
        Check.Equal(FieldState.Value, rial.State, "rial state");

        var arabicYeh = FieldNormalizer.NormalizeMoney("12,500,000", "ريال");
        Check.Equal(CurrencyUnit.Irr, arabicYeh.Unit, "arabic yeh rial unit");
        Check.Equal("12500000", arabicYeh.NormalizedAmountIrr, "arabic yeh rial amount");

        foreach (var latinUnit in new[] { "IRR", "irr", "Rial", "RIAL" })
        {
            var result = FieldNormalizer.NormalizeMoney("12,500,000", latinUnit);
            Check.Equal(CurrencyUnit.Irr, result.Unit, $"latin rial unit '{latinUnit}'");
            Check.Equal("12500000", result.NormalizedAmountIrr, $"latin rial amount '{latinUnit}'");
        }

        foreach (var tomanUnit in new[] { "تومان", "تومن", "Toman", "TOMAN" })
        {
            var result = FieldNormalizer.NormalizeMoney("12,500,000", tomanUnit);
            Check.Equal(CurrencyUnit.Toman, result.Unit, $"toman unit '{tomanUnit}'");
            Check.Equal("125000000", result.NormalizedAmountIrr, $"toman amount '{tomanUnit}'");
        }

        var paddedUnit = FieldNormalizer.NormalizeMoney("12,500,000", "  ریال  ");
        Check.Equal(CurrencyUnit.Irr, paddedUnit.Unit, "padded unit");
        Check.Equal("12500000", paddedUnit.NormalizedAmountIrr, "padded unit amount");

        var sameUnitTokens = FieldNormalizer.NormalizeMoney("12,500,000", "ریال (IRR)");
        Check.Equal(CurrencyUnit.Irr, sameUnitTokens.Unit, "same unit tokens");
        Check.Equal("12500000", sameUnitTokens.NormalizedAmountIrr, "same unit tokens amount");

        var mixedDigits = FieldNormalizer.NormalizeMoney("1۲٬۰۰۰", "تومان");
        Check.Equal("120000", mixedDigits.NormalizedAmountIrr, "mixed digit toman x10");

        var leadingZeros = FieldNormalizer.NormalizeMoney("۰۰۱۲۳۴", "ریال");
        Check.Equal("001234", leadingZeros.AsciiDigits, "leading zeros retained in ascii digits");
        Check.Equal("1234", leadingZeros.NormalizedAmountIrr, "leading zeros canonical integer IRR");

        AssertMoneyInvariant(toman, "toman");
        AssertMoneyInvariant(rial, "rial");
        foreach (var result in new[] { toman, rial, arabicYeh, paddedUnit, sameUnitTokens, mixedDigits, leadingZeros })
        {
            Check.Matches(CanonicalIntegerIrr, result.NormalizedAmountIrr!, "normalized integer IRR canonical");
        }
    }

    private static void CheckMoneyUnitAmbiguity()
    {
        foreach (var (unit, expectedUnitState, expectedState, expectedReason) in new (string?, FieldState, FieldState, string)[]
                 {
                     (null, FieldState.Unknown, FieldState.Unknown, "unit-missing"),
                     ("", FieldState.Unknown, FieldState.Unknown, "unit-missing"),
                     ("   ", FieldState.Unknown, FieldState.Unknown, "unit-missing"),
                     ("ریال تومان", FieldState.Uncertain, FieldState.Uncertain, "unit-ambiguous-conflicting"),
                     ("ریال/تومان", FieldState.Uncertain, FieldState.Uncertain, "unit-ambiguous-conflicting"),
                     ("تومان-ریال", FieldState.Uncertain, FieldState.Uncertain, "unit-ambiguous-conflicting"),
                     ("دلار", FieldState.Unknown, FieldState.Unknown, "unit-unrecognized"),
                     ("USD", FieldState.Unknown, FieldState.Unknown, "unit-unrecognized"),
                     ("تومان یا ریال", FieldState.Unknown, FieldState.Unknown, "unit-unrecognized"),
                 })
        {
            var result = FieldNormalizer.NormalizeMoney("1000", unit);
            Check.Equal(expectedUnitState, result.UnitState, $"unit state '{unit}'");
            Check.Equal(expectedState, result.State, $"money state '{unit}'");
            Check.Null(result.Unit, $"unit withheld '{unit}'");
            Check.Null(result.NormalizedAmountIrr, $"normalized amount withheld '{unit}'");
            Check.Equal(expectedReason, result.Reason, $"money reason '{unit}'");
            Check.True(result.State != FieldState.Value, $"state not value '{unit}'");
            AssertMoneyInvariant(result, $"unit '{unit}'");
        }

        var badDigitsWithUnit = FieldNormalizer.NormalizeMoney("12,34", "تومان");
        Check.Equal(FieldState.Uncertain, badDigitsWithUnit.State, "bad digits with valid unit state");
        Check.Equal(FieldState.Uncertain, badDigitsWithUnit.DigitsState, "bad digits state");
        Check.Null(badDigitsWithUnit.NormalizedAmountIrr, "bad digits normalized amount withheld");
        Check.Equal("malformed-grouping", badDigitsWithUnit.Reason, "bad digits reason");
        AssertMoneyInvariant(badDigitsWithUnit, "bad digits");

        var unreadableDigits = FieldNormalizer.NormalizeMoney("12?", "ریال");
        Check.Equal(FieldState.Unknown, unreadableDigits.State, "unreadable digits state");
        Check.Null(unreadableDigits.NormalizedAmountIrr, "unreadable digits amount withheld");
        AssertMoneyInvariant(unreadableDigits, "unreadable digits");

        var decimalDigits = FieldNormalizer.NormalizeMoney("12.5", "ریال");
        Check.Equal(FieldState.Uncertain, decimalDigits.State, "decimal amount state");
        Check.Null(decimalDigits.NormalizedAmountIrr, "decimal amount withheld");
        AssertMoneyInvariant(decimalDigits, "decimal amount");

        var signedUnsignedNormalizer = FieldNormalizer.NormalizeMoney("-1000", "ریال");
        Check.Equal(FieldState.Uncertain, signedUnsignedNormalizer.State, "signed literal requires signed rule");
        Check.Null(signedUnsignedNormalizer.NormalizedAmountIrr, "signed literal withheld by money normalizer");
        AssertMoneyInvariant(signedUnsignedNormalizer, "signed literal");

        var unknownAndAmbiguous = FieldNormalizer.NormalizeMoney("12?", "ریال تومان");
        Check.Equal(FieldState.Uncertain, unknownAndAmbiguous.State, "unknown digits plus ambiguous unit state");
        Check.Null(unknownAndAmbiguous.NormalizedAmountIrr, "unknown digits plus ambiguous unit withheld");
    }

    private static void CheckMoneyZeroLargeFeeSeparate()
    {
        var zeroRial = FieldNormalizer.NormalizeMoney("۰", "ریال");
        Check.Equal("0", zeroRial.NormalizedAmountIrr, "zero rial canonical");
        Check.Equal(FieldState.Value, zeroRial.State, "zero rial state");
        AssertMoneyInvariant(zeroRial, "zero rial");

        var zeroToman = FieldNormalizer.NormalizeMoney("0,000", "تومان");
        Check.Equal("0", zeroToman.NormalizedAmountIrr, "zero toman canonical");
        AssertMoneyInvariant(zeroToman, "zero toman");

        var hugeRaw = string.Join("٬", Enumerable.Repeat("۹۹۹", 9));
        var huge = FieldNormalizer.NormalizeMoney(hugeRaw, "تومان");
        Check.Equal(FieldState.Value, huge.State, "huge toman state");
        Check.Equal(new string('9', 27) + "0", huge.NormalizedAmountIrr, "huge toman x10 big integer exact");
        Check.Equal(hugeRaw, huge.RawAmountLiteral, "huge raw preserved");
        AssertMoneyInvariant(huge, "huge toman");

        // Fee is normalized independently and is never added to the principal by any primitive here.
        var principal = FieldNormalizer.NormalizeMoney("1000", "تومان");
        var fee = FieldNormalizer.NormalizeMoney("500", "ریال");
        Check.Equal("10000", principal.NormalizedAmountIrr, "principal independent");
        Check.Equal("500", fee.NormalizedAmountIrr, "fee independent");
        var declared = typeof(FieldNormalizer)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToArray();
        Check.Equal(4, declared.Length, "no amount-combining primitive is exposed");
        foreach (var name in declared)
        {
            Check.True(
                name is "NormalizeDigits" or "NormalizeMoney" or "ParseTracking" or "ResolveSignedAmount",
                $"unexpected public primitive '{name}'");
        }
    }

    private static void CheckTrackingVerified()
    {
        var verified = FieldNormalizer.ParseTracking("001234567890123456", 18, false);
        Check.Equal("001234567890123456", verified.NormalizedDigits, "tracking digits leading zeros preserved");
        Check.Equal(18, verified.ObservedDigitWidth, "tracking observed width");
        Check.Equal(18, verified.VerifiedWidth, "tracking verified width echo");
        Check.Equal(TrackingVerification.Verified, verified.Verification, "tracking verified state");
        Check.Equal("001234567890123456", verified.Value, "tracking verified value");
        Check.Equal(FieldState.Value, verified.State, "tracking verified field state");
        Check.Equal(false, verified.RequiresHumanReview, "tracking verified no review");
        Check.Null(verified.RawLatinToken, "tracking digits only token null");
        Check.Equal("001234567890123456", verified.RawLiteral, "tracking raw literal preserved");

        var persian = FieldNormalizer.ParseTracking("۱۲۳۴۵۶۷۸۹۰", 10, false);
        Check.Equal("1234567890", persian.Value, "tracking persian digits verified");
        Check.Equal("1234567890", persian.NormalizedDigits, "tracking persian digits normalized");
        Check.Equal(FieldState.Value, persian.State, "tracking persian state");

        var arabic = FieldNormalizer.ParseTracking("١٢٣٤٥٦٧٨٩٠", 10, false);
        Check.Equal("1234567890", arabic.Value, "tracking arabic digits verified");

        var mixed = FieldNormalizer.ParseTracking("1۲3٤5٦7٨9٠", 10, false);
        Check.Equal("1234567890", mixed.Value, "tracking mixed digits verified");

        var leadingZeros = FieldNormalizer.ParseTracking("000123", 6, false);
        Check.Equal("000123", leadingZeros.Value, "tracking leading zeros preserved in value");
        Check.Equal(FieldState.Value, leadingZeros.State, "tracking leading zeros verified");

        var padded = FieldNormalizer.ParseTracking("  001234  ", 6, false);
        Check.Equal("001234", padded.Value, "tracking outer whitespace trimmed for parsing");
        Check.Equal("  001234  ", padded.RawLiteral, "tracking outer whitespace exact raw literal");

        var nineDigits = FieldNormalizer.ParseTracking("123456789", 9, false);
        Check.Equal("123456789", nineDigits.Value, "tracking nine digits verified only with approved width 9");
        Check.Equal(FieldState.Value, nineDigits.State, "tracking nine digits state");

        var sixDigits = FieldNormalizer.ParseTracking("123456", 6, false);
        Check.Equal("123456", sixDigits.Value, "tracking six digits verified only with approved width 6");
        Check.Equal(FieldState.Value, sixDigits.State, "tracking six digits state");
    }

    private static void CheckTrackingUnknownNoGuessedWidth()
    {
        var noWidth = FieldNormalizer.ParseTracking("001234567890123456", null, false);
        Check.Equal(TrackingVerification.Unknown, noWidth.Verification, "tracking no width unknown");
        Check.Equal(FieldState.Uncertain, noWidth.State, "tracking no width state");
        Check.Null(noWidth.Value, "tracking no width value withheld");
        Check.Equal(true, noWidth.RequiresHumanReview, "tracking no width review required");
        Check.Equal(18, noWidth.ObservedDigitWidth, "tracking no width observed width diagnostic only");
        Check.Null(noWidth.VerifiedWidth, "tracking no width verified width null");
        Check.Equal("width-not-verified-no-guess", noWidth.Reason, "tracking no width reason");
        Check.Equal("001234567890123456", noWidth.RawLiteral, "tracking no width raw literal preserved");

        foreach (var wrongWidth in new[] { 6, 8, 9, 12, 17, 19 })
        {
            var mismatch = FieldNormalizer.ParseTracking("001234567890123456", wrongWidth, false);
            Check.Equal(TrackingVerification.Unknown, mismatch.Verification, $"tracking width {wrongWidth} unknown");
            Check.Equal(FieldState.Uncertain, mismatch.State, $"tracking width {wrongWidth} state");
            Check.Null(mismatch.Value, $"tracking width {wrongWidth} value withheld");
            Check.Equal(true, mismatch.RequiresHumanReview, $"tracking width {wrongWidth} review");
            Check.Equal("width-mismatch-not-verified", mismatch.Reason, $"tracking width {wrongWidth} reason");
        }

        // Earlier generic 6/8/9-digit candidates are never applied implicitly: no approved width means no value.
        foreach (var raw in new[] { "123456", "12345678", "123456789" })
        {
            var unknown = FieldNormalizer.ParseTracking(raw, null, false);
            Check.Equal(TrackingVerification.Unknown, unknown.Verification, $"generic width not guessed for '{raw}'");
            Check.Null(unknown.Value, $"generic width not guessed value for '{raw}'");
            Check.Equal(true, unknown.RequiresHumanReview, $"generic width not guessed review for '{raw}'");
        }

        foreach (var observed in new[] { "12345678", "123456789" })
        {
            var conflictingCandidate = FieldNormalizer.ParseTracking(observed, 6, false);
            Check.Null(conflictingCandidate.Value, $"conflicting candidate width 6 withheld for '{observed}'");
            Check.Equal(TrackingVerification.Unknown, conflictingCandidate.Verification, $"conflicting candidate unknown '{observed}'");
        }

        foreach (var invalidWidth in new[] { 0, -1, -18 })
        {
            var invalid = FieldNormalizer.ParseTracking("123456", invalidWidth, false);
            Check.Equal(TrackingVerification.Unknown, invalid.Verification, $"invalid width {invalidWidth} unknown");
            Check.Null(invalid.Value, $"invalid width {invalidWidth} value withheld");
            Check.Null(invalid.VerifiedWidth, $"invalid width {invalidWidth} verified width null");
            Check.Equal("width-not-verified-no-guess", invalid.Reason, $"invalid width {invalidWidth} reason");
        }
    }

    private static void CheckTrackingLatinToken()
    {
        var unverifiedToken = FieldNormalizer.ParseTracking("ABC001234567890", 12, false);
        Check.Equal("ABC", unverifiedToken.RawLatinToken, "latin token exact raw preserved");
        Check.Equal("001234567890", unverifiedToken.NormalizedDigits, "latin token digits normalized");
        Check.Equal(12, unverifiedToken.ObservedDigitWidth, "latin token observed width");
        Check.Equal(TrackingVerification.Unknown, unverifiedToken.Verification, "token not counted when unverified");
        Check.Equal(FieldState.Uncertain, unverifiedToken.State, "unverified token state");
        Check.Null(unverifiedToken.Value, "unverified token value withheld");
        Check.Equal(true, unverifiedToken.RequiresHumanReview, "unverified token review");
        Check.Equal("latin-token-not-verified", unverifiedToken.Reason, "unverified token reason");

        var verifiedToken = FieldNormalizer.ParseTracking("ABC001234567890", 12, true);
        Check.Equal(TrackingVerification.Verified, verifiedToken.Verification, "verified token state");
        Check.Equal("ABC001234567890", verifiedToken.Value, "verified token counted in value");
        Check.Equal(FieldState.Value, verifiedToken.State, "verified token field state");
        Check.Equal(false, verifiedToken.RequiresHumanReview, "verified token no review");
        Check.Equal("ABC", verifiedToken.RawLatinToken, "verified token raw preserved");
        Check.Equal("ABC001234567890", verifiedToken.RawLiteral, "verified token raw literal preserved");
        Check.Equal("verified-by-width-and-token", verifiedToken.Reason, "verified token reason");

        var lowercase = FieldNormalizer.ParseTracking("abc123456789", 9, true);
        Check.Equal("abc123456789", lowercase.Value, "exact raw latin token case preserved");
        Check.Equal("abc", lowercase.RawLatinToken, "exact raw latin token preserved");

        var suffixToken = FieldNormalizer.ParseTracking("123456789xyz", 9, true);
        Check.Equal("123456789xyz", suffixToken.Value, "suffix latin token verified exact");
        Check.Equal("xyz", suffixToken.RawLatinToken, "suffix latin token preserved");

        var tokenWidthMismatch = FieldNormalizer.ParseTracking("ABC001234567890", 18, true);
        Check.Equal(TrackingVerification.Unknown, tokenWidthMismatch.Verification, "token width mismatch unknown");
        Check.Null(tokenWidthMismatch.Value, "token width mismatch value withheld");
        Check.Equal("width-mismatch-not-verified", tokenWidthMismatch.Reason, "token width mismatch reason");

        var tokenNoWidth = FieldNormalizer.ParseTracking("ABC001234567890", null, true);
        Check.Equal(TrackingVerification.Unknown, tokenNoWidth.Verification, "token without approved width unknown");
        Check.Null(tokenNoWidth.Value, "token without approved width value withheld");
        Check.Equal("width-not-verified-no-guess", tokenNoWidth.Reason, "token without approved width reason");
    }

    private static void CheckTrackingUnreadable()
    {
        var placeholder = FieldNormalizer.ParseTracking("001234?67890", 10, false);
        Check.Equal(TrackingVerification.Unknown, placeholder.Verification, "tracking placeholder unknown");
        Check.Equal(FieldState.Unknown, placeholder.State, "tracking placeholder state");
        Check.Null(placeholder.Value, "tracking placeholder value withheld");
        Check.Null(placeholder.ObservedDigitWidth, "tracking placeholder no observed width");
        Check.Equal(true, placeholder.RequiresHumanReview, "tracking placeholder review");
        Check.Equal("unreadable-or-unsupported-character", placeholder.Reason, "tracking placeholder reason");
        Check.Equal("001234?67890", placeholder.RawLiteral, "tracking placeholder raw preserved");

        foreach (var raw in new[] { "0012-3456", "0012 3456", "0012,3456", "AB12CD", "12AB34", "ABCDEF" })
        {
            var result = FieldNormalizer.ParseTracking(raw, 8, true);
            Check.Equal(TrackingVerification.Unknown, result.Verification, $"tracking shape '{raw}' unknown");
            Check.Null(result.Value, $"tracking shape '{raw}' value withheld");
            Check.Equal(true, result.RequiresHumanReview, $"tracking shape '{raw}' review");
            Check.Equal(raw, result.RawLiteral, $"tracking shape '{raw}' raw preserved");
        }

        var empty = FieldNormalizer.ParseTracking("", 8, false);
        Check.Equal(FieldState.Unknown, empty.State, "tracking empty state");
        Check.Null(empty.Value, "tracking empty value withheld");
        Check.Equal("tracking-missing", empty.Reason, "tracking empty reason");

        var whitespace = FieldNormalizer.ParseTracking("   ", 8, false);
        Check.Equal(FieldState.Unknown, whitespace.State, "tracking whitespace state");
        Check.Null(whitespace.Value, "tracking whitespace value withheld");

        var missing = FieldNormalizer.ParseTracking(null, 8, false);
        Check.Equal(FieldState.Unknown, missing.State, "tracking null state");
        Check.Null(missing.Value, "tracking null value withheld");
        Check.Equal(string.Empty, missing.RawLiteral, "tracking null raw empty");
    }

    private static void CheckSignedOutgoingPositiveNegative()
    {
        var negative = FieldNormalizer.ResolveSignedAmount("-12500000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("-12500000", negative.RawLiteral, "negative literal exact");
        Check.Equal("-", negative.RawSignToken, "negative sign token exact");
        Check.Equal(SignKind.Negative, negative.LiteralSign, "negative literal sign preserved");
        Check.Equal(CurrencyUnit.Irr, negative.Unit, "negative unit");
        Check.Equal("12500000", negative.MatchingAmountIrr, "negative absolute magnitude for matching");
        Check.Equal(SignKind.Positive, negative.MatchingSign, "matching sign positive");
        Check.Equal(FieldState.Value, negative.State, "negative successful outgoing state");
        Check.Equal(false, negative.RequiresHumanReview, "negative successful outgoing no review");
        Check.Equal("successful-outgoing-absolute-for-matching", negative.Reason, "negative outgoing reason");

        var unicodeMinus = FieldNormalizer.ResolveSignedAmount("−1000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("−1000", unicodeMinus.RawLiteral, "unicode minus raw exact");
        Check.Equal("−", unicodeMinus.RawSignToken, "unicode minus token exact");
        Check.Equal(SignKind.Negative, unicodeMinus.LiteralSign, "unicode minus literal sign negative");
        Check.Equal("1000", unicodeMinus.MatchingAmountIrr, "unicode minus matching absolute");
        Check.Equal(SignKind.Positive, unicodeMinus.MatchingSign, "unicode minus matching sign positive");

        var positive = FieldNormalizer.ResolveSignedAmount("+12500000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("+12500000", positive.RawLiteral, "positive literal exact");
        Check.Equal("+", positive.RawSignToken, "positive sign token exact");
        Check.Equal(SignKind.Positive, positive.LiteralSign, "positive literal sign preserved");
        Check.Equal("12500000", positive.MatchingAmountIrr, "positive matching amount");
        Check.Equal(SignKind.Positive, positive.MatchingSign, "positive matching sign");
        Check.Equal(FieldState.Value, positive.State, "positive state");
        Check.Equal(false, positive.RequiresHumanReview, "positive no review");
        Check.Equal("successful-outgoing-positive-for-matching", positive.Reason, "positive reason");

        var unsigned = FieldNormalizer.ResolveSignedAmount("12500000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("", unsigned.RawSignToken, "unsigned sign token empty");
        Check.Equal(SignKind.Unsigned, unsigned.LiteralSign, "unsigned literal sign preserved");
        Check.Equal("12500000", unsigned.MatchingAmountIrr, "unsigned matching amount");
        Check.Equal(SignKind.Positive, unsigned.MatchingSign, "unsigned matching sign positive");
        Check.Equal(FieldState.Value, unsigned.State, "unsigned state");
        Check.Equal(false, unsigned.RequiresHumanReview, "unsigned no review");

        var padded = FieldNormalizer.ResolveSignedAmount("  -12,500,000  ", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("  -12,500,000  ", padded.RawLiteral, "padded signed raw exact");
        Check.Equal("-", padded.RawSignToken, "padded signed token exact");
        Check.Equal(SignKind.Negative, padded.LiteralSign, "padded signed literal sign negative");
        Check.Equal("12500000", padded.MatchingAmountIrr, "padded signed matching amount");

        var leadingZeros = FieldNormalizer.ResolveSignedAmount("۰۰۱۲۳۴", "تومان", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal(SignKind.Unsigned, leadingZeros.LiteralSign, "leading zeros unsigned");
        Check.Equal("12340", leadingZeros.MatchingAmountIrr, "leading zeros unsigned toman x10");

        var negativeZero = FieldNormalizer.ResolveSignedAmount("-0", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal(SignKind.Negative, negativeZero.LiteralSign, "negative zero sign preserved");
        Check.Equal("0", negativeZero.MatchingAmountIrr, "negative zero magnitude");
        Check.Equal(SignKind.Positive, negativeZero.MatchingSign, "negative zero matching sign positive");
    }

    private static void CheckSignedOwnerReviewed14()
    {
        // Owner-reviewed #14: negative literal on an identified successful outgoing transfer uses the
        // absolute amount for matching comparison only; the original sign and literal stay preserved.
        var result = FieldNormalizer.ResolveSignedAmount("-۱۲٬۵۰۰٬۰۰۰", "تومان", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("-۱۲٬۵۰۰٬۰۰۰", result.RawLiteral, "#14 raw literal exact");
        Check.Equal("-", result.RawSignToken, "#14 raw sign token exact");
        Check.Equal(SignKind.Negative, result.LiteralSign, "#14 original sign preserved");
        Check.Equal(CurrencyUnit.Toman, result.Unit, "#14 unit");
        Check.Equal("125000000", result.MatchingAmountIrr, "#14 absolute matching amount toman x10");
        Check.Equal(SignKind.Positive, result.MatchingSign, "#14 matching sign positive");
        Check.Equal(FieldState.Value, result.State, "#14 state value");
        Check.Equal(false, result.RequiresHumanReview, "#14 no human review for successful outgoing");
        Check.Equal("successful-outgoing-absolute-for-matching", result.Reason, "#14 reason");
        Check.Contains(result.RawLiteral, "-", "#14 literal keeps its sign");
        Check.Matches(CanonicalIntegerIrr, result.MatchingAmountIrr!, "#14 matching integer canonical");

        var ascii = FieldNormalizer.ResolveSignedAmount("-12,500,000", "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
        Check.Equal("12500000", ascii.MatchingAmountIrr, "#14 ascii negative matching amount");
        Check.Equal(SignKind.Negative, ascii.LiteralSign, "#14 ascii original sign preserved");
        Check.Equal("-12,500,000", ascii.RawLiteral, "#14 ascii raw literal preserved");
    }

    private static void CheckSignedNonOutgoingReview()
    {
        var reviewClassifications = new[]
        {
            SignedTransferClassification.Refund,
            SignedTransferClassification.Reversal,
            SignedTransferClassification.Failed,
            SignedTransferClassification.Unknown,
            SignedTransferClassification.Ambiguous,
        };

        foreach (var classification in reviewClassifications)
        {
            foreach (var literal in new[] { "-۱۲٬۵۰۰٬۰۰۰", "+۱۲٬۵۰۰٬۰۰۰", "۱۲٬۵۰۰٬۰۰۰" })
            {
                var result = FieldNormalizer.ResolveSignedAmount(literal, "تومان", classification);
                Check.Equal(literal, result.RawLiteral, $"{classification} raw literal exact '{literal}'");
                Check.Equal(classification, result.Classification, $"{classification} classification echo");
                Check.Null(result.MatchingAmountIrr, $"{classification} no normalized matching amount '{literal}'");
                Check.Null(result.MatchingSign, $"{classification} no matching sign '{literal}'");
                Check.Equal(FieldState.Uncertain, result.State, $"{classification} state uncertain '{literal}'");
                Check.Equal(true, result.RequiresHumanReview, $"{classification} human review '{literal}'");
                Check.Contains(result.Reason, "human-review-not-successful-outgoing:", $"{classification} reason '{literal}'");
            }

            var negative = FieldNormalizer.ResolveSignedAmount("-۱۲٬۵۰۰٬۰۰۰", "تومان", classification);
            Check.Equal(SignKind.Negative, negative.LiteralSign, $"{classification} original negative sign preserved");
            Check.Equal("-", negative.RawSignToken, $"{classification} raw sign token preserved");
            Check.Equal("-۱۲٬۵۰۰٬۰۰۰", negative.RawLiteral, $"{classification} raw literal preserved");
            Check.DoesNotContain(negative.Reason, "absolute-for-matching", $"{classification} never blanket abs");
        }
    }

    private static void CheckSignedAmbiguous()
    {
        foreach (var literal in new[] { "--1000", "+-1000", "-+1000", "100-000", "10+00", "1−000", "−-1000" })
        {
            var result = FieldNormalizer.ResolveSignedAmount(literal, "ریال", SignedTransferClassification.SuccessfulOutgoingTransfer);
            Check.Equal(literal, result.RawLiteral, $"ambiguous sign raw preserved '{literal}'");
            Check.Equal(SignKind.Ambiguous, result.LiteralSign, $"ambiguous sign kind '{literal}'");
            Check.Equal("", result.RawSignToken, $"ambiguous sign token not chosen '{literal}'");
            Check.Null(result.MatchingAmountIrr, $"ambiguous sign amount withheld '{literal}'");
            Check.Null(result.MatchingSign, $"ambiguous sign matching sign null '{literal}'");
            Check.Equal(FieldState.Uncertain, result.State, $"ambiguous sign state '{literal}'");
            Check.Equal(true, result.RequiresHumanReview, $"ambiguous sign review '{literal}'");
            Check.Equal("ambiguous-sign-human-review", result.Reason, $"ambiguous sign reason '{literal}'");
        }

        var ambiguousRefund = FieldNormalizer.ResolveSignedAmount("--1000", "ریال", SignedTransferClassification.Refund);
        Check.Equal(SignKind.Ambiguous, ambiguousRefund.LiteralSign, "ambiguous sign on refund");
        Check.Null(ambiguousRefund.MatchingAmountIrr, "ambiguous sign on refund withheld");
        Check.Equal(true, ambiguousRefund.RequiresHumanReview, "ambiguous sign on refund review");
    }

    private static void CheckSignedUnnormalized()
    {
        foreach (var (literal, unit, expectedState, expectedReason) in new (string, string, FieldState, string)[]
                 {
                     ("-1000", "", FieldState.Unknown, "amount-not-normalized-human-review:unit-missing"),
                     ("-1000", "ریال تومان", FieldState.Uncertain, "amount-not-normalized-human-review:unit-ambiguous-conflicting"),
                     ("-12?000", "ریال", FieldState.Unknown, "amount-not-normalized-human-review:unreadable-or-unsupported-character"),
                     ("-12.5", "ریال", FieldState.Uncertain, "amount-not-normalized-human-review:decimal-separator-not-integer"),
                     ("", "ریال", FieldState.Unknown, "amount-not-normalized-human-review:missing"),
                 })
        {
            var result = FieldNormalizer.ResolveSignedAmount(literal, unit, SignedTransferClassification.SuccessfulOutgoingTransfer);
            Check.Equal(expectedState, result.State, $"unnormalized '{literal}'/'{unit}' state");
            Check.Null(result.MatchingAmountIrr, $"unnormalized '{literal}'/'{unit}' amount withheld");
            Check.Null(result.MatchingSign, $"unnormalized '{literal}'/'{unit}' matching sign null");
            Check.Equal(true, result.RequiresHumanReview, $"unnormalized '{literal}'/'{unit}' review");
            Check.Equal(expectedReason, result.Reason, $"unnormalized '{literal}'/'{unit}' reason");
            Check.Equal(literal, result.RawLiteral, $"unnormalized '{literal}'/'{unit}' raw preserved");
        }
    }

    private static void CheckSignedMatrixNoAutoPass()
    {
        var literalSigns = new (string Literal, SignKind ExpectedSign)[]
        {
            ("-1000", SignKind.Negative),
            ("+1000", SignKind.Positive),
            ("1000", SignKind.Unsigned),
        };

        foreach (var classification in AllClassifications)
        {
            foreach (var (literal, expectedSign) in literalSigns)
            {
                var result = FieldNormalizer.ResolveSignedAmount(literal, "ریال", classification);
                Check.Equal(expectedSign, result.LiteralSign, $"matrix literal sign '{literal}' {classification}");
                Check.Equal(literal, result.RawLiteral, $"matrix raw literal '{literal}' {classification}");

                var authorized = classification == SignedTransferClassification.SuccessfulOutgoingTransfer;
                if (authorized)
                {
                    Check.Equal(FieldState.Value, result.State, $"matrix authorized state '{literal}'");
                    Check.Equal("1000", result.MatchingAmountIrr, $"matrix authorized amount '{literal}'");
                    Check.Equal(SignKind.Positive, result.MatchingSign, $"matrix authorized matching sign '{literal}'");
                    Check.Equal(false, result.RequiresHumanReview, $"matrix authorized review flag '{literal}'");
                    Check.Equal(FieldState.Value, result.State, "authorized value state");
                }
                else
                {
                    Check.Equal(FieldState.Uncertain, result.State, $"matrix non-outgoing state '{literal}' {classification}");
                    Check.Null(result.MatchingAmountIrr, $"matrix non-outgoing amount '{literal}' {classification}");
                    Check.Null(result.MatchingSign, $"matrix non-outgoing sign '{literal}' {classification}");
                    Check.Equal(true, result.RequiresHumanReview, $"matrix non-outgoing review '{literal}' {classification}");
                }

                Check.True(result.MatchingSign is null or SignKind.Positive, "matching sign is never negative");
                Check.True(
                    result.State == FieldState.Value || result.RequiresHumanReview,
                    "withheld state always requires human review");
                Check.True(
                    result.State != FieldState.Value || !result.RequiresHumanReview,
                    "value state never marked review required");
            }
        }

        // Positive/negative/ambiguous/refund rule summary: only the authorized successful outgoing path is normalized.
        var cases = new (string Literal, SignedTransferClassification Classification, bool MatchingExpected)[]
        {
            ("-1000", SignedTransferClassification.SuccessfulOutgoingTransfer, true),
            ("+1000", SignedTransferClassification.SuccessfulOutgoingTransfer, true),
            ("1000", SignedTransferClassification.SuccessfulOutgoingTransfer, true),
            ("--1000", SignedTransferClassification.SuccessfulOutgoingTransfer, false),
            ("-1000", SignedTransferClassification.Refund, false),
            ("-1000", SignedTransferClassification.Reversal, false),
            ("-1000", SignedTransferClassification.Failed, false),
            ("-1000", SignedTransferClassification.Unknown, false),
            ("-1000", SignedTransferClassification.Ambiguous, false),
        };
        foreach (var (literal, classification, matchingExpected) in cases)
        {
            var result = FieldNormalizer.ResolveSignedAmount(literal, "ریال", classification);
            Check.Equal(matchingExpected, result.MatchingAmountIrr is not null, $"rule summary matching '{literal}' {classification}");
            Check.Equal(!matchingExpected, result.RequiresHumanReview, $"rule summary review '{literal}' {classification}");
        }
    }

    private static void CheckContractJsonChildProcess(string repoRoot)
    {
        var processPath = Environment.ProcessPath;
        Check.True(!string.IsNullOrEmpty(processPath), "standalone executable path available");
        var child = RunProcess(processPath!, new[] { "--emit-contract-json" }, repoRoot, 60);
        Check.Equal(0, child.ExitCode, $"contract child exit code; stderr={child.Stderr}");
        Check.Equal(string.Empty, child.Stderr.Trim(), "contract child stderr empty");

        var document = JsonNode.Parse(child.Stdout) as JsonObject ?? throw new CheckFailure("contract child output is not a JSON object");
        Check.Equal("ocr-field-parsing-contract-probe-v1", Str(document["schema"]), "contract probe schema");
        Check.Equal(true, Bool(document["syntheticOnly"]), "contract probe syntheticOnly");

        var money = document["money"] as JsonArray ?? throw new CheckFailure("money array missing");
        Check.Equal(5, money.Count, "money probe count");
        foreach (var node in money)
        {
            var item = node as JsonObject ?? throw new CheckFailure("money item not object");
            var state = Str(item["state"]) ?? throw new CheckFailure("money state missing");
            Check.Matches(ContractStatePattern, state, "money contract state");
            var value = Str(item["value"]);
            var unit = Str(item["unit"]);
            if (state == "value")
            {
                Check.NotNull(value, "money value present when state value");
                Check.Matches(CanonicalIntegerIrr, value!, "money value canonical integer IRR");
                Check.Equal("IRR", unit, "money unit IRR when state value");
            }
            else
            {
                Check.Null(value, $"money value withheld when state {state}");
                Check.Null(unit, $"money unit withheld when state {state}");
            }
        }

        var moneyItems = money.Cast<JsonObject>().ToArray();
        Check.Equal("value", Str(moneyItems[0]["state"]), "probe toman state value");
        Check.Equal("125000000", Str(moneyItems[0]["value"]), "probe toman x10 value");
        Check.Equal("unknown", Str(moneyItems[2]["state"]), "probe missing unit state unknown");
        Check.Null(moneyItems[2]["value"], "probe missing unit value withheld");
        Check.Equal("uncertain", Str(moneyItems[3]["state"]), "probe conflicting unit state uncertain");
        Check.Equal("unknown", Str(moneyItems[4]["state"]), "probe unreadable digits state unknown");

        var tracking = document["tracking"] as JsonArray ?? throw new CheckFailure("tracking array missing");
        Check.Equal(6, tracking.Count, "tracking probe count");
        foreach (var node in tracking)
        {
            var item = node as JsonObject ?? throw new CheckFailure("tracking item not object");
            var state = Str(item["state"]) ?? throw new CheckFailure("tracking state missing");
            Check.Matches(ContractStatePattern, state, "tracking contract state");
            var value = Str(item["value"]);
            var verification = Str(item["verification"]);
            var reviewRequired = Bool(item["review_required"]);
            if (state == "value")
            {
                Check.Equal("verified", verification, "tracking value only when verified");
                Check.NotNull(value, "tracking value present when state value");
                Check.Equal(false, reviewRequired, "tracking verified no review");
            }
            else
            {
                Check.Equal("unknown", verification, "tracking non-value is unknown");
                Check.Null(value, $"tracking value withheld when state {state}");
                Check.Equal(true, reviewRequired, "tracking unverified review required");
            }
        }

        var trackingItems = tracking.Cast<JsonObject>().ToArray();
        Check.Equal("value", Str(trackingItems[0]["state"]), "probe verified width tracking state");
        Check.Equal("001234567890123456", Str(trackingItems[0]["value"]), "probe verified width tracking value");
        Check.Equal("uncertain", Str(trackingItems[1]["state"]), "probe no width tracking state");
        Check.Null(trackingItems[1]["value"], "probe no width tracking value withheld");
        Check.Equal(18, Int(trackingItems[1]["observed_digit_width"]), "probe observed width diagnostic");
        Check.Null(trackingItems[1]["verified_width"], "probe verified width null");
        Check.Null(trackingItems[2]["value"], "probe nine digit generic candidate not guessed");
        Check.Equal("unknown", Str(trackingItems[3]["verification"]), "probe latin token unverified");
        Check.Null(trackingItems[3]["value"], "probe latin token unverified value withheld");
        Check.Equal("ABC001234567890", Str(trackingItems[4]["value"]), "probe latin token verified value");
        Check.Equal("ABC", Str(trackingItems[4]["raw_latin_token"]), "probe latin token raw preserved");
        Check.Equal("unknown", Str(trackingItems[5]["state"]), "probe unreadable tracking state");

        var signed = document["signed"] as JsonArray ?? throw new CheckFailure("signed array missing");
        Check.Equal(7, signed.Count, "signed probe count");
        foreach (var node in signed)
        {
            var item = node as JsonObject ?? throw new CheckFailure("signed item not object");
            var state = Str(item["state"]) ?? throw new CheckFailure("signed state missing");
            Check.Matches(ContractStatePattern, state, "signed contract state");
            var value = Str(item["value"]);
            var matchingSign = Str(item["matching_sign"]);
            var reviewRequired = Bool(item["review_required"]);
            if (state == "value")
            {
                Check.NotNull(value, "signed value present when state value");
                Check.Matches(CanonicalIntegerIrr, value!, "signed value canonical integer IRR");
                Check.Equal("positive", matchingSign, "signed matching sign positive when value");
                Check.Equal(false, reviewRequired, "signed value no review");
            }
            else
            {
                Check.Null(value, $"signed value withheld when state {state}");
                Check.Null(matchingSign, $"signed matching sign null when state {state}");
                Check.Equal(true, reviewRequired, "signed review required when withheld");
            }
        }

        var signedItems = signed.Cast<JsonObject>().ToArray();
        Check.Equal("value", Str(signedItems[0]["state"]), "probe #14 signed state value");
        Check.Equal("125000000", Str(signedItems[0]["value"]), "probe #14 signed matching amount");
        Check.Equal("negative", Str(signedItems[0]["literal_sign"]), "probe #14 literal sign preserved");
        Check.Equal("-", Str(signedItems[0]["raw_sign_token"]), "probe #14 raw sign token");
        Check.Equal("uncertain", Str(signedItems[3]["state"]), "probe refund state uncertain");
        Check.Null(signedItems[3]["value"], "probe refund matching amount withheld");
        Check.Equal("uncertain", Str(signedItems[4]["state"]), "probe failed state uncertain");
        Check.Equal("uncertain", Str(signedItems[5]["state"]), "probe ambiguous sign state uncertain");
        Check.Equal("ambiguous", Str(signedItems[5]["literal_sign"]), "probe ambiguous sign preserved");
        Check.Equal("unknown", Str(signedItems[6]["state"]), "probe missing unit signed state unknown");

        AssertNoForbiddenJsonNames(document);
    }

    private static void CheckSyntheticSafety(string repoRoot)
    {
        var sourcePath = Path.Combine(repoRoot, "ocr-service", "src", "Parsing", "Fields.cs");
        Check.True(File.Exists(sourcePath), "owned parsing source exists");
        var source = File.ReadAllText(sourcePath, Encoding.UTF8);
        var code = StripComments(source);
        Check.True(code.Length > 0, "parsing source contains code");

        var bankNames = new Regex(
            "\\b(mellat|melli|saderat|tejarat|saman|parsian|pasargad|refah|keshavarzi|blubank|sepah|ayandeh|sina|karafarin|enbank|postbank|bmi)\\b|بانک|ملی|ملت|صادرات|تجارت|سامان|پاسارگاد|رفاه|کشاورزی|بلوبانک|سپه|آینده|سینا|کارآفرین|پارسیان|پست بانک|قرض الحسنه|دلار|یورو",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        Check.True(!bankNames.IsMatch(code), "parsing source has no bank-specific labels or names");

        var capabilityNames = new Regex(
            "(?i)(auto[-_]?approv\\w*|auto[-_]?pass\\w*|threshold\\w*|confidence\\w*|approv\\w*|eligible\\w*)",
            RegexOptions.Compiled);
        Check.True(!capabilityNames.IsMatch(code), "parsing source has no threshold/approval/auto-pass identifiers");

        var ioNetwork = new Regex(
            "System\\.Net|System\\.IO|HttpClient|WebClient|Socket|Dns\\b|Process\\b|File\\.|Directory\\.|Console\\.|Environment\\.",
            RegexOptions.Compiled);
        Check.True(!ioNetwork.IsMatch(code), "parsing source performs no I/O, process or network access");

        var secretLike = new Regex("[0-9a-fA-F]{64}|Bearer|password|secret|C:\\\\\\\\|/home/|Users/", RegexOptions.Compiled);
        Check.True(!secretLike.IsMatch(code), "parsing source has no secret-like literal or private path");

        Check.Contains(code, "NormalizeDigits", "parsing source exposes digit primitive");
        Check.Contains(code, "NormalizeMoney", "parsing source exposes money primitive");
        Check.Contains(code, "ParseTracking", "parsing source exposes tracking primitive");
        Check.Contains(code, "ResolveSignedAmount", "parsing source exposes signed primitive");

        var assembly = typeof(FieldNormalizer).Assembly;
        var exported = assembly.GetExportedTypes();
        var forbiddenMember = new Regex(
            "(?i)(approv|threshold|confidence|bank|label|template|autopass|eligible|automatic)",
            RegexOptions.Compiled);
        foreach (var type in exported)
        {
            Check.True(!forbiddenMember.IsMatch(type.Name), $"exported type name forbidden: {type.Name}");
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Check.True(!forbiddenMember.IsMatch(member.Name), $"exported member forbidden: {type.Name}.{member.Name}");
            }
        }

        var normalizer = typeof(FieldNormalizer);
        Check.Equal(0, normalizer.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Length, "no static threshold property");
        Check.Equal(0, normalizer.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Length, "no static threshold field");
        var methods = normalizer.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Check.Equal(
            "NormalizeDigits,NormalizeMoney,ParseTracking,ResolveSignedAmount",
            string.Join(",", methods),
            "exact public primitive surface");

        Check.True(exported.Any(type => type == typeof(FieldState)), "FieldState exported");
        Check.Equal("value", FieldState.Value.ToContractString(), "contract state value string");
        Check.Equal("unknown", FieldState.Unknown.ToContractString(), "contract state unknown string");
        Check.Equal("conflict", FieldState.Conflict.ToContractString(), "contract state conflict string");
        Check.Equal("uncertain", FieldState.Uncertain.ToContractString(), "contract state uncertain string");
        var threw = false;
        try
        {
            _ = ((FieldState)99).ToContractString();
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Check.True(threw, "invalid field state rejected");

        var testSourcePath = SourceFilePath();
        Check.True(File.Exists(testSourcePath), "standalone E2E source exists");
        var testSource = File.ReadAllText(testSourcePath, Encoding.UTF8);
        Check.True(!testSource.Contains("using System." + "Net", StringComparison.Ordinal), "E2E makes no HTTP calls");
        Check.True(!testSource.Contains("new Http" + "Client", StringComparison.Ordinal), "E2E makes no HTTP calls");
        Check.True(!testSource.Contains("using Npg" + "sql", StringComparison.Ordinal), "E2E uses no database");
        Check.True(!testSource.Contains("goldsettle." + "local.json", StringComparison.Ordinal), "E2E reads no private config");
    }

    private static void AssertMoneyInvariant(MoneyNormalizationResult result, string label)
    {
        Check.True(
            (result.State == FieldState.Value) == (result.NormalizedAmountIrr is not null),
            $"{label}: normalized amount present iff state value");
        if (result.State != FieldState.Value)
        {
            Check.Null(result.NormalizedAmountIrr, $"{label}: withheld normalized amount");
        }
        else
        {
            Check.NotNull(result.Unit, $"{label}: unit present when value");
            Check.Matches(CanonicalIntegerIrr, result.NormalizedAmountIrr!, $"{label}: canonical integer IRR");
        }
    }

    private static void AssertNoForbiddenJsonNames(JsonNode node)
    {
        var forbidden = new Regex("(?i)(approv|threshold|confidence|bank|label|template|autopass|eligible)", RegexOptions.Compiled);
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                Check.True(!forbidden.IsMatch(pair.Key), $"forbidden contract key '{pair.Key}'");
                if (pair.Value is not null)
                {
                    AssertNoForbiddenJsonNames(pair.Value);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is not null)
                {
                    AssertNoForbiddenJsonNames(item);
                }
            }
        }
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//[^\r\n]*", " ");
    }

    private static string? Str(JsonNode? node) => node?.GetValue<string>();

    private static bool Bool(JsonNode? node) => node?.GetValue<bool>() ?? throw new CheckFailure("boolean node missing");

    private static int? Int(JsonNode? node) => node is null ? null : node.GetValue<int>();

    private static string SignName(SignKind kind) => kind switch
    {
        SignKind.Unsigned => "unsigned",
        SignKind.Positive => "positive",
        SignKind.Negative => "negative",
        SignKind.Ambiguous => "ambiguous",
        _ => "unrecognized",
    };

    private static string UnitName(CurrencyUnit unit) => unit switch
    {
        CurrencyUnit.Irr => "IRR",
        CurrencyUnit.Toman => "TOMAN",
        _ => "unrecognized",
    };

    private static string ClassificationName(SignedTransferClassification classification) => classification switch
    {
        SignedTransferClassification.SuccessfulOutgoingTransfer => "successful-outgoing-transfer",
        SignedTransferClassification.Refund => "refund",
        SignedTransferClassification.Reversal => "reversal",
        SignedTransferClassification.Failed => "failed",
        SignedTransferClassification.Unknown => "unknown",
        SignedTransferClassification.Ambiguous => "ambiguous",
        _ => "unrecognized",
    };

    private static ProcessResult RunProcess(string fileName, string[] arguments, string workingDirectory, int timeoutSeconds)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new CheckFailure($"cannot start '{fileName}'");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            throw new CheckFailure($"'{fileName}' timed out after {timeoutSeconds}s");
        }

        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    private static string SourceFilePath([CallerFilePath] string sourceFile = "") => sourceFile;

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile) ?? throw new CheckFailure("Cannot resolve source directory.");
        var root = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        if (!File.Exists(Path.Combine(root, "ocr-service", "src", "Parsing", "GoldSettle.Ocr.Parsing.csproj")))
        {
            throw new CheckFailure($"Cannot locate repository root from '{directory}'.");
        }

        return root;
    }
}
