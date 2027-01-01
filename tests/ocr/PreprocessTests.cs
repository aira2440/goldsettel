#:project ../../ocr-service/src/Extraction/GoldSettle.Ocr.Extraction.csproj
#:property PublishAot=false
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GoldSettle.Ocr.Extraction;

// OCR-09A runnable synthetic standalone executable E2E over generated synthetic image files and
// the real local ImageMagick toolchain. No unit test framework, no xUnit, no in-process mocking,
// no database/network/provider and no private receipt samples.
// Single owned test file: run with `dotnet run tests/ocr/PreprocessTests.cs`.
return new PreprocessE2E().Run();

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

    public static void NotEqual<T>(T unexpected, T actual, string message)
    {
        if (EqualityComparer<T>.Default.Equals(unexpected, actual))
        {
            throw new CheckFailure($"{message}: did not expect '{unexpected}'");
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
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {exception.Message}");
        }
    }
}

internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

internal sealed class SyntheticImage
{
    private readonly byte[] _rgb;

    public SyntheticImage(int width, int height, byte r = 245, byte g = 245, byte b = 245)
    {
        Width = width;
        Height = height;
        _rgb = new byte[width * height * 3];
        Fill(0, 0, width, height, r, g, b);
    }

    public int Width { get; }

    public int Height { get; }

    public SyntheticImage Fill(int x0, int y0, int x1, int y1, byte r, byte g, byte b)
    {
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var index = (y * Width + x) * 3;
                _rgb[index] = r;
                _rgb[index + 1] = g;
                _rgb[index + 2] = b;
            }
        }

        return this;
    }

    public byte[] EncodePng() => PngCodec.Encode(Width, Height, _rgb);
}

internal static class PngCodec
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, byte[] rgb)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR", ihdr);

        var stride = width * 3;
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        {
            raw[y * (stride + 1)] = 0;
            Buffer.BlockCopy(rgb, y * stride, raw, y * (stride + 1) + 1, stride);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, typeBytes);
        crc = UpdateCrc(crc, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc ^ 0xFFFFFFFFu);
        stream.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, byte[] bytes)
    {
        foreach (var value in bytes)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}

internal sealed class PpmImage
{
    private PpmImage(int width, int height, byte[] rgb)
    {
        Width = width;
        Height = height;
        Rgb = rgb;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Rgb { get; }

    public (byte R, byte G, byte B) Pixel(int x, int y)
    {
        var index = (y * Width + x) * 3;
        return (Rgb[index], Rgb[index + 1], Rgb[index + 2]);
    }

    public int Luma(int x, int y)
    {
        var (r, g, b) = Pixel(x, y);
        return (r * 30 + g * 59 + b * 11) / 100;
    }

    public static PpmImage Load(string path)
    {
        var data = File.ReadAllBytes(path);
        var offset = 0;
        string Token()
        {
            while (offset < data.Length && IsWhitespace(data[offset]))
            {
                offset++;
            }

            while (offset < data.Length && data[offset] == (byte)'#')
            {
                while (offset < data.Length && data[offset] != (byte)'\n')
                {
                    offset++;
                }

                while (offset < data.Length && IsWhitespace(data[offset]))
                {
                    offset++;
                }
            }

            var start = offset;
            while (offset < data.Length && !IsWhitespace(data[offset]))
            {
                offset++;
            }

            return Encoding.ASCII.GetString(data, start, offset - start);
        }

        Check.Equal("P6", Token(), "PPM magic");
        Check.True(int.TryParse(Token(), out var width), "PPM width");
        Check.True(int.TryParse(Token(), out var height), "PPM height");
        Check.Equal("255", Token(), "PPM max value");
        Check.True(offset < data.Length && IsWhitespace(data[offset]), "PPM header terminator");
        offset++;
        Check.Equal(width * height * 3, data.Length - offset, "PPM payload length");
        var rgb = new byte[width * height * 3];
        Buffer.BlockCopy(data, offset, rgb, 0, rgb.Length);
        return new PpmImage(width, height, rgb);
    }

    private static bool IsWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}

internal sealed class PreprocessE2E
{
    private readonly Dictionary<string, string> _fixtureHashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _outputHashes = new(StringComparer.OrdinalIgnoreCase);
    private string _repoRoot = string.Empty;
    private string _tempRoot = string.Empty;
    private string _fixtureDir = string.Empty;
    private string _outDir = string.Empty;
    private string _workDir = string.Empty;
    private string? _magickPath;
    private string? _fixtureError;
    private string _basePng = string.Empty;
    private string _lowContrastPng = string.Empty;
    private string _rectPng = string.Empty;
    private string _largePng = string.Empty;
    private string _skewPng = string.Empty;
    private string _r90Png = string.Empty;
    private string _r180Png = string.Empty;
    private string _r270Png = string.Empty;
    private string _corruptPng = string.Empty;
    private string _emptyPng = string.Empty;

    public int Run()
    {
        _repoRoot = FindRepoRoot();
        _tempRoot = Path.Combine(Path.GetTempPath(), "gs-ocr-preprocess-e2e-" + Guid.NewGuid().ToString("N"));
        _fixtureDir = Path.Combine(_tempRoot, "fixtures");
        _outDir = Path.Combine(_tempRoot, "out");
        _workDir = Path.Combine(_tempRoot, "work");
        Directory.CreateDirectory(_fixtureDir);
        Directory.CreateDirectory(_outDir);
        Directory.CreateDirectory(_workDir);
        var runner = new CheckRunner();
        try
        {
            CreateFixtures();
            runner.Run("E2E-OCR09A-1 extraction-project-build-own-project", CheckBuild);
            runner.Run("E2E-OCR09A-1 toolchain-imagemagick-real-version", CheckToolchain);
            runner.Run("E2E-OCR09A-1 rotation-90-180-270-deterministic", CheckRotate);
            runner.Run("E2E-OCR09A-1 rotation-scoring-90-180-270-deterministic", CheckRotationScoring);
            runner.Run("E2E-OCR09A-1 deskew-deterministic-and-skew-reduced", CheckDeskew);
            runner.Run("E2E-OCR09A-1 perspective-rectify-deterministic", CheckRectify);
            runner.Run("E2E-OCR09A-1 contrast-threshold-deterministic", CheckContrastThreshold);
            runner.Run("E2E-OCR09A-1 colored-ink-isolation-deterministic", CheckColoredInk);
            runner.Run("E2E-OCR09A-1 upscale-deterministic", CheckUpscale);
            runner.Run("E2E-OCR09A-1 deterministic-output-hashes-and-original-sha-unchanged", CheckDeterminismSummary);
            runner.Run("E2E-OCR09A-2 limits-input-size-fail-closed", CheckInputLimit);
            runner.Run("E2E-OCR09A-2 limits-output-size-and-dimensions-fail-closed", CheckOutputLimits);
            runner.Run("E2E-OCR09A-2 timeout-fail-closed", CheckTimeout);
            runner.Run("E2E-OCR09A-2 tool-unavailable-and-invalid-input-fail-closed", CheckToolAndInputFailures);
            runner.Run("E2E-OCR09A-2 synthetic-safety-source-and-api-scan", CheckSyntheticSafety);
        }
        finally
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch (Exception)
            {
            }
        }

