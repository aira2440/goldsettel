using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed class ReceiptToolFactAttribute : FactAttribute
{
    public ReceiptToolFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_RECEIPT_TOOLS") != "1")
            Skip = "Set GOLDSETTLE_TEST_RECEIPT_TOOLS=1 with ImageMagick, Poppler and Tesseract (fas+eng) installed.";
    }
}

public sealed partial class BaselineTests
{
    private static readonly ReceiptBox ReceiptLine = new(25, 30, 180, 55);
    private static ReceiptObservation Printed(string text) => new(text, ReceiptLine, "fixture-print", 99);

    [Fact]
    public async Task S09TwoRegionsKeepOneOriginalAndSeparateAmountFeeAndIdentifiers()
    {
        var reader = new ReceiptReader(new(), new FixtureDocument(TwoRegions()),
            new FixtureVision([Printed("مبلغ: ۸۰۰٬۰۰۰ ریال"), Printed("کارمزد: ۲۰ تومان"), Printed("شماره پیگیری: ۰۰۱۲۳۴۵۶"),
                Printed("شماره فرم: ۰۰۶"), Printed("شماره مرجع: ۰۰۲"), Printed("شماره درخواست: ۰۰۳"),
                Printed("شماره تراکنش: ۰۰۴"), Printed("صاحب حساب: نام ساختگی"), Printed("متصدی: نام دیگر")]));
        var reading = await reader.Read("%PDF-synthetic"u8.ToArray(), "application/pdf", "original", 2, default);
        Assert.Equal("review", reading.Outcome);
        Assert.Equal(2, reading.SourceRevision);
        var page = Assert.Single(reading.Pages);
        Assert.Equal(2, page.Slips.Length);
        Assert.Equal(2, page.Slips.Select(x => x.Id).Distinct().Count());
        Assert.All(page.Slips, slip =>
        {
            Assert.StartsWith("0:original:p1:", slip.Id);
            Assert.Equal(4, slip.OriginalCorners.Length);
            Assert.All(slip.OriginalCorners, corner =>
            {
                Assert.InRange(corner.X, slip.Region.X, slip.Region.X + slip.Region.Width - 1);
                Assert.InRange(corner.Y, slip.Region.Y, slip.Region.Y + slip.Region.Height - 1);
            });
            Assert.Equal(800_000L, slip.AmountIrr);
            Assert.Equal(200L, slip.FeeIrr);
            Assert.Equal("00123456", slip.Fields["tracking"]);
            Assert.Equal("006", slip.Fields["form"]);
            Assert.Equal("002", slip.Fields["reference"]);
            Assert.Equal("003", slip.Fields["request"]);
            Assert.Equal("004", slip.Fields["transaction"]);
            Assert.Null(slip.Depositor);
        });
    }

    [Fact]
    public async Task S09UnknownAndConflictEvidenceQuarantinesFieldsWithoutOpeningQr()
    {
        var stampPage = TwoRegions(withStamp: true);
        var reader = new ReceiptReader(new(), new FixtureDocument(stampPage), new FixtureVision([
            Printed("amount: 100 IRR") with { Bounds = new(1,1,100,10) },
            Printed("amount in words: دویست ریال") with { Bounds = new(1,1,100,10) },
            Printed("tracking: 00?41"), Printed("form: 00222") with { Bounds = new(1,1,100,10) },
            new("tracking: 00142",new(1,1,100,10),"fixture-handwriting",95,"handwriting"),
            new("tracking: 00143",new(1,1,100,10),"fixture-qr",null,"qr"),
            new("https://synthetic.invalid/receipt",stampPage.Bounds,"fixture-qr",null,"qr")]));
        var reading = await reader.Read("%PDF-synthetic"u8.ToArray(), null, "digest", 0, default);
        var stamped = reading.Pages[0].Slips[0];
        Assert.Contains("tracking", stamped.Uncertain);
        Assert.Contains("amount", stamped.Uncertain);
        Assert.Null(stamped.AmountIrr);
        Assert.Null(stamped.Fields["tracking"]);
        Assert.Null(stamped.Depositor);
        Assert.Equal("00222", stamped.Fields["form"]);
        Assert.Contains(stamped.Evidence, x => x is { Raw: "00?41", Normalized: null, Source: "printed" });
        Assert.Contains(stamped.Evidence, x => x is { Raw: "00142", Source: "handwriting" });
        Assert.Contains(stamped.Evidence, x => x is { Raw: "00143", Source: "qr" });
        Assert.Contains(stamped.Evidence, x => x is { Raw: "https://synthetic.invalid/receipt", Normalized: null });
    }

