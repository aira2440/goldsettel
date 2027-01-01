using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GoldSettle.Ocr.Extraction;

// OCR-09A - bank-agnostic deterministic preprocessing variants over a real local ImageMagick process.
//
// Scope: deterministic image transforms (quarter-turn rotation, OCR-free rotation scoring, deskew,
// perspective rectification, grayscale contrast, binary threshold, colored-ink isolation, upscale)
// with explicit bounded time/size/resource limits and fail-closed results. This file contains no
// bank names, no bank labels, no bank rules and no payment/approval/confidence policy; every image
// threshold is a generic image-processing parameter, not a business decision. Input files are
// opened read-only and their SHA-256 is verified unchanged before and after every operation; output
// is written to a unique temporary file and published atomically only after all checks pass.
// No network, database, provider, receipt sample or external service is used.

/// <summary>Stable constants and bounded limits of the OCR-09A preprocessing contract.</summary>
public static class PreprocessContract
{
    public const int SchemaVersion = 1;

    public const int MinTimeoutMilliseconds = 1;
    public const int MaxTimeoutMilliseconds = 60_000;
    public const int DefaultTimeoutMilliseconds = 15_000;

    public const int HardMaxInputBytes = 128 * 1024 * 1024;
    public const int DefaultMaxInputBytes = 32 * 1024 * 1024;
    public const int HardMaxOutputBytes = 128 * 1024 * 1024;
    public const int DefaultMaxOutputBytes = 32 * 1024 * 1024;

    public const int HardMaxImageDimension = 12_000;
    public const int DefaultMaxInputDimension = 6_000;
    public const int DefaultMaxOutputWidth = 4_000;
    public const int DefaultMaxOutputHeight = 4_000;
    public const long HardMaxOutputPixels = 40_000_000;
    public const long DefaultMaxOutputPixels = 16_000_000;

    public const int MinMemoryLimitMiB = 16;
    public const int MaxMemoryLimitMiB = 1024;
    public const int DefaultMemoryLimitMiB = 128;

    public const int MaxScoreDimension = 1_200;
    public const int MaxStderrBytes = 64 * 1024;
    public const int MaxIdentifyBytes = 256;

    public const int MinUpscaleFactor = 2;
    public const int MaxUpscaleFactor = 4;

    // Generic ink/paper binarization cutoff for OCR-free rotation scoring only (not a business threshold).
    public const int InkLumaCutoff = 128;

    public const string VariantRotate = "rotate";
    public const string VariantRotationScore = "rotation-score";
    public const string VariantDeskew = "deskew";
    public const string VariantRectify = "rectify";
    public const string VariantContrast = "contrast";
    public const string VariantThreshold = "threshold";
    public const string VariantColoredInk = "colored-ink-isolation";
    public const string VariantUpscale = "upscale";

    public const string FailureInvalidOptions = "invalid-options";
    public const string FailureInputMissing = "input-missing";
    public const string FailureInputTooLarge = "input-too-large";
    public const string FailureInputModified = "input-modified";
    public const string FailureInvalidInput = "invalid-input";
    public const string FailureInvalidPerspective = "invalid-perspective";
    public const string FailureToolUnavailable = "tool-unavailable";
    public const string FailureTimeout = "timeout";
    public const string FailureResourceLimit = "resource-limit";
    public const string FailureOutputTooLarge = "output-too-large";
    public const string FailureOutputInvalid = "output-invalid";
    public const string FailureProcessFailed = "process-failed";
    public const string FailureIoError = "io-error";
}

/// <summary>Caller-supplied bounds; invalid or excessive values fail closed as invalid-options.</summary>
public sealed record PreprocessLimits
{
    public int TimeoutMilliseconds { get; init; } = PreprocessContract.DefaultTimeoutMilliseconds;
    public int MaxInputBytes { get; init; } = PreprocessContract.DefaultMaxInputBytes;
    public int MaxOutputBytes { get; init; } = PreprocessContract.DefaultMaxOutputBytes;
    public int MaxInputDimension { get; init; } = PreprocessContract.DefaultMaxInputDimension;
    public int MaxOutputWidth { get; init; } = PreprocessContract.DefaultMaxOutputWidth;
    public int MaxOutputHeight { get; init; } = PreprocessContract.DefaultMaxOutputHeight;
    public long MaxOutputPixels { get; init; } = PreprocessContract.DefaultMaxOutputPixels;
    public int MemoryLimitMiB { get; init; } = PreprocessContract.DefaultMemoryLimitMiB;
    public string? MagickPath { get; init; }

    public static PreprocessLimits Default => new();

    internal void Validate()
    {
        if (TimeoutMilliseconds is < PreprocessContract.MinTimeoutMilliseconds or > PreprocessContract.MaxTimeoutMilliseconds)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Timeout limit is outside the supported range.");
        }

