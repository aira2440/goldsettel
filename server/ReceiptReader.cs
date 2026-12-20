using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

sealed record ReceiptBox(int X, int Y, int Width, int Height)
{
    internal int Right => X + Width;
    internal int Bottom => Y + Height;
    internal bool Overlaps(ReceiptBox other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}
sealed record ReceiptPoint(int X, int Y);
sealed record FieldEvidence(string Label, string Raw, string? Normalized, ReceiptBox Bounds,
    string Method, double? Confidence, int Version, string Source, string? RawLabel = null);
sealed record Slip(string Id, int Page, ReceiptBox Region, ReceiptPoint[] OriginalCorners,
    int Rotation, int CropWidth, int CropHeight, FieldEvidence[] Evidence,
    Dictionary<string, string?> Fields, string[] Uncertain, string? Bank, string? TemplateVersion,
    string? Status, long? AmountIrr, long? FeeIrr, string? Depositor, string? RegionDigest = null, ulong?[]? Similarity = null);
sealed record ReceiptPage(int Number, int Width, int Height, Slip[] Slips);
sealed record ReceiptReading(int AttachmentId, string OriginalDigest, int SourceRevision, int Version, string ReaderVersion,
    string Outcome, ReceiptPage[] Pages, string[] Unavailable);
sealed record ReceiptObservation(string Text, ReceiptBox Bounds, string Method, double? Confidence,
    string Source = "printed", bool Obscured = false);
sealed record ReceiptObservations(ReceiptObservation[] Lines, string[] Unavailable);
sealed record ReceiptRasterPage(ReceiptRaster Image, int Number);

interface IReceiptDocument
{
    Task<ReceiptRasterPage[]> Render(byte[] original, string format, CancellationToken ct);
}
interface IReceiptVision
{
    Task<ReceiptObservations> Observe(ReceiptRaster crop, bool comparison, CancellationToken ct);
}

sealed class ReceiptReader(OcrSettings settings, IReceiptDocument document, IReceiptVision vision)
{
    private const string ReaderVersion = "receipt-v1";
    internal bool Enabled => settings.ReceiptReaderEnabled;

    internal async Task<ReceiptReading> Read(byte[] original, string? mime, string digest, int revision, CancellationToken ct, int attachmentId = 0)
    {
        if (!Enabled) return Result("disabled");
        var format = Detect(original);
        if (format is null || !string.IsNullOrWhiteSpace(mime) && mime != format) return Result("unsupported");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var rendered = await document.Render(original, format, limit.Token);
            var pages = new List<ReceiptPage>();
            var unavailable = new HashSet<string>();
            foreach (var (page, number) in rendered)
            {
                var slips = new List<Slip>();
                var regions = page.FindRegions();
                foreach (var region in regions)
                {
                    limit.Token.ThrowIfCancellationRequested();
                    var (crop, corners) = page.Rectify(region);
                    var chosen = crop;
                    var rotation = 0;
                    var candidate = await vision.Observe(crop, false, limit.Token);
                    var best = ReceiptFields.CountLabels(candidate.Lines);
                    if (best == 0 && !candidate.Unavailable.Contains("printed"))
                    {
                        for (var turn = 1; turn < 4; turn++)
                        {
                            var rotated = crop.Rotate(turn);
                            var trial = await vision.Observe(rotated, false, limit.Token);
                            var score = ReceiptFields.CountLabels(trial.Lines);
                            if (score <= best) continue;
                            (chosen, candidate, best, rotation) = (rotated, trial, score, turn * 90);
                        }
                    }
                    var comparison = candidate.Unavailable.Contains("printed") ? candidate :
                        await vision.Observe(chosen, true, limit.Token);
                    unavailable.UnionWith(candidate.Unavailable);
                    unavailable.UnionWith(comparison.Unavailable);
                    var id = FormattableString.Invariant($"{attachmentId}:{digest}:p{number}:r{region.X},{region.Y},{region.Width},{region.Height}");
                    var observed = ReferenceEquals(candidate, comparison) ? candidate.Lines : [..candidate.Lines, ..comparison.Lines];
                    slips.Add(ReceiptFields.Build(id, number, region, corners, rotation, chosen, observed));
                }
                pages.Add(new(number, page.Width, page.Height, slips.ToArray()));
            }
            return Result(pages.Count == 0 ? "unreadable" : "review", pages.ToArray(), unavailable.Order().ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Result("timeout"); }
        catch (ReceiptToolUnavailable problem) { return Result("unavailable", unavailable: [problem.Tool]); }
        catch (Exception problem) when (problem is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { return Result("unreadable"); }

        ReceiptReading Result(string outcome, ReceiptPage[]? pages = null, string[]? unavailable = null) =>
            new(attachmentId, digest, revision, 0, ReaderVersion, outcome, pages ?? [], unavailable ?? []);
    }

    internal async Task<byte[]> Crop(byte[] original, Slip slip, CancellationToken ct)
    {
        if (Detect(original) is not { } format) throw new PilotException("قالب تصویر قابل نمایش نیست.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var pages = await document.Render(original, format, limit.Token);
            var page = pages.SingleOrDefault(x => x.Number == slip.Page);
            if (page is null) throw new PilotException("صفحهٔ فیش در دسترس نیست.");
            var (crop, corners) = page.Image.Rectify(slip.Region);
            if (slip.Rotation != 0) crop = crop.Rotate(slip.Rotation / 90);
            if (!corners.SequenceEqual(slip.OriginalCorners) || crop.Width != slip.CropWidth || crop.Height != slip.CropHeight)
                throw new PilotException("تصویر با نسخهٔ ثبت‌شدهٔ برش مطابقت ندارد.");
            return crop.Bitmap();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new PilotException("زمان تولید تصویر برش پایان یافت."); }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ReceiptToolUnavailable)
        { throw new PilotException("بازسازی تصویر برش ممکن نشد."); }
    }