    [Fact]
    public async Task S09StampOverReadableDigitMakesTrackingUncertain()
    {
        var reader = new ReceiptReader(new(), new FixtureDocument(TwoRegions(withStamp: true)),
            new FixtureVision([Printed("tracking: 00041")]));
        var reading = await reader.Read("%PDF-synthetic"u8.ToArray(), null, "digest", 0, default);
        Assert.Contains("tracking", reading.Pages[0].Slips[0].Uncertain);
        Assert.Null(reading.Pages[0].Slips[0].Fields["tracking"]);
        Assert.Equal("00041", reading.Pages[0].Slips[1].Fields["tracking"]);
    }

    [Fact]
    public async Task S09UnsupportedAndDisabledStayWithOriginalForManualReview()
    {
        var brokenTool = new FixtureDocument();
        var reader = new ReceiptReader(new(), brokenTool, new FixtureVision([]));
        var unsupported = await reader.Read("<svg/>"u8.ToArray(), "image/svg+xml", "digest", 0, default);
        Assert.Equal("unsupported", unsupported.Outcome);
        Assert.Empty(unsupported.Pages);
        var off = new ReceiptReader(new(ReceiptReaderEnabled: false), brokenTool, new FixtureVision([]));
        Assert.Equal("disabled", (await off.Read("%PDF-"u8.ToArray(), null, "digest", 0, default)).Outcome);
        Assert.Equal(0, brokenTool.RenderCalls);
    }

