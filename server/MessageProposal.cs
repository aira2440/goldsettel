using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed record ProposalSource(int InboxId, int Revision, string ChatId, string MessageId);
sealed record ProposalReply(string ChatId, string MessageId, int? InboxId, int? Revision);
sealed record ProposalEvidence(string Field, string Quote, string Source);
sealed record AnalysisSource(ProposalSource Message, string Text, DateTimeOffset SentAt,
    ProposalReply? Reply, string? ReplyText);
sealed record MessageProposal(int SchemaVersion, int Version, string Intent, string? AmountRaw, string? Unit,
    long? AmountIrr, string? DestinationRaw, string? Owner, string? DueDate, string? Reference,
    ProposalSource SourceMessage, ProposalReply? ReplyReference, ProposalEvidence[] Evidence, string[] Missing,
    bool Ambiguous, string? Question, string? ModelVersion, string Outcome, string Hint)
{
    internal static MessageProposal Unavailable(AnalysisSource source, string? model, string outcome, string hint) =>
        new(1, 0, "unclear", null, null, null, null, null, null, null, source.Message, source.Reply,
            [], [], true, null, model, outcome, hint);
}

// An optional on-device adapter. No transcript provider is enabled by default.
interface ILocalTranscript
{
    Task<string?> ReadAsync(byte[] audio, CancellationToken cancellationToken);
}

static partial class ProposalParser
{
    private static readonly string[] Fields = ["intent", "intentQuote", "amountRaw", "destinationRaw", "owner", "dueDate", "reference"];
    private static readonly string[] Intents = ["account", "receipt", "increase", "cancel", "ordinary", "unclear"];
    private static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    internal static readonly object OutputSchema = new
    {
        type = "object",
        properties = Fields.ToDictionary(field => field, field => field == "intent"
            ? (object)new { type = "string", @enum = Intents }
            : new { type = new[] { "string", "null" } }),
        required = Fields,
        additionalProperties = false
    };

    internal static MessageProposal Parse(string raw, AnalysisSource source, string model, string? derivedText = null, string derivedSource = "transcript")
    {
        using var document = JsonDocument.Parse(raw);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var item in document.RootElement.EnumerateObject())
        {
            if (!Fields.Contains(item.Name) || item.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                || !values.TryAdd(item.Name, item.Value.GetString()) || values[item.Name]?.Length > 256)
                throw new JsonException();
        }
        if (values.Count != Fields.Length || !Intents.Contains(values["intent"]))
            throw new JsonException();

        var evidence = new List<ProposalEvidence>();
        var missing = new List<string>();
        var intentQuote = Quote("intentQuote");
        var intent = intentQuote is null ? "unclear" : values["intent"]!;
        string? amount = null, unit = null, destination = null, owner = null, due = null, reference = null;
        long? irr = null;

