using System.Globalization;
using System.Text.Json;

internal static class CustomerIdentifiers
{
    // Permit only leading/trailing whitespace and bidi formatting from pasted identifiers.
    // Interior formatting and separators are ambiguous and never silently deleted.
    internal static string Normalize(string? raw)
    {
        if (raw is null) return "";
        static bool Edge(char c) => char.IsWhiteSpace(c) || c is '\u061c' or '\u200e' or '\u200f' or
            '\u202a' or '\u202b' or '\u202c' or '\u202d' or '\u202e' or '\u2066' or '\u2067' or '\u2068' or '\u2069';
        int a = 0, b = raw.Length;
        while (a < b && Edge(raw[a])) a++;
        while (b > a && Edge(raw[b - 1])) b--;
        return new string(raw[a..b].Select(c => c switch
        {
            >= '\u06f0' and <= '\u06f9' => (char)('0' + c - '\u06f0'),
            >= '\u0660' and <= '\u0669' => (char)('0' + c - '\u0660'),
            '\u2212' => '-',
            _ => c
        }).ToArray());
    }

    private static string WireText(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return "";
        if (value.ValueKind == JsonValueKind.String) return Normalize(value.GetString());
        // Backwards compatible only for exact, safe JSON integers. Large IDs require text.
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) &&
            n is >= -9007199254740991L and <= 9007199254740991L)
            return value.GetRawText();
        throw new PilotException("شناسه گروه نامعتبر است.");
    }

    internal static long GroupId(JsonElement value)
    {
        var text = WireText(value);
        if (text.Length == 0) throw new PilotException("شناسه گروه را وارد کنید.");
        var digits = text.StartsWith('-') ? text[1..] : text;
        if (digits.Length == 0 || digits.Length > 19 || digits.Any(c => c is < '0' or > '9') ||
            digits[0] == '0' || !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var chat))
            throw new PilotException("شناسه گروه نامعتبر است.");
        if (chat >= 0) throw new PilotException("شناسه گروه تلگرام باید با علامت منفی آغاز شود.");
        return chat;
    }

    internal static long UserId(string? value)
    {
        var text = Normalize(value);
        if (text.Length == 0 || text.Length > 19 || text[0] == '0' ||
            text.Any(c => c is < '0' or > '9') || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var user))
            throw new PilotException("شناسه عددی کاربر تلگرام نامعتبر است.");
        return user;
    }
}
