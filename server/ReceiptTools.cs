using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

sealed class ReceiptToolUnavailable(string tool) : IOException
{
    internal string Tool => tool;
}

sealed partial class LocalReceiptTools(OcrSettings settings) : IReceiptDocument, IReceiptVision
{
    private const int RasterLimit = 2400 * 2400 * 3 + 1024;
    private const int TextLimit = 384 * 1024;
    private const int PagesLimit = 8;
    private const string WindowsTesseract = @"C:\Program Files\Tesseract-OCR\tesseract.exe";

    [GeneratedRegex(@"(?m)^Pages:\s*([0-9]+)\s*$")]
    private static partial Regex PageCount();

    public async Task<ReceiptRasterPage[]> Render(byte[] original, string format, CancellationToken ct)
    {
        if (format != "application/pdf")
        {
            var coder = format[6..];
            string[] arguments = ["-limit", "thread", "1", "-limit", "memory", "128MiB",
                "-limit", "map", "0", "-limit", "disk", "0", "-limit", "width", "6000",
                "-limit", "height", "6000", coder + ":-[0]", "-background", "white", "-alpha", "remove",
                "-colorspace", "sRGB", "-resize", "2400x2400>", "-depth", "8", "ppm:-"];
            var image = await Run("magick", arguments, original, RasterLimit, ct);
            if (image.ExitCode != 0) throw new InvalidDataException("Cannot decode receipt image.");
            return [new(ReceiptRaster.Parse(image.Output), 1)];
        }

        var info = await Run("pdfinfo", ["-"], original, TextLimit, ct);
        var count = PageCount().Match(Encoding.UTF8.GetString(info.Output)).Groups[1].Value;
        if (info.ExitCode != 0 || !int.TryParse(count, out var pages) || pages is < 1 or > PagesLimit)
            throw new InvalidDataException("Cannot determine a supported receipt page count.");
        var rendered = new List<ReceiptRasterPage>();
        for (var page = 1; page <= pages; page++)
        {
            var index = page.ToString(CultureInfo.InvariantCulture);
            var result = await Run("pdftoppm", ["-f", index, "-l", index, "-singlefile", "-hide-annotations", "-scale-to", "2000", "-"], original, RasterLimit, ct);
            if (result.ExitCode != 0) throw new InvalidDataException("Cannot render receipt page.");
            rendered.Add(new(ReceiptRaster.Parse(result.Output), page));
        }
        return rendered.ToArray();
    }

    public async Task<ReceiptObservations> Observe(ReceiptRaster crop, bool comparison, CancellationToken ct)
    {
        var lines = new List<ReceiptObservation>();
        var unavailable = new List<string>();
        var executable = settings.TesseractPath ?? (File.Exists(WindowsTesseract) ? WindowsTesseract : "tesseract");
        await ReadOcr(comparison ? "contrast" : "original", comparison ? "11" : "6", "printed");
        if (comparison)
        {
            // Chromatic marks are candidates for handwriting or stamps. Their OCR is independent.
            unavailable.Add("handwriting-classifier");
            if (crop.HasColoredInk(crop.Bounds)) await ReadOcr("colored-ink", "11", "handwriting-candidate");
            try
            {
                var qr = await Run("zbarimg", ["--quiet", "--xml", "--nodbus", "-Sdisable", "-Sqrcode.enable", "-"], crop.Encode(), TextLimit, ct);
                if (qr.ExitCode == 0)
                    foreach (var symbol in XDocument.Parse(Encoding.UTF8.GetString(qr.Output)).Descendants()
                                 .Where(x => x.Name.LocalName == "symbol"))
                    {
                        var data = symbol.Elements().FirstOrDefault(x => x.Name.LocalName == "data");
                        var polygon = symbol.Elements().FirstOrDefault(x => x.Name.LocalName == "polygon");
                        if (data is not null)
                            lines.Add(new(data.Value, BarcodeBounds(polygon, crop.Bounds), "zbar-qr", null, "qr"));
                    }
                else if (qr.ExitCode != 4) unavailable.Add("qr");
            }
            catch (Exception problem) when (problem is ReceiptToolUnavailable or System.Xml.XmlException or InvalidDataException)
            { unavailable.Add("qr"); }
        }
        return new(lines.ToArray(), unavailable.ToArray());

        async Task ReadOcr(string variant, string mode, string source)
        {
            try
            {
                var ocr = await Run(executable, ["stdin", "stdout", "-l", "fas+eng", "--psm", mode, "tsv"], crop.Encode(variant), TextLimit, ct);
                if (ocr.ExitCode != 0 || Encoding.UTF8.GetString(ocr.Errors).Contains("Failed loading language", StringComparison.Ordinal))
                {
                    unavailable.Add(source);
                    return;
                }
                lines.AddRange(ParseLines(Encoding.UTF8.GetString(ocr.Output), crop.Bounds, $"tesseract-psm{mode}-{variant}", source));
            }
            catch (ReceiptToolUnavailable) { unavailable.Add(source); }
        }
    }