        if (MaxInputBytes is < 1 or > PreprocessContract.HardMaxInputBytes)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Input byte limit is outside the supported range.");
        }

        if (MaxOutputBytes is < 1 or > PreprocessContract.HardMaxOutputBytes)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output byte limit is outside the supported range.");
        }

        if (MaxInputDimension is < 1 or > PreprocessContract.HardMaxImageDimension)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Input dimension limit is outside the supported range.");
        }

        if (MaxOutputWidth is < 1 or > PreprocessContract.HardMaxImageDimension ||
            MaxOutputHeight is < 1 or > PreprocessContract.HardMaxImageDimension)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output dimension limit is outside the supported range.");
        }

        if (MaxOutputPixels is < 1 or > PreprocessContract.HardMaxOutputPixels)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output pixel limit is outside the supported range.");
        }

        if (MemoryLimitMiB is < PreprocessContract.MinMemoryLimitMiB or > PreprocessContract.MaxMemoryLimitMiB)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Memory limit is outside the supported range.");
        }

        if (MagickPath is not null && string.IsNullOrWhiteSpace(MagickPath))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Configured local tool path is invalid.");
        }
    }
}

/// <summary>Result of one file-to-file preprocessing variant. Failures carry a stable value-free code.</summary>
public sealed record PreprocessResult(
    bool Succeeded,
    string Variant,
    string? FailureCode,
    string? FailureDetail,
    string? OriginalSha256,
    string? OutputSha256,
    int OutputWidth,
    int OutputHeight,
    long OutputBytes,
    int? AppliedAngle = null,
    int? AppliedScale = null);

/// <summary>Integer pixel coordinate in a source image.</summary>
public sealed record ImagePoint(int X, int Y);

/// <summary>Perspective source quad in clock-wise order; rectified to the requested output rectangle.</summary>
public sealed record PerspectiveQuad(ImagePoint TopLeft, ImagePoint TopRight, ImagePoint BottomRight, ImagePoint BottomLeft);

/// <summary>Deterministic OCR-free orientation candidate scored by horizontal line-band count and ink bias.</summary>
public sealed record RotationCandidate(int Angle, long Score, int LineBands, int ColumnBands, long InkPixels, long TopBias);

/// <summary>Report of deterministic rotation candidates (angles are clockwise degrees to apply to the input).</summary>
public sealed record RotationScoreReport(
    bool Succeeded,
    string? FailureCode,
    string? FailureDetail,
    string? OriginalSha256,
    int Width,
    int Height,
    int BestAngle,
    IReadOnlyList<RotationCandidate> Candidates);