        if (intent is "account" or "increase")
        {
            var normalized = NormalizeDigits(source.Text);
            var amounts = MonetaryAmount().Matches(normalized);
            var amountQuote = Quote("amountRaw", sourceOnly: true);
            amount = amountQuote?.Quote;
            if (amountQuote is not null && amounts.Count == 1 && amounts[0].Value == NormalizeDigits(amountQuote.Quote) &&
                !AmountPrefix().IsMatch(normalized[..amounts[0].Index]) &&
                !AmountContinuation().IsMatch(normalized[(amounts[0].Index + amounts[0].Length)..]))
            {
                var match = amounts[0];
                var coefficient = match.Groups["number"].Value.Replace(",", "").Replace("٬", "");
                var multiplier = match.Groups["scale"].Value switch
                {
                    "هزار" => 1_000L, "میلیون" => 1_000_000L, "میلیارد" => 1_000_000_000L, _ => 1L
                };
                if (long.TryParse(coefficient, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                {
                    try
                    {
                        var baseUnit = match.Groups["unit"].Value == "تومان" ? "toman" : "irr";
                        irr = checked(number * multiplier * (baseUnit == "toman" ? 10 : 1));
                        unit = baseUnit;
                    }
                    catch (OverflowException) { }
                }
            }
            if (amountQuote is not null) evidence.Add(amountQuote);
            if (irr is null) missing.Add("amount");
            if (intent == "account")
            {
                var demo = Quote("destinationRaw", sourceOnly: true);
                destination = demo?.Quote;
                if (demo is not null) evidence.Add(demo);
                if (destination is null || !DemoDestination().IsMatch(destination) ||
                    DemoMention().Matches(source.Text).Select(match => match.Value).Distinct().Count() != 1)
                    missing.Add("destination");
                owner = AddQuote("owner");
                var dueQuote = Quote("dueDate", sourceOnly: true);
                if (dueQuote is not null)
                {
                    var date = NormalizeDigits(dueQuote.Quote);
                    if (date == "امروز")
                        due = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(source.SentAt, Tehran).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    else if (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        due = parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (due is not null) evidence.Add(dueQuote);
                }
                if (due is null) missing.Add("dueDate");
            }
        }
        else if (intent == "receipt")
        {
            reference = AddQuote("reference");
            if (reference is null) missing.Add("reference");
        }
        else if (intent == "unclear") missing.Add("intent");
        if (intent is "cancel" or "increase" && source.Reply is null) missing.Add("replyReference");

        if (intentQuote is not null) evidence.Insert(0, intentQuote);
        var question = missing.FirstOrDefault() switch
        {
            "amount" => "مبلغ کامل و واحد آن را مشخص می‌کنید؟",
            "destination" => "مقصد این درخواست را مشخص می‌کنید؟",
            "dueDate" => "تاریخ تسویه را مشخص می‌کنید؟",
            "replyReference" => "این درخواست مربوط به کدام پیام یا دستور است؟",
            "reference" => "اصل فیش و پیگیری مربوط به همین پرداخت را می‌فرستید؟",
            "intent" => "منظور از این پیام را مشخص می‌کنید؟",
            _ => null
        };
        var hint = question ?? "برداشت برای بررسی دستی ثبت شد.";
        return new(1, 0, intent, amount, unit, irr, destination, owner, due, reference,
            source.Message, source.Reply, [.. evidence], [.. missing], missing.Count != 0, question, model, "parsed", hint);

        ProposalEvidence? Quote(string field, bool sourceOnly = false)
        {
            var value = values[field];
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (ContainsQuote(source.Text, value)) return new(field, value, "message");
            if (!sourceOnly && derivedText is not null && ContainsQuote(derivedText, value))
                return new(field, value, derivedSource);
            return null;
        }

        string? AddQuote(string field)
        {
            var quote = Quote(field);
            if (quote is null) return null;
            evidence.Add(quote);
            return quote.Quote;
        }
    }

    private static bool ContainsQuote(string text, string value)
    {
        var offset = 0;
        while (offset < text.Length)
        {
            var index = text.IndexOf(value, offset, StringComparison.Ordinal);
            if (index < 0) return false;
            var end = index + value.Length;
            if ((index == 0 || !IsTokenCharacter(text[index - 1])) &&
                (end == text.Length || !IsTokenCharacter(text[end]))) return true;
            offset = index + 1;
        }
        return false;
    }

    private static bool IsTokenCharacter(char value) => char.IsLetterOrDigit(value) || value is '-' or '_' or '/';

    private static string NormalizeDigits(string text) => string.Concat(text.Select(c => c switch
    {
        >= '۰' and <= '۹' => (char)('0' + c - '۰'),
        >= '٠' and <= '٩' => (char)('0' + c - '٠'),
        _ => c
    }));

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,٬٫/+−\-])(?<number>[0-9]{1,3}(?:[,٬][0-9]{3})+|[0-9]+)[ \t]*(?:(?<scale>هزار|میلیون|میلیارد)[ \t]+)?(?<unit>تومان|ریال)(?![\p{L}\p{N}])")]
    private static partial Regex MonetaryAmount();

    // Unsupported numeric expressions stay in review instead of accepting their last component.
    [GeneratedRegex(@"(?:[+−\-/٫]|[0-9](?:[ \t]*(?:هزار|میلیون|میلیارد))?(?:[ \t]+(?:و|یا|الی|تا))?)[ \t]*\z")]
    private static partial Regex AmountPrefix();

    [GeneratedRegex(@"\A[ \t]*(?:(?:و|یا|الی|تا)[ \t]+|[-−/][ \t]*)[0-9]")]
    private static partial Regex AmountContinuation();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_-])DEMO-[0-9]{4}(?![\p{L}\p{N}_-])")]
    private static partial Regex DemoMention();

    [GeneratedRegex(@"\ADEMO-[0-9]{4}\z")]
    private static partial Regex DemoDestination();
}