        Console.WriteLine($"PREPROCESS_E2E: {(runner.Failed == 0 ? "PASS" : "FAIL")} passed={runner.Passed} failed={runner.Failed} skipped=0");
        return runner.Failed == 0 ? 0 : 1;
    }

    private void CreateFixtures()
    {
        _basePng = Path.Combine(_fixtureDir, "synthetic-base.png");
        _lowContrastPng = Path.Combine(_fixtureDir, "synthetic-lowcontrast.png");
        _rectPng = Path.Combine(_fixtureDir, "synthetic-rectify.png");
        _largePng = Path.Combine(_fixtureDir, "synthetic-large.png");
        _skewPng = Path.Combine(_fixtureDir, "synthetic-skew.png");
        _r90Png = Path.Combine(_fixtureDir, "synthetic-base-r90.png");
        _r180Png = Path.Combine(_fixtureDir, "synthetic-base-r180.png");
        _r270Png = Path.Combine(_fixtureDir, "synthetic-base-r270.png");
        _corruptPng = Path.Combine(_fixtureDir, "synthetic-corrupt.bin");
        _emptyPng = Path.Combine(_fixtureDir, "synthetic-empty.bin");

        var baseImage = new SyntheticImage(160, 120)
            .Fill(12, 8, 148, 14, 20, 20, 20)
            .Fill(12, 26, 110, 30, 20, 20, 20)
            .Fill(12, 38, 110, 42, 20, 20, 20)
            .Fill(12, 50, 110, 54, 20, 20, 20)
            .Fill(118, 22, 146, 42, 200, 20, 20)
            .Fill(118, 46, 146, 56, 20, 40, 200)
            .Fill(12, 80, 90, 90, 180, 180, 180)
            .Fill(12, 100, 80, 106, 60, 60, 60);
        File.WriteAllBytes(_basePng, baseImage.EncodePng());

        var lowContrast = new SyntheticImage(120, 80)
            .Fill(10, 15, 110, 25, 180, 180, 180)
            .Fill(10, 35, 110, 45, 180, 180, 180)
            .Fill(10, 55, 110, 65, 180, 180, 180);
        File.WriteAllBytes(_lowContrastPng, lowContrast.EncodePng());

        var rect = new SyntheticImage(200, 160)
            .Fill(20, 15, 62, 55, 220, 30, 30)
            .Fill(148, 12, 192, 52, 30, 200, 30)
            .Fill(152, 122, 196, 158, 30, 30, 220)
            .Fill(18, 120, 64, 158, 230, 210, 20)
            .Fill(95, 75, 125, 95, 20, 20, 20);
        File.WriteAllBytes(_rectPng, rect.EncodePng());

        var large = new SyntheticImage(1200, 900);
        for (var y = 20; y < 840; y += 80)
        {
            large.Fill(30, y, 1000, y + 20, 40, 40, 40);
        }

        File.WriteAllBytes(_largePng, large.EncodePng());
        File.WriteAllBytes(_corruptPng, Encoding.ASCII.GetBytes("synthetic corrupt image bytes - not an image"));
        File.WriteAllBytes(_emptyPng, Array.Empty<byte>());

        _magickPath = PreprocessToolchain.LocateMagick();
        if (_magickPath is null)
        {
            _fixtureError = "local ImageMagick toolchain was not located";
        }
        else
        {
            _fixtureError = TryCreateMagickFixture(_basePng, _skewPng, ["-rotate", "4", "-background", "white"])
                ?? TryCreateMagickFixture(_basePng, _r90Png, ["-rotate", "90"])
                ?? TryCreateMagickFixture(_basePng, _r180Png, ["-rotate", "180"])
                ?? TryCreateMagickFixture(_basePng, _r270Png, ["-rotate", "270"]);
        }

        foreach (var path in new[] { _basePng, _lowContrastPng, _rectPng, _largePng, _skewPng, _r90Png, _r180Png, _r270Png })
        {
            if (File.Exists(path))
            {
                _fixtureHashes[path] = FileSha256(path);
            }
        }
    }

    private string? TryCreateMagickFixture(string input, string output, string[] operations)
    {
        var args = new List<string> { input };
        args.AddRange(operations);
        args.AddRange(["-strip", "-depth", "8", "PNG24:" + ForwardPath(output)]);
        var result = RunProcess(_magickPath!, args.ToArray(), _workDir, 60);
        if (result.ExitCode != 0 || !File.Exists(output))
        {
            return $"fixture tool failed exit={result.ExitCode} stderr={result.Stderr}";
        }

        return null;
    }

    private void RequireMagickFixture()
    {
        if (!string.IsNullOrEmpty(_fixtureError))
        {
            throw new CheckFailure(_fixtureError!);
        }
    }

    private string RequireMagick()
    {
        RequireMagickFixture();
        return _magickPath ?? throw new CheckFailure("local ImageMagick toolchain unavailable");
    }