/// <summary>Locates the real local ImageMagick executable without network or installation actions.</summary>
public static class PreprocessToolchain
{
    /// <summary>Returns the resolved local executable path or null when unavailable/invalid.</summary>
    public static string? LocateMagick(PreprocessLimits? limits = null)
    {
        try
        {
            var resolved = limits ?? PreprocessLimits.Default;
            resolved.Validate();
            return Preprocessor.ResolveLocalTool(resolved);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Bank-agnostic preprocessing variants. All methods are deterministic and fail closed: expected
/// failures return a result with <see cref="PreprocessResult.Succeeded"/> false and a stable
/// <see cref="PreprocessResult.FailureCode"/>; partial outputs are never published.
/// </summary>
public static class Preprocessor
{
    private static readonly int[] CandidateAngleValues = [0, 90, 180, 270];

    /// <summary>Rotate the input by 90, 180 or 270 degrees clockwise through the local toolchain.</summary>
    public static PreprocessResult Rotate(string inputPath, string outputPath, int angleDegrees, PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantRotate,
            inputPath,
            outputPath,
            limits,
            angleDegrees,
            null,
            (input, effective, tempPath) =>
            {
                if (angleDegrees is not (90 or 180 or 270))
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Rotation angle must be 90, 180 or 270 degrees.");
                }

                var width = angleDegrees == 180 ? input.Width : input.Height;
                var height = angleDegrees == 180 ? input.Height : input.Width;
                EnsureOutputSize(width, height, effective);
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-rotate", angleDegrees.ToString(CultureInfo.InvariantCulture));
                return new FilePlan(width, height, arguments);
            });

    /// <summary>
    /// Score the input orientation at 0/90/180/270 clockwise degrees without OCR. The primary signal
    /// is the count of horizontal ink line bands (OCR-free label lines), then horizontal projection
    /// concentration and a deterministic top/bottom ink bias tie-break. Ties prefer lower angle order.
    /// </summary>
    public static RotationScoreReport ScoreRotations(string inputPath, PreprocessLimits? limits = null)
    {
        string? originalSha = null;
        try
        {
            var effective = limits ?? PreprocessLimits.Default;
            effective.Validate();
            var executable = ResolveLocalTool(effective);
            var input = PrepareInput(inputPath, effective, executable);
            originalSha = input.Sha256;

            var arguments = new List<string>
            {
                "-limit", "thread", "1",
                "-limit", "memory", effective.MemoryLimitMiB.ToString(CultureInfo.InvariantCulture) + "MiB",
                "-limit", "map", "0",
                "-limit", "disk", "0",
                "-limit", "width", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
                "-limit", "height", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
                ToMagickPath(input.FullPath),
                "-background", "white", "-alpha", "remove", "-alpha", "off",
                "-colorspace", "sRGB", "-depth", "8",
                "-filter", "Lanczos",
                "-resize", $"{PreprocessContract.MaxScoreDimension}x{PreprocessContract.MaxScoreDimension}>",
                "ppm:-",
            };

            var ppmLimit = (PreprocessContract.MaxScoreDimension * PreprocessContract.MaxScoreDimension * 3) + 1024;
            var outcome = RunLocalTool(executable, arguments, effective, ppmLimit);
            if (!outcome.Success)
            {
                throw PreprocessFailure.Error(outcome.FailureCode!, outcome.FailureDetail!);
            }

            var raster = ParsePpm(outcome.Stdout);
            var candidates = ScoreRaster(raster);
            var bestAngle = 0;
            long bestScore = long.MinValue;
            foreach (var candidate in candidates)
            {
                if (candidate.Score > bestScore)
                {
                    bestScore = candidate.Score;
                    bestAngle = candidate.Angle;
                }
            }

            VerifyInputUnchanged(input);
            return new RotationScoreReport(
                true,
                null,
                null,
                input.Sha256,
                input.Width,
                input.Height,
                bestAngle,
                candidates);
        }
        catch (PreprocessFailureException failure)
        {
            return FailedScore(failure.Code, failure.Detail, originalSha);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return FailedScore(PreprocessContract.FailureIoError, "Input or tool output could not be read.", originalSha);
        }
        catch (Exception)
        {
            return FailedScore(PreprocessContract.FailureProcessFailed, "Rotation scoring failed closed.", originalSha);
        }
    }

    /// <summary>Deskew using a generic percentage parameter; output dimensions are bounded after the tool runs.</summary>
    public static PreprocessResult Deskew(string inputPath, string outputPath, double thresholdPercent = 40, PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantDeskew,
            inputPath,
            outputPath,
            limits,
            null,
            null,
            (input, effective, tempPath) =>
            {
                ValidatePercent(thresholdPercent, 1, 99, "Deskew percentage");
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-deskew", FormatPercent(thresholdPercent));
                return new FilePlan(null, null, arguments);
            });

    /// <summary>Rectify a perspective quad to the requested output rectangle through the local toolchain.</summary>
    public static PreprocessResult RectifyPerspective(
        string inputPath,
        string outputPath,
        PerspectiveQuad quad,
        int outputWidth,
        int outputHeight,
        PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantRectify,
            inputPath,
            outputPath,
            limits,
            null,
            null,
            (input, effective, tempPath) =>
            {
                if (quad is null)
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureInvalidPerspective, "Perspective corners are required.");
                }

                if (outputWidth < 1 || outputHeight < 1)
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Rectified output dimensions must be positive.");
                }

                EnsureOutputSize(outputWidth, outputHeight, effective);
                ValidateQuad(quad, input.Width, input.Height);
                var perspective = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{quad.TopLeft.X},{quad.TopLeft.Y} 0,0 " +
                    $"{quad.TopRight.X},{quad.TopRight.Y} {outputWidth - 1},0 " +
                    $"{quad.BottomRight.X},{quad.BottomRight.Y} {outputWidth - 1},{outputHeight - 1} " +
                    $"{quad.BottomLeft.X},{quad.BottomLeft.Y} 0,{outputHeight - 1}");
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-colorspace", "sRGB",
                    "-virtual-pixel", "white",
                    "-set", "option:distort:viewport", $"{outputWidth}x{outputHeight}+0+0",
                    "-distort", "Perspective", perspective,
                    "+repage");
                return new FilePlan(outputWidth, outputHeight, arguments);
            });

    /// <summary>Grayscale autocontrast followed by a generic sigmoidal contrast curve.</summary>
    public static PreprocessResult Contrast(
        string inputPath,
        string outputPath,
        int strength = 3,
        double midpointPercent = 50,
        PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantContrast,
            inputPath,
            outputPath,
            limits,
            null,
            null,
            (input, effective, tempPath) =>
            {
                if (strength is < 1 or > 10)
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Contrast strength is outside the supported range.");
                }

                ValidatePercent(midpointPercent, 10, 90, "Contrast midpoint");
                EnsureOutputSize(input.Width, input.Height, effective);
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-colorspace", "Gray",
                    "-auto-level",
                    "-sigmoidal-contrast", string.Create(CultureInfo.InvariantCulture, $"{strength}x{FormatPercent(midpointPercent)}"));
                return new FilePlan(input.Width, input.Height, arguments);
            });

    /// <summary>Grayscale autocontrast followed by a generic binary threshold.</summary>
    public static PreprocessResult Threshold(
        string inputPath,
        string outputPath,
        double thresholdPercent = 50,
        PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantThreshold,
            inputPath,
            outputPath,
            limits,
            null,
            null,
            (input, effective, tempPath) =>
            {
                ValidatePercent(thresholdPercent, 1, 99, "Threshold percentage");
                EnsureOutputSize(input.Width, input.Height, effective);
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-colorspace", "Gray",
                    "-auto-level",
                    "-threshold", FormatPercent(thresholdPercent));
                return new FilePlan(input.Width, input.Height, arguments);
            });

    /// <summary>Isolate chromatic ink as black on white using the saturation channel; neutral ink becomes white.</summary>
    public static PreprocessResult IsolateColoredInk(
        string inputPath,
        string outputPath,
        double saturationPercent = 15,
        PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantColoredInk,
            inputPath,
            outputPath,
            limits,
            null,
            null,
            (input, effective, tempPath) =>
            {
                ValidatePercent(saturationPercent, 1, 99, "Saturation percentage");
                EnsureOutputSize(input.Width, input.Height, effective);
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-colorspace", "HSL",
                    "-channel", "G", "-separate", "+channel",
                    "-threshold", FormatPercent(saturationPercent),
                    "-negate");
                return new FilePlan(input.Width, input.Height, arguments);
            });

    /// <summary>Deterministic Lanczos upscale by an integer factor from 2 through 4.</summary>
    public static PreprocessResult Upscale(string inputPath, string outputPath, int factor = 2, PreprocessLimits? limits = null) =>
        ExecuteFileVariant(
            PreprocessContract.VariantUpscale,
            inputPath,
            outputPath,
            limits,
            null,
            factor,
            (input, effective, tempPath) =>
            {
                if (factor is < PreprocessContract.MinUpscaleFactor or > PreprocessContract.MaxUpscaleFactor)
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Upscale factor must be between 2 and 4.");
                }

                var widthLong = (long)input.Width * factor;
                var heightLong = (long)input.Height * factor;
                if (widthLong > int.MaxValue || heightLong > int.MaxValue)
                {
                    throw PreprocessFailure.Error(PreprocessContract.FailureOutputTooLarge, "Upscaled output exceeds the bounded dimensions.");
                }

                var width = (int)widthLong;
                var height = (int)heightLong;
                EnsureOutputSize(width, height, effective);
                var arguments = FileArguments(
                    effective,
                    input.FullPath,
                    tempPath,
                    "-background", "white", "-alpha", "remove", "-alpha", "off",
                    "-filter", "Lanczos",
                    "-resize", (factor * 100).ToString(CultureInfo.InvariantCulture) + "%");
                return new FilePlan(width, height, arguments);
            });

    internal static string ResolveLocalTool(PreprocessLimits limits)
    {
        if (limits.MagickPath is not null)
        {
            if (!File.Exists(limits.MagickPath))
            {
                throw PreprocessFailure.Error(PreprocessContract.FailureToolUnavailable, "Configured local tool is not available.");
            }

            return limits.MagickPath;
        }

        var configured = Environment.GetEnvironmentVariable("GOLDSETTLE_MAGICK");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!File.Exists(configured))
            {
                throw PreprocessFailure.Error(PreprocessContract.FailureToolUnavailable, "Configured local tool is not available.");
            }

            return configured;
        }

        var toolsDir = Environment.GetEnvironmentVariable("GOLDSETTLE_OCR_TOOLS_DIR");
        if (!string.IsNullOrWhiteSpace(toolsDir))
        {
            var candidate = Path.Combine(toolsDir, "imagemagick", "magick.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var candidate = Path.Combine(localAppData, "GoldSettle", "ocr-toolchain", "imagemagick", "magick.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var name in OperatingSystem.IsWindows() ? new[] { "magick.exe", "magick" } : new[] { "magick" })
                {
                    try
                    {
                        var candidate = Path.Combine(directory.Trim(), name);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        throw PreprocessFailure.Error(PreprocessContract.FailureToolUnavailable, "Local toolchain executable is not available.");
    }

    private static PreprocessResult ExecuteFileVariant(
        string variant,
        string inputPath,
        string outputPath,
        PreprocessLimits? limits,
        int? appliedAngle,
        int? appliedScale,
        Func<InputInfo, PreprocessLimits, string, FilePlan> makePlan)
    {
        string? originalSha = null;
        try
        {
            var effective = limits ?? PreprocessLimits.Default;
            effective.Validate();
            var executable = ResolveLocalTool(effective);
            var input = PrepareInput(inputPath, effective, executable);
            originalSha = input.Sha256;
            var outputFull = PrepareOutputPath(input.FullPath, outputPath);
            var tempPath = MakeTempPath(outputFull);
            try
            {
                var plan = makePlan(input, effective, tempPath);
                var outcome = RunLocalTool(executable, plan.Arguments, effective, PreprocessContract.MaxStderrBytes);
                if (!outcome.Success)
                {
                    return Failed(variant, outcome.FailureCode!, outcome.FailureDetail!, input.Sha256);
                }

                var info = new FileInfo(tempPath);
                if (!info.Exists || info.Length == 0)
                {
                    return Failed(variant, PreprocessContract.FailureOutputInvalid, "Preprocessor produced no output image.", input.Sha256);
                }

                if (info.Length > effective.MaxOutputBytes)
                {
                    return Failed(variant, PreprocessContract.FailureOutputTooLarge, "Output exceeds the bounded byte size.", input.Sha256);
                }

                if (!TryReadPngDimensions(tempPath, out var width, out var height))
                {
                    return Failed(variant, PreprocessContract.FailureOutputInvalid, "Output is not a readable PNG image.", input.Sha256);
                }

                if (width > effective.MaxOutputWidth || height > effective.MaxOutputHeight ||
                    (long)width * height > effective.MaxOutputPixels)
                {
                    return Failed(variant, PreprocessContract.FailureOutputTooLarge, "Output exceeds the bounded dimensions.", input.Sha256);
                }

                if (plan.ExpectedWidth is int expectedWidth && plan.ExpectedHeight is int expectedHeight &&
                    (width != expectedWidth || height != expectedHeight))
                {
                    return Failed(variant, PreprocessContract.FailureOutputInvalid, "Output dimensions did not match the requested transform.", input.Sha256);
                }

                VerifyInputUnchanged(input);
                var outputSha = ComputeFileSha256(tempPath);
                var outputBytes = info.Length;
                File.Move(tempPath, outputFull, overwrite: true);
                tempPath = null;
                return new PreprocessResult(
                    true,
                    variant,
                    null,
                    null,
                    input.Sha256,
                    outputSha,
                    width,
                    height,
                    outputBytes,
                    appliedAngle,
                    appliedScale);
            }
            finally
            {
                CleanupTemp(tempPath);
            }
        }
        catch (PreprocessFailureException failure)
        {
            return Failed(variant, failure.Code, failure.Detail, originalSha);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Failed(variant, PreprocessContract.FailureIoError, "Input or output path could not be processed.", originalSha);
        }
        catch (Exception)
        {
            return Failed(variant, PreprocessContract.FailureProcessFailed, "Preprocessing failed closed.", originalSha);
        }
    }

    private static InputInfo PrepareInput(string inputPath, PreprocessLimits limits, string executable)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Input path is required.");
        }

        var fullPath = Path.GetFullPath(inputPath);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInputMissing, "Input file does not exist.");
        }

        if (info.Length == 0)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidInput, "Input file is empty.");
        }

        if (info.Length > limits.MaxInputBytes)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInputTooLarge, "Input file exceeds the bounded byte size.");
        }

        var sha = ComputeFileSha256(fullPath);
        var dimensions = Identify(fullPath, limits, executable);
        if (dimensions.Width > limits.MaxInputDimension || dimensions.Height > limits.MaxInputDimension)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInputTooLarge, "Input image exceeds the bounded dimensions.");
        }

        return new InputInfo(fullPath, sha, dimensions.Width, dimensions.Height);
    }

    private static string PrepareOutputPath(string inputFullPath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output path is required.");
        }

        var fullPath = Path.GetFullPath(outputPath);
        if (string.Equals(fullPath, inputFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output path must differ from the input path.");
        }

        if (Directory.Exists(fullPath))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureIoError, "Output path is a directory.");
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureIoError, "Output directory does not exist.");
        }

        return fullPath;
    }

    private static (int Width, int Height) Identify(string path, PreprocessLimits limits, string executable)
    {
        var arguments = new List<string>
        {
            "identify",
            "-limit", "thread", "1",
            "-limit", "memory", limits.MemoryLimitMiB.ToString(CultureInfo.InvariantCulture) + "MiB",
            "-limit", "map", "0",
            "-limit", "disk", "0",
            "-limit", "width", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
            "-limit", "height", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
            "-format", "%w %h",
            ToMagickPath(path),
        };

        var outcome = RunLocalTool(executable, arguments, limits, PreprocessContract.MaxIdentifyBytes);
        if (!outcome.Success)
        {
            if (outcome.FailureCode is PreprocessContract.FailureToolUnavailable or PreprocessContract.FailureTimeout or PreprocessContract.FailureResourceLimit)
            {
                throw PreprocessFailure.Error(outcome.FailureCode!, outcome.FailureDetail!);
            }

            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidInput, "Input image could not be decoded by the local toolchain.");
        }

        var text = Encoding.UTF8.GetString(outcome.Stdout).Trim();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
            width < 1 || height < 1)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidInput, "Input image dimensions could not be determined.");
        }

        return (width, height);
    }

    private static ProcessOutcome RunLocalTool(string executable, IReadOnlyList<string> arguments, PreprocessLimits limits, int stdoutLimit)
    {
        var start = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        start.Environment["LC_ALL"] = "C";
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return ProcessOutcome.Failure(PreprocessContract.FailureToolUnavailable, "Local tool could not be started.");
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return ProcessOutcome.Failure(PreprocessContract.FailureToolUnavailable, "Local tool could not be started.");
        }

        using var timeoutSource = new CancellationTokenSource();
        timeoutSource.CancelAfter(limits.TimeoutMilliseconds);
        using var limitSource = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, limitSource.Token);
        var cancellationToken = linked.Token;
        var stdoutExceeded = 0;
        var stderrExceeded = 0;
        var stdoutTask = ReadBoundedAsync(process.StandardOutput.BaseStream, stdoutLimit, cancellationToken, () =>
        {
            if (Interlocked.Exchange(ref stdoutExceeded, 1) == 0)
            {
                limitSource.Cancel();
            }
        });
        var stderrTask = ReadBoundedAsync(
            process.StandardError.BaseStream,
            PreprocessContract.MaxStderrBytes,
            cancellationToken,
            () =>
            {
                if (Interlocked.Exchange(ref stderrExceeded, 1) == 0)
                {
                    limitSource.Cancel();
                }
            });

        var exited = false;
        try
        {
            process.WaitForExitAsync(cancellationToken).GetAwaiter().GetResult();
            exited = true;
        }
        catch (OperationCanceledException)
        {
        }

        if (!process.HasExited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            try
            {
                process.WaitForExit(30_000);
            }
            catch (Exception)
            {
            }
        }

        var stdout = AwaitBytes(stdoutTask);
        var stderr = Encoding.UTF8.GetString(AwaitBytes(stderrTask));

        if (Volatile.Read(ref stdoutExceeded) == 1 || Volatile.Read(ref stderrExceeded) == 1)
        {
            return ProcessOutcome.Failure(PreprocessContract.FailureResourceLimit, "Local tool output exceeded the bounded size.");
        }

        if (!exited)
        {
            if (timeoutSource.IsCancellationRequested)
            {
                return ProcessOutcome.Failure(PreprocessContract.FailureTimeout, "Local tool invocation exceeded the bounded time.");
            }

            return ProcessOutcome.Failure(PreprocessContract.FailureResourceLimit, "Local tool invocation was stopped by a resource bound.");
        }

        if (!process.HasExited)
        {
            return ProcessOutcome.Failure(PreprocessContract.FailureResourceLimit, "Local tool process did not exit cleanly.");
        }

        if (process.ExitCode != 0)
        {
            var code = stderr.Contains("limit", StringComparison.OrdinalIgnoreCase)
                ? PreprocessContract.FailureResourceLimit
                : PreprocessContract.FailureProcessFailed;
            return ProcessOutcome.Failure(code, "Local tool invocation failed closed.");
        }

        return new ProcessOutcome(true, null, null, process.ExitCode, stdout);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximum, CancellationToken token, Action onExceeded)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (memory.Length + read > maximum)
                {
                    onExceeded();
                    break;
                }

                memory.Write(buffer, 0, read);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        return memory.ToArray();
    }

    private static byte[] AwaitBytes(Task<byte[]> task)
    {
        try
        {
            return task.GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return Array.Empty<byte>();
        }
    }

    private static List<string> FileArguments(PreprocessLimits limits, string inputPath, string tempPath, params string[] operations)
    {
        var arguments = new List<string>
        {
            "-limit", "thread", "1",
            "-limit", "memory", limits.MemoryLimitMiB.ToString(CultureInfo.InvariantCulture) + "MiB",
            "-limit", "map", "0",
            "-limit", "disk", "0",
            "-limit", "width", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
            "-limit", "height", PreprocessContract.HardMaxImageDimension.ToString(CultureInfo.InvariantCulture),
            ToMagickPath(inputPath),
        };
        arguments.AddRange(operations);
        arguments.AddRange(["-strip", "-depth", "8", "PNG24:" + ToMagickPath(tempPath)]);
        return arguments;
    }

    private static void ValidatePercent(double value, double minimum, double maximum, string label)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, $"{label} is outside the supported range.");
        }
    }

    private static string FormatPercent(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture) + "%";

    private static void EnsureOutputSize(int width, int height, PreprocessLimits limits)
    {
        if (width < 1 || height < 1)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidOptions, "Output dimensions must be positive.");
        }

        if (width > limits.MaxOutputWidth || height > limits.MaxOutputHeight ||
            (long)width * height > limits.MaxOutputPixels)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureOutputTooLarge, "Requested output exceeds the bounded dimensions.");
        }
    }

    private static void ValidateQuad(PerspectiveQuad quad, int width, int height)
    {
        var points = new[] { quad.TopLeft, quad.TopRight, quad.BottomRight, quad.BottomLeft };
        if (points.Any(point => point is null))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidPerspective, "Perspective corners are required.");
        }

        foreach (var point in points)
        {
            if (point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height)
            {
                throw PreprocessFailure.Error(PreprocessContract.FailureInvalidPerspective, "Perspective corners must lie inside the input image.");
            }
        }

        var distinct = points.Select(point => (point.X, point.Y)).Distinct().Count();
        if (distinct != 4)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidPerspective, "Perspective corners must be distinct.");
        }

        long signedArea = 0;
        var positive = 0;
        var negative = 0;
        var zero = 0;
        for (var index = 0; index < 4; index++)
        {
            var a = points[index];
            var b = points[(index + 1) % 4];
            var c = points[(index + 2) % 4];
            signedArea += (long)a.X * b.Y - (long)b.X * a.Y;
            var cross = (long)(b.X - a.X) * (c.Y - b.Y) - (long)(b.Y - a.Y) * (c.X - b.X);
            if (cross > 0)
            {
                positive++;
            }
            else if (cross < 0)
            {
                negative++;
            }
            else
            {
                zero++;
            }
        }

        if (signedArea == 0 || zero > 0 || (positive > 0 && negative > 0))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInvalidPerspective, "Perspective corners must form a non-degenerate convex quad.");
        }
    }

    private static Raster ParsePpm(byte[] data)
    {
        var offset = 0;
        string Token()
        {
            while (offset < data.Length && IsPpmWhitespace(data[offset]))
            {
                offset++;
            }

            while (offset < data.Length && data[offset] == (byte)'#')
            {
                while (offset < data.Length && data[offset] != (byte)'\n')
                {
                    offset++;
                }

                while (offset < data.Length && IsPpmWhitespace(data[offset]))
                {
                    offset++;
                }
            }

            var start = offset;
            while (offset < data.Length && !IsPpmWhitespace(data[offset]) && offset - start < 20)
            {
                offset++;
            }

            return Encoding.ASCII.GetString(data, start, offset - start);
        }

        var magic = Token();
        if (magic != "P6" ||
            !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
            width is < 1 or > PreprocessContract.MaxScoreDimension ||
            height is < 1 or > PreprocessContract.MaxScoreDimension ||
            Token() != "255" ||
            offset >= data.Length ||
            !IsPpmWhitespace(data[offset]))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureOutputInvalid, "Local tool produced an invalid scoring raster.");
        }

        offset++;
        var expected = checked(width * height * 3);
        if (data.Length - offset != expected)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureOutputInvalid, "Local tool produced a truncated scoring raster.");
        }

        var rgb = new byte[expected];
        Buffer.BlockCopy(data, offset, rgb, 0, expected);
        return new Raster(width, height, rgb);
    }

    private static bool IsPpmWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static IReadOnlyList<RotationCandidate> ScoreRaster(Raster raster)
    {
        var width = raster.Width;
        var height = raster.Height;
        var rowCounts = new int[4][];
        var columnCounts = new int[4][];
        rowCounts[0] = new int[height];
        columnCounts[0] = new int[width];
        rowCounts[1] = new int[width];
        columnCounts[1] = new int[height];
        rowCounts[2] = new int[height];
        columnCounts[2] = new int[width];
        rowCounts[3] = new int[width];
        columnCounts[3] = new int[height];

        long inkPixels = 0;
        var rgb = raster.Rgb;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width + x) * 3;
                var luma = (rgb[index] * 30 + rgb[index + 1] * 59 + rgb[index + 2] * 11) / 100;
                if (luma >= PreprocessContract.InkLumaCutoff)
                {
                    continue;
                }

                inkPixels++;
                rowCounts[0][y]++;
                columnCounts[0][x]++;
                rowCounts[1][x]++;
                columnCounts[1][height - 1 - y]++;
                rowCounts[2][height - 1 - y]++;
                columnCounts[2][width - 1 - x]++;
                rowCounts[3][width - 1 - x]++;
                columnCounts[3][y]++;
            }
        }

        var candidates = new RotationCandidate[4];
        var outWidths = new[] { width, height, width, height };
        var outHeights = new[] { height, width, height, width };
        for (var index = 0; index < 4; index++)
        {
            var outWidth = outWidths[index];
            var outHeight = outHeights[index];
            var rowMinimum = Math.Max(1, outWidth / 100);
            var columnMinimum = Math.Max(1, outHeight / 100);
            var lineBands = CountBands(rowCounts[index], rowMinimum);
            var columnBands = CountBands(columnCounts[index], columnMinimum);
            long squareSum = 0;
            long topInk = 0;
            for (var y = 0; y < outHeight; y++)
            {
                squareSum += (long)rowCounts[index][y] * rowCounts[index][y];
                if (y < outHeight / 2)
                {
                    topInk += rowCounts[index][y];
                }
            }

            var bottomInk = inkPixels - topInk;
            var horizontalConcentration = inkPixels > 0 ? squareSum * 1000 / inkPixels : 0;
            var topBias = inkPixels > 0 ? (topInk - bottomInk) * 1000 / inkPixels : 0;
            var score = lineBands * 10_000_000_000L + horizontalConcentration * 1000L + topBias;
            candidates[index] = new RotationCandidate(
                CandidateAngleValues[index],
                score,
                lineBands,
                columnBands,
                inkPixels,
                topBias);
        }

        return candidates;
    }

    private static int CountBands(int[] counts, int minimum)
    {
        var bands = 0;
        var inside = false;
        foreach (var count in counts)
        {
            if (count >= minimum)
            {
                if (!inside)
                {
                    bands++;
                    inside = true;
                }
            }
            else
            {
                inside = false;
            }
        }

        return bands;
    }

    private static string ComputeFileSha256(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureIoError, "File could not be read for digest verification.");
        }
    }

    private static void VerifyInputUnchanged(InputInfo input)
    {
        var after = ComputeFileSha256(input.FullPath);
        if (!string.Equals(after, input.Sha256, StringComparison.Ordinal))
        {
            throw PreprocessFailure.Error(PreprocessContract.FailureInputModified, "Input bytes changed during preprocessing.");
        }
    }

    private static string MakeTempPath(string outputFullPath)
    {
        var directory = Path.GetDirectoryName(outputFullPath)!;
        var name = Path.GetFileName(outputFullPath);
        return Path.Combine(directory, "." + name + ".preprocess-tmp-" + Guid.NewGuid().ToString("N") + ".png");
    }

    private static void CleanupTemp(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
        }
    }

    private static bool TryReadPngDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64, FileOptions.SequentialScan);
            Span<byte> header = stackalloc byte[24];
            stream.ReadExactly(header);
            ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            if (!header[..8].SequenceEqual(signature))
            {
                return false;
            }

            if (header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
            {
                return false;
            }

            width = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16, 4));
            height = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20, 4));
            return width > 0 && height > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return false;
        }
    }

    private static string ToMagickPath(string path) => path.Replace('\\', '/');

    private static PreprocessResult Failed(string variant, string code, string detail, string? originalSha) =>
        new(false, variant, code, detail, originalSha, null, 0, 0, 0);

    private static RotationScoreReport FailedScore(string code, string detail, string? originalSha) =>
        new(false, code, detail, originalSha, 0, 0, 0, Array.Empty<RotationCandidate>());

    private sealed record InputInfo(string FullPath, string Sha256, int Width, int Height);

    private sealed record FilePlan(int? ExpectedWidth, int? ExpectedHeight, IReadOnlyList<string> Arguments);

    private sealed record Raster(int Width, int Height, byte[] Rgb);

    private sealed record ProcessOutcome(bool Success, string? FailureCode, string? FailureDetail, int ExitCode, byte[] Stdout)
    {
        public static ProcessOutcome Failure(string code, string detail) => new(false, code, detail, -1, Array.Empty<byte>());
    }
}

internal sealed class PreprocessFailureException : Exception
{
    public PreprocessFailureException(string code, string detail) : base(detail)
    {
        Code = code;
        Detail = detail;
    }

    public string Code { get; }

    public string Detail { get; }
}

internal static class PreprocessFailure
{
    public static PreprocessFailureException Error(string code, string detail) => new(code, detail);
}