    private static string? Detect(ReadOnlySpan<byte> original)
    {
        if (original.StartsWith("%PDF-"u8)) return "application/pdf";
        if (original.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (original.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (original.Length >= 12 && original.StartsWith("RIFF"u8) && original[8..].StartsWith("WEBP"u8)) return "image/webp";
        return null;
    }
}

static partial class ReceiptFields
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["مبلغ"] = "amount", ["amount"] = "amount", ["مبلغ به حروف"] = "amountWords", ["amount in words"] = "amountWords",
        ["کارمزد"] = "fee", ["fee"] = "fee", ["نام واریز کننده"] = "depositor", ["نام واریزکننده"] = "depositor",
        ["depositor"] = "depositor", ["صاحب حساب"] = "accountOwner", ["account owner"] = "accountOwner",
        ["متصدی"] = "clerk", ["clerk"] = "clerk", ["بانک"] = "bank", ["bank"] = "bank",
        ["نوع فرم"] = "formKind", ["form type"] = "formKind",
        ["شماره دستور"] = "instruction", ["instruction id"] = "instruction",
        ["قالب"] = "template", ["template"] = "template", ["وضعیت"] = "status", ["status"] = "status",
        ["ساعت"] = "time", ["time"] = "time", ["تاریخ"] = "date", ["date"] = "date",
        ["مقصد"] = "destination", ["destination"] = "destination", ["شماره پیگیری"] = "tracking", ["پیگیری"] = "tracking",
        ["tracking"] = "tracking", ["شماره مرجع"] = "reference", ["reference"] = "reference",
        ["شماره تراکنش"] = "transaction", ["transaction id"] = "transaction", ["شماره فرم"] = "form", ["form"] = "form",
        ["شماره درخواست"] = "request", ["request id"] = "request", ["روش"] = "method", ["method"] = "method"
    };
    internal static string? CanonicalLabel(string label) => Labels.GetValueOrDefault(label);

