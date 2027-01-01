#:project ../../ocr-service/src/Parsing/GoldSettle.Ocr.Parsing.csproj
#:property PublishAot=false
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Parsing;

// OCR-10B1 runnable synthetic executable E2E (no database, network, provider, bank rules, approval or real data).
// Single owned test file: run with `dotnet run tests/ocr/ValidatorCoreTests.cs`.
// The same compiled executable is re-invoked as a real child process with --emit-contract-json to verify the
// contract JSON shape over synthetic validator results.
if (args.Contains("--emit-contract-json", StringComparer.Ordinal))
{
    Console.Write(ValidatorCoreE2E.BuildContractJson());
    return 0;
}

return ValidatorCoreE2E.Run();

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

internal static class ValidatorCoreE2E
{
    private static readonly Regex ContractStatePattern = new("^(value|unknown|conflict|uncertain)$", RegexOptions.Compiled);
    private static readonly Regex CanonicalIntegerIrr = new("^(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    private static readonly string[] ExpectedBlockers =
    {
        "conflict-or-uncertain",
        "tracking-unverified",
        "unit-ambiguous",
        "unreadable-mandatory-field",
        "unsupported-or-unlisted-form",
    };

    public static int Run()
    {
        var repoRoot = FindRepoRoot();
        var runner = new CheckRunner();

        runner.Run("E2E-OCR10B1-1 parsing-project-build-own-project", () => CheckParsingBuild(repoRoot));
        runner.Run("E2E-OCR10B1-1 value-only-when-state-value-matrix", CheckValueOnlyWhenStateValue);
        runner.Run("E2E-OCR10B1-1 amount-toman-rial-normalized-irr", CheckAmountNormalization);
        runner.Run("E2E-OCR10B1-1 amount-unit-ambiguous-blocker", CheckUnitAmbiguousBlocker);
        runner.Run("E2E-OCR10B1-1 printed-vs-printed-conflict", CheckPrintedVsPrintedConflict);
        runner.Run("E2E-OCR10B1-1 digits-vs-words-conflict", CheckDigitsVsWordsConflict);
        runner.Run("E2E-OCR10B1-1 handwriting-vs-printed-conflict", CheckHandwritingVsPrintedConflict);
        runner.Run("E2E-OCR10B1-1 qr-vs-printed-conflict", CheckQrVsPrintedConflict);
        runner.Run("E2E-OCR10B1-1 stamp-colored-ink-uncertain", CheckStampColoredInkUncertain);
        runner.Run("E2E-OCR10B1-1 nonprinted-never-fills-missing-printed", CheckNonPrintedNeverFills);
        runner.Run("E2E-OCR10B1-1 tracking-verified-width-and-latin-token-caller-only", CheckTrackingVerifiedCallerOnly);
        runner.Run("E2E-OCR10B1-1 tracking-no-guessed-width-and-unverified-token", CheckTrackingNoGuessedWidth);
        runner.Run("E2E-OCR10B1-1 tracking-conflicts-and-nonprinted", CheckTrackingConflicts);
        runner.Run("E2E-OCR10B1-1 form-support-caller-supplied", CheckFormSupport);
        runner.Run("E2E-OCR10B1-1 unreadable-mandatory-field-blocker", CheckUnreadableMandatory);
        runner.Run("E2E-OCR10B1-1 unknown-stays-review-never-auto-pass", CheckUnknownStaysReview);
        runner.Run("E2E-OCR10B1-1 engine-level-blockers-out-of-scope", CheckEngineBlockersOutOfScope);
        runner.Run("E2E-OCR10B1-1 contract-json-shape-child-process", () => CheckContractJsonChildProcess(repoRoot));
        runner.Run("E2E-OCR10B1-1 synthetic-safety-source-and-api-scan", () => CheckSyntheticSafety(repoRoot));

        Console.WriteLine($"VALIDATORCORE_E2E: {(runner.Failed == 0 ? "PASS" : "FAIL")} passed={runner.Passed} failed={runner.Failed} skipped=0");
        return runner.Failed == 0 ? 0 : 1;
    }

    public static string BuildContractJson()
    {
        var cases = new JsonArray();
        AddProbeCase(cases, "amount-toman-value", new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "۱۲٬۵۰۰٬۰۰۰", unitLiteral: "تومان") }));
        AddProbeCase(cases, "amount-printed-conflict", new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Printed(FieldKey.Amount, "2000", unitLiteral: "ریال"),
            }));
        AddProbeCase(cases, "amount-unit-ambiguous", new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال تومان") }));
        AddProbeCase(cases, "amount-stamp-uncertain", new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال", overlay: true) }));
        AddProbeCase(cases, "amount-unreadable", new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "12?34", unitLiteral: "ریال") }));
        AddProbeCase(cases, "tracking-verified", new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "ABC001234567890") },
            Tracking: new TrackingRuleInputs(12, true)));
        AddProbeCase(cases, "tracking-unverified-no-width", new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "001234567890") },
            Tracking: null));
        AddProbeCase(cases, "form-unlisted", new FieldEvaluationRequest(
            FieldKey.Form,
            new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") },
            FormSupport: null));
        AddProbeCase(cases, "generic-handwriting-only", new FieldEvaluationRequest(
            FieldKey.Status,
            new[] { Handwriting(FieldKey.Status, "SYNTHETIC_STATUS") }));

        var document = new JsonObject
        {
            ["schema"] = "ocr-validator-core-contract-probe-v1",
            ["syntheticOnly"] = true,
            ["cases"] = cases,
        };
        return document.ToJsonString();
    }

    private static void AddProbeCase(JsonArray cases, string name, FieldEvaluationRequest request)
    {
        var result = FieldValidator.Evaluate(request);
        var blockers = FieldValidator.EvaluateBlockers(request);
        var blockerNames = new JsonArray();
        foreach (var blocker in blockers.Blockers)
        {
            blockerNames.Add(ValidatorCoreHelpers.BlockerName(blocker));
        }

        var reasons = new JsonArray();
        foreach (var reason in result.Reasons)
        {
            reasons.Add(reason);
        }

        cases.Add(new JsonObject
        {
            ["name"] = name,
            ["field"] = result.Field is null ? null : ValidatorCoreHelpers.FieldKeyName(result.Field.Value),
            ["state"] = result.State.ToContractString(),
            ["value"] = result.State == FieldState.Value ? result.Value : null,
            ["unit"] = result.State == FieldState.Value ? result.Unit : null,
            ["review_required"] = result.RequiresHumanReview,
            ["blocker_review_required"] = blockers.RequiresHumanReview,
            ["blockers"] = blockerNames,
            ["reasons"] = reasons,
        });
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

    private static void CheckValueOnlyWhenStateValue()
    {
        var requests = new[]
        {
            ValueAmountRequest(),
            ConflictAmountRequest(),
            new FieldEvaluationRequest(FieldKey.Amount, new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "") }),
            new FieldEvaluationRequest(FieldKey.Amount, new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال تومان") }),
            new FieldEvaluationRequest(FieldKey.Amount, new[] { Printed(FieldKey.Amount, "12?34", unitLiteral: "ریال") }),
            new FieldEvaluationRequest(FieldKey.Tracking, new[] { Printed(FieldKey.Tracking, "001234567890") }, Tracking: null),
            new FieldEvaluationRequest(FieldKey.Tracking, new[] { Printed(FieldKey.Tracking, "0012?4567") }, Tracking: new TrackingRuleInputs(8, false)),
            new FieldEvaluationRequest(FieldKey.Tracking, new[] { Printed(FieldKey.Tracking, "001234567890") }, Tracking: new TrackingRuleInputs(12, false)),
            new FieldEvaluationRequest(FieldKey.Status, new[] { Handwriting(FieldKey.Status, "SYNTHETIC_STATUS") }),
            new FieldEvaluationRequest(FieldKey.Status, new[] { Printed(FieldKey.Status, "SYNTHETIC_STATUS", overlay: true) }),
            new FieldEvaluationRequest(FieldKey.Form, new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") }, FormSupport: new FormSupportInputs(true, true)),
            new FieldEvaluationRequest(FieldKey.Form, new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") }, FormSupport: null),
            new FieldEvaluationRequest(FieldKey.Unit, new[]
            {
                Printed(FieldKey.Unit, "ریال"),
                Printed(FieldKey.Unit, "تومان"),
            }),
            new FieldEvaluationRequest(FieldKey.Amount, Array.Empty<FieldObservation>()),
            null,
        };

        foreach (var request in requests)
        {
            var result = FieldValidator.Evaluate(request);
            var blockers = FieldValidator.EvaluateBlockers(request);
            var label = request is null
                ? "null-request"
                : $"{ValidatorCoreHelpers.FieldKeyName(request.Field)}:{result.Reasons.FirstOrDefault() ?? "none"}";
            Check.Equal(
                result.State == FieldState.Value,
                result.Value is not null,
                $"{label}: value present iff state value");
            if (result.State != FieldState.Value)
            {
                Check.Null(result.Value, $"{label}: withheld value null");
                Check.Null(result.Unit, $"{label}: withheld unit null");
                Check.Equal(true, result.RequiresHumanReview, $"{label}: withheld always review");
            }

            Check.Equal(
                blockers.State == FieldState.Value,
                blockers.Value is not null,
                $"{label}: blocker result value present iff state value");
            Check.True(
                blockers.Blockers.Count == 0 || blockers.RequiresHumanReview,
                $"{label}: any blocker requires review");
            Check.True(
                blockers.State != FieldState.Value || blockers.Blockers.Count == 0 || blockers.RequiresHumanReview,
                $"{label}: value with blocker requires review");
        }
    }

    private static void CheckAmountNormalization()
    {
        var toman = FieldValidator.Evaluate(ValueAmountRequest());
        Check.Equal(FieldState.Value, toman.State, "toman amount state");
        Check.Equal("125000000", toman.Value, "toman amount x10 integer IRR");
        Check.Equal("IRR", toman.Unit, "toman amount unit IRR");
        Check.Equal(false, toman.RequiresHumanReview, "toman amount no review");
        Check.Equal(FieldKey.Amount, toman.Field, "toman amount field echo");
        Check.True(!FieldValidator.EvaluateBlockers(ValueAmountRequest()).Blockers.Any(), "toman amount no blockers");

        var tomanResult = FieldValidator.EvaluateBlockers(ValueAmountRequest());
        Check.Equal(FieldState.Value, tomanResult.State, "toman blocker state value");
        Check.Equal("125000000", tomanResult.Value, "toman blocker value");
        Check.Equal(false, tomanResult.RequiresHumanReview, "toman blocker no review");

        var rial = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "12,500,000", unitLiteral: "ریال") }));
        Check.Equal("12500000", rial.Value, "rial amount x1");
        Check.Equal("IRR", rial.Unit, "rial amount unit IRR");

        var missingUnit = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "") }));
        Check.Equal(FieldState.Unknown, missingUnit.State, "missing unit state unknown");
        Check.Null(missingUnit.Value, "missing unit value withheld");
        var missingUnitBlockers = FieldValidator.EvaluateBlockers(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "") }));
        Check.True(missingUnitBlockers.HasBlocker(ParsingBlocker.UnreadableMandatoryField), "missing unit unreadable mandatory blocker");
        Check.True(missingUnitBlockers.RequiresHumanReview, "missing unit review required");

        var unitField = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Unit,
            new[] { Printed(FieldKey.Unit, "تومان") }));
        Check.Equal(FieldState.Value, unitField.State, "unit field state value");
        Check.Equal("TOMAN", unitField.Value, "unit field canonical toman");
        Check.Null(unitField.Unit, "unit field result unit null");
    }

    private static void CheckUnitAmbiguousBlocker()
    {
        var ambiguousAmountRequest = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال تومان") });
        var amount = FieldValidator.Evaluate(ambiguousAmountRequest);
        Check.Equal(FieldState.Uncertain, amount.State, "ambiguous unit amount state uncertain");
        Check.Null(amount.Value, "ambiguous unit amount value withheld");
        Check.Equal(true, amount.RequiresHumanReview, "ambiguous unit amount review");
        var amountBlockers = FieldValidator.EvaluateBlockers(ambiguousAmountRequest);
        Check.True(amountBlockers.HasBlocker(ParsingBlocker.UnitAmbiguous), "ambiguous unit blocker flagged");
        Check.True(amountBlockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "ambiguous unit conflict/uncertain flagged");
        Check.True(amountBlockers.RequiresHumanReview, "ambiguous unit review required");

        var conflictingUnitRequest = new FieldEvaluationRequest(
            FieldKey.Unit,
            new[]
            {
                Printed(FieldKey.Unit, "ریال"),
                Printed(FieldKey.Unit, "تومان"),
            });
        var unit = FieldValidator.Evaluate(conflictingUnitRequest);
        Check.Equal(FieldState.Conflict, unit.State, "conflicting unit field state conflict");
        Check.Null(unit.Value, "conflicting unit field value withheld");
        var unitBlockers = FieldValidator.EvaluateBlockers(conflictingUnitRequest);
        Check.True(unitBlockers.HasBlocker(ParsingBlocker.UnitAmbiguous), "conflicting unit field unit ambiguous blocker");
        Check.True(unitBlockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "conflicting unit field conflict blocker");
        Check.Equal(false, unitBlockers.RequiresHumanReview == false, "conflicting unit review required");
    }

    private static void CheckPrintedVsPrintedConflict()
    {
        var conflict = FieldValidator.Evaluate(ConflictAmountRequest());
        Check.Equal(FieldState.Conflict, conflict.State, "printed amount conflict state");
        Check.Null(conflict.Value, "printed amount conflict value withheld");
        Check.Equal(true, conflict.RequiresHumanReview, "printed amount conflict review");
        Check.True(conflict.Reasons.Contains("printed-conflict"), "printed amount conflict reason");
        var blockers = FieldValidator.EvaluateBlockers(ConflictAmountRequest());
        Check.True(blockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "printed conflict blocker");
        Check.True(blockers.RequiresHumanReview, "printed conflict review required");

        var same = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Printed(FieldKey.Amount, "۱۰۰۰", unitLiteral: "ریال"),
            }));
        Check.Equal(FieldState.Value, same.State, "printed same amount state value");
        Check.Equal("1000", same.Value, "printed same amount value");

        var genericConflict = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Status,
            new[]
            {
                Printed(FieldKey.Status, "SYNTHETIC_STATUS_A"),
                Printed(FieldKey.Status, "SYNTHETIC_STATUS_B"),
            }));
        Check.Equal(FieldState.Conflict, genericConflict.State, "printed generic conflict state");
        Check.Null(genericConflict.Value, "printed generic conflict value withheld");

        var unitMismatch = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "0", unitLiteral: "ریال"),
                Printed(FieldKey.Amount, "0", unitLiteral: "تومان"),
            }));
        Check.Equal(FieldState.Conflict, unitMismatch.State, "printed unit mismatch is conflict");
        Check.Null(unitMismatch.Value, "printed unit mismatch value withheld");
    }

    private static void CheckDigitsVsWordsConflict()
    {
        var conflict = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.AmountWords,
            new[]
            {
                Printed(FieldKey.AmountWords, "1000", kind: "digits"),
                Printed(FieldKey.AmountWords, "2000", kind: "words"),
            }));
        Check.Equal(FieldState.Conflict, conflict.State, "digits vs words conflict state");
        Check.Null(conflict.Value, "digits vs words conflict value withheld");
        Check.Equal(true, conflict.RequiresHumanReview, "digits vs words review");
        var blockers = FieldValidator.EvaluateBlockers(new FieldEvaluationRequest(
            FieldKey.AmountWords,
            new[]
            {
                Printed(FieldKey.AmountWords, "1000", kind: "digits"),
                Printed(FieldKey.AmountWords, "2000", kind: "words"),
            }));
        Check.True(blockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "digits vs words conflict blocker");

        var agree = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.AmountWords,
            new[]
            {
                Printed(FieldKey.AmountWords, "1000", kind: "digits"),
                Printed(FieldKey.AmountWords, "1000", kind: "words"),
            }));
        Check.Equal(FieldState.Value, agree.State, "digits vs words agreement state value");
        Check.Equal("1000", agree.Value, "digits vs words agreement value");

        var unknownKind = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.AmountWords,
            new[] { Printed(FieldKey.AmountWords, "1000", kind: "synthetic-unrecognized") }));
        Check.Equal(FieldState.Unknown, unknownKind.State, "unrecognized observation kind fails closed");
        Check.Null(unknownKind.Value, "unrecognized observation kind value withheld");
    }

    private static void CheckHandwritingVsPrintedConflict()
    {
        var request = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Handwriting(FieldKey.Amount, "2000", unitLiteral: "ریال"),
            });
        var conflict = FieldValidator.Evaluate(request);
        Check.Equal(FieldState.Conflict, conflict.State, "handwriting vs printed conflict state");
        Check.Null(conflict.Value, "handwriting vs printed value withheld");
        Check.Equal(true, conflict.RequiresHumanReview, "handwriting vs printed review");
        Check.True(conflict.Reasons.Contains("handwriting-conflict"), "handwriting conflict reason");
        Check.True(FieldValidator.EvaluateBlockers(request).HasBlocker(ParsingBlocker.ConflictOrUncertain), "handwriting conflict blocker");

        var matching = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Handwriting(FieldKey.Amount, "۱۰۰۰", unitLiteral: "ریال"),
            }));
        Check.Equal(FieldState.Value, matching.State, "matching handwriting state value");
        Check.Equal("1000", matching.Value, "matching handwriting value from printed");

        var handwritingOnly = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Handwriting(FieldKey.Amount, "1000", unitLiteral: "ریال") }));
        Check.Equal(FieldState.Unknown, handwritingOnly.State, "handwriting only state unknown");
        Check.Null(handwritingOnly.Value, "handwriting only value withheld");
        Check.True(handwritingOnly.Reasons.Contains("handwriting-does-not-fill-printed"), "handwriting no-fill reason");
    }

    private static void CheckQrVsPrintedConflict()
    {
        var request = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Qr(FieldKey.Amount, "2000", unitLiteral: "ریال"),
            });
        var conflict = FieldValidator.Evaluate(request);
        Check.Equal(FieldState.Conflict, conflict.State, "qr vs printed conflict state");
        Check.Null(conflict.Value, "qr vs printed value withheld");
        Check.True(conflict.Reasons.Contains("qr-conflict"), "qr conflict reason");
        Check.True(FieldValidator.EvaluateBlockers(request).HasBlocker(ParsingBlocker.ConflictOrUncertain), "qr conflict blocker");

        var matching = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Qr(FieldKey.Amount, "1000", unitLiteral: "ریال"),
            }));
        Check.Equal(FieldState.Value, matching.State, "matching qr state value");
        Check.Equal("1000", matching.Value, "matching qr value from printed");

        var qrOnly = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Qr(FieldKey.Amount, "1000", unitLiteral: "ریال") }));
        Check.Equal(FieldState.Unknown, qrOnly.State, "qr only state unknown");
        Check.Null(qrOnly.Value, "qr only value withheld");
        Check.True(qrOnly.Reasons.Contains("qr-does-not-fill-printed"), "qr no-fill reason");
    }

    private static void CheckStampColoredInkUncertain()
    {
        foreach (var overlayRequest in new[]
                 {
                     new FieldEvaluationRequest(
                         FieldKey.Amount,
                         new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال", overlay: true) }),
                     new FieldEvaluationRequest(
                         FieldKey.Tracking,
                         new[] { Printed(FieldKey.Tracking, "001234567890", overlay: true) },
                         Tracking: new TrackingRuleInputs(12, false)),
                     new FieldEvaluationRequest(
                         FieldKey.Status,
                         new[] { Printed(FieldKey.Status, "SYNTHETIC_STATUS", overlay: true) }),
                 })
        {
            var result = FieldValidator.Evaluate(overlayRequest);
            Check.Equal(FieldState.Uncertain, result.State, $"{overlayRequest.Field} stamp overlay state uncertain");
            Check.Null(result.Value, $"{overlayRequest.Field} stamp overlay value withheld");
            Check.Equal(true, result.RequiresHumanReview, $"{overlayRequest.Field} stamp overlay review");
            Check.True(result.Reasons.Contains("stamp-or-colored-ink-overlay"), $"{overlayRequest.Field} stamp reason");
            var blockers = FieldValidator.EvaluateBlockers(overlayRequest);
            Check.True(blockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), $"{overlayRequest.Field} stamp blocker");
        }
    }

    private static void CheckNonPrintedNeverFills()
    {
        foreach (var origin in new[] { ObservationOrigin.HandwritingCandidate, ObservationOrigin.Qr })
        {
            var request = new FieldEvaluationRequest(
                FieldKey.FinancialInstitution,
                new[] { new FieldObservation(FieldKey.FinancialInstitution, origin, "SYNTHETIC_VALUE") });
            var result = FieldValidator.Evaluate(request);
            Check.Equal(FieldState.Unknown, result.State, $"{origin} only state unknown");
            Check.Null(result.Value, $"{origin} only value withheld");
            Check.Equal(true, result.RequiresHumanReview, $"{origin} only review");
            var blockers = FieldValidator.EvaluateBlockers(request);
            Check.True(blockers.HasBlocker(ParsingBlocker.UnreadableMandatoryField), $"{origin} only unreadable mandatory blocker");
        }

        var generic = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Status,
            new[] { Handwriting(FieldKey.Status, "SYNTHETIC_STATUS") }));
        Check.True(generic.Reasons.Contains("handwriting-does-not-fill-printed"), "generic handwriting no-fill");
        var qrGeneric = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Status,
            new[] { Qr(FieldKey.Status, "SYNTHETIC_STATUS") }));
        Check.True(qrGeneric.Reasons.Contains("qr-does-not-fill-printed"), "generic qr no-fill");
    }

    private static void CheckTrackingVerifiedCallerOnly()
    {
        var withToken = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "ABC001234567890") },
            Tracking: new TrackingRuleInputs(12, true));
        var tokenResult = FieldValidator.Evaluate(withToken);
        Check.Equal(FieldState.Value, tokenResult.State, "verified tracking token state value");
        Check.Equal("ABC001234567890", tokenResult.Value, "verified tracking token value exact");
        Check.Equal(false, tokenResult.RequiresHumanReview, "verified tracking token no review");
        Check.True(!FieldValidator.EvaluateBlockers(withToken).Blockers.Any(), "verified tracking token no blockers");

        var digitsOnly = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "001234567890") },
            Tracking: new TrackingRuleInputs(12, false));
        var digitsResult = FieldValidator.Evaluate(digitsOnly);
        Check.Equal(FieldState.Value, digitsResult.State, "verified tracking digits state value");
        Check.Equal("001234567890", digitsResult.Value, "verified tracking leading zeros preserved");
        Check.True(!FieldValidator.EvaluateBlockers(digitsOnly).Blockers.Any(), "verified tracking digits no blockers");

        var persian = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "۱۲۳۴۵۶۷۸۹۰") },
            Tracking: new TrackingRuleInputs(10, false)));
        Check.Equal("1234567890", persian.Value, "tracking persian digits normalized by caller width");

        var mismatch = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "001234567890") },
            Tracking: new TrackingRuleInputs(8, false));
        var mismatchResult = FieldValidator.Evaluate(mismatch);
        Check.Equal(FieldState.Uncertain, mismatchResult.State, "tracking width mismatch uncertain");
        Check.Null(mismatchResult.Value, "tracking width mismatch value withheld");
        var mismatchBlockers = FieldValidator.EvaluateBlockers(mismatch);
        Check.True(mismatchBlockers.HasBlocker(ParsingBlocker.TrackingUnverified), "tracking width mismatch blocker");
        Check.True(mismatchBlockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "tracking width mismatch conflict blocker");
    }

    private static void CheckTrackingNoGuessedWidth()
    {
        foreach (var raw in new[] { "123456", "12345678", "123456789", "001234567890" })
        {
            var request = new FieldEvaluationRequest(
                FieldKey.Tracking,
                new[] { Printed(FieldKey.Tracking, raw) },
                Tracking: null);
            var result = FieldValidator.Evaluate(request);
            Check.Equal(FieldState.Uncertain, result.State, $"tracking no width '{raw}' uncertain");
            Check.Null(result.Value, $"tracking no width '{raw}' value withheld");
            Check.Equal(true, result.RequiresHumanReview, $"tracking no width '{raw}' review");
            var blockers = FieldValidator.EvaluateBlockers(request);
            Check.True(blockers.HasBlocker(ParsingBlocker.TrackingUnverified), $"tracking no width '{raw}' blocker");
        }

        var tokenUnverified = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "ABC001234567890") },
            Tracking: new TrackingRuleInputs(12, false));
        var tokenResult = FieldValidator.Evaluate(tokenUnverified);
        Check.Equal(FieldState.Uncertain, tokenResult.State, "unverified latin token uncertain");
        Check.Null(tokenResult.Value, "unverified latin token value withheld");
        Check.True(tokenResult.Reasons.Any(reason => reason.Contains("latin-token-not-verified", StringComparison.Ordinal)), "unverified latin token reason");
        Check.True(FieldValidator.EvaluateBlockers(tokenUnverified).HasBlocker(ParsingBlocker.TrackingUnverified), "unverified latin token blocker");

        var unreadable = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "0012?4567") },
            Tracking: new TrackingRuleInputs(8, false));
        var unreadableResult = FieldValidator.Evaluate(unreadable);
        Check.Equal(FieldState.Unknown, unreadableResult.State, "unreadable tracking state unknown");
        Check.Null(unreadableResult.Value, "unreadable tracking value withheld");
        var unreadableBlockers = FieldValidator.EvaluateBlockers(unreadable);
        Check.True(unreadableBlockers.HasBlocker(ParsingBlocker.UnreadableMandatoryField), "unreadable tracking mandatory blocker");
        Check.True(unreadableBlockers.HasBlocker(ParsingBlocker.TrackingUnverified), "unreadable tracking unverified blocker");

        var invalidWidth = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Printed(FieldKey.Tracking, "123456") },
            Tracking: new TrackingRuleInputs(0, false)));
        Check.Equal(FieldState.Uncertain, invalidWidth.State, "invalid tracking width uncertain");
        Check.Null(invalidWidth.Value, "invalid tracking width value withheld");
    }

    private static void CheckTrackingConflicts()
    {
        var printedConflict = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[]
            {
                Printed(FieldKey.Tracking, "001234567890"),
                Printed(FieldKey.Tracking, "009876543210"),
            },
            Tracking: new TrackingRuleInputs(12, false));
        var conflict = FieldValidator.Evaluate(printedConflict);
        Check.Equal(FieldState.Conflict, conflict.State, "tracking printed conflict state");
        Check.Null(conflict.Value, "tracking printed conflict value withheld");
        var conflictBlockers = FieldValidator.EvaluateBlockers(printedConflict);
        Check.True(conflictBlockers.HasBlocker(ParsingBlocker.ConflictOrUncertain), "tracking printed conflict blocker");
        Check.True(conflictBlockers.HasBlocker(ParsingBlocker.TrackingUnverified), "tracking conflict unverified blocker");

        var handwritingConflict = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[]
            {
                Printed(FieldKey.Tracking, "001234567890"),
                Handwriting(FieldKey.Tracking, "009876543210"),
            },
            Tracking: new TrackingRuleInputs(12, false));
        var handwritingResult = FieldValidator.Evaluate(handwritingConflict);
        Check.Equal(FieldState.Conflict, handwritingResult.State, "tracking handwriting conflict state");
        Check.Null(handwritingResult.Value, "tracking handwriting conflict value withheld");

        var qrConflict = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[]
            {
                Printed(FieldKey.Tracking, "001234567890"),
                Qr(FieldKey.Tracking, "009876543210"),
            },
            Tracking: new TrackingRuleInputs(12, false));
        var qrResult = FieldValidator.Evaluate(qrConflict);
        Check.Equal(FieldState.Conflict, qrResult.State, "tracking qr conflict state");
        Check.Null(qrResult.Value, "tracking qr conflict value withheld");

        var matching = FieldValidator.Evaluate(new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[]
            {
                Printed(FieldKey.Tracking, "001234567890"),
                Handwriting(FieldKey.Tracking, "001234567890"),
            },
            Tracking: new TrackingRuleInputs(12, false)));
        Check.Equal(FieldState.Value, matching.State, "matching tracking handwriting state value");
        Check.Equal("001234567890", matching.Value, "matching tracking value");

        var nonPrintedOnly = new FieldEvaluationRequest(
            FieldKey.Tracking,
            new[] { Handwriting(FieldKey.Tracking, "001234567890") },
            Tracking: new TrackingRuleInputs(12, false));
        var nonPrintedResult = FieldValidator.Evaluate(nonPrintedOnly);
        Check.Equal(FieldState.Unknown, nonPrintedResult.State, "tracking nonprinted only state unknown");
        Check.Null(nonPrintedResult.Value, "tracking nonprinted only value withheld");
        Check.True(nonPrintedResult.Reasons.Contains("handwriting-does-not-fill-printed"), "tracking nonprinted no-fill reason");
        Check.True(FieldValidator.EvaluateBlockers(nonPrintedOnly).HasBlocker(ParsingBlocker.TrackingUnverified), "tracking nonprinted unverified blocker");
    }

    private static void CheckFormSupport()
    {
        var listed = new FieldEvaluationRequest(
            FieldKey.Form,
            new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") },
            FormSupport: new FormSupportInputs(true, true));
        var listedResult = FieldValidator.Evaluate(listed);
        Check.Equal(FieldState.Value, listedResult.State, "listed form state value");
        Check.Equal("SYNTHETIC_FORM_A", listedResult.Value, "listed form value preserved");
        var listedBlockers = FieldValidator.EvaluateBlockers(listed);
        Check.True(listedBlockers.Blockers.Count == 0, "listed form no blockers");
        Check.Equal(false, listedBlockers.RequiresHumanReview, "listed form no review");

        foreach (var support in new FormSupportInputs?[]
                 {
                     null,
                     new FormSupportInputs(false, true),
                     new FormSupportInputs(true, false),
                 })
        {
            var request = new FieldEvaluationRequest(
                FieldKey.Form,
                new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") },
                FormSupport: support);
            var blockers = FieldValidator.EvaluateBlockers(request);
            Check.True(blockers.HasBlocker(ParsingBlocker.UnsupportedOrUnlistedForm), $"form support {support} unlisted blocker");
            Check.Equal(true, blockers.RequiresHumanReview, $"form support {support} review required");
        }

        var formKind = new FieldEvaluationRequest(
            FieldKey.FormKind,
            new[] { Printed(FieldKey.FormKind, "SYNTHETIC_KIND_A") },
            FormSupport: new FormSupportInputs(true, true));
        Check.True(!FieldValidator.EvaluateBlockers(formKind).Blockers.Any(), "listed formKind no blockers");
        var formKindUnsupported = new FieldEvaluationRequest(
            FieldKey.FormKind,
            new[] { Printed(FieldKey.FormKind, "SYNTHETIC_KIND_A") },
            FormSupport: null);
        Check.True(FieldValidator.EvaluateBlockers(formKindUnsupported).HasBlocker(ParsingBlocker.UnsupportedOrUnlistedForm), "unlisted formKind blocker");
    }

    private static void CheckUnreadableMandatory()
    {
        var unreadableAmount = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "12?34", unitLiteral: "ریال") });
        var amountResult = FieldValidator.Evaluate(unreadableAmount);
        Check.Equal(FieldState.Unknown, amountResult.State, "unreadable amount state unknown");
        Check.Null(amountResult.Value, "unreadable amount value withheld");
        Check.True(FieldValidator.EvaluateBlockers(unreadableAmount).HasBlocker(ParsingBlocker.UnreadableMandatoryField), "unreadable amount mandatory blocker");

        var unreadableGeneric = new FieldEvaluationRequest(
            FieldKey.Status,
            new[] { Printed(FieldKey.Status, "SYNTHETIC\uFFFDSTATUS") });
        var genericResult = FieldValidator.Evaluate(unreadableGeneric);
        Check.Equal(FieldState.Unknown, genericResult.State, "unreadable generic state unknown");
        Check.Null(genericResult.Value, "unreadable generic value withheld");
        Check.True(FieldValidator.EvaluateBlockers(unreadableGeneric).HasBlocker(ParsingBlocker.UnreadableMandatoryField), "unreadable generic mandatory blocker");

        var emptyObservations = new FieldEvaluationRequest(FieldKey.Amount, Array.Empty<FieldObservation>());
        Check.Equal(FieldState.Unknown, FieldValidator.Evaluate(emptyObservations).State, "empty observations unknown");
        Check.True(FieldValidator.EvaluateBlockers(emptyObservations).HasBlocker(ParsingBlocker.UnreadableMandatoryField), "empty observations blocker");

        var missingRequest = FieldValidator.Evaluate(null);
        Check.Equal(FieldState.Unknown, missingRequest.State, "null request unknown");
        Check.Null(missingRequest.Value, "null request value withheld");
        Check.True(FieldValidator.EvaluateBlockers(null).HasBlocker(ParsingBlocker.UnreadableMandatoryField), "null request blocker");

        var invalidKey = new FieldEvaluationRequest((FieldKey)999, new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال") });
        Check.Equal(FieldState.Unknown, FieldValidator.Evaluate(invalidKey).State, "invalid field key unknown");
        Check.True(FieldValidator.EvaluateBlockers(invalidKey).HasBlocker(ParsingBlocker.UnreadableMandatoryField), "invalid field key blocker");

        var mismatchedObservation = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Status, "SYNTHETIC_STATUS") });
        Check.Equal(FieldState.Unknown, FieldValidator.Evaluate(mismatchedObservation).State, "observation field mismatch unknown");
        Check.Null(FieldValidator.Evaluate(mismatchedObservation).Value, "observation field mismatch value withheld");
    }

    private static void CheckUnknownStaysReview()
    {
        var withheldRequests = new[]
        {
            ConflictAmountRequest(),
            new FieldEvaluationRequest(FieldKey.Amount, new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال تومان") }),
            new FieldEvaluationRequest(FieldKey.Amount, new[] { Printed(FieldKey.Amount, "12?34", unitLiteral: "ریال") }),
            new FieldEvaluationRequest(FieldKey.Tracking, new[] { Printed(FieldKey.Tracking, "001234567890") }, Tracking: null),
            new FieldEvaluationRequest(FieldKey.Status, new[] { Handwriting(FieldKey.Status, "SYNTHETIC_STATUS") }),
        };
        foreach (var request in withheldRequests)
        {
            var result = FieldValidator.Evaluate(request);
            var blockers = FieldValidator.EvaluateBlockers(request);
            Check.True(result.State != FieldState.Value, "withheld state never value");
            Check.Null(result.Value, "withheld value null");
            Check.Equal(true, result.RequiresHumanReview, "withheld result review");
            Check.Equal(true, blockers.RequiresHumanReview, "withheld blockers result review");
            Check.True(blockers.Blockers.Count > 0, "withheld request has blocker");
        }

        var valueNoBlocker = new FieldEvaluationRequest(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "1000", unitLiteral: "ریال") });
        Check.Equal(false, FieldValidator.Evaluate(valueNoBlocker).RequiresHumanReview, "clean value no review");
        Check.Equal(false, FieldValidator.EvaluateBlockers(valueNoBlocker).RequiresHumanReview, "clean value no blockers review");

        var valueWithBlocker = new FieldEvaluationRequest(
            FieldKey.Form,
            new[] { Printed(FieldKey.Form, "SYNTHETIC_FORM_A") },
            FormSupport: null);
        Check.Equal(FieldState.Value, FieldValidator.Evaluate(valueWithBlocker).State, "form value state value");
        Check.Equal(true, FieldValidator.EvaluateBlockers(valueWithBlocker).RequiresHumanReview, "form blocker still review");
    }

    private static void CheckEngineBlockersOutOfScope()
    {
        var names = Enum.GetNames<ParsingBlocker>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Check.Equal(
            "ConflictOrUncertain,TrackingUnverified,UnitAmbiguous,UnreadableMandatoryField,UnsupportedOrUnlistedForm",
            string.Join(",", names),
            "exact parsing-derived blocker surface");

        var forbidden = new Regex("(?i)(duplicate|checkpaymentmatch|check_match|timing|18:00|cutoff|unavailable|timeout|association|service)", RegexOptions.Compiled);
        foreach (var name in names)
        {
            Check.True(!forbidden.IsMatch(name), $"engine-level blocker leaked into enum: {name}");
        }

        var source = StripComments(File.ReadAllText(Path.Combine(FindRepoRoot(), "ocr-service", "src", "Parsing", "Validators.cs"), Encoding.UTF8));
        Check.True(!forbidden.IsMatch(source), "validator source contains no engine-level blocker identifiers");
        Check.DoesNotContain(source, "CheckPaymentMatch", "no CheckPaymentMatch in validator source");
    }

    private static void CheckContractJsonChildProcess(string repoRoot)
    {
        var processPath = Environment.ProcessPath;
        Check.True(!string.IsNullOrEmpty(processPath), "standalone executable path available");
        var child = RunProcess(processPath!, new[] { "--emit-contract-json" }, repoRoot, 60);
        Check.Equal(0, child.ExitCode, $"contract child exit code; stderr={child.Stderr}");
        Check.Equal(string.Empty, child.Stderr.Trim(), "contract child stderr empty");

        var document = JsonNode.Parse(child.Stdout) as JsonObject ?? throw new CheckFailure("contract child output is not a JSON object");
        Check.Equal("ocr-validator-core-contract-probe-v1", Str(document["schema"]), "contract probe schema");
        Check.Equal(true, Bool(document["syntheticOnly"]), "contract probe syntheticOnly");

        var cases = document["cases"] as JsonArray ?? throw new CheckFailure("cases array missing");
        Check.Equal(9, cases.Count, "contract probe case count");
        var byName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var node in cases)
        {
            var item = node as JsonObject ?? throw new CheckFailure("case item not object");
            var name = Str(item["name"]) ?? throw new CheckFailure("case name missing");
            byName[name] = item;
            var state = Str(item["state"]) ?? throw new CheckFailure("case state missing");
            Check.Matches(ContractStatePattern, state, $"case {name} contract state");
            var value = Str(item["value"]);
            var unit = Str(item["unit"]);
            var reviewRequired = Bool(item["review_required"]);
            var blockerReview = Bool(item["blocker_review_required"]);
            var blockers = item["blockers"] as JsonArray ?? throw new CheckFailure($"case {name} blockers missing");
            if (state == "value")
            {
                Check.NotNull(value, $"case {name} value present when state value");
                Check.Equal(false, reviewRequired, $"case {name} value no review");
            }
            else
            {
                Check.Null(value, $"case {name} value withheld when state {state}");
                Check.Null(unit, $"case {name} unit withheld when state {state}");
                Check.Equal(true, reviewRequired, $"case {name} review required when withheld");
            }

            if (unit is not null)
            {
                Check.Equal("IRR", unit, $"case {name} unit only IRR");
            }

            if (blockers.Count > 0)
            {
                Check.Equal(true, blockerReview, $"case {name} blockers require review");
            }

            foreach (var blockerNode in blockers)
            {
                var blockerName = blockerNode?.GetValue<string>() ?? throw new CheckFailure($"case {name} blocker name missing");
                Check.True(ExpectedBlockers.Contains(blockerName, StringComparer.Ordinal), $"case {name} blocker name '{blockerName}' recognized");
            }
        }

        var amountValue = byName["amount-toman-value"];
        Check.Equal("value", Str(amountValue["state"]), "probe amount value state");
        Check.Equal("125000000", Str(amountValue["value"]), "probe amount value");
        Check.Equal("IRR", Str(amountValue["unit"]), "probe amount unit");
        var conflict = byName["amount-printed-conflict"];
        Check.Equal("conflict", Str(conflict["state"]), "probe conflict state");
        Check.Null(conflict["value"], "probe conflict value withheld");
        Check.True((conflict["reasons"] as JsonArray)!.Any(node => Str(node) == "printed-conflict"), "probe conflict reason");
        var ambiguous = byName["amount-unit-ambiguous"];
        Check.Equal("uncertain", Str(ambiguous["state"]), "probe unit ambiguous state");
        Check.True((ambiguous["blockers"] as JsonArray)!.Any(node => Str(node) == "unit-ambiguous"), "probe unit ambiguous blocker");
        var stamp = byName["amount-stamp-uncertain"];
        Check.Equal("uncertain", Str(stamp["state"]), "probe stamp state");
        Check.Null(stamp["value"], "probe stamp value withheld");
        var unreadable = byName["amount-unreadable"];
        Check.Equal("unknown", Str(unreadable["state"]), "probe unreadable state");
        Check.True((unreadable["blockers"] as JsonArray)!.Any(node => Str(node) == "unreadable-mandatory-field"), "probe unreadable blocker");
        var trackingVerified = byName["tracking-verified"];
        Check.Equal("value", Str(trackingVerified["state"]), "probe verified tracking state");
        Check.Equal("ABC001234567890", Str(trackingVerified["value"]), "probe verified tracking value");
        var trackingUnverified = byName["tracking-unverified-no-width"];
        Check.Equal("uncertain", Str(trackingUnverified["state"]), "probe unverified tracking state");
        Check.Null(trackingUnverified["value"], "probe unverified tracking value withheld");
        Check.True((trackingUnverified["blockers"] as JsonArray)!.Any(node => Str(node) == "tracking-unverified"), "probe tracking unverified blocker");
        var formUnlisted = byName["form-unlisted"];
        Check.Equal("value", Str(formUnlisted["state"]), "probe unlisted form value state");
        Check.Equal(true, Bool(formUnlisted["blocker_review_required"]), "probe unlisted form blocker review");
        Check.True((formUnlisted["blockers"] as JsonArray)!.Any(node => Str(node) == "unsupported-or-unlisted-form"), "probe form blocker");
        var handwrittenOnly = byName["generic-handwriting-only"];
        Check.Equal("unknown", Str(handwrittenOnly["state"]), "probe handwriting only state");
        Check.Null(handwrittenOnly["value"], "probe handwriting only value withheld");

        AssertNoForbiddenJsonNames(document);
    }

    private static void CheckSyntheticSafety(string repoRoot)
    {
        var sourcePath = Path.Combine(repoRoot, "ocr-service", "src", "Parsing", "Validators.cs");
        Check.True(File.Exists(sourcePath), "owned validator source exists");
        var source = File.ReadAllText(sourcePath, Encoding.UTF8);
        var code = StripComments(source);
        Check.True(code.Length > 0, "validator source contains code");

        var bankNames = new Regex(
            "\\b(mellat|melli|saderat|tejarat|saman|parsian|pasargad|refah|keshavarzi|blubank|sepah|ayandeh|sina|karafarin|enbank|postbank|bmi)\\b|بانک|ملی|ملت|صادرات|تجارت|سامان|پاسارگاد|رفاه|کشاورزی|بلوبانک|سپه|آینده|سینا|کارآفرین|پارسیان|پست بانک|قرض الحسنه|دلار|یورو",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        Check.True(!bankNames.IsMatch(code), "validator source has no bank-specific labels or names");

        var capabilityNames = new Regex(
            "(?i)(auto[-_]?approv\\w*|auto[-_]?pass\\w*|threshold\\w*|confidence\\w*|approv\\w*|eligible\\w*)",
            RegexOptions.Compiled);
        Check.True(!capabilityNames.IsMatch(code), "validator source has no threshold/approval/auto-pass identifiers");

        var ioNetwork = new Regex(
            "System\\.Net|System\\.IO|HttpClient|WebClient|Socket|Dns\\b|Process\\b|File\\.|Directory\\.|Console\\.|Environment\\.",
            RegexOptions.Compiled);
        Check.True(!ioNetwork.IsMatch(code), "validator source performs no I/O, process or network access");

        var secretLike = new Regex("[0-9a-fA-F]{64}|Bearer|password|secret|C:\\\\\\\\|/home/|Users/", RegexOptions.Compiled);
        Check.True(!secretLike.IsMatch(code), "validator source has no secret-like literal or private path");

        var assembly = typeof(FieldValidator).Assembly;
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

        var validator = typeof(FieldValidator);
        Check.Equal(0, validator.GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Length, "no static threshold property");
        Check.Equal(0, validator.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Length, "no static threshold field");
        var methods = validator.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Check.Equal("Evaluate,EvaluateBlockers", string.Join(",", methods), "exact public validator surface");

        Check.Equal("value", FieldState.Value.ToContractString(), "contract state value string");
        Check.Equal("unknown", FieldState.Unknown.ToContractString(), "contract state unknown string");
        Check.Equal("conflict", FieldState.Conflict.ToContractString(), "contract state conflict string");
        Check.Equal("uncertain", FieldState.Uncertain.ToContractString(), "contract state uncertain string");

        var keyNames = Enum.GetValues<FieldKey>()
            .Select(ValidatorCoreHelpers.FieldKeyName)
            .ToArray();
        Check.Equal(19, keyNames.Length, "all v2 field keys mapped");
        foreach (var expected in new[]
                 {
                     "amount", "amountWords", "fee", "unit", "bank", "status", "date", "time", "tracking",
                     "reference", "transaction", "form", "request", "formKind", "depositor", "accountOwner",
                     "clerk", "destination", "template",
                 })
        {
            Check.True(keyNames.Contains(expected, StringComparer.Ordinal), $"v2 field key mapped: {expected}");
        }

        var testSourcePath = SourceFilePath();
        Check.True(File.Exists(testSourcePath), "standalone E2E source exists");
        var testSource = File.ReadAllText(testSourcePath, Encoding.UTF8);
        Check.True(!testSource.Contains("using System." + "Net", StringComparison.Ordinal), "E2E makes no HTTP calls");
        Check.True(!testSource.Contains("new Http" + "Client", StringComparison.Ordinal), "E2E makes no HTTP calls");
        Check.True(!testSource.Contains("using Npg" + "sql", StringComparison.Ordinal), "E2E uses no database");
        Check.True(!testSource.Contains("goldsettle." + "local.json", StringComparison.Ordinal), "E2E reads no private config");
    }

    private static FieldEvaluationRequest ValueAmountRequest() =>
        new(
            FieldKey.Amount,
            new[] { Printed(FieldKey.Amount, "۱۲٬۵۰۰٬۰۰۰", unitLiteral: "تومان") });

    private static FieldEvaluationRequest ConflictAmountRequest() =>
        new(
            FieldKey.Amount,
            new[]
            {
                Printed(FieldKey.Amount, "1000", unitLiteral: "ریال"),
                Printed(FieldKey.Amount, "2000", unitLiteral: "ریال"),
            });

    private static FieldObservation Printed(
        FieldKey field,
        string raw,
        string? kind = null,
        string? unitLiteral = null,
        bool overlay = false) =>
        new(field, ObservationOrigin.Printed, raw, kind, unitLiteral, overlay);

    private static FieldObservation Handwriting(FieldKey field, string raw, string? unitLiteral = null) =>
        new(field, ObservationOrigin.HandwritingCandidate, raw, null, unitLiteral);

    private static FieldObservation Qr(FieldKey field, string raw, string? unitLiteral = null) =>
        new(field, ObservationOrigin.Qr, raw, null, unitLiteral);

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