    private static ReceiptBox BarcodeBounds(XElement? polygon, ReceiptBox crop)
    {
        var points = new List<ReceiptPoint>();
        foreach (var pair in ((string?)polygon?.Attribute("points") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = pair.Split(',');
            if (values.Length == 2 && int.TryParse(values[0], out var x) && int.TryParse(values[1], out var y) &&
                x >= 0 && x < crop.Width && y >= 0 && y < crop.Height) points.Add(new(x, y));
        }
        if (points.Count < 3) return crop;
        var left = points.Min(x => x.X);
        var top = points.Min(x => x.Y);
        return new(left, top, points.Max(x => x.X) - left + 1, points.Max(x => x.Y) - top + 1);
    }

    internal static ReceiptObservation[] ParseLines(string tsv, ReceiptBox crop, string method, string source)
    {
        var words = new List<(string Line, ReceiptBox Box, double Confidence, string Text)>();
        foreach (var record in tsv.Split('\n').Skip(1))
        {
            var columns = record.Split('\t', 12);
            if (columns.Length != 12 || columns[0] != "5" ||
                !int.TryParse(columns[6], out var x) || !int.TryParse(columns[7], out var y) ||
                !int.TryParse(columns[8], out var w) || !int.TryParse(columns[9], out var h) ||
                !double.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) ||
                x < 0 || y < 0 || w < 1 || h < 1 || w > crop.Width - x || h > crop.Height - y ||
                confidence is < 0 or > 100 || !double.IsFinite(confidence) || string.IsNullOrWhiteSpace(columns[11])) continue;
            words.Add((string.Join('.', columns[1..5]), new(x, y, w, h), confidence, columns[11].Trim()));
        }
        return words.GroupBy(x => x.Line).Take(100).Select(group =>
        {
            var left = group.Min(x => x.Box.X);
            var top = group.Min(x => x.Box.Y);
            return new ReceiptObservation(string.Join(' ', group.Select(x => x.Text)),
                new(left, top, group.Max(x => x.Box.Right) - left, group.Max(x => x.Box.Bottom) - top),
                method, group.Min(x => x.Confidence), source);
        }).ToArray();
    }

    private static async Task<(int ExitCode, byte[] Output, byte[] Errors)> Run(string executable, string[] arguments,
        byte[] input, int outputLimit, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["LC_ALL"] = "C";
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var tool = new Process { StartInfo = start };
        try { if (!tool.Start()) throw new ReceiptToolUnavailable(Path.GetFileName(executable)); }
        catch (Win32Exception) { throw new ReceiptToolUnavailable(Path.GetFileName(executable)); }
        using var processLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = processLimit.Token;
        try
        {
            var output = ReadBounded(tool.StandardOutput.BaseStream, outputLimit);
            var errors = ReadBounded(tool.StandardError.BaseStream, TextLimit);
            var sent = Send();
            await Task.WhenAll(sent, output, errors, tool.WaitForExitAsync(token));
            return (tool.ExitCode, await output, await errors);
        }
        finally
        {
            if (!tool.HasExited)
            {
                try { tool.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (tool.HasExited) { }
                await tool.WaitForExitAsync(CancellationToken.None);
            }
        }

        async Task Send()
        {
            try { await tool.StandardInput.BaseStream.WriteAsync(input, token); }
            catch (IOException) { /* Decoder may reject input early. */ }
            finally { tool.StandardInput.Close(); }
        }

        async Task<byte[]> ReadBounded(Stream stream, int maximum)
        {
            using var memory = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(buffer, token)) > 0)
            {
                if (memory.Length + count > maximum)
                {
                    processLimit.Cancel();
                    throw new InvalidDataException("Receipt process exceeded its output limit.");
                }
                memory.Write(buffer, 0, count);
            }
            return memory.ToArray();
        }
    }
}
