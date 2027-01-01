using System.Text;

namespace GoldSettle.Ocr.Parsing;

/// <summary>
/// Caller-supplied physical origin of one field observation (generic, bank-agnostic).
/// Non-printed origins are never eligible to fill a missing printed value.
/// </summary>
public enum ObservationOrigin
{
    Printed,
    HandwritingCandidate,
    Qr,
}

/// <summary>
/// Generic field keys frozen by the receipt-reading-v2 field schema. Names stay label-free; the
/// canonical contract string mapping lives in <see cref="ValidatorCoreHelpers.FieldKeyName"/>.
/// </summary>
public enum FieldKey
{
    Amount,
    AmountWords,
    Fee,
    Unit,
    FinancialInstitution,
    Status,
    Date,
    Time,
    Tracking,
    Reference,
    Transaction,
    Form,
    Request,
    FormKind,
    Depositor,
    AccountOwner,
    Clerk,
    Destination,
    DocumentForm,
}

/// <summary>
/// One caller-supplied, already-extracted observation of a field. This validator never reads an image,
/// opens/executes QR data, guesses labels, widths, units or form identity, or performs I/O.
/// For <see cref="FieldKey.Amount"/> and <see cref="FieldKey.Fee"/>, <see cref="UnitLiteral"/> is the
/// caller-supplied raw unit evidence for that observation (never inferred).
/// </summary>
public sealed record FieldObservation(
    FieldKey Field,
    ObservationOrigin Origin,
    string? RawLiteral,
    string? Kind = null,
    string? UnitLiteral = null,
    bool OverlaidByStampOrColoredInk = false);

/// <summary>
/// Caller-supplied rule-derived tracking inputs, matching the OCR-10A
/// <see cref="FieldNormalizer.ParseTracking"/> argument shape. No width is ever guessed here.
/// </summary>
public sealed record TrackingRuleInputs(int? VerifiedWidthFromRule, bool LatinTokenVerified);

/// <summary>Caller-supplied, already-classified form support boundary. No identity is inferred here.</summary>
public sealed record FormSupportInputs(bool FormListedByCaller, bool? FormKindSupportedByCaller = null);

public sealed record FieldEvaluationRequest(
    FieldKey Field,
    IReadOnlyList<FieldObservation>? Observations,
    TrackingRuleInputs? Tracking = null,
    FormSupportInputs? FormSupport = null);