    private static readonly string[] OrderedLabels = Labels.Keys.OrderByDescending(x => x.Length).ToArray();
    private static readonly Dictionary<string, int> PersianCardinals = new(StringComparer.Ordinal)
    {
        ["صفر"]=0, ["یک"]=1, ["دو"]=2, ["سه"]=3, ["چهار"]=4, ["پنج"]=5, ["شش"]=6, ["هفت"]=7, ["هشت"]=8, ["نه"]=9,
        ["ده"]=10, ["یازده"]=11, ["دوازده"]=12, ["سیزده"]=13, ["چهارده"]=14, ["پانزده"]=15, ["شانزده"]=16,
        ["هفده"]=17, ["هجده"]=18, ["نوزده"]=19, ["بیست"]=20, ["سی"]=30, ["چهل"]=40, ["پنجاه"]=50,
        ["شصت"]=60, ["هفتاد"]=70, ["هشتاد"]=80, ["نود"]=90, ["صد"]=100, ["یکصد"]=100, ["دویست"]=200,
        ["سیصد"]=300, ["چهارصد"]=400, ["پانصد"]=500, ["ششصد"]=600, ["هفتصد"]=700, ["هشتصد"]=800, ["نهصد"]=900
    };
    private static readonly Dictionary<string, long> PersianScales = new(StringComparer.Ordinal)
    {
        ["هزار"]=1_000, ["میلیون"]=1_000_000, ["میلیارد"]=1_000_000_000, ["تریلیون"]=1_000_000_000_000
    };

    [GeneratedRegex(@"^(?<n>[0-9]+|[0-9]{1,3}(?:[,٬][0-9]{3})+)[ \t]+(?<u>IRR|ریال|ريال|تومان|toman)$", RegexOptions.IgnoreCase)]
    private static partial Regex Money();
    [GeneratedRegex(@"^[0-9]+$")]
    private static partial Regex Digits();

    private static (string Label, string Raw, string? RawLabel)? LabelOf(string line)
    {
        var trimmed = line.Trim().Trim('\u200e', '\u200f');
        foreach (var label in OrderedLabels)
        {
            if (!trimmed.StartsWith(label, StringComparison.OrdinalIgnoreCase) || trimmed.Length == label.Length ||
                trimmed[label.Length] is not (' ' or ':' or '：' or '\t')) continue;
            return (Labels[label], trimmed[label.Length..].TrimStart(' ', ':', '：', '\t'), trimmed[..label.Length]);
        }
        return null;
    }

    internal static int CountLabels(ReceiptObservation[] lines) =>
        lines.Where(x => x.Source == "printed").Select(x => LabelOf(x.Text)?.Label).OfType<string>().Distinct().Count();

    internal static Slip Build(string id, int page, ReceiptBox region, ReceiptPoint[] corners, int rotation,
        ReceiptRaster crop, ReceiptObservation[] lines)
    {
        var fields = Labels.Values.Distinct().ToDictionary(x => x, _ => (string?)null);
        var evidence = new List<FieldEvidence>();
        var uncertain = new HashSet<string>();
        var printed = lines.Where(x => x.Source == "printed").ToArray();
        foreach (var line in lines)
        {
            var parsed = LabelOf(line.Text);
            if (parsed is not null && line.Source == "qr" && (line.Text.Contains("://") || line.Text.Contains('\n')))
                parsed = null;
            var (label, raw, rawLabel) = parsed ?? (line.Source == "printed" ? "unlabelled" : line.Source, line.Text, null);
            var obscured = line.Obscured || line.Source == "printed" && crop.HasColoredInk(line.Bounds);
            var normalized = obscured || line.Confidence is < 75 ? null : Normalize(label, raw);

            // Non-printed evidence can dispute a reading, but cannot fill a missing printed field.
            if (label == "unlabelled" && (obscured || line.Confidence is < 75))
                foreach (var other in printed.Where(x => x.Bounds.Overlaps(line.Bounds)))
                    if (LabelOf(other.Text) is { } overlap) uncertain.Add(overlap.Label);
            if (obscured || (parsed is not null && normalized is null)) uncertain.Add(label);
            evidence.Add(new(label, raw, normalized, line.Bounds, line.Method, line.Confidence, 1, line.Source, rawLabel));
        }

        foreach (var group in evidence.Where(x => fields.ContainsKey(x.Label)).GroupBy(x => x.Label))
        {
            var values = group.Select(x => x.Normalized).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var printedMethods = group.Where(x => x.Source == "printed" && x.Normalized is not null)
                .Select(x => x.Method).Distinct(StringComparer.Ordinal).Count();
            if (values.Length > 1 || printedMethods == 0 || group.Key == "tracking" && printedMethods < 2)
                uncertain.Add(group.Key);
            if (values.Length == 1 && !uncertain.Contains(group.Key)) fields[group.Key] = values[0];
        }

        if (fields["amountWords"] is not null && (fields["amount"] is null || fields["amountWords"] != fields["amount"]))
            uncertain.Add("amount");
        if (evidence.Any(x => x.Label == "amountWords" && x.Normalized is null))
            uncertain.Add("amount");
        foreach (var name in uncertain.Where(fields.ContainsKey)) fields[name] = null;

        var amountField = evidence.FirstOrDefault(x => x.Label == "amount" && x.Normalized == fields["amount"] && x.Normalized is not null);
        fields["unit"] = amountField is null ? null : Unit(Money().Match(Ascii(amountField.Raw)).Groups["u"].Value);
        return new(id, page, region, corners, rotation, crop.Width, crop.Height, evidence.ToArray(), fields,
            uncertain.Order().ToArray(), fields["bank"], fields["template"], fields["status"],
            ToLong(fields["amount"]), ToLong(fields["fee"]), fields["depositor"], crop.RegionDigest(), crop.Similarity());
    }

