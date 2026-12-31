using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// OCR-08 runnable synthetic executable E2E (no database, provider, bank rules, approval or real data).
// Single owned file: run with `dotnet run tests/ocr/SegmentationTests.cs`.
return await SegmentationE2E.RunAsync();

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

    public static void NoLeak(string text, string label, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret) && text.Contains(secret, StringComparison.Ordinal))
            {
                throw new CheckFailure($"{label} contains forbidden raw value material");
            }
        }
    }
}

internal sealed class CheckRunner
{
    private int _passed;
    private int _failed;

    public int Passed => _passed;
    public int Failed => _failed;

    public async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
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

internal sealed class PixelCanvas
{
    private readonly byte[] _rgb;

    public PixelCanvas(int width, int height)
    {
        Width = width;
        Height = height;
        _rgb = new byte[width * height * 3];
    }

    public int Width { get; }
    public int Height { get; }

    public PixelCanvas Fill(int x, int y, int w, int h, byte r, byte g, byte b)
    {
        for (var row = y; row < y + h; row++)
        {
            for (var column = x; column < x + w; column++)
            {
                var index = (row * Width + column) * 3;
                _rgb[index] = r;
                _rgb[index + 1] = g;
                _rgb[index + 2] = b;
            }
        }

        return this;
    }

    public byte[] ToPpm()
    {
        var header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"P6\n{Width} {Height}\n255\n"));
        var output = new byte[header.Length + _rgb.Length];
        Buffer.BlockCopy(header, 0, output, 0, header.Length);
        Buffer.BlockCopy(_rgb, 0, output, header.Length, _rgb.Length);
        return output;
    }
}

internal static class SegmentationE2E
{
    private static readonly Regex SlipIdPattern = new("^[0-9]+:p[1-9][0-9]*:r[0-9]+,[0-9]+,[0-9]+,[0-9]+$", RegexOptions.Compiled);
    private static readonly Regex DigestPattern = new("^sha256:[0-9a-f]{64}$", RegexOptions.Compiled);