/// <summary>
/// One fail-closed field result. <see cref="Value"/> is non-null only when <see cref="State"/> is
/// <see cref="FieldState.Value"/>; <see cref="Unit"/> is only IRR and only for normalized amount/fee values.
/// </summary>
public sealed record FieldEvaluationResult(
    FieldKey? Field,
    FieldState State,
    string? Value,
    string? Unit,
    bool RequiresHumanReview,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Hard review blockers derived strictly from parsing/validation of a supplied field request.
/// Engine-level conditions (duplicate payment, CheckPaymentMatch, 18:00 timing, service unavailability,
/// association ambiguity) are intentionally out of scope and are owned by D13/OCR-12.
/// </summary>
public enum ParsingBlocker
{
    UnreadableMandatoryField,
    ConflictOrUncertain,
    UnsupportedOrUnlistedForm,
    TrackingUnverified,
    UnitAmbiguous,
}

/// <summary>All parsing-derived blockers for a request/result; never an approval or eligibility decision.</summary>
public sealed record ParsingBlockerResult(
    IReadOnlyList<ParsingBlocker> Blockers,
    bool RequiresHumanReview,
    FieldState State,
    string? Value,
    string? Reason)
{
    public bool HasBlocker(ParsingBlocker blocker) => Blockers.Contains(blocker);
}

/// <summary>
/// Bank-agnostic fail-closed field validator core (OCR-10B1). Evidence only: no bank names, labels, templates,
/// widths, thresholds, confidence policy, auto-pass or payment decision is produced here. Every withheld state
/// carries a null value and requires human review; a value state never marks review required by itself.
/// </summary>
public static class FieldValidator
{
    private static readonly string[] KnownObservationKinds = { "digits", "words" };

    /// <summary>
    /// Evaluates one field from caller-supplied observations using generic, bank-agnostic normalizers only.
    /// No approved tracking width is supplied implicitly: callers pass <see cref="TrackingRuleInputs"/> explicitly,
    /// and an absent rule input means unverified (value withheld, review required).
    /// </summary>
    public static FieldEvaluationResult Evaluate(FieldEvaluationRequest? request)
    {
        if (request is null)
        {
            return Withheld(null, FieldState.Unknown, "field-missing");
        }

        if (!IsKnownField(request.Field))
        {
            return Withheld(request.Field, FieldState.Unknown, "field-key-unrecognized");
        }

        var observations = request.Observations ?? Array.Empty<FieldObservation>();
        if (observations.Any(observation => observation is null))
        {
            return Withheld(request.Field, FieldState.Unknown, "observation-missing");
        }

        foreach (var observation in observations)
        {
            if (observation.Field != request.Field)
            {
                return Withheld(request.Field, FieldState.Unknown, "observation-field-mismatch");
            }

            if (!IsKnownOrigin(observation.Origin))
            {
                return Withheld(request.Field, FieldState.Unknown, "observation-origin-unrecognized");
            }
        }

        if (request.Field == FieldKey.Tracking)
        {
            return EvaluateTracking(request, observations);
        }

        if (observations.Any(observation => observation.OverlaidByStampOrColoredInk))
        {
            return Summarize(request.Field, FieldState.Uncertain, null, null, new[] { "stamp-or-colored-ink-overlay" });
        }

        var evaluated = observations
            .Select(observation => (Observation: observation, Evaluation: EvaluateGenericObservation(request.Field, observation)))
            .ToArray();
        var reasons = new List<string>();
        reasons.AddRange(CollectNonValueReasons(evaluated));

        var printed = evaluated.Where(item => item.Observation.Origin == ObservationOrigin.Printed).ToArray();
        if (printed.Length == 0)
        {
            reasons.Add("no-printed-evidence");
            if (evaluated.Any(item => item.Observation.Origin == ObservationOrigin.HandwritingCandidate))
            {
                reasons.Add("handwriting-does-not-fill-printed");
            }

            if (evaluated.Any(item => item.Observation.Origin == ObservationOrigin.Qr))
            {
                reasons.Add("qr-does-not-fill-printed");
            }

            return Summarize(request.Field, FieldState.Unknown, null, null, reasons);
        }

        if (printed.Any(item => item.Evaluation.State == FieldState.Conflict))
        {
            reasons.Add("printed-conflict");
            return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
        }

        if (printed.Any(item => item.Evaluation.State == FieldState.Uncertain))
        {
            reasons.Add("printed-uncertain");
            return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
        }

        if (printed.Any(item => item.Evaluation.State != FieldState.Value || string.IsNullOrEmpty(item.Evaluation.Value)))
        {
            reasons.Add("printed-unreadable");
            return Summarize(request.Field, FieldState.Unknown, null, null, reasons);
        }

        var printedValue = printed[0].Evaluation.Value!;
        var printedSourceUnit = printed[0].Evaluation.SourceUnit;
        if (printed.Any(item => !SameValue(item.Evaluation, printedValue, printedSourceUnit)))
        {
            reasons.Add("printed-conflict");
            return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
        }

        var handwriting = evaluated.Where(item => item.Observation.Origin == ObservationOrigin.HandwritingCandidate).ToArray();
        if (handwriting.Length > 0)
        {
            if (handwriting.Any(item => item.Evaluation.State == FieldState.Conflict))
            {
                reasons.Add("handwriting-conflict");
                return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
            }

            if (handwriting.Any(item => item.Evaluation.State != FieldState.Value || string.IsNullOrEmpty(item.Evaluation.Value)))
            {
                reasons.Add("handwriting-unreadable");
                return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
            }

            if (handwriting.Any(item => !SameValue(item.Evaluation, printedValue, printedSourceUnit)))
            {
                reasons.Add("handwriting-conflict");
                return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
            }
        }

        var qr = evaluated.Where(item => item.Observation.Origin == ObservationOrigin.Qr).ToArray();
        if (qr.Length > 0)
        {
            if (qr.Any(item => item.Evaluation.State == FieldState.Conflict))
            {
                reasons.Add("qr-conflict");
                return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
            }

            if (qr.Any(item => item.Evaluation.State != FieldState.Value || string.IsNullOrEmpty(item.Evaluation.Value)))
            {
                reasons.Add("qr-unreadable");
                return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
            }

            if (qr.Any(item => !SameValue(item.Evaluation, printedValue, printedSourceUnit)))
            {
                reasons.Add("qr-conflict");
                return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
            }
        }

        return Summarize(request.Field, FieldState.Value, printedValue, printed[0].Evaluation.Unit, reasons);
    }

    /// <summary>
    /// Derives parsing-only hard blockers from the request and its field result. Never returns an approval or
    /// auto-pass decision; any withheld state or any listed parsing condition forces manual review.
    /// </summary>
    public static ParsingBlockerResult EvaluateBlockers(FieldEvaluationRequest? request)
    {
        var result = Evaluate(request);
        var blockers = new List<ParsingBlocker>();

        if (result.State == FieldState.Unknown)
        {
            blockers.Add(ParsingBlocker.UnreadableMandatoryField);
        }

        if (result.State is FieldState.Conflict or FieldState.Uncertain)
        {
            blockers.Add(ParsingBlocker.ConflictOrUncertain);
        }

        if (request is not null && IsKnownField(request.Field))
        {
            if (request.Field is FieldKey.Form or FieldKey.FormKind)
            {
                var formSupport = request.FormSupport;
                if (formSupport is null
                    || !formSupport.FormListedByCaller
                    || formSupport.FormKindSupportedByCaller == false)
                {
                    blockers.Add(ParsingBlocker.UnsupportedOrUnlistedForm);
                }
            }

            if (request.Field == FieldKey.Tracking)
            {
                var trackingVerified = IsTrackingVerified(request) && result.State == FieldState.Value;
                if (!trackingVerified)
                {
                    blockers.Add(ParsingBlocker.TrackingUnverified);
                }
            }

            if (request.Field is FieldKey.Amount or FieldKey.Fee or FieldKey.Unit && HasAmbiguousUnit(request))
            {
                blockers.Add(ParsingBlocker.UnitAmbiguous);
            }
        }

        var distinct = blockers
            .Distinct()
            .OrderBy(blocker => (int)blocker)
            .ToArray();
        return new ParsingBlockerResult(
            distinct,
            result.RequiresHumanReview || distinct.Length > 0,
            result.State,
            result.Value,
            result.Reasons.Count == 0 ? null : string.Join("|", result.Reasons));
    }

    private static FieldEvaluationResult EvaluateTracking(
        FieldEvaluationRequest request,
        IReadOnlyList<FieldObservation> observations)
    {
        if (observations.Any(observation => observation.OverlaidByStampOrColoredInk))
        {
            return Summarize(request.Field, FieldState.Uncertain, null, null, new[] { "stamp-or-colored-ink-overlay" });
        }

        var reasons = new List<string>();
        var printed = observations.Where(observation => observation.Origin == ObservationOrigin.Printed).ToArray();
        if (printed.Length == 0)
        {
            reasons.Add("no-printed-evidence");
            if (observations.Any(observation => observation.Origin == ObservationOrigin.HandwritingCandidate))
            {
                reasons.Add("handwriting-does-not-fill-printed");
            }

            if (observations.Any(observation => observation.Origin == ObservationOrigin.Qr))
            {
                reasons.Add("qr-does-not-fill-printed");
            }

            return Summarize(request.Field, FieldState.Unknown, null, null, reasons);
        }

        var rule = request.Tracking;
        var parsed = printed
            .Select(observation => FieldNormalizer.ParseTracking(
                observation.RawLiteral,
                rule?.VerifiedWidthFromRule,
                rule?.LatinTokenVerified ?? false))
            .ToArray();

        foreach (var item in parsed)
        {
            if (item.State != FieldState.Value || item.Verification != TrackingVerification.Verified)
            {
                reasons.Add("printed:" + item.Reason);
            }
        }

        if (parsed.Any(item => item.State == FieldState.Unknown))
        {
            reasons.Add("printed-unreadable");
            return Summarize(request.Field, FieldState.Unknown, null, null, reasons);
        }

        if (parsed.Any(item => item.State != FieldState.Value || item.Verification != TrackingVerification.Verified || item.Value is null))
        {
            return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
        }

        var printedValue = parsed[0].Value!;
        if (parsed.Any(item => !string.Equals(item.Value, printedValue, StringComparison.Ordinal)))
        {
            reasons.Add("printed-conflict");
            return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
        }

        var handwriting = observations.Where(observation => observation.Origin == ObservationOrigin.HandwritingCandidate).ToArray();
        if (handwriting.Length > 0)
        {
            foreach (var observation in handwriting)
            {
                var digits = FieldNormalizer.NormalizeDigits(observation.RawLiteral);
                if (digits.State != FieldState.Value || digits.AsciiDigits is null)
                {
                    reasons.Add("handwriting-unreadable");
                    return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
                }

                if (!string.Equals(digits.AsciiDigits, printedValue, StringComparison.Ordinal))
                {
                    reasons.Add("handwriting-conflict");
                    return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
                }
            }
        }

        var qr = observations.Where(observation => observation.Origin == ObservationOrigin.Qr).ToArray();
        if (qr.Length > 0)
        {
            foreach (var observation in qr)
            {
                var digits = FieldNormalizer.NormalizeDigits(observation.RawLiteral);
                if (digits.State != FieldState.Value || digits.AsciiDigits is null)
                {
                    reasons.Add("qr-unreadable");
                    return Summarize(request.Field, FieldState.Uncertain, null, null, reasons);
                }

                if (!string.Equals(digits.AsciiDigits, printedValue, StringComparison.Ordinal))
                {
                    reasons.Add("qr-conflict");
                    return Summarize(request.Field, FieldState.Conflict, null, null, reasons);
                }
            }
        }

        reasons.Add(parsed[0].Reason);
        return Summarize(request.Field, FieldState.Value, printedValue, null, reasons);
    }

    private static bool IsTrackingVerified(FieldEvaluationRequest request)
    {
        var observations = request.Observations ?? Array.Empty<FieldObservation>();
        var printed = observations.Where(observation => observation.Origin == ObservationOrigin.Printed).ToArray();
        if (request.Tracking is null || printed.Length == 0)
        {
            return false;
        }

        foreach (var observation in printed)
        {
            var parsed = FieldNormalizer.ParseTracking(
                observation.RawLiteral,
                request.Tracking.VerifiedWidthFromRule,
                request.Tracking.LatinTokenVerified);
            if (parsed.Verification != TrackingVerification.Verified || parsed.State != FieldState.Value || parsed.Value is null)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasAmbiguousUnit(FieldEvaluationRequest request)
    {
        var observations = request.Observations ?? Array.Empty<FieldObservation>();
        var units = new HashSet<CurrencyUnit>();
        foreach (var observation in observations.Where(item => item.Origin == ObservationOrigin.Printed))
        {
            var unitText = request.Field switch
            {
                FieldKey.Amount or FieldKey.Fee => observation.UnitLiteral,
                FieldKey.Unit => observation.RawLiteral,
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(unitText))
            {
                continue;
            }

            var parsed = FieldNormalizer.NormalizeMoney("0", unitText);
            if (parsed.UnitState == FieldState.Uncertain)
            {
                return true;
            }

            if (parsed.UnitState == FieldState.Value && parsed.Unit is not null)
            {
                units.Add(parsed.Unit.Value);
            }
        }

        return units.Count > 1;
    }

    private sealed record ObservationEvaluation(
        FieldState State,
        string? Value,
        string? Unit,
        string? SourceUnit,
        string Reason);

    private static ObservationEvaluation EvaluateGenericObservation(FieldKey field, FieldObservation observation)
    {
        var raw = observation.RawLiteral ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new ObservationEvaluation(FieldState.Unknown, null, null, null, "missing");
        }

        if (field is FieldKey.Amount or FieldKey.Fee)
        {
            var money = FieldNormalizer.NormalizeMoney(raw, observation.UnitLiteral ?? string.Empty);
            if (money.State != FieldState.Value || money.NormalizedAmountIrr is null)
            {
                return new ObservationEvaluation(
                    money.State == FieldState.Unknown ? FieldState.Unknown : FieldState.Uncertain,
                    null,
                    null,
                    null,
                    money.Reason);
            }

            var sourceUnit = money.Unit == CurrencyUnit.Toman ? "TOMAN" : "IRR";
            return new ObservationEvaluation(FieldState.Value, money.NormalizedAmountIrr, "IRR", sourceUnit, money.Reason);
        }

        if (field == FieldKey.Unit)
        {
            var money = FieldNormalizer.NormalizeMoney("0", raw);
            if (money.UnitState != FieldState.Value || money.Unit is null)
            {
                return new ObservationEvaluation(
                    money.UnitState == FieldState.Unknown ? FieldState.Unknown : FieldState.Uncertain,
                    null,
                    null,
                    null,
                    money.UnitReason);
            }

            var sourceUnit = money.Unit == CurrencyUnit.Toman ? "TOMAN" : "IRR";
            return new ObservationEvaluation(FieldState.Value, sourceUnit, null, sourceUnit, money.UnitReason);
        }

        if (observation.Kind is not null && !KnownObservationKinds.Contains(observation.Kind, StringComparer.Ordinal))
        {
            return new ObservationEvaluation(FieldState.Unknown, null, null, null, "observation-kind-unrecognized");
        }

        var normalized = NormalizeGenericLiteral(raw);
        return normalized is null
            ? new ObservationEvaluation(FieldState.Unknown, null, null, null, "unreadable-generic-literal")
            : new ObservationEvaluation(FieldState.Value, normalized, null, null, "normalized-generic-literal");
    }

    private static bool SameValue(ObservationEvaluation evaluation, string printedValue, string? printedSourceUnit) =>
        string.Equals(evaluation.Value, printedValue, StringComparison.Ordinal)
        && string.Equals(evaluation.SourceUnit, printedSourceUnit, StringComparison.Ordinal);

    private static string? NormalizeGenericLiteral(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var builder = new StringBuilder(trimmed.Length);
        var previousWasSpace = false;
        foreach (var ch in trimmed)
        {
            if (ch is '\uFFFD' or '?' or '\u061F' or '*' or '\u2026' or '\u0007' or '\u200C')
            {
                return null;
            }

            if (char.IsControl(ch) || ch is ' ' or '\t' or '\r' or '\n' or '\u00A0' or '\u202F')
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                }

                previousWasSpace = true;
                continue;
            }

            previousWasSpace = false;
            builder.Append(ch switch
            {
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                '\u064A' => '\u06CC',
                '\u0643' => '\u06A9',
                _ => ch,
            });
        }

        var normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? null : normalized;
    }

    private static bool IsKnownField(FieldKey field) => Enum.IsDefined(field);

    private static bool IsKnownOrigin(ObservationOrigin origin) => Enum.IsDefined(origin);

    private static IEnumerable<string> CollectNonValueReasons(
        IEnumerable<(FieldObservation Observation, ObservationEvaluation Evaluation)> evaluated)
    {
        foreach (var item in evaluated)
        {
            if (item.Evaluation.State != FieldState.Value)
            {
                yield return $"{OriginName(item.Observation.Origin)}:{ValidatorCoreHelpers.FieldKeyName(item.Observation.Field)}:{item.Evaluation.Reason}";
            }
        }
    }

    private static string OriginName(ObservationOrigin origin) => origin switch
    {
        ObservationOrigin.Printed => "printed",
        ObservationOrigin.HandwritingCandidate => "handwriting",
        ObservationOrigin.Qr => "qr",
        _ => "unrecognized",
    };

    private static FieldEvaluationResult Withheld(FieldKey? field, FieldState state, string reason) =>
        new(field, state, null, null, true, new[] { reason });

    private static FieldEvaluationResult Summarize(
        FieldKey? field,
        FieldState state,
        string? value,
        string? unit,
        IEnumerable<string> reasons)
    {
        var normalizedReasons = reasons
            .Where(reason => !string.IsNullOrWhiteSpace(reason))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (state != FieldState.Value)
        {
            value = null;
            unit = null;
        }
        else if (string.IsNullOrEmpty(value))
        {
            state = FieldState.Unknown;
            value = null;
            unit = null;
            normalizedReasons = normalizedReasons
                .Concat(new[] { "value-empty-after-check" })
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        return new FieldEvaluationResult(field, state, value, unit, state != FieldState.Value, normalizedReasons);
    }
}

/// <summary>
/// Shared label-free contract-name helpers used by the validator core and its standalone executable E2E.
/// </summary>
public static class ValidatorCoreHelpers
{
    public static string FieldKeyName(FieldKey field) => field switch
    {
        FieldKey.Amount => "amount",
        FieldKey.AmountWords => "amountWords",
        FieldKey.Fee => "fee",
        FieldKey.Unit => "unit",
        FieldKey.FinancialInstitution => "bank",
        FieldKey.Status => "status",
        FieldKey.Date => "date",
        FieldKey.Time => "time",
        FieldKey.Tracking => "tracking",
        FieldKey.Reference => "reference",
        FieldKey.Transaction => "transaction",
        FieldKey.Form => "form",
        FieldKey.Request => "request",
        FieldKey.FormKind => "formKind",
        FieldKey.Depositor => "depositor",
        FieldKey.AccountOwner => "accountOwner",
        FieldKey.Clerk => "clerk",
        FieldKey.Destination => "destination",
        FieldKey.DocumentForm => "template",
        _ => "unrecognized",
    };

    public static string OriginName(ObservationOrigin origin) => origin switch
    {
        ObservationOrigin.Printed => "printed",
        ObservationOrigin.HandwritingCandidate => "handwriting-candidate",
        ObservationOrigin.Qr => "qr",
        _ => "unrecognized",
    };

    public static string BlockerName(ParsingBlocker blocker) => blocker switch
    {
        ParsingBlocker.UnreadableMandatoryField => "unreadable-mandatory-field",
        ParsingBlocker.ConflictOrUncertain => "conflict-or-uncertain",
        ParsingBlocker.UnsupportedOrUnlistedForm => "unsupported-or-unlisted-form",
        ParsingBlocker.TrackingUnverified => "tracking-unverified",
        ParsingBlocker.UnitAmbiguous => "unit-ambiguous",
        _ => "unrecognized",
    };

    public static string StateName(FieldState state) => state.ToContractString();
}
