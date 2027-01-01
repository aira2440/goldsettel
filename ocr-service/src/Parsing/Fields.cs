using System.Globalization;
using System.Numerics;
using System.Text;

namespace GoldSettle.Ocr.Parsing;

/// <summary>
/// Contract field states frozen by the generic OCR receipt-reading contract (OCR-05A, schema v2).
/// Only <see cref="Value"/> may carry a normalized value; every other state withholds it (fail-closed).
/// </summary>
public enum FieldState
{
    Value,
    Unknown,
    Conflict,
    Uncertain,
}

/// <summary>Canonical contract strings for <see cref="FieldState"/> (value | unknown | conflict | uncertain).</summary>
public static class FieldStateContract
{
    public const string Value = "value";
    public const string Unknown = "unknown";
    public const string Conflict = "conflict";
    public const string Uncertain = "uncertain";

    public static string ToContractString(this FieldState state) => state switch
    {
        FieldState.Value => Value,
        FieldState.Unknown => Unknown,
        FieldState.Conflict => Conflict,
        FieldState.Uncertain => Uncertain,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unsupported field state"),
    };
}

/// <summary>Generic currency units accepted by the bank-agnostic money normalizer.</summary>
public enum CurrencyUnit
{
    /// <summary>Rial (factor 1 to integer IRR).</summary>
    Irr,

    /// <summary>Toman (factor 10 to integer IRR).</summary>
    Toman,
}

/// <summary>Sign of a raw signed amount literal; the original sign is preserved, never rewritten.</summary>
public enum SignKind
{
    Unsigned,
    Positive,
    Negative,
    Ambiguous,
}

/// <summary>
/// Caller-supplied, already identified classification of a signed transfer line.
/// This enum is bank-agnostic: it carries no bank labels or status wording.
/// Only <see cref="SuccessfulOutgoingTransfer"/> is eligible for the absolute-for-matching rule.
/// </summary>
public enum SignedTransferClassification
{
    SuccessfulOutgoingTransfer,
    Refund,
    Reversal,
    Failed,
    Unknown,
    Ambiguous,
}

/// <summary>Tracking verification result: only <see cref="Verified"/> may count as a tracking value.</summary>
public enum TrackingVerification
{
    Verified,
    Unknown,
}

/// <summary>Result of normalizing a digit/separator literal. The exact raw literal is always preserved.</summary>
public sealed record DigitNormalizationResult(
    string RawLiteral,
    string? AsciiDigits,
    FieldState State,
    string Reason);

/// <summary>
/// Result of normalizing an unsigned amount literal with an explicit unit.
/// <see cref="NormalizedAmountIrr"/> is non-null only when <see cref="State"/> is <see cref="FieldState.Value"/>.
/// </summary>
public sealed record MoneyNormalizationResult(
    string RawAmountLiteral,
    string RawUnitLiteral,
    string? AsciiDigits,
    FieldState DigitsState,
    string DigitsReason,
    CurrencyUnit? Unit,
    FieldState UnitState,
    string UnitReason,
    string? NormalizedAmountIrr,
    FieldState State,
    string Reason);

/// <summary>
/// Result of parsing a tracking literal. A tracking token is counted as part of the value only when verified
/// (approved width supplied by the caller and any Latin token verified); otherwise the value is withheld.
/// </summary>
public sealed record TrackingParseResult(
    string RawLiteral,
    string? RawLatinToken,
    string? NormalizedDigits,
    int? ObservedDigitWidth,
    int? VerifiedWidth,
    TrackingVerification Verification,
    string? Value,
    FieldState State,
    bool RequiresHumanReview,
    string Reason);

/// <summary>
/// Result of the signed-amount rule (owner-reviewed #14). The raw literal and literal sign are preserved;
/// <see cref="MatchingAmountIrr"/> is non-null only for an identified successful outgoing transfer.
/// </summary>
public sealed record SignedAmountResult(
    string RawLiteral,
    string RawSignToken,
    SignKind LiteralSign,
    SignedTransferClassification Classification,
    CurrencyUnit? Unit,
    string? MatchingAmountIrr,
    SignKind? MatchingSign,
    FieldState State,
    bool RequiresHumanReview,
    string Reason);