    private static string? Normalize(string label, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.IndexOfAny(['?', '؟', '�', '*', '_']) >= 0) return null;
        var ascii = Ascii(raw);
        if (label == "amountWords") return NormalizeWrittenAmount(ascii);
        if (label is "amount" or "fee")
        {
            var match = Money().Match(ascii);
            if (!match.Success) return null;
            var amount = match.Groups["n"].Value.Replace(",", "").Replace("٬", "");
            var factor = Unit(match.Groups["u"].Value) == "toman" ? 10L : 1L;
            return ToLong(amount) is long value && value <= long.MaxValue / factor ?
                (value * factor).ToString(CultureInfo.InvariantCulture) : null;
        }
        // Preserve the observed identifier for S17. Only an approved mapping can accept it.
        if (label is "tracking" or "reference" or "transaction")
            return ascii.Contains('…') || ascii.Contains("...", StringComparison.Ordinal) ? null : ascii;
        if (label is "form" or "request") return Digits().IsMatch(ascii) ? ascii : null;
        if (label == "time")
            return TimeOnly.TryParseExact(ascii, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) ? ascii : null;
        return label is "qr" or "handwriting" or "handwriting-candidate" or "unlabelled" ? null : ascii;
    }

    private static string? NormalizeWrittenAmount(string text)
    {
        var words = text.Replace('ي', 'ی').Replace('ك', 'ک').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words[^1] is not ("ریال" or "تومان")) return null;
        long total = 0, lastScale = long.MaxValue;
        var group = 0;
        var nextLimit = 1000;
        var expectNumber = true;
        for (var index = 0; index < words.Length - 1; index++)
        {
            var word = words[index];
            if (word == "و")
            {
                if (expectNumber) return null;
                expectNumber = true;
            }
            else if (PersianScales.TryGetValue(word, out var scale))
            {
                if (expectNumber || group == 0 || scale >= lastScale) return null;
                total += group * scale;
                lastScale = scale;
                group = 0;
                nextLimit = 1000;
            }
            else if (expectNumber && PersianCardinals.TryGetValue(word, out var value) && value < nextLimit &&
                     (value != 0 || words.Length == 2))
            {
                group += value;
                nextLimit = value >= 100 ? 100 : value >= 20 ? 10 : 0;
                expectNumber = false;
            }
            else return null;
        }
        if (expectNumber) return null;
        var valueIrr = (total + group) * (words[^1] == "تومان" ? 10 : 1);
        return valueIrr.ToString(CultureInfo.InvariantCulture);
    }

    private static string Unit(string raw) => raw is "تومان" || raw.Equals("toman", StringComparison.OrdinalIgnoreCase) ? "toman" : "IRR";
    private static long? ToLong(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    private static string Ascii(string text) => string.Concat(text.Select(c => c switch
    {
        >= '۰' and <= '۹' => (char)('0' + c - '۰'),
        >= '٠' and <= '٩' => (char)('0' + c - '٠'),
        _ => c
    }));
}