    [Fact]
    public async Task S09WorkerStoresUnsupportedOriginalAndReprocessingAppendsScopedEvidence()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        const int telegramId = 678;
        using (var host = sandbox.Host(telegram, new FakeModel()))
        using (var client = Client(host))
        {
            telegram.Enqueue(new { update_id = 1, message = new { message_id = telegramId, date = Sent,
                from = new { id = CustomerSender, is_bot = false }, chat = new { id = Group21, type = "supergroup" },
                document = new { file_id = "synthetic", mime_type = "image/svg+xml" } } });
            var done = await Until(client, state => Rows(state).Length == 1 && Row(state, telegramId).GetProperty("status").GetString() == "review");
            var row = Row(done, telegramId);
            var id = row.GetProperty("id").GetInt32();
            var initial = Assert.Single(row.GetProperty("receiptReadings").EnumerateArray());
            Assert.Equal("unsupported", initial.GetProperty("outcome").GetString());
            var digest = Convert.ToHexString(SHA256.HashData([1, 2, 3]));
            Assert.Equal(digest, initial.GetProperty("originalDigest").GetString());
            Assert.Equal(id, initial.GetProperty("attachmentId").GetInt32());
            Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetByteArrayAsync("/api/file/" + id));
            Assert.Empty(done.GetProperty("state").GetProperty("entries").EnumerateArray());
            Assert.Empty(telegram.Sent);
        }
        using var restart = sandbox.Host(new FakeTelegram(), new FakeModel());
        using var reopened = Client(restart);
        using var result = await reopened.PostAsJsonAsync("/api/message/1/analyse-receipt", new { });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var rowAfter = Row(await State(reopened), telegramId);
        Assert.Equal(new[] { 1, 2 }, rowAfter.GetProperty("receiptReadings").EnumerateArray().Select(x => x.GetProperty("version").GetInt32()));
        Assert.Equal("review", rowAfter.GetProperty("status").GetString());
        Assert.Equal(new byte[] { 1, 2, 3 }, await reopened.GetByteArrayAsync("/api/file/1"));
    }

    [Theory]
    [InlineData("tracking: 00?41", null)]
    [InlineData("form: 00041", null)]
    [InlineData("reference: 00041", null)]
    [InlineData("tracking: 00041", "00041")]
    public async Task S09TrackingContractDoesNotBypassLegacySingleMessagePosting(string line, string? expected)
    {
        using var sandbox = new Sandbox(reviewPolicy: new(true, 60, new() { [Owner] = 2 }));
        using var pilot = new Pilot(PilotSettings.Load(AppContext.BaseDirectory));
        var when = DateTimeOffset.FromUnixTimeSeconds(Sent);
        var account = pilot.AddIncoming(Group12, 700, CustomerSender, "text", "synthetic", when, null, null, "", null)!;
        pilot.CompleteTelegram(pilot.NextTelegramJob(false)!, "account", "synthetic", null, null);
        var order = LegacyOrderFixture.Add(pilot, new(1, "12", "21", Day, 100, 0, "DEMO-4821", account.Id, Group12, Group21));
        var row = pilot.AddIncoming(Group21, 701, CustomerSender, "document", "", when, null, "synthetic", ".pdf", null)!;
        var job = pilot.NextTelegramJob(true)!;
        var bytes = "%PDF-synthetic"u8.ToArray();
        var original = pilot.Originals.Store(row.Id, ".pdf", bytes);
        var reader = new ReceiptReader(new(), new FixtureDocument(TwoRegions()),
            new FixtureVision([Printed(line), Printed("amount: 100 IRR"), Printed("مبلغ به حروف: صد ریال")]));
        var reading = await reader.Read(bytes, "application/pdf", original.Digest, row.Revision, default, row.Id);
        Assert.True(pilot.CompleteTelegram(job, "receipt", "synthetic", original, null, reading: reading));
        var stored = pilot.Snapshot().Messages.Single(x => x.Id == row.Id);
        var version = Assert.Single(stored.ReceiptReadings!);
        Assert.All(version.Pages[0].Slips, slip =>
        {
            Assert.Equal(expected, slip.Fields["tracking"]);
            Assert.Equal(100L, slip.AmountIrr);
        });
        var review = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)).Take(1));
        Assert.Equal(expected, review.Tracking);
        var claimed = pilot.ChangeReview(OwnerAccount, row.Id, new(review.SlipId, review.Version, "claim"));
        Assert.Throws<PilotException>(() => pilot.ChangeReview(OwnerAccount, row.Id, new(claimed.SlipId,
            claimed.Version, "recheck", Reason: "synthetic", OrderId: order.Id)));
        Assert.Empty(pilot.Snapshot().Entries);
        Assert.Equal(0L, Assert.Single(pilot.Snapshot().Orders).Paid);
        var disabled = new ReceiptReader(new(ReceiptReaderEnabled: false), new FixtureDocument(), new FixtureVision([]));
        var rollback = await disabled.Read(bytes, "application/pdf", original.Digest, row.Revision, default, row.Id);
        Assert.Equal("disabled", pilot.SaveReceiptAnalysis(OwnerAccount, pilot.ReceiptForAnalysis(OwnerAccount, row.Id).Row, rollback).Outcome);
        var after = pilot.Snapshot().Messages.Single(x => x.Id == row.Id);
        Assert.Equal(expected, after.ReceiptReadings![0].Pages[0].Slips[0].Fields["tracking"]);
        Assert.Equal(new[] { 1, 2 }, after.ReceiptReadings.Select(x => x.Version));
        Assert.Equal(bytes, pilot.Originals.Read(after));
    }

    [Fact]
    public async Task S09CorrectsRotationAndTracesPerspectiveQuad()
    {
        const int width = 300, height = 500;
        var pixels = new byte[width * height * 3];
        for (var y = 40; y < 460; y++)
            for (var x = 25 + y / 12; x < 280 - y / 12; x++)
                pixels.AsSpan((y * width + x) * 3, 3).Fill(255);
        var reader = new ReceiptReader(new(), new FixtureDocument(new ReceiptRaster(width, height, pixels)),
            new RotationFixture());
        var reading = await reader.Read("%PDF-synthetic"u8.ToArray(), null, "digest", 0, default);
        var slip = Assert.Single(Assert.Single(reading.Pages).Slips);
        Assert.Equal(90, slip.Rotation);
        Assert.True(slip.CropWidth > slip.CropHeight);
        Assert.NotEqual(slip.OriginalCorners[0].X, slip.OriginalCorners[3].X);
        Assert.Equal("00041", slip.Fields["tracking"]);
    }

    private sealed class RotationFixture : IReceiptVision
    {
        public Task<ReceiptObservations> Observe(ReceiptRaster crop, bool comparison, CancellationToken ct) =>
            Task.FromResult(new ReceiptObservations(crop.Width < crop.Height
                ? [] : [Printed("tracking: 00041") with { Method = comparison ? "rotated-contrast" : "rotated" }], []));
    }

    [ReceiptToolFact]
    public async Task S09RealPdfAndLocalOcrSmoke()
    {
        var settings = new OcrSettings(TimeoutSeconds: 60);
        var tools = new LocalReceiptTools(settings);
        var reader = new ReceiptReader(settings, tools, tools);
        var pdf = MakePdf();
        var reading = await reader.Read(pdf, "application/pdf", "digest", 0, default);
        Assert.Equal("review", reading.Outcome);
        Assert.Equal(new[] { 1, 2 }, reading.Pages.Select(x => x.Number));
        foreach (var page in reading.Pages)
        {
            var slip = Assert.Single(page.Slips);
            var methods = slip.Evidence.GroupBy(x => x.Method).ToArray();
            Assert.Contains(methods, x => x.Key == "tesseract-psm6-original");
            Assert.Contains(methods, x => x.Key == "tesseract-psm11-contrast");
            foreach (var method in methods)
                output.WriteLine($"Page {page.Number} {method.Key}: {string.Join(" | ", method.Select(x => x.Label + "=" + x.Raw))}");
            Assert.Equal(800000L, slip.AmountIrr);
            Assert.Equal(200L, slip.FeeIrr);
            Assert.Equal("00123456", slip.Fields["tracking"]);
        }

        var mixedPdf = MakePdf(withColoredInk: true);
        var mixed = await reader.Read(mixedPdf, "application/pdf", "synthetic-ink", 0, default);
        Assert.Equal("review", mixed.Outcome);
        Assert.Contains("handwriting-classifier", mixed.Unavailable);
        foreach (var slip in mixed.Pages.SelectMany(x => x.Slips))
        {
            var printed = Assert.Single(slip.Evidence, x => x is { Method: "tesseract-psm6-original", Label: "tracking", Raw: "00123456" });
            var ink = Assert.Single(slip.Evidence, x => x is { Source: "handwriting-candidate", Label: "tracking" });
            Assert.Equal("00123457", ink.Raw.Replace(" ", ""));
            Assert.False(printed.Bounds.Overlaps(ink.Bounds));
            Assert.Contains("tracking", slip.Uncertain);
            Assert.Null(slip.Fields["tracking"]);
            output.WriteLine($"Page {slip.Page} ink comparison: {printed.Raw} vs {ink.Raw}");
        }

        var sample = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_RECEIPT_PERSIAN");
        var qr = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_RECEIPT_QR");
        if (qr is not null)
        {
            var code = await reader.Read(await File.ReadAllBytesAsync(qr), "image/png", "synthetic-qr", 0, default);
            Assert.Equal("review", code.Outcome);
            Assert.Contains(code.Pages.SelectMany(x => x.Slips).SelectMany(x => x.Evidence),
                x => x is { Source: "qr", Raw: "00123456", Label: "tracking" });
            Assert.All(code.Pages.SelectMany(x => x.Slips), slip =>
            {
                Assert.Null(slip.Fields["tracking"]);
                var barcode = Assert.Single(slip.Evidence, x => x.Source == "qr");
                Assert.InRange(barcode.Bounds.Width, 1, slip.CropWidth - 1);
            });
        }
        if (sample is null) return;
        var persian = await reader.Read(await File.ReadAllBytesAsync(sample), "image/png", "synthetic-persian", 0, default);
        Assert.Equal("review", persian.Outcome);
        Assert.All(persian.Pages.SelectMany(x => x.Slips), slip =>
        {
            Assert.Null(slip.AmountIrr);
            Assert.Null(slip.Fields["tracking"]);
        });
        var observations = persian.Pages.SelectMany(x => x.Slips).SelectMany(x => x.Evidence);
        foreach (var method in observations.GroupBy(x => x.Method))
            output.WriteLine($"Persian {method.Key}: {string.Join(" | ", method.Select(x => x.Label + "=" + x.Raw))}");
    }

    private sealed class FixtureDocument(params ReceiptRaster[] pages) : IReceiptDocument
    {
        public int RenderCalls;
        public Task<ReceiptRasterPage[]> Render(byte[] original, string format, CancellationToken ct)
        {
            RenderCalls++;
            return Task.FromResult(pages.Select((x, i) => new ReceiptRasterPage(x, i + 1)).ToArray());
        }
    }

    private sealed class FixtureVision(ReceiptObservation[] lines) : IReceiptVision
    {
        public Task<ReceiptObservations> Observe(ReceiptRaster crop, bool comparison, CancellationToken ct) =>
            Task.FromResult(new ReceiptObservations(comparison
                ? lines.Select(x => x with { Method = x.Method + "-contrast" }).ToArray() : lines, []));
    }

    private static ReceiptRaster TwoRegions(bool withStamp = false)
    {
        const int width = 620, height = 250;
        var pixels = new byte[width * height * 3];
        for (var y = 10; y < 230; y++)
            for (var x = 10; x < 280; x++) pixels.AsSpan((y * width + x) * 3, 3).Fill(255);
        for (var y = 10; y < 230; y++)
            for (var x = 325; x < 600; x++) pixels.AsSpan((y * width + x) * 3, 3).Fill(255);
        if (withStamp)
            for (var y = 47; y < 61; y++)
                for (var x = 153; x < 169; x++) pixels.AsSpan((y * width + x) * 3, 3).Fill(100);
        if (withStamp)
            for (var y = 47; y < 61; y++)
                for (var x = 153; x < 169; x++) pixels[(y * width + x) * 3] = 220;
        return new(width, height, pixels);
    }

    private static byte[] MakePdf(bool withColoredInk = false)
    {
        var text = "BT /F1 23 Tf 40 280 Td (amount: 800000 IRR) Tj 0 -45 Td (fee: 200 IRR) Tj 0 -45 Td (tracking: 00123456) Tj ET";
        if (withColoredInk) text += " 1 0 0 rg BT /F1 23 Tf 40 95 Td (tracking: 00123457) Tj ET";
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 450 330] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R >>";
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            page, page, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", $"<< /Length {text.Length} >>\nstream\n{text}\nendstream"];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer << /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