/// <summary>
/// Bank-agnostic field parsing/normalization primitives (OCR-10A).
/// Evidence only: these primitives never decide payment, approval, confidence, bank/method/form identity,
/// tracking width or any financial policy. Bank/method/form labels, approved widths and hard blockers live in
/// the approved registry/validators (OCR-05B/OCR-10B).
/// </summary>
public static class FieldNormalizer
{
    private const char PersianZero = '\u06F0';
    private const char PersianNine = '\u06F9';
    private const char ArabicIndicZero = '\u0660';
    private const char ArabicIndicNine = '\u0669';
    private const char ArabicThousandsSeparator = '\u066C';
    private const char ArabicDecimalSeparator = '\u066B';
    private const char ArabicYeh = '\u064A';
    private const char PersianYeh = '\u06CC';
    private const char ArabicKaf = '\u0643';
    private const char PersianKaf = '\u06A9';
    private const char UnicodeMinusSign = '\u2212';

    /// <summary>
    /// Normalizes Persian, Arabic-Indic and Latin digits to ASCII digits and validates grouping separators.
    /// The exact raw literal is preserved. Placeholders/unreadable characters, decimals, malformed grouping,
    /// mixed separators and signs are never normalized (fail-closed, <see cref="State"/> is not Value).
    /// </summary>
    public static DigitNormalizationResult NormalizeDigits(string? rawLiteral)
    {
        var raw = rawLiteral ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new DigitNormalizationResult(raw, null, FieldState.Unknown, "missing");
        }

        var trimmed = TrimOuterWhitespace(raw);
        var groups = new List<StringBuilder>();
        var current = new StringBuilder();
        char? separatorChar = null;

        foreach (var ch in trimmed)
        {
            var ascii = ToAsciiDigit(ch);
            if (ascii is not null)
            {
                current.Append(ascii.Value);
                continue;
            }

            if (IsGroupingSeparator(ch))
            {
                if (current.Length == 0)
                {
                    return DigitsFailure(raw, FieldState.Uncertain, "malformed-grouping");
                }

                if (separatorChar is null)
                {
                    separatorChar = ch;
                }
                else if (separatorChar != ch)
                {
                    return DigitsFailure(raw, FieldState.Uncertain, "mixed-grouping-separators");
                }

                groups.Add(current);
                current = new StringBuilder();
                continue;
            }

            if (ch == '.' || ch == ArabicDecimalSeparator)
            {
                return DigitsFailure(raw, FieldState.Uncertain, "decimal-separator-not-integer");
            }

            if (IsSignChar(ch))
            {
                return DigitsFailure(raw, FieldState.Uncertain, "sign-requires-signed-amount-rule");
            }

            return DigitsFailure(raw, FieldState.Unknown, "unreadable-or-unsupported-character");
        }

        if (current.Length == 0)
        {
            return DigitsFailure(
                raw,
                groups.Count == 0 ? FieldState.Unknown : FieldState.Uncertain,
                groups.Count == 0 ? "no-digits" : "malformed-grouping");
        }

        groups.Add(current);

        if (groups.Count > 1)
        {
            if (groups[0].Length is < 1 or > 3)
            {
                return DigitsFailure(raw, FieldState.Uncertain, "malformed-grouping");
            }

            for (var index = 1; index < groups.Count; index++)
            {
                if (groups[index].Length != 3)
                {
                    return DigitsFailure(raw, FieldState.Uncertain, "malformed-grouping");
                }
            }
        }