    private void CheckBuild()
    {
        var projectPath = Path.Combine(_repoRoot, "ocr-service", "src", "Extraction", "GoldSettle.Ocr.Extraction.csproj");
        var build = RunProcess("dotnet", ["build", projectPath, "--nologo"], _repoRoot, 240);
        Check.Equal(0, build.ExitCode, $"extraction project build exit code; stdout={build.Stdout}; stderr={build.Stderr}");
        Check.Contains(build.Stdout, "0 Warning(s)", "extraction project build has zero warnings");
        Check.Contains(build.Stdout, "0 Error(s)", "extraction project build has zero errors");
        var dllPath = Path.Combine(_repoRoot, "ocr-service", "src", "Extraction", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Extraction.dll");
        Check.True(File.Exists(dllPath), "extraction project assembly was produced");
        Console.WriteLine("INFO extraction-build exit=0 warnings=0 errors=0");
    }

    private void CheckToolchain()
    {
        var magick = RequireMagick();
        Check.True(File.Exists(magick), "local ImageMagick executable exists");
        var version = RunProcess(magick, ["-version"], _workDir, 60);
        Check.Equal(0, version.ExitCode, "ImageMagick version exits 0");
        var text = version.Stdout + version.Stderr;
        Check.Contains(text, "ImageMagick 7.1.2-39", "pinned local ImageMagick version");
        Check.Contains(text, "Q16 x64", "local ImageMagick build");
        var firstLine = text.Split('\n')[0].Trim();
        Console.WriteLine($"INFO tool={firstLine} exe_sha256={FileSha256(magick)}");
    }

    private void CheckRotate()
    {
        var baseSha = FileSha256(_basePng);
        foreach (var angle in new[] { 90, 180, 270 })
        {
            var outA = Path.Combine(_outDir, $"rotate-{angle}-a.png");
            var outB = Path.Combine(_outDir, $"rotate-{angle}-b.png");
            var first = Preprocessor.Rotate(_basePng, outA, angle);
            var second = Preprocessor.Rotate(_basePng, outB, angle);
            AssertSucceeded(first, $"rotate {angle} first");
            AssertSucceeded(second, $"rotate {angle} second");
            Check.Equal(baseSha, first.OriginalSha256, $"rotate {angle} original SHA-256");
            Check.Equal(baseSha, second.OriginalSha256, $"rotate {angle} original SHA-256 second");
            Check.Equal(first.OutputSha256, second.OutputSha256, $"rotate {angle} deterministic output hash");
            Check.Equal(first.OutputSha256, FileSha256(outA), $"rotate {angle} output hash A");
            Check.Equal(second.OutputSha256, FileSha256(outB), $"rotate {angle} output hash B");
            var expectedWidth = angle == 180 ? 160 : 120;
            var expectedHeight = angle == 180 ? 120 : 160;
            Check.Equal(expectedWidth, first.OutputWidth, $"rotate {angle} width");
            Check.Equal(expectedHeight, first.OutputHeight, $"rotate {angle} height");
            Check.Equal(angle, first.AppliedAngle, $"rotate {angle} applied angle");
            AssertMagickDimensions(first.OutputWidth, first.OutputHeight, outA);
            Check.Equal(baseSha, FileSha256(_basePng), $"rotate {angle} original bytes unchanged");
            AssertNoTemp(_outDir);
            _outputHashes[outA] = first.OutputSha256!;
            RecordInfo("rotate", $"angle={angle}", first.OutputSha256!, first.OriginalSha256!);
        }

        foreach (var invalidAngle in new[] { 0, 45, -90, 360 })
        {
            var invalidOut = Path.Combine(_outDir, $"rotate-invalid-{invalidAngle}.png");
            var result = Preprocessor.Rotate(_basePng, invalidOut, invalidAngle);
            Check.True(!result.Succeeded, $"rotate {invalidAngle} must fail closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"rotate {invalidAngle} failure code");
            Check.True(!File.Exists(invalidOut), $"rotate {invalidAngle} leaves no output");
            AssertNoTemp(_outDir);
        }

        var samePath = Preprocessor.Rotate(_basePng, _basePng, 90);
        Check.True(!samePath.Succeeded, "rotate output=source must fail closed");
        Check.Equal(PreprocessContract.FailureInvalidOptions, samePath.FailureCode, "rotate output=source failure code");
        Check.Equal(baseSha, FileSha256(_basePng), "rotate output=source leaves original bytes unchanged");
    }

    private void CheckRotationScoring()
    {
        RequireMagickFixture();
        var baseSha = FileSha256(_basePng);
        var first = Preprocessor.ScoreRotations(_basePng);
        var second = Preprocessor.ScoreRotations(_basePng);
        AssertSucceeded(first, "score base first");
        AssertSucceeded(second, "score base second");
        Check.Equal(baseSha, first.OriginalSha256, "score base original SHA-256");
        Check.Equal(baseSha, second.OriginalSha256, "score base original SHA-256 second");
        Check.Equal(160, first.Width, "score base width");
        Check.Equal(120, first.Height, "score base height");
        Check.Equal(0, first.BestAngle, "score base best angle");
        AssertRotationEqual(first, second, "score base deterministic");
        AssertScoreCandidates(first);
        Check.Equal(4, first.Candidates.Count, "score candidates count");
        Check.True(first.Candidates.Single(c => c.Angle == 0).LineBands > first.Candidates.Single(c => c.Angle == 90).LineBands,
            "upright synthetic horizontal lines outrank quarter turn line bands");
        Check.True(first.Candidates.Single(c => c.Angle == 0).Score > first.Candidates.Single(c => c.Angle == 180).Score,
            "top-bias tie-break separates 0 from 180");
        RecordInfo("rotation-score", "input=base best=0", $"{first.BestAngle}", baseSha);
        Console.WriteLine("INFO rotation-score base=" + string.Join(";", first.Candidates.Select(c => $"{c.Angle}:{c.Score}:bands={c.LineBands}")));

        var cases = new[]
        {
            (_r90Png, 270, "input-rotated-90"),
            (_r180Png, 180, "input-rotated-180"),
            (_r270Png, 90, "input-rotated-270"),
        };
        foreach (var (path, expectedBest, label) in cases)
        {
            var inputSha = FileSha256(path);
            var report = Preprocessor.ScoreRotations(path);
            var repeat = Preprocessor.ScoreRotations(path);
            AssertSucceeded(report, $"score {label}");
            AssertSucceeded(repeat, $"score {label} repeat");
            Check.Equal(inputSha, report.OriginalSha256, $"score {label} original SHA-256");
            Check.Equal(inputSha, FileSha256(path), $"score {label} original bytes unchanged");
            Check.Equal(expectedBest, report.BestAngle, $"score {label} best angle");
            AssertRotationEqual(report, repeat, $"score {label} deterministic");
            AssertScoreCandidates(report);
            Console.WriteLine($"INFO rotation-score input={label} best={report.BestAngle} candidates=" +
                string.Join(";", report.Candidates.Select(c => $"{c.Angle}:{c.Score}:bands={c.LineBands}")));
        }

        var corrupt = Preprocessor.ScoreRotations(_corruptPng);
        Check.True(!corrupt.Succeeded, "score corrupt input fails closed");
        Check.Equal(PreprocessContract.FailureInvalidInput, corrupt.FailureCode, "score corrupt failure code");
        Check.Equal(0, corrupt.Candidates.Count, "score corrupt returns no candidates");

        var tooLarge = Preprocessor.ScoreRotations(_basePng, new PreprocessLimits { MaxInputBytes = 64 });
        Check.True(!tooLarge.Succeeded, "score input limit fails closed");
        Check.Equal(PreprocessContract.FailureInputTooLarge, tooLarge.FailureCode, "score input limit failure code");

        Check.Equal(baseSha, FileSha256(_basePng), "scoring leaves base bytes unchanged");
    }

    private void CheckDeskew()
    {
        var magick = RequireMagick();
        var skewSha = FileSha256(_skewPng);
        var outA = Path.Combine(_outDir, "deskew-a.png");
        var outB = Path.Combine(_outDir, "deskew-b.png");
        var first = Preprocessor.Deskew(_skewPng, outA);
        var second = Preprocessor.Deskew(_skewPng, outB);
        AssertSucceeded(first, "deskew first");
        AssertSucceeded(second, "deskew second");
        Check.Equal(skewSha, first.OriginalSha256, "deskew original SHA-256");
        Check.Equal(first.OutputSha256, second.OutputSha256, "deskew deterministic output hash");
        Check.Equal(first.OutputSha256, FileSha256(outA), "deskew output hash A");
        Check.True(first.OutputWidth > 0 && first.OutputHeight > 0, "deskew output dimensions positive");
        Check.True(first.OutputWidth <= PreprocessContract.DefaultMaxOutputWidth && first.OutputHeight <= PreprocessContract.DefaultMaxOutputHeight, "deskew output within default bounds");
        AssertMagickDimensions(first.OutputWidth, first.OutputHeight, outA);
        var beforeVariance = RowProjectionVariance(magick, _skewPng);
        var afterVariance = RowProjectionVariance(magick, outA);
        Check.True(afterVariance > beforeVariance, $"deskew increases horizontal row projection variance ({beforeVariance:0.##} -> {afterVariance:0.##})");
        Check.Equal(skewSha, FileSha256(_skewPng), "deskew original bytes unchanged");
        AssertNoTemp(_outDir);
        _outputHashes[outA] = first.OutputSha256!;
        RecordInfo("deskew", $"row_variance={beforeVariance:0.##}->{afterVariance:0.##}", first.OutputSha256!, first.OriginalSha256!);

        foreach (var invalid in new[] { 0d, 100d, -1d, double.NaN })
        {
            var invalidOut = Path.Combine(_outDir, "deskew-invalid.png");
            var result = Preprocessor.Deskew(_skewPng, invalidOut, invalid);
            Check.True(!result.Succeeded, $"deskew {invalid} fails closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"deskew {invalid} failure code");
            Check.True(!File.Exists(invalidOut), $"deskew {invalid} leaves no output");
            AssertNoTemp(_outDir);
        }
    }

    private void CheckRectify()
    {
        var magick = RequireMagick();
        var rectSha = FileSha256(_rectPng);
        var quad = new PerspectiveQuad(
            new ImagePoint(40, 35),
            new ImagePoint(170, 30),
            new ImagePoint(175, 142),
            new ImagePoint(40, 140));
        var outA = Path.Combine(_outDir, "rectify-a.png");
        var outB = Path.Combine(_outDir, "rectify-b.png");
        var first = Preprocessor.RectifyPerspective(_rectPng, outA, quad, 160, 120);
        var second = Preprocessor.RectifyPerspective(_rectPng, outB, quad, 160, 120);
        AssertSucceeded(first, "rectify first");
        AssertSucceeded(second, "rectify second");
        Check.Equal(rectSha, first.OriginalSha256, "rectify original SHA-256");
        Check.Equal(first.OutputSha256, second.OutputSha256, "rectify deterministic output hash");
        Check.Equal(160, first.OutputWidth, "rectify width");
        Check.Equal(120, first.OutputHeight, "rectify height");
        AssertMagickDimensions(160, 120, outA);
        var ppm = MagickToPpm(magick, outA, Path.Combine(_workDir, "rectify-a.ppm"));
        var tl = ppm.Pixel(5, 5);
        var tr = ppm.Pixel(154, 5);
        var br = ppm.Pixel(154, 114);
        var bl = ppm.Pixel(5, 114);
        var center = ppm.Pixel(80, 60);
        Check.True(tl.R > 180 && tl.G < 80 && tl.B < 80, $"rectify TL marker red (got {tl})");
        Check.True(tr.G > 160 && tr.R < 90 && tr.B < 90, $"rectify TR marker green (got {tr})");
        Check.True(br.B > 180 && br.R < 90 && br.G < 90, $"rectify BR marker blue (got {br})");
        Check.True(bl.R > 180 && bl.G > 160 && bl.B < 90, $"rectify BL marker yellow (got {bl})");
        Check.True(center.R < 70 && center.G < 70 && center.B < 70, $"rectify center marker black (got {center})");
        Check.Equal(rectSha, FileSha256(_rectPng), "rectify original bytes unchanged");
        AssertNoTemp(_outDir);
        _outputHashes[outA] = first.OutputSha256!;
        RecordInfo("rectify", "quad=40,35-170,30-175,142-40,140->160x120", first.OutputSha256!, first.OriginalSha256!);

        var invalidCases = new (PerspectiveQuad Quad, string Label)[]
        {
            (new PerspectiveQuad(new ImagePoint(300, 10), new ImagePoint(170, 30), new ImagePoint(175, 142), new ImagePoint(40, 140)), "outside"),
            (new PerspectiveQuad(new ImagePoint(40, 35), new ImagePoint(40, 35), new ImagePoint(175, 142), new ImagePoint(40, 140)), "duplicate"),
            (new PerspectiveQuad(new ImagePoint(20, 20), new ImagePoint(180, 140), new ImagePoint(180, 20), new ImagePoint(20, 140)), "crossed"),
        };
        foreach (var (invalidQuad, label) in invalidCases)
        {
            var invalidOut = Path.Combine(_outDir, $"rectify-invalid-{label}.png");
            var result = Preprocessor.RectifyPerspective(_rectPng, invalidOut, invalidQuad, 160, 120);
            Check.True(!result.Succeeded, $"rectify {label} fails closed");
            Check.Equal(PreprocessContract.FailureInvalidPerspective, result.FailureCode, $"rectify {label} failure code");
            Check.True(!File.Exists(invalidOut), $"rectify {label} leaves no output");
            AssertNoTemp(_outDir);
        }

        var tooWide = Preprocessor.RectifyPerspective(
            _rectPng,
            Path.Combine(_outDir, "rectify-too-wide.png"),
            quad,
            160,
            120,
            new PreprocessLimits { MaxOutputWidth = 100 });
        Check.True(!tooWide.Succeeded, "rectify output width limit fails closed");
        Check.Equal(PreprocessContract.FailureOutputTooLarge, tooWide.FailureCode, "rectify output width limit failure code");
        AssertNoTemp(_outDir);
    }

    private void CheckContrastThreshold()
    {
        var magick = RequireMagick();
        var baseSha = FileSha256(_basePng);
        var lowSha = FileSha256(_lowContrastPng);
        var contrastA = Path.Combine(_outDir, "contrast-a.png");
        var contrastB = Path.Combine(_outDir, "contrast-b.png");
        var contrastFirst = Preprocessor.Contrast(_basePng, contrastA);
        var contrastSecond = Preprocessor.Contrast(_basePng, contrastB);
        AssertSucceeded(contrastFirst, "contrast first");
        AssertSucceeded(contrastSecond, "contrast second");
        Check.Equal(baseSha, contrastFirst.OriginalSha256, "contrast original SHA-256");
        Check.Equal(contrastFirst.OutputSha256, contrastSecond.OutputSha256, "contrast deterministic output hash");
        Check.Equal(160, contrastFirst.OutputWidth, "contrast width");
        Check.Equal(120, contrastFirst.OutputHeight, "contrast height");
        var contrastPpm = MagickToPpm(magick, contrastA, Path.Combine(_workDir, "contrast-a.ppm"));
        var contrastMidtone = contrastPpm.Luma(50, 85);
        Check.True(contrastMidtone is > 60 and < 240, $"contrast keeps grayscale midtone (got {contrastMidtone})");
        Check.True(contrastPpm.Luma(50, 10) < 40, $"contrast stretches dark synthetic bar dark (got {contrastPpm.Luma(50, 10)})");
        Check.True(contrastPpm.Luma(150, 100) > 240, $"contrast keeps synthetic paper light (got {contrastPpm.Luma(150, 100)})");
        Check.Equal(baseSha, FileSha256(_basePng), "contrast original bytes unchanged");
        _outputHashes[contrastA] = contrastFirst.OutputSha256!;
        RecordInfo("contrast", "strength=3 midpoint=50", contrastFirst.OutputSha256!, contrastFirst.OriginalSha256!);

        var thresholdA = Path.Combine(_outDir, "threshold-a.png");
        var thresholdB = Path.Combine(_outDir, "threshold-b.png");
        var thresholdFirst = Preprocessor.Threshold(_lowContrastPng, thresholdA);
        var thresholdSecond = Preprocessor.Threshold(_lowContrastPng, thresholdB);
        AssertSucceeded(thresholdFirst, "threshold first");
        AssertSucceeded(thresholdSecond, "threshold second");
        Check.Equal(lowSha, thresholdFirst.OriginalSha256, "threshold original SHA-256");
        Check.Equal(thresholdFirst.OutputSha256, thresholdSecond.OutputSha256, "threshold deterministic output hash");
        Check.Equal(120, thresholdFirst.OutputWidth, "threshold width");
        Check.Equal(80, thresholdFirst.OutputHeight, "threshold height");
        var thresholdPpm = MagickToPpm(magick, thresholdA, Path.Combine(_workDir, "threshold-a.ppm"));
        for (var y = 0; y < thresholdPpm.Height; y++)
        {
            for (var x = 0; x < thresholdPpm.Width; x++)
            {
                var (r, g, b) = thresholdPpm.Pixel(x, y);
                Check.True(r == g && g == b && (r == 0 || r == 255), $"threshold output is bilevel at {x},{y} (got {r},{g},{b})");
            }
        }

        Check.Equal(0, thresholdPpm.Luma(60, 20), "threshold synthetic ink black");
        Check.Equal(255, thresholdPpm.Luma(5, 5), "threshold synthetic paper white");
        Check.Equal(lowSha, FileSha256(_lowContrastPng), "threshold original bytes unchanged");
        AssertNoTemp(_outDir);
        _outputHashes[thresholdA] = thresholdFirst.OutputSha256!;
        RecordInfo("threshold", "percent=50", thresholdFirst.OutputSha256!, thresholdFirst.OriginalSha256!);

        foreach (var (label, result) in new[]
        {
            ("contrast strength 0", Preprocessor.Contrast(_lowContrastPng, Path.Combine(_outDir, "contrast-bad1.png"), 0, 50)),
            ("contrast strength 11", Preprocessor.Contrast(_lowContrastPng, Path.Combine(_outDir, "contrast-bad2.png"), 11, 50)),
            ("contrast midpoint 5", Preprocessor.Contrast(_lowContrastPng, Path.Combine(_outDir, "contrast-bad3.png"), 3, 5)),
            ("threshold 0", Preprocessor.Threshold(_lowContrastPng, Path.Combine(_outDir, "threshold-bad1.png"), 0)),
            ("threshold 100", Preprocessor.Threshold(_lowContrastPng, Path.Combine(_outDir, "threshold-bad2.png"), 100)),
        })
        {
            Check.True(!result.Succeeded, $"{label} fails closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"{label} failure code");
        }

        AssertNoTemp(_outDir);
    }

    private void CheckColoredInk()
    {
        var magick = RequireMagick();
        var baseSha = FileSha256(_basePng);
        var outA = Path.Combine(_outDir, "colored-ink-a.png");
        var outB = Path.Combine(_outDir, "colored-ink-b.png");
        var first = Preprocessor.IsolateColoredInk(_basePng, outA);
        var second = Preprocessor.IsolateColoredInk(_basePng, outB);
        AssertSucceeded(first, "colored-ink first");
        AssertSucceeded(second, "colored-ink second");
        Check.Equal(baseSha, first.OriginalSha256, "colored-ink original SHA-256");
        Check.Equal(first.OutputSha256, second.OutputSha256, "colored-ink deterministic output hash");
        Check.Equal(160, first.OutputWidth, "colored-ink width");
        Check.Equal(120, first.OutputHeight, "colored-ink height");
        var ppm = MagickToPpm(magick, outA, Path.Combine(_workDir, "colored-ink-a.ppm"));
        Check.Equal(0, ppm.Luma(130, 30), "red synthetic ink isolated black");
        Check.Equal(0, ppm.Luma(130, 50), "blue synthetic ink isolated black");
        Check.Equal(255, ppm.Luma(50, 85), "neutral gray synthetic bar isolated white");
        Check.Equal(255, ppm.Luma(50, 10), "neutral dark bar isolated white");
        Check.Equal(255, ppm.Luma(150, 100), "paper isolated white");
        Check.Equal(baseSha, FileSha256(_basePng), "colored-ink original bytes unchanged");
        AssertNoTemp(_outDir);
        _outputHashes[outA] = first.OutputSha256!;
        RecordInfo("colored-ink-isolation", "saturation=15", first.OutputSha256!, first.OriginalSha256!);

        foreach (var invalid in new[] { 0d, 100d, -5d })
        {
            var result = Preprocessor.IsolateColoredInk(_basePng, Path.Combine(_outDir, $"colored-ink-invalid-{invalid}.png"), invalid);
            Check.True(!result.Succeeded, $"colored-ink {invalid} fails closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"colored-ink {invalid} failure code");
        }

        AssertNoTemp(_outDir);
    }

    private void CheckUpscale()
    {
        var baseSha = FileSha256(_basePng);
        var outA = Path.Combine(_outDir, "upscale-2x-a.png");
        var outB = Path.Combine(_outDir, "upscale-2x-b.png");
        var first = Preprocessor.Upscale(_basePng, outA, 2);
        var second = Preprocessor.Upscale(_basePng, outB, 2);
        AssertSucceeded(first, "upscale 2x first");
        AssertSucceeded(second, "upscale 2x second");
        Check.Equal(baseSha, first.OriginalSha256, "upscale original SHA-256");
        Check.Equal(first.OutputSha256, second.OutputSha256, "upscale deterministic output hash");
        Check.Equal(320, first.OutputWidth, "upscale 2x width");
        Check.Equal(240, first.OutputHeight, "upscale 2x height");
        Check.Equal(2, first.AppliedScale, "upscale applied scale");
        AssertMagickDimensions(320, 240, outA);
        Check.Equal(baseSha, FileSha256(_basePng), "upscale original bytes unchanged");
        _outputHashes[outA] = first.OutputSha256!;
        RecordInfo("upscale", "factor=2", first.OutputSha256!, first.OriginalSha256!);

        var out4 = Path.Combine(_outDir, "upscale-4x.png");
        var fourth = Preprocessor.Upscale(_basePng, out4, 4);
        AssertSucceeded(fourth, "upscale 4x");
        Check.Equal(640, fourth.OutputWidth, "upscale 4x width");
        Check.Equal(480, fourth.OutputHeight, "upscale 4x height");
        AssertMagickDimensions(640, 480, out4);
        _outputHashes[out4] = fourth.OutputSha256!;
        RecordInfo("upscale", "factor=4", fourth.OutputSha256!, fourth.OriginalSha256!);

        foreach (var invalid in new[] { 0, 1, 5, -2 })
        {
            var result = Preprocessor.Upscale(_basePng, Path.Combine(_outDir, $"upscale-invalid-{invalid}.png"), invalid);
            Check.True(!result.Succeeded, $"upscale {invalid} fails closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"upscale {invalid} failure code");
        }

        AssertNoTemp(_outDir);
    }

    private void CheckDeterminismSummary()
    {
        Check.True(_fixtureHashes.Count > 0, "synthetic fixture hashes recorded");
        foreach (var pair in _fixtureHashes)
        {
            if (!File.Exists(pair.Key))
            {
                throw new CheckFailure($"fixture disappeared: {Path.GetFileName(pair.Key)}");
            }

            Check.Equal(pair.Value, FileSha256(pair.Key), $"fixture original SHA-256 unchanged: {Path.GetFileName(pair.Key)}");
        }

        Check.True(_outputHashes.Count >= 10, $"multiple deterministic variant outputs recorded (got {_outputHashes.Count})");
        foreach (var pair in _outputHashes)
        {
            Check.True(File.Exists(pair.Key), $"variant output exists: {Path.GetFileName(pair.Key)}");
            Check.Equal(pair.Value, FileSha256(pair.Key), $"variant output hash re-verified: {Path.GetFileName(pair.Key)}");
        }

        AssertNoTemp(_outDir);
        AssertNoTemp(_fixtureDir);
        Console.WriteLine($"INFO deterministic-summary fixtures={_fixtureHashes.Count} outputs={_outputHashes.Count} original_sha_unchanged=true");
    }

    private void CheckInputLimit()
    {
        var baseSha = FileSha256(_basePng);
        var output = Path.Combine(_outDir, "input-limit.png");
        var result = Preprocessor.Rotate(_basePng, output, 90, new PreprocessLimits { MaxInputBytes = 64 });
        Check.True(!result.Succeeded, "input byte limit fails closed");
        Check.Equal(PreprocessContract.FailureInputTooLarge, result.FailureCode, "input byte limit failure code");
        Check.True(!File.Exists(output), "input byte limit leaves no output");
        AssertNoTemp(_outDir);
        Check.Equal(baseSha, FileSha256(_basePng), "input byte limit leaves original unchanged");

        var dimensionOutput = Path.Combine(_outDir, "dimension-limit.png");
        var dimensionResult = Preprocessor.Rotate(_largePng, dimensionOutput, 90, new PreprocessLimits { MaxInputDimension = 100 });
        Check.True(!dimensionResult.Succeeded, "input dimension limit fails closed");
        Check.Equal(PreprocessContract.FailureInputTooLarge, dimensionResult.FailureCode, "input dimension limit failure code");
        Check.True(!File.Exists(dimensionOutput), "input dimension limit leaves no output");
        AssertNoTemp(_outDir);
        Check.Equal(_fixtureHashes[_largePng], FileSha256(_largePng), "input dimension limit leaves large fixture unchanged");
    }

    private void CheckOutputLimits()
    {
        var baseSha = FileSha256(_basePng);
        var byteOutput = Path.Combine(_outDir, "output-byte-limit.png");
        var byteResult = Preprocessor.Rotate(_basePng, byteOutput, 90, new PreprocessLimits { MaxOutputBytes = 32 });
        Check.True(!byteResult.Succeeded, "output byte limit fails closed");
        Check.Equal(PreprocessContract.FailureOutputTooLarge, byteResult.FailureCode, "output byte limit failure code");
        Check.True(!File.Exists(byteOutput), "output byte limit leaves no output");
        AssertNoTemp(_outDir);

        var widthOutput = Path.Combine(_outDir, "output-width-limit.png");
        var widthResult = Preprocessor.Upscale(_basePng, widthOutput, 2, new PreprocessLimits { MaxOutputWidth = 200 });
        Check.True(!widthResult.Succeeded, "output dimension limit fails closed");
        Check.Equal(PreprocessContract.FailureOutputTooLarge, widthResult.FailureCode, "output dimension limit failure code");
        Check.True(!File.Exists(widthOutput), "output dimension limit leaves no output");
        AssertNoTemp(_outDir);

        var pixelOutput = Path.Combine(_outDir, "output-pixel-limit.png");
        var pixelResult = Preprocessor.Threshold(_basePng, pixelOutput, 50, new PreprocessLimits { MaxOutputPixels = 1_000 });
        Check.True(!pixelResult.Succeeded, "output pixel limit fails closed");
        Check.Equal(PreprocessContract.FailureOutputTooLarge, pixelResult.FailureCode, "output pixel limit failure code");
        Check.True(!File.Exists(pixelOutput), "output pixel limit leaves no output");
        AssertNoTemp(_outDir);

        var deskewOutput = Path.Combine(_outDir, "deskew-output-width-limit.png");
        var deskewResult = Preprocessor.Deskew(_skewPng, deskewOutput, 40, new PreprocessLimits { MaxOutputWidth = 170 });
        Check.True(!deskewResult.Succeeded, "post-run deskew dimension limit fails closed");
        Check.Equal(PreprocessContract.FailureOutputTooLarge, deskewResult.FailureCode, "post-run deskew dimension limit failure code");
        Check.True(!File.Exists(deskewOutput), "post-run deskew dimension limit leaves no output");
        AssertNoTemp(_outDir);

        foreach (var (label, result) in new[]
        {
            ("timeout 0", Preprocessor.Rotate(_basePng, Path.Combine(_outDir, "bad-opt-timeout.png"), 90, new PreprocessLimits { TimeoutMilliseconds = 0 })),
            ("memory 0", Preprocessor.Rotate(_basePng, Path.Combine(_outDir, "bad-opt-memory.png"), 90, new PreprocessLimits { MemoryLimitMiB = 0 })),
            ("dimension 0", Preprocessor.Rotate(_basePng, Path.Combine(_outDir, "bad-opt-dim.png"), 90, new PreprocessLimits { MaxInputDimension = 0 })),
            ("blank tool path", Preprocessor.Rotate(_basePng, Path.Combine(_outDir, "bad-opt-tool.png"), 90, new PreprocessLimits { MagickPath = "   " })),
        })
        {
            Check.True(!result.Succeeded, $"{label} invalid options fail closed");
            Check.Equal(PreprocessContract.FailureInvalidOptions, result.FailureCode, $"{label} failure code");
        }

        AssertNoTemp(_outDir);
        Check.Equal(baseSha, FileSha256(_basePng), "output limits leave base fixture unchanged");
    }

    private void CheckTimeout()
    {
        var magick = RequireMagick();
        var baseSha = FileSha256(_basePng);
        var output = Path.Combine(_outDir, "timeout.png");
        var stopwatch = Stopwatch.StartNew();
        var result = Preprocessor.Rotate(_basePng, output, 90, new PreprocessLimits { TimeoutMilliseconds = 1 });
        stopwatch.Stop();
        Check.True(!result.Succeeded, "timeout fails closed");
        Check.Equal(PreprocessContract.FailureTimeout, result.FailureCode, "timeout failure code");
        Check.True(!File.Exists(output), "timeout leaves no output");
        Check.True(stopwatch.ElapsedMilliseconds < 10_000, $"timeout returned promptly ({stopwatch.ElapsedMilliseconds} ms)");
        AssertNoTemp(_outDir);
        Check.Equal(baseSha, FileSha256(_basePng), "timeout leaves original bytes unchanged");

        var scoreStopwatch = Stopwatch.StartNew();
        var score = Preprocessor.ScoreRotations(_basePng, new PreprocessLimits { TimeoutMilliseconds = 1 });
        scoreStopwatch.Stop();
        Check.True(!score.Succeeded, "scoring timeout fails closed");
        Check.Equal(PreprocessContract.FailureTimeout, score.FailureCode, "scoring timeout failure code");
        Check.True(scoreStopwatch.ElapsedMilliseconds < 10_000, $"scoring timeout returned promptly ({scoreStopwatch.ElapsedMilliseconds} ms)");
        Check.Equal(baseSha, FileSha256(_basePng), "scoring timeout leaves original bytes unchanged");
        Console.WriteLine($"INFO timeout exit=timeout file_variant_ms={stopwatch.ElapsedMilliseconds} scoring_ms={scoreStopwatch.ElapsedMilliseconds} tool={Path.GetFileName(magick)}");
    }

    private void CheckToolAndInputFailures()
    {
        var baseSha = FileSha256(_basePng);
        var nonexistentTool = Path.Combine(_tempRoot, "no-such-magick.exe");
        var missingToolResult = Preprocessor.Rotate(_basePng, Path.Combine(_outDir, "missing-tool.png"), 90, new PreprocessLimits { MagickPath = nonexistentTool });
        Check.True(!missingToolResult.Succeeded, "missing tool fails closed");
        Check.Equal(PreprocessContract.FailureToolUnavailable, missingToolResult.FailureCode, "missing tool failure code");
        Check.Null(PreprocessToolchain.LocateMagick(new PreprocessLimits { MagickPath = nonexistentTool }), "missing tool cannot be located");
        AssertNoTemp(_outDir);

        var corruptSha = FileSha256(_corruptPng);
        var corruptResult = Preprocessor.Rotate(_corruptPng, Path.Combine(_outDir, "corrupt.png"), 90);
        Check.True(!corruptResult.Succeeded, "corrupt input fails closed");
        Check.Equal(PreprocessContract.FailureInvalidInput, corruptResult.FailureCode, "corrupt input failure code");
        Check.True(!File.Exists(Path.Combine(_outDir, "corrupt.png")), "corrupt input leaves no output");
        Check.Equal(corruptSha, FileSha256(_corruptPng), "corrupt input bytes unchanged");
        AssertNoTemp(_outDir);

        var missingInput = Preprocessor.Rotate(Path.Combine(_fixtureDir, "does-not-exist.png"), Path.Combine(_outDir, "missing-input.png"), 90);
        Check.True(!missingInput.Succeeded, "missing input fails closed");
        Check.Equal(PreprocessContract.FailureInputMissing, missingInput.FailureCode, "missing input failure code");

        var emptyInput = Preprocessor.Rotate(_emptyPng, Path.Combine(_outDir, "empty-input.png"), 90);
        Check.True(!emptyInput.Succeeded, "empty input fails closed");
        Check.Equal(PreprocessContract.FailureInvalidInput, emptyInput.FailureCode, "empty input failure code");

        var missingDirectory = Preprocessor.Rotate(_basePng, Path.Combine(_tempRoot, "absent-dir", "out.png"), 90);
        Check.True(!missingDirectory.Succeeded, "missing output directory fails closed");
        Check.Equal(PreprocessContract.FailureIoError, missingDirectory.FailureCode, "missing output directory failure code");

        AssertNoTemp(_outDir);
        Check.Equal(baseSha, FileSha256(_basePng), "tool/input failures leave base fixture unchanged");
    }

    private void CheckSyntheticSafety()
    {
        var sourcePath = Path.Combine(_repoRoot, "ocr-service", "src", "Extraction", "Preprocess.cs");
        var source = File.ReadAllText(sourcePath);
        var code = StripComments(source);
        var forbiddenSourceTokens = new[]
        {
            "bank", "mellat", "melli", "saderat", "tejarat", "saman", "parsian", "pasargad", "sepah",
            "keshavarzi", "refah", "maskan", "ayandeh", "resalat", "postbank", "blubank", "jiring",
            "shaparak", "sadad", "zarinpal", "approval", "approve", "autopass", "auto-pass", "confidence",
            "tracking", "payment", "receipt", "amount", "currency", "rial", "toman", "\"irr\"",
            "http" + "://", "https" + "://", "httpclient", "webrequest", "socket", "dns", "sqlconnection", "npgsql",
            "password", "bearer", "-----begin",
        };
        foreach (var token in forbiddenSourceTokens)
        {
            Check.DoesNotContain(code.ToLowerInvariant(), token, "Preprocess.cs has no private/bank/business/network token");
        }

        foreach (var required in new[]
        {
            "magick.exe", "-limit", "-rotate", "-deskew", "-distort", "-sigmoidal-contrast", "-threshold",
            "-colorspace", "-filter", "-resize", "identify", "ProcessStartInfo", "SHA256", "PNG24:",
        })
        {
            Check.Contains(source, required, $"Preprocess.cs invokes the real local toolchain primitive {required}");
        }

        Check.Contains(source, "No network", "Preprocess.cs documents no-network scope");
        Check.Contains(source, "no bank", "Preprocess.cs documents no-bank scope");

        var testSource = File.ReadAllText(SourceFilePath());
        foreach (var token in new[] { "Http" + "Client", "Sql" + "Connection", "Npg" + "sql", "http" + "://", "https" + "://" })
        {
            Check.DoesNotContain(testSource, token, "standalone E2E uses no network or database client");
        }

        var publicMethods = typeof(Preprocessor)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Check.Equal(
            "Contrast,Deskew,IsolateColoredInk,RectifyPerspective,Rotate,ScoreRotations,Threshold,Upscale",
            string.Join(",", publicMethods),
            "Preprocessor exposes exactly the bounded variant methods");
        var forbiddenApiTokens = new[] { "approval", "approve", "autopass", "confidence", "bank", "tracking", "payment", "receipt", "amount", "currency" };
        foreach (var name in publicMethods.Concat(typeof(PreprocessContract).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => field.Name)))
        {
            foreach (var token in forbiddenApiTokens)
            {
                Check.DoesNotContain(name.ToLowerInvariant(), token, "public API has no bank/business decision token");
            }
        }

        Check.Equal("15000", PreprocessContract.DefaultTimeoutMilliseconds.ToString(), "default timeout constant sanity");
        Check.True(PreprocessContract.MaxTimeoutMilliseconds <= 60_000, "timeout hard cap bounded");
        Check.True(PreprocessContract.HardMaxInputBytes <= 128 * 1024 * 1024, "input hard cap bounded");
        Check.True(PreprocessContract.HardMaxOutputBytes <= 128 * 1024 * 1024, "output hard cap bounded");
        Check.True(PreprocessContract.HardMaxImageDimension <= 12_000, "image dimension hard cap bounded");

        Console.WriteLine("INFO synthetic-safety source_reflection=clean network_db=absent bank_labels_rules=absent original_sha_verified=true");
    }

    private static string StripComments(string source)
    {
        var block = Regex.Replace(source, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        return Regex.Replace(block, @"//[^\r\n]*", " ");
    }

    private void AssertSucceeded(PreprocessResult result, string label)
    {
        if (!result.Succeeded)
        {
            throw new CheckFailure($"{label} failed code={result.FailureCode} detail={result.FailureDetail}");
        }

        Check.Null(result.FailureCode, $"{label} success has no failure code");
        Check.NotNull(result.OriginalSha256, $"{label} original sha256 present");
        Check.NotNull(result.OutputSha256, $"{label} output sha256 present");
        Check.True(result.OutputBytes > 0, $"{label} output bytes positive");
    }

    private void AssertSucceeded(RotationScoreReport report, string label)
    {
        if (!report.Succeeded)
        {
            throw new CheckFailure($"{label} failed code={report.FailureCode} detail={report.FailureDetail}");
        }

        Check.Null(report.FailureCode, $"{label} success has no failure code");
        Check.NotNull(report.OriginalSha256, $"{label} original sha256 present");
    }

    private void AssertScoreCandidates(RotationScoreReport report)
    {
        Check.Equal(4, report.Candidates.Count, "rotation scoring has four candidates");
        Check.Equal("0,90,180,270", string.Join(",", report.Candidates.Select(candidate => candidate.Angle)), "rotation scoring candidate angles");
        Check.True(report.Candidates.All(candidate => candidate.LineBands >= 0 && candidate.ColumnBands >= 0 && candidate.InkPixels >= 0), "rotation scoring metrics non-negative");
    }

    private void AssertRotationEqual(RotationScoreReport first, RotationScoreReport second, string label)
    {
        Check.Equal(first.Width, second.Width, $"{label} width");
        Check.Equal(first.Height, second.Height, $"{label} height");
        Check.Equal(first.BestAngle, second.BestAngle, $"{label} best angle");
        Check.Equal(first.OriginalSha256, second.OriginalSha256, $"{label} original sha256");
        Check.Equal(first.Candidates.Count, second.Candidates.Count, $"{label} candidate count");
        for (var index = 0; index < first.Candidates.Count; index++)
        {
            Check.Equal(first.Candidates[index], second.Candidates[index], $"{label} candidate {index}");
        }
    }

    private void AssertMagickDimensions(int expectedWidth, int expectedHeight, string imagePath)
    {
        var magick = RequireMagick();
        var result = RunProcess(magick, ["identify", "-format", "%w %h", imagePath], _workDir, 60);
        Check.Equal(0, result.ExitCode, $"magick identify exit for {Path.GetFileName(imagePath)}");
        Check.Equal($"{expectedWidth} {expectedHeight}", result.Stdout.Trim(), $"magick identify dimensions for {Path.GetFileName(imagePath)}");
    }

    private static PpmImage MagickToPpm(string magick, string sourcePath, string ppmPath)
    {
        var result = RunProcess(magick, [sourcePath, "-depth", "8", "PPM:" + ForwardPath(ppmPath)], Path.GetDirectoryName(ppmPath)!, 60);
        Check.Equal(0, result.ExitCode, $"magick PPM conversion for {Path.GetFileName(sourcePath)}; stderr={result.Stderr}");
        return PpmImage.Load(ppmPath);
    }

    private static double RowProjectionVariance(string magick, string imagePath)
    {
        var ppmPath = Path.Combine(Path.GetTempPath(), "gs-ocr-preprocess-rowvar-" + Guid.NewGuid().ToString("N") + ".ppm");
        try
        {
            var ppm = MagickToPpm(magick, imagePath, ppmPath);
            var counts = new double[ppm.Height];
            for (var y = 0; y < ppm.Height; y++)
            {
                for (var x = 0; x < ppm.Width; x++)
                {
                    if (ppm.Luma(x, y) < PreprocessContract.InkLumaCutoff)
                    {
                        counts[y]++;
                    }
                }
            }

            var mean = counts.Average();
            return counts.Sum(count => (count - mean) * (count - mean)) / counts.Length;
        }
        finally
        {
            try
            {
                if (File.Exists(ppmPath))
                {
                    File.Delete(ppmPath);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private static void AssertNoTemp(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        var leftovers = Directory.GetFiles(directory, "*preprocess-tmp*", SearchOption.AllDirectories);
        Check.Equal(0, leftovers.Length, $"no temporary preprocess artifacts remain ({string.Join(",", leftovers.Select(Path.GetFileName))})");
    }

    private static void RecordInfo(string variant, string parameters, string outputSha, string originalSha) =>
        Console.WriteLine($"INFO variant={variant} {parameters} output_sha256={outputSha} original_sha256={originalSha} original_unchanged=true");

    private static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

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
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            throw new CheckFailure($"'{Path.GetFileName(fileName)}' timed out after {timeoutSeconds}s");
        }

        return new ProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string ForwardPath(string path) => path.Replace('\\', '/');

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile) ?? throw new CheckFailure("Cannot resolve source directory.");
        var root = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        if (!File.Exists(Path.Combine(root, "ocr-service", "src", "Extraction", "GoldSettle.Ocr.Extraction.csproj")))
        {
            throw new CheckFailure($"Cannot locate repository root from '{directory}'.");
        }

        return root;
    }

    private static string SourceFilePath([CallerFilePath] string sourceFile = "") => sourceFile;
}