    public static async Task<int> RunAsync()
    {
        var repoRoot = FindRepoRoot();
        var projectPath = Path.Combine(repoRoot, "ocr-service", "src", "Segmentation", "GoldSettle.Ocr.Segmentation.csproj");
        var dllPath = Path.Combine(repoRoot, "ocr-service", "src", "Segmentation", "bin", "Debug", "net10.0", "GoldSettle.Ocr.Segmentation.dll");

        var build = await RunProcessAsync("dotnet", new[] { "build", projectPath, "--nologo", "-v", "q" }, repoRoot, 180);
        if (build.ExitCode != 0)
        {
            Console.WriteLine($"FAIL segmentation-build: exit={build.ExitCode}\n{build.Stdout}\n{build.Stderr}");
            return 1;
        }

        if (!File.Exists(dllPath))
        {
            Console.WriteLine("FAIL segmentation-build: executable assembly was not produced");
            return 1;
        }

        Console.WriteLine("Segmentation build: exit=0");
        var tempDir = Path.Combine(Path.GetTempPath(), "gs-ocr-segmentation-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            return await RunChecksAsync(dllPath, tempDir);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    private static async Task<int> RunChecksAsync(string dllPath, string tempDir)
    {
        var single = new PixelCanvas(320, 260)
            .Fill(40, 40, 240, 180, 255, 255, 255)
            .ToPpm();
        var twoSlips = new PixelCanvas(640, 280)
            .Fill(20, 30, 260, 200, 255, 255, 255)
            .Fill(340, 40, 280, 180, 255, 255, 255)
            .Fill(370, 70, 10, 10, 60, 60, 60)
            .ToPpm();
        var overlapping = new PixelCanvas(640, 280)
            .Fill(20, 20, 240, 220, 255, 255, 255)
            .Fill(160, 110, 440, 140, 255, 255, 255)
            .ToPpm();
        var touchingSeparator = new PixelCanvas(640, 280)
            .Fill(20, 30, 260, 200, 255, 255, 255)
            .Fill(284, 40, 280, 180, 255, 255, 255)
            .ToPpm();
        var duplicateSlips = new PixelCanvas(620, 260)
            .Fill(30, 30, 240, 180, 255, 255, 255)
            .Fill(50, 50, 10, 10, 60, 60, 60)
            .Fill(350, 30, 240, 180, 255, 255, 255)
            .Fill(370, 50, 10, 10, 60, 60, 60)
            .ToPpm();
        var blank = new PixelCanvas(320, 260).ToPpm();

        var singleJson = RequestJson(9001, single).ToJsonString();
        var twoJson = RequestJson(9002, twoSlips).ToJsonString();
        var overlapJson = RequestJson(9003, overlapping).ToJsonString();
        var separatorJson = RequestJson(9004, touchingSeparator).ToJsonString();
        var duplicateJson = RequestJson(9005, duplicateSlips).ToJsonString();
        var multipageJson = RequestJson(9201, (2, single), (1, twoSlips)).ToJsonString();
        var blankJson = RequestJson(9006, blank).ToJsonString();

        var singlePath = WriteRequest(tempDir, "single", singleJson);
        var twoPath = WriteRequest(tempDir, "two-slip", twoJson);
        var overlapPath = WriteRequest(tempDir, "overlap", overlapJson);
        var separatorPath = WriteRequest(tempDir, "separator", separatorJson);
        var duplicatePath = WriteRequest(tempDir, "duplicate", duplicateJson);
        var multipagePath = WriteRequest(tempDir, "multipage", multipageJson);
        var blankPath = WriteRequest(tempDir, "blank", blankJson);

        var runner = new CheckRunner();
        string? firstTwoStdout = null;

        await runner.RunAsync("parent-image-id-separates-provenance", async () =>
        {
            var request = RequestJson(9301, single);
            request["parentImageId"] = 9302;
            var path = WriteRequest(tempDir, "parent-image", request.ToJsonString());
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(0, result.ExitCode, "parent-id exit code");
            Check.Equal(string.Empty, result.Stderr, "parent-id stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal(9302, Int(segmentation["parentImageId"], "parentImageId"), "explicit parentImageId");
            var slip = SlipObjects(Object(Array(root["pages"], "pages").Single(), "page"))[0];
            Check.Equal("9302:p1", Str(slip["parentProvenance"], "parentProvenance"), "provenance uses parentImageId");
            Check.Equal("9302:p1:r40,40,240,180", Str(slip["slipId"], "slipId"), "slipId uses parentImageId");
            Check.Equal("validate", Str(slip["validationRoute"], "validationRoute"), "parent-id slip route");
        });

        await runner.RunAsync("single-slip-parent-and-route", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, singlePath, tempDir);
            Check.Equal(0, result.ExitCode, "single slip exit code");
            Check.Equal(string.Empty, result.Stderr, "single slip stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.True(Keys(segmentation).SetEquals(new[] { "parentImageId", "method", "slips", "ambiguous" }), "segmentation block contract keys");
            Check.Equal(9001, Int(segmentation["parentImageId"], "parentImageId"), "parentImageId");
            Check.Equal("detected", Str(segmentation["method"], "method"), "segmentation method");
            Check.Equal(1, Int(segmentation["slips"], "segmentation.slips"), "segmentation slip count");
            Check.Equal(false, Bool(segmentation["ambiguous"], "ambiguous"), "segmentation ambiguous");
            Check.Equal(false, Bool(root["reviewRequired"], "reviewRequired"), "reviewRequired");
            var pages = Array(root["pages"], "pages");
            Check.Equal(1, pages.Count, "page count");
            var page = Object(pages[0], "page");
            Check.Equal(1, Int(page["number"], "page.number"), "page number");
            Check.Equal(320, Int(page["width"], "page.width"), "page width");
            Check.Equal(260, Int(page["height"], "page.height"), "page height");
            var slips = SlipObjects(page);
            Check.Equal(1, slips.Count, "slip count");
            var slip = slips[0];
            Check.Equal("9001:p1:r40,40,240,180", Str(slip["slipId"], "slipId"), "slipId");
            Check.Equal("9001:p1", Str(slip["parentProvenance"], "parentProvenance"), "parentProvenance");
            Check.Equal((40, 40, 240, 180), Region(slip), "single slip region");
            Check.True(Keys(Object(slip["region"], "region")).SetEquals(new[] { "x", "y", "w", "h" }), "region keys exactly x,y,w,h");
            Check.Equal(0, Int(slip["rotation"], "rotation"), "rotation");
            Matches(DigestPattern, Str(slip["regionDigest"], "regionDigest"), "single regionDigest shape");
            Check.Equal("validate", Str(slip["validationRoute"], "validationRoute"), "single validation route");
            Check.True(slip["duplicateOf"] is null, "single duplicateOf is null");
            Check.Equal(0, Reasons(slip).Length, "single slip review reasons");
            Check.Equal(0, Array(root["duplicateGroups"], "duplicateGroups").Count, "single duplicate groups");
            Check.NoLeak(result.Stdout, "single stdout", Convert.ToBase64String(single), tempDir);
        });

        await runner.RunAsync("two-slip-ids-one-parent-provenance", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, twoPath, tempDir);
            Check.Equal(0, result.ExitCode, "two-slip exit code");
            Check.Equal(string.Empty, result.Stderr, "two-slip stderr");
            firstTwoStdout = result.Stdout;
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.True(Keys(segmentation).SetEquals(new[] { "parentImageId", "method", "slips", "ambiguous" }), "two segmentation block contract keys");
            Check.Equal(9002, Int(segmentation["parentImageId"], "parentImageId"), "two parentImageId");
            Check.Equal("detected", Str(segmentation["method"], "method"), "two method");
            Check.Equal(2, Int(segmentation["slips"], "slips"), "two slip count");
            Check.Equal(false, Bool(segmentation["ambiguous"], "ambiguous"), "two ambiguous");
            Check.Equal(false, Bool(root["reviewRequired"], "reviewRequired"), "two reviewRequired");
            var slips = SlipObjects(Object(Array(root["pages"], "pages").Single(), "page"));
            Check.Equal(2, slips.Count, "two slips length");
            var expectedRegions = new HashSet<(int, int, int, int)> { (20, 30, 260, 200), (340, 40, 280, 180) };
            var expectedIds = new HashSet<string> { "9002:p1:r20,30,260,200", "9002:p1:r340,40,280,180" };
            Check.True(expectedRegions.SetEquals(slips.Select(Region).ToArray()), "two-slip region set");
            Check.True(expectedIds.SetEquals(slips.Select(slip => Str(slip["slipId"], "slipId")).ToArray()), "two-slip slipId set");
            Check.Equal(1, slips.Select(slip => Str(slip["parentProvenance"], "parentProvenance")).Distinct(StringComparer.Ordinal).Count(), "one parent provenance");
            Check.True(slips.All(slip => Str(slip["parentProvenance"], "parentProvenance") == "9002:p1"), "two slips share parent 9002:p1");
            Check.True(slips.All(slip => Str(slip["validationRoute"], "validationRoute") == "validate"), "two slips route validate");
            Check.True(slips.All(slip => slip["duplicateOf"] is null), "two slips duplicateOf null");
            Check.True(slips.All(slip => Reasons(slip).Length == 0), "two slips no review reasons");
            Check.True(slips.All(slip => DigestPattern.IsMatch(Str(slip["regionDigest"], "regionDigest"))), "two digests shape");
            Check.Equal(2, slips.Select(slip => Str(slip["regionDigest"], "regionDigest")).Distinct(StringComparer.Ordinal).Count(), "two distinct digests");
            Check.True(slips.All(slip => SlipIdPattern.IsMatch(Str(slip["slipId"], "slipId"))), "two slipId shape");
            Check.Equal(0, Array(root["duplicateGroups"], "duplicateGroups").Count, "two duplicate groups");
            Check.NoLeak(result.Stdout, "two-slip stdout", Convert.ToBase64String(twoSlips), tempDir);
            Check.NoLeak(result.Stdout, "two-slip stdout", "SYNTHETIC-OUGHT-NOT-APPEAR");
        });

        await runner.RunAsync("two-slip-deterministic-repeat", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, twoPath, tempDir);
            Check.Equal(0, result.ExitCode, "repeat exit code");
            Check.True(firstTwoStdout is not null, "repeat baseline captured");
            Check.Equal(firstTwoStdout ?? string.Empty, result.Stdout, "repeat output deterministic");
            Check.Equal(0, result.Stderr.Length, "repeat stderr empty");
        });

        await runner.RunAsync("overlapping-ambiguous-fails-to-review-not-merged", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, overlapPath, tempDir);
            Check.Equal(0, result.ExitCode, "overlap exit code");
            Check.Equal(string.Empty, result.Stderr, "overlap stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal("detected", Str(segmentation["method"], "method"), "overlap method");
            Check.Equal(true, Bool(segmentation["ambiguous"], "ambiguous"), "overlap ambiguous");
            Check.Equal(0, Int(segmentation["slips"], "slips"), "overlap emits no merged slip");
            Check.Equal(true, Bool(root["reviewRequired"], "reviewRequired"), "overlap reviewRequired");
            var page = Object(Array(root["pages"], "pages").Single(), "page");
            Check.Equal(0, SlipObjects(page).Count, "overlap page has no merged slip");
            Check.True(Reasons(page).Contains("non-rectangular-region", StringComparer.Ordinal), "overlap page reason");
            Check.True(!result.Stdout.Contains("r20,20,580,230", StringComparison.Ordinal), "overlap merged box never emitted");
            Check.NoLeak(result.Stdout, "overlap stdout", Convert.ToBase64String(overlapping), tempDir);
        });

        await runner.RunAsync("unresolved-separator-ambiguous-review-separate-slips", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, separatorPath, tempDir);
            Check.Equal(0, result.ExitCode, "separator exit code");
            Check.Equal(string.Empty, result.Stderr, "separator stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal(true, Bool(segmentation["ambiguous"], "ambiguous"), "separator ambiguous");
            Check.Equal(2, Int(segmentation["slips"], "slips"), "separator emits two candidates");
            Check.Equal(true, Bool(root["reviewRequired"], "reviewRequired"), "separator reviewRequired");
            var page = Object(Array(root["pages"], "pages").Single(), "page");
            Check.True(Reasons(page).Contains("unresolved-separator", StringComparer.Ordinal), "separator page reason");
            var slips = SlipObjects(page);
            Check.Equal(2, slips.Count, "separator slip count");
            var expectedRegions = new HashSet<(int, int, int, int)> { (20, 30, 260, 200), (284, 40, 280, 180) };
            Check.True(expectedRegions.SetEquals(slips.Select(Region).ToArray()), "separator regions stay separate");
            Check.Equal(2, slips.Select(slip => Str(slip["slipId"], "slipId")).Distinct(StringComparer.Ordinal).Count(), "separator distinct slip IDs");
            Check.True(slips.All(slip => Str(slip["validationRoute"], "validationRoute") == "review"), "separator all route review");
            Check.True(slips.All(slip => Reasons(slip).Contains("ambiguous-segmentation", StringComparer.Ordinal)), "separator ambiguous-slip reason");
            Check.True(slips.All(slip => Reasons(slip).Contains("unresolved-separator", StringComparer.Ordinal)), "separator unresolved-slip reason");
            Check.True(slips.All(slip => slip["duplicateOf"] is null), "separator no duplicates");
            Check.Equal(0, Array(root["duplicateGroups"], "duplicateGroups").Count, "separator duplicate groups empty");
            Check.NoLeak(result.Stdout, "separator stdout", Convert.ToBase64String(touchingSeparator), tempDir);
        });

        await runner.RunAsync("duplicate-across-slips-prevented-via-review", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, duplicatePath, tempDir);
            Check.Equal(0, result.ExitCode, "duplicate exit code");
            Check.Equal(string.Empty, result.Stderr, "duplicate stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal(false, Bool(segmentation["ambiguous"], "ambiguous"), "duplicate ambiguous false");
            Check.Equal(2, Int(segmentation["slips"], "slips"), "duplicate keeps two slips");
            Check.Equal(true, Bool(root["reviewRequired"], "reviewRequired"), "duplicate reviewRequired");
            var page = Object(Array(root["pages"], "pages").Single(), "page");
            var slips = SlipObjects(page);
            Check.Equal(2, slips.Count, "duplicate slip count");
            var expectedRegions = new HashSet<(int, int, int, int)> { (30, 30, 240, 180), (350, 30, 240, 180) };
            Check.True(expectedRegions.SetEquals(slips.Select(Region).ToArray()), "duplicate regions");
            var firstId = Str(slips[0]["slipId"], "sliceId[0]");
            var secondId = Str(slips[1]["slipId"], "sliceId[1]");
            Check.True(firstId != secondId, "duplicate slips keep distinct identities");
            var firstDigest = Str(slips[0]["regionDigest"], "digest[0]");
            var secondDigest = Str(slips[1]["regionDigest"], "digest[1]");
            Check.Equal(firstDigest, secondDigest, "identical crops share regionDigest");
            Matches(DigestPattern, firstDigest, "duplicate digest shape");
            Check.True(slips[0]["duplicateOf"] is null, "first duplicateOf null");
            Check.Equal(firstId, Str(slips[1]["duplicateOf"], "duplicateOf"), "second duplicateOf first");
            Check.True(slips.All(slip => Str(slip["validationRoute"], "validationRoute") == "review"), "duplicate slips route review");
            Check.True(slips.All(slip => Reasons(slip).Contains("duplicate-region", StringComparer.Ordinal)), "duplicate reason present");
            var groups = Array(root["duplicateGroups"], "duplicateGroups");
            Check.Equal(1, groups.Count, "duplicate group count");
            var group = Object(groups[0], "duplicate group");
            Check.Equal(firstDigest, Str(group["regionDigest"], "group digest"), "duplicate group digest");
            var groupIds = Array(group["slipIds"], "group slipIds").Select(item => Str(item, "group slipId")).ToHashSet(StringComparer.Ordinal);
            Check.True(groupIds.SetEquals(new[] { firstId, secondId }), "duplicate group slip ids");
            Check.NoLeak(result.Stdout, "duplicate stdout", Convert.ToBase64String(duplicateSlips), tempDir);
        });

        await runner.RunAsync("multipage-provenance-and-page-sorting", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, multipagePath, tempDir);
            Check.Equal(0, result.ExitCode, "multipage exit code");
            Check.Equal(string.Empty, result.Stderr, "multipage stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal(9201, Int(segmentation["parentImageId"], "parentImageId"), "multipage parent id");
            Check.Equal(3, Int(segmentation["slips"], "slips"), "multipage slip count");
            Check.Equal(false, Bool(segmentation["ambiguous"], "ambiguous"), "multipage ambiguous");
            Check.Equal(false, Bool(root["reviewRequired"], "reviewRequired"), "multipage reviewRequired");
            var pages = Array(root["pages"], "pages");
            Check.Equal(2, pages.Count, "multipage page count");
            Check.Equal(1, Int(Object(pages[0], "page0")["number"], "page0.number"), "page order first");
            Check.Equal(2, Int(Object(pages[1], "page1")["number"], "page1.number"), "page order second");
            var page1Slips = SlipObjects(Object(pages[0], "page0"));
            var page2Slips = SlipObjects(Object(pages[1], "page1"));
            Check.Equal(2, page1Slips.Count, "page 1 slips");
            Check.Equal(1, page2Slips.Count, "page 2 slips");
            Check.True(page1Slips.All(slip => Str(slip["parentProvenance"], "parentProvenance") == "9201:p1"), "page 1 provenance");
            Check.True(page2Slips.All(slip => Str(slip["parentProvenance"], "parentProvenance") == "9201:p2"), "page 2 provenance");
            var allSlips = page1Slips.Concat(page2Slips).ToList();
            Check.Equal(3, allSlips.Select(slip => Str(slip["slipId"], "slipId")).Distinct(StringComparer.Ordinal).Count(), "multipage unique slip ids");
            Check.Equal(3, allSlips.Select(slip => Str(slip["regionDigest"], "regionDigest")).Distinct(StringComparer.Ordinal).Count(), "multipage unique digests");
            Check.True(allSlips.All(slip => Str(slip["validationRoute"], "validationRoute") == "validate"), "multipage all validate");
            Check.Equal(0, Array(root["duplicateGroups"], "duplicateGroups").Count, "multipage no duplicate groups");
            Check.NoLeak(result.Stdout, "multipage stdout", Convert.ToBase64String(twoSlips), Convert.ToBase64String(single), tempDir);
        });

        await runner.RunAsync("blank-page-fail-closed-review", async () =>
        {
            var result = await RunSegmentationAsync(dllPath, blankPath, tempDir);
            Check.Equal(0, result.ExitCode, "blank exit code");
            Check.Equal(string.Empty, result.Stderr, "blank stderr");
            var root = ParseObject(result.Stdout);
            var segmentation = Object(root["segmentation"], "segmentation");
            Check.Equal("none", Str(segmentation["method"], "method"), "blank method");
            Check.Equal(0, Int(segmentation["slips"], "slips"), "blank slips");
            Check.Equal(false, Bool(segmentation["ambiguous"], "ambiguous"), "blank ambiguous");
            Check.Equal(true, Bool(root["reviewRequired"], "reviewRequired"), "blank reviewRequired");
            var page = Object(Array(root["pages"], "pages").Single(), "page");
            Check.Equal(0, SlipObjects(page).Count, "blank no slips");
            Check.True(Reasons(page).Contains("no-receipt-region", StringComparer.Ordinal), "blank page reason");
        });

        await runner.RunAsync("invalid-malformed-json-fails-closed", async () =>
        {
            var path = WriteRequest(tempDir, "malformed", "{not-json");
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "malformed exit code");
            Check.Equal(string.Empty, result.Stdout, "malformed stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "malformed safe error");
        });

        await runner.RunAsync("invalid-unknown-property-no-echo", async () =>
        {
            var request = RequestJson(9002, twoSlips);
            request["syntheticMarkerProbe"] = "SYNTHETIC-PROBE-8101";
            var path = WriteRequest(tempDir, "unknown-property", request.ToJsonString());
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "unknown-property exit code");
            Check.Equal(string.Empty, result.Stdout, "unknown-property stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "unknown-property safe error");
            Check.NoLeak(result.Stderr, "unknown-property stderr", "SYNTHETIC-PROBE-8101");
        });

        await runner.RunAsync("invalid-attachment-id-fails-closed", async () =>
        {
            var path = WriteRequest(tempDir, "bad-attachment", RequestJson(0, single).ToJsonString());
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "zero attachment exit code");
            Check.Equal(string.Empty, result.Stdout, "zero attachment stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "zero attachment safe error");
        });

        await runner.RunAsync("invalid-format-fails-closed", async () =>
        {
            var request = RequestJson(9001, single);
            request["pages"]!.AsArray()[0]!["format"] = "png";
            var path = WriteRequest(tempDir, "bad-format", request.ToJsonString());
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "bad-format exit code");
            Check.Equal(string.Empty, result.Stdout, "bad-format stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "bad-format safe error");
        });

        await runner.RunAsync("invalid-ppm-fails-closed-no-base64-echo", async () =>
        {
            var marker = "SYNTHETIC-NOT-PPM-8102";
            var payload = Convert.ToBase64String(Encoding.ASCII.GetBytes(marker));
            var request = new JsonObject
            {
                ["attachmentId"] = 9001,
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["number"] = 1,
                    ["format"] = "ppm",
                    ["dataBase64"] = payload,
                }),
            };
            var path = WriteRequest(tempDir, "bad-ppm", request.ToJsonString());
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "bad-ppm exit code");
            Check.Equal(string.Empty, result.Stdout, "bad-ppm stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "bad-ppm safe error");
            Check.NoLeak(result.Stderr, "bad-ppm stderr", payload, marker);
        });

        await runner.RunAsync("invalid-empty-pages-fails-closed", async () =>
        {
            var path = WriteRequest(tempDir, "empty-pages", "{\"attachmentId\":9001,\"pages\":[]}");
            var result = await RunSegmentationAsync(dllPath, path, tempDir);
            Check.Equal(2, result.ExitCode, "empty-pages exit code");
            Check.Equal(string.Empty, result.Stdout, "empty-pages stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "empty-pages safe error");
        });

        await runner.RunAsync("invalid-missing-request-file-fails-closed", async () =>
        {
            var missing = Path.Combine(tempDir, "missing-request.json");
            var result = await RunSegmentationAsync(dllPath, missing, tempDir);
            Check.Equal(2, result.ExitCode, "missing-file exit code");
            Check.Equal(string.Empty, result.Stdout, "missing-file stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "missing-file safe error");
        });

        await runner.RunAsync("invalid-no-args-fails-closed", async () =>
        {
            var result = await RunProcessAsync("dotnet", new[] { dllPath }, tempDir, 30);
            Check.Equal(2, result.ExitCode, "no-args exit code");
            Check.Equal(string.Empty, result.Stdout, "no-args stdout empty");
            Check.True(result.Stderr.Contains("validation-failed", StringComparison.Ordinal), "no-args safe error");
        });

        Console.WriteLine($"SEGMENTATION_E2E: {(runner.Failed == 0 ? "PASS" : "FAIL")} passed={runner.Passed} failed={runner.Failed} skipped=0");
        return runner.Failed == 0 ? 0 : 1;
    }

    private static JsonObject RequestJson(int attachmentId, params (int Number, byte[] Ppm)[] pages)
    {
        var pageArray = new JsonArray();
        foreach (var (number, ppm) in pages)
        {
            JsonNode pageNode = new JsonObject
            {
                ["number"] = number,
                ["format"] = "ppm",
                ["dataBase64"] = Convert.ToBase64String(ppm),
            };
            pageArray.Add(pageNode);
        }

        return new JsonObject
        {
            ["attachmentId"] = attachmentId,
            ["pages"] = pageArray,
        };
    }

    private static JsonObject RequestJson(int attachmentId, byte[] ppm) =>
        RequestJson(attachmentId, (1, ppm));

    private static string WriteRequest(string directory, string name, string json)
    {
        var path = Path.Combine(directory, name + ".json");
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }

    private static Task<ProcessResult> RunSegmentationAsync(string dllPath, string requestPath, string workingDirectory) =>
        RunProcessAsync("dotnet", new[] { dllPath, "--request", requestPath }, workingDirectory, 30);

    private static async Task<ProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        int timeoutSeconds)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            throw new CheckFailure($"Failed to start '{fileName}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            return new ProcessResult(-1, string.Empty, "process timed out");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    private static JsonObject ParseObject(string stdout)
    {
        try
        {
            return JsonNode.Parse(stdout)?.AsObject() ?? throw new CheckFailure("stdout is not a JSON object");
        }
        catch (Exception exception) when (exception is not CheckFailure)
        {
            throw new CheckFailure($"stdout is not valid JSON: {exception.GetType().Name}");
        }
    }

    private static JsonObject Object(JsonNode? node, string label) =>
        node?.AsObject() ?? throw new CheckFailure($"{label} is not a JSON object");

    private static JsonArray Array(JsonNode? node, string label) =>
        node?.AsArray() ?? throw new CheckFailure($"{label} is not a JSON array");

    private static List<JsonObject> SlipObjects(JsonObject page) =>
        Array(page["slips"], "slips").Select(item => Object(item, "slip")).ToList();

    private static string Str(JsonNode? node, string label)
    {
        if (node is null)
        {
            throw new CheckFailure($"{label} is missing");
        }

        return node.GetValue<string>();
    }

    private static bool Bool(JsonNode? node, string label)
    {
        if (node is null)
        {
            throw new CheckFailure($"{label} is missing");
        }

        return node.GetValue<bool>();
    }

    private static int Int(JsonNode? node, string label)
    {
        if (node is null)
        {
            throw new CheckFailure($"{label} is missing");
        }

        return node.GetValue<int>();
    }

    private static (int X, int Y, int W, int H) Region(JsonObject slip)
    {
        var region = Object(slip["region"], "region");
        return (Int(region["x"], "region.x"), Int(region["y"], "region.y"), Int(region["w"], "region.w"), Int(region["h"], "region.h"));
    }

    private static string[] Reasons(JsonObject node) =>
        Array(node["reviewReasons"], "reviewReasons").Select(item => item!.GetValue<string>()).ToArray();

    private static HashSet<string> Keys(JsonObject node) =>
        node.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);

    private static void Matches(Regex pattern, string actual, string label)
    {
        if (!pattern.IsMatch(actual))
        {
            throw new CheckFailure($"{label}: '{actual}' does not match {pattern}");
        }
    }

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile) ?? throw new CheckFailure("Cannot resolve source directory.");
        var root = Path.GetFullPath(Path.Combine(directory, "..", ".."));
        if (!File.Exists(Path.Combine(root, "ocr-service", "src", "Segmentation", "GoldSettle.Ocr.Segmentation.csproj")))
        {
            throw new CheckFailure($"Cannot locate repository root from '{directory}'.");
        }

        return root;
    }
}