        var digits = string.Concat(groups.Select(group => group.ToString()));
        return new DigitNormalizationResult(raw, digits, FieldState.Value, "normalized-digits");
    }

    /// <summary>
    /// Normalizes an unsigned amount literal to a canonical integer IRR string.
    /// Toman is multiplied by 10, rial by 1. A missing, unrecognized or conflicting unit withholds the normalized
    /// amount (<see cref="NormalizedAmountIrr"/> is null and <see cref="State"/> is not Value).
    /// The exact raw amount and unit literals are preserved. No positivity threshold or policy is applied here.
    /// </summary>
    public static MoneyNormalizationResult NormalizeMoney(string? rawAmountLiteral, string? rawUnitLiteral)
    {
        var rawAmount = rawAmountLiteral ?? string.Empty;
        var rawUnit = rawUnitLiteral ?? string.Empty;
        var digits = NormalizeDigits(rawAmount);
        var unit = ParseUnit(rawUnit);

        var digitsOk = digits.State == FieldState.Value && digits.AsciiDigits is not null;
        var unitOk = unit.State == FieldState.Value && unit.Unit is not null;

        FieldState state;
        string reason;
        if (digitsOk && unitOk)
        {
            state = FieldState.Value;
            reason = "normalized-integer-irr";
        }
        else
        {
            state = digits.State == FieldState.Uncertain || unit.State == FieldState.Uncertain
                ? FieldState.Uncertain
                : FieldState.Unknown;
            reason = !digitsOk ? digits.Reason : unit.Reason;
        }

        string? normalizedIrr = null;
        if (state == FieldState.Value)
        {
            var value = BigInteger.Parse(digits.AsciiDigits!, NumberStyles.None, CultureInfo.InvariantCulture);
            if (unit.Unit == CurrencyUnit.Toman)
            {
                value *= 10;
            }

            normalizedIrr = value.ToString(CultureInfo.InvariantCulture);
        }

        return new MoneyNormalizationResult(
            rawAmount,
            rawUnit,
            digits.AsciiDigits,
            digits.State,
            digits.Reason,
            unit.Unit,
            unit.State,
            unit.Reason,
            normalizedIrr,
            state,
            reason);
    }

    /// <summary>
    /// Parses a tracking literal bank-agnostically. Leading zeros are retained as string digits.
    /// The tracking value is <see cref="TrackingVerification.Verified"/> only when the caller supplies an approved
    /// width (<paramref name="verifiedWidthFromRule"/>) that exactly matches the observed digit count and
    /// any Latin token is verified (<paramref name="latinTokenVerified"/>). Width is never guessed from the literal,
    /// no generic length rule is applied, and the exact raw literal and raw Latin token are preserved.
    /// Unverified tracking stays review-required with a null value.
    /// </summary>
    public static TrackingParseResult ParseTracking(string? rawLiteral, int? verifiedWidthFromRule, bool latinTokenVerified)
    {
        var raw = rawLiteral ?? string.Empty;
        var verifiedWidth = verifiedWidthFromRule is > 0 ? verifiedWidthFromRule : null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return TrackingUnknown(raw, null, null, null, verifiedWidth, FieldState.Unknown, "tracking-missing");
        }

        var trimmed = TrimOuterWhitespace(raw);
        var segments = new List<(bool IsLatin, string Text)>();
        var current = new StringBuilder();
        bool? currentIsLatin = null;

        foreach (var ch in trimmed)
        {
            var ascii = ToAsciiDigit(ch);
            if (ascii is not null)
            {
                if (currentIsLatin == true)
                {
                    segments.Add((true, current.ToString()));
                    current.Clear();
                }

                currentIsLatin = false;
                current.Append(ascii.Value);
                continue;
            }

            if (char.IsAsciiLetter(ch))
            {
                if (currentIsLatin == false)
                {
                    segments.Add((false, current.ToString()));
                    current.Clear();
                }

                currentIsLatin = true;
                current.Append(ch);
                continue;
            }

            return TrackingUnknown(raw, null, null, null, verifiedWidth, FieldState.Unknown, "unreadable-or-unsupported-character");
        }

        if (current.Length > 0 && currentIsLatin is not null)
        {
            segments.Add((currentIsLatin.Value, current.ToString()));
        }

        if (segments.Count == 0 || segments.Count > 2)
        {
            return TrackingUnknown(raw, null, null, null, verifiedWidth, FieldState.Unknown, "unreadable-or-unsupported-character");
        }

        string? latinToken = null;
        string? digits = null;
        foreach (var segment in segments)
        {
            if (segment.IsLatin)
            {
                if (latinToken is not null)
                {
                    return TrackingUnknown(raw, null, null, null, verifiedWidth, FieldState.Unknown, "multiple-latin-tokens");
                }

                latinToken = segment.Text;
            }
            else
            {
                digits = segment.Text;
            }
        }

        if (digits is null)
        {
            return TrackingUnknown(raw, latinToken, null, null, verifiedWidth, FieldState.Unknown, "no-digits");
        }

        var observedWidth = digits.Length;
        var widthKnown = verifiedWidth is not null;
        var widthMatches = widthKnown && observedWidth == verifiedWidth;
        var tokenOk = latinToken is null || latinTokenVerified;

        if (widthKnown && widthMatches && tokenOk)
        {
            var tokenIsPrefix = segments.Count == 2 && segments[0].IsLatin;
            var value = latinToken is null
                ? digits
                : tokenIsPrefix ? latinToken + digits : digits + latinToken;
            return new TrackingParseResult(
                raw,
                latinToken,
                digits,
                observedWidth,
                verifiedWidth,
                TrackingVerification.Verified,
                value,
                FieldState.Value,
                false,
                latinToken is null ? "verified-by-width" : "verified-by-width-and-token");
        }

        string reason;
        if (!widthKnown)
        {
            reason = "width-not-verified-no-guess";
        }
        else if (!widthMatches)
        {
            reason = "width-mismatch-not-verified";
        }
        else
        {
            reason = "latin-token-not-verified";
        }

        return new TrackingParseResult(
            raw,
            latinToken,
            digits,
            observedWidth,
            verifiedWidth,
            TrackingVerification.Unknown,
            null,
            FieldState.Uncertain,
            true,
            reason);
    }

    /// <summary>
    /// Applies the owner-reviewed #14 sign rule. The exact raw literal and original sign are always preserved.
    /// Only an identified <see cref="SignedTransferClassification.SuccessfulOutgoingTransfer"/> may use the
    /// absolute magnitude for settlement matching (positive canonical integer IRR, <see cref="MatchingSign"/> positive).
    /// Refund, reversal, failed, unknown and ambiguous classifications, ambiguous signs, or any non-normalized
    /// amount always require human review with a null matching amount. There is no blanket absolute conversion
    /// and no payment decision here.
    /// </summary>
    public static SignedAmountResult ResolveSignedAmount(
        string? rawAmountLiteral,
        string? rawUnitLiteral,
        SignedTransferClassification classification)
    {
        var raw = rawAmountLiteral ?? string.Empty;
        var trimmed = TrimOuterWhitespace(raw);
        var signCharIndex = -1;
        var signCharCount = 0;

        for (var index = 0; index < trimmed.Length; index++)
        {
            if (!IsSignChar(trimmed[index]))
            {
                continue;
            }

            signCharCount++;
            if (signCharIndex < 0)
            {
                signCharIndex = index;
            }
        }

        var rawSignToken = string.Empty;
        var literalSign = SignKind.Unsigned;
        string body;

        if (trimmed.Length == 0)
        {
            body = string.Empty;
        }
        else if (signCharCount == 0)
        {
            body = trimmed;
        }
        else if (signCharCount == 1 && signCharIndex == 0)
        {
            rawSignToken = trimmed[..1];
            literalSign = rawSignToken is "-" or "\u2212" ? SignKind.Negative : SignKind.Positive;
            body = TrimOuterWhitespace(trimmed[1..]);
        }
        else
        {
            literalSign = SignKind.Ambiguous;
            body = trimmed;
        }

        var money = NormalizeMoney(body, rawUnitLiteral);
        var classificationName = ClassificationName(classification);

        if (classification != SignedTransferClassification.SuccessfulOutgoingTransfer)
        {
            return new SignedAmountResult(
                raw,
                rawSignToken,
                literalSign,
                classification,
                money.Unit,
                null,
                null,
                FieldState.Uncertain,
                true,
                "human-review-not-successful-outgoing:" + classificationName);
        }

        if (literalSign == SignKind.Ambiguous)
        {
            return new SignedAmountResult(
                raw,
                string.Empty,
                literalSign,
                classification,
                money.Unit,
                null,
                null,
                FieldState.Uncertain,
                true,
                "ambiguous-sign-human-review");
        }

        if (money.State != FieldState.Value || money.NormalizedAmountIrr is null)
        {
            return new SignedAmountResult(
                raw,
                rawSignToken,
                literalSign,
                classification,
                money.Unit,
                null,
                null,
                money.State == FieldState.Unknown ? FieldState.Unknown : FieldState.Uncertain,
                true,
                "amount-not-normalized-human-review:" + money.Reason);
        }

        return new SignedAmountResult(
            raw,
            rawSignToken,
            literalSign,
            classification,
            money.Unit,
            money.NormalizedAmountIrr,
            SignKind.Positive,
            FieldState.Value,
            false,
            literalSign == SignKind.Negative
                ? "successful-outgoing-absolute-for-matching"
                : "successful-outgoing-positive-for-matching");
    }

    private static DigitNormalizationResult DigitsFailure(string raw, FieldState state, string reason) =>
        new(raw, null, state, reason);

    private static TrackingParseResult TrackingUnknown(
        string raw,
        string? latinToken,
        string? digits,
        int? observedWidth,
        int? verifiedWidth,
        FieldState state,
        string reason) =>
        new(raw, latinToken, digits, observedWidth, verifiedWidth, TrackingVerification.Unknown, null, state, true, reason);

    private static (CurrencyUnit? Unit, FieldState State, string Reason) ParseUnit(string rawUnitLiteral)
    {
        if (string.IsNullOrWhiteSpace(rawUnitLiteral))
        {
            return (null, FieldState.Unknown, "unit-missing");
        }

        var tokens = rawUnitLiteral.Split(
            new[] { ' ', '\t', '\r', '\n', '\u00A0', '\u202F', ':', '(', ')', '.', '،', ',', '/', '-', '|', '«', '»', '[', ']' },
            StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return (null, FieldState.Unknown, "unit-missing");
        }

        CurrencyUnit? unit = null;
        foreach (var token in tokens)
        {
            var normalized = CanonicalUnitToken(token);
            CurrencyUnit? mapped = normalized switch
            {
                "ریال" or "irr" or "rial" => CurrencyUnit.Irr,
                "تومان" or "تومن" or "toman" => CurrencyUnit.Toman,
                _ => null,
            };

            if (mapped is null)
            {
                return (null, FieldState.Unknown, "unit-unrecognized");
            }

            if (unit is null)
            {
                unit = mapped;
            }
            else if (unit != mapped)
            {
                return (null, FieldState.Uncertain, "unit-ambiguous-conflicting");
            }
        }

        return (unit, FieldState.Value, unit == CurrencyUnit.Toman ? "unit-toman" : "unit-rial");
    }

    private static string CanonicalUnitToken(string token)
    {
        var builder = new StringBuilder(token.Length);
        foreach (var ch in token)
        {
            builder.Append(ch switch
            {
                ArabicYeh => PersianYeh,
                ArabicKaf => PersianKaf,
                _ => char.ToLowerInvariant(ch),
            });
        }

        return builder.ToString();
    }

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

    private static char? ToAsciiDigit(char ch)
    {
        if (ch is >= '0' and <= '9')
        {
            return ch;
        }

        if (ch is >= PersianZero and <= PersianNine)
        {
            return (char)('0' + (ch - PersianZero));
        }

        if (ch is >= ArabicIndicZero and <= ArabicIndicNine)
        {
            return (char)('0' + (ch - ArabicIndicZero));
        }

        return null;
    }

    private static bool IsGroupingSeparator(char ch) =>
        ch is ',' or ArabicThousandsSeparator or ' ' or '\u00A0' or '\u202F';

    private static bool IsSignChar(char ch) => ch is '-' or '+' or UnicodeMinusSign;

    private static string TrimOuterWhitespace(string value) => value.Trim();
}
