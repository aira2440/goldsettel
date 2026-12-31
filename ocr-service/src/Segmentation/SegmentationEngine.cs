namespace GoldSettle.Ocr.Segmentation;

/// <summary>
/// Deterministic multi-receipt region detection, parent provenance, per-slip identity,
/// duplicate grouping and fail-closed ambiguous-to-review routing. Geometry only: no bank
/// rules, OCR field parsing, approval decision, financial action or database access.
/// </summary>
public static class SegmentationEngine
{
    public const int SchemaVersion = 1;
    public const int MaxPages = 8;
    public const int MinRegionExtent = 24;
    public const int MaxSplitDepth = 3;
    public const int MaxRegionsPerPage = 32;

    public const string ValidationRouteValidate = "validate";
    public const string ValidationRouteReview = "review";

    // Conservative geometry checks: ambiguity is routed to manual review, never merged or approved.
    private const double MinRectangularFill = 0.90;
    private const double SeparatorPaperFractionLimit = 0.10;

    public static SegmentationResult Segment(
        int attachmentId,
        int? parentImageId,
        IReadOnlyList<(int Number, RasterImage Image)> pages)
    {
        if (attachmentId < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(attachmentId));
        }

        var parent = parentImageId ?? attachmentId;
        if (parent < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(parentImageId));
        }

        if (pages is null || pages.Count is < 1 or > MaxPages)
        {
            throw new ArgumentException("Invalid page count.", nameof(pages));
        }

        var seenNumbers = new HashSet<int>();
        foreach (var (number, image) in pages)
        {
            if (number < 1 || image is null || !seenNumbers.Add(number))
            {
                throw new ArgumentException("Invalid page number or image.", nameof(pages));
            }
        }

        var builders = new List<SlipBuilder>();
        var pageDrafts = new List<PageDraft>();
        var anyPaper = false;
        var ambiguous = false;

        foreach (var (number, image) in pages.OrderBy(page => page.Number))
        {
            var analysis = new PageAnalysis();
            DetectPage(image, analysis);
            var regions = analysis.Regions
                .OrderBy(region => region.Y)
                .ThenBy(region => region.X)
                .ThenBy(region => region.W)
                .ThenBy(region => region.H)
                .ToList();

            // Never merge overlapping candidate regions: keep them separate and route the page to review.
            for (var i = 0; i < regions.Count; i++)
            {
                for (var j = i + 1; j < regions.Count; j++)
                {
                    if (regions[i].Overlaps(regions[j]))
                    {
                        analysis.Ambiguous = true;
                        AddReason(analysis.ReviewReasons, "overlapping-regions");
                    }
                }
            }

            if (regions.Count > MaxRegionsPerPage)
            {
                analysis.Ambiguous = true;
                AddReason(analysis.ReviewReasons, "too-many-regions");
                regions.Clear();
            }

            if (!analysis.AnyPaper)
            {
                AddReason(analysis.ReviewReasons, "no-receipt-region");
            }

            anyPaper |= analysis.AnyPaper;
            ambiguous |= analysis.Ambiguous;

            var pageBuilders = new List<SlipBuilder>();
            foreach (var region in regions)
            {
                var crop = image.Crop(region);
                var provenance = FormattableString.Invariant($"{parent}:p{number}");
                var slipId = FormattableString.Invariant($"{parent}:p{number}:r{region.X},{region.Y},{region.W},{region.H}");
                var builder = new SlipBuilder
                {
                    PageNumber = number,
                    Region = region,
                    SlipId = slipId,
                    ParentProvenance = provenance,
                    Digest = RegionDigest.Compute(crop),
                    PageAmbiguous = analysis.Ambiguous,
                };
                if (analysis.Ambiguous)
                {
                    AddReason(builder.ReviewReasons, "ambiguous-segmentation");
                }

                foreach (var reason in analysis.ReviewReasons)
                {
                    if (reason != "no-receipt-region")
                    {
                        AddReason(builder.ReviewReasons, reason);
                    }
                }

                pageBuilders.Add(builder);
                builders.Add(builder);
            }

            pageDrafts.Add(new PageDraft(number, image.Width, image.Height, pageBuilders, analysis.ReviewReasons));
        }

        // Duplicate prevention across all slips of the same parent image (including across pages):
        // exact region digests stay as separate slip identities but are grouped and routed to review.
        var duplicateGroups = DetectDuplicates(builders);

        var pageResults = new List<SegmentationPageResult>(pageDrafts.Count);
        foreach (var draft in pageDrafts)
        {
            var slipResults = draft.Slips
                .Select(slip => new SegmentationSlipResult(
                    slip.SlipId,
                    slip.ParentProvenance,
                    slip.Region,
                    0,
                    slip.Digest,
                    slip.PageAmbiguous || slip.ReviewReasons.Count > 0
                        ? ValidationRouteReview
                        : ValidationRouteValidate,
                    slip.DuplicateOf,
                    Sorted(slip.ReviewReasons)))
                .ToList();
            pageResults.Add(new SegmentationPageResult(
                draft.Number,
                draft.Width,
                draft.Height,
                slipResults,
                Sorted(draft.ReviewReasons)));
        }

        var reviewRequired = ambiguous ||
                             duplicateGroups.Count > 0 ||
                             pageResults.Any(page => page.ReviewReasons.Count > 0) ||
                             pageResults.Any(page => page.Slips.Any(slip => slip.ValidationRoute == ValidationRouteReview));
        var summary = new SegmentationSummary(
            parent,
            anyPaper ? "detected" : "none",
            builders.Count,
            ambiguous);

        return new SegmentationResult(
            SchemaVersion,
            summary,
            reviewRequired,
            pageResults,
            duplicateGroups);
    }

    private static List<SegmentationDuplicateGroup> DetectDuplicates(List<SlipBuilder> builders)
    {
        var groups = new Dictionary<string, List<SlipBuilder>>(StringComparer.Ordinal);
        foreach (var builder in builders)
        {
            if (!groups.TryGetValue(builder.Digest, out var group))
            {
                group = new List<SlipBuilder>();
                groups[builder.Digest] = group;
            }

            group.Add(builder);
        }

        var emitted = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SegmentationDuplicateGroup>();
        foreach (var builder in builders)
        {
            if (emitted.Contains(builder.Digest))
            {
                continue;
            }

            emitted.Add(builder.Digest);
            var group = groups[builder.Digest];
            if (group.Count < 2)
            {
                continue;
            }

            var first = group[0];
            for (var index = 0; index < group.Count; index++)
            {
                var slip = group[index];
                AddReason(slip.ReviewReasons, "duplicate-region");
                if (index > 0)
                {
                    slip.DuplicateOf = first.SlipId;
                }
            }

            result.Add(new SegmentationDuplicateGroup(
                builder.Digest,
                group.Select(slip => slip.SlipId).ToList()));
        }

        return result;
    }

    private static void DetectPage(RasterImage image, PageAnalysis analysis)
    {
        SplitArea(image, 0, 0, image.Width, image.Height, 0, analysis);
    }

    private static void SplitArea(
        RasterImage image,
        int areaX,
        int areaY,
        int areaWidth,
        int areaHeight,
        int depth,
        PageAnalysis analysis)
    {
        var rows = new int[areaHeight];
        var columns = new int[areaWidth];
        var totalPaper = 0;
        for (var y = 0; y < areaHeight; y++)
        {
            for (var x = 0; x < areaWidth; x++)
            {
                if (image.IsPaper(areaX + x, areaY + y))
                {
                    rows[y]++;
                    columns[x]++;
                    totalPaper++;
                }
            }
        }

        if (totalPaper == 0)
        {
            return;
        }

        analysis.AnyPaper = true;
        var rowRuns = Runs(rows, Math.Max(4, areaWidth / 7));
        var columnRuns = Runs(columns, Math.Max(4, areaHeight / 7));

        if (depth < MaxSplitDepth && rowRuns.Length > 1)
        {
            foreach (var (begin, end) in rowRuns)
            {
                SplitArea(image, areaX, areaY + begin, areaWidth, end - begin, depth + 1, analysis);
            }

            return;
        }

        if (depth < MaxSplitDepth && columnRuns.Length > 1)
        {
            foreach (var (begin, end) in columnRuns)
            {
                SplitArea(image, areaX + begin, areaY, end - begin, areaHeight, depth + 1, analysis);
            }

            return;
        }

        int top;
        int bottom;
        int left;
        int right;
        if (rowRuns.Length == 1 && columnRuns.Length == 1)
        {
            (top, bottom) = rowRuns[0];
            (left, right) = columnRuns[0];
            // Keep all edge pixels of a skewed paper sheet inside the one-run bounds.
            for (var y = top; y < bottom; y++)
            {
                for (var x = 0; x < areaWidth; x++)
                {
                    if (image.IsPaper(areaX + x, areaY + y))
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x + 1);
                    }
                }
            }
        }
        else
        {
            var bounds = PaperBounds(image, areaX, areaY, areaWidth, areaHeight);
            if (bounds is null)
            {
                return;
            }

            (left, top, right, bottom) = bounds.Value;
        }

        var box = new RegionBox(areaX + left, areaY + top, right - left, bottom - top);
        EmitRegionOrAmbiguity(image, box, depth, analysis);
    }

    private static void EmitRegionOrAmbiguity(
        RasterImage image,
        RegionBox box,
        int depth,
        PageAnalysis analysis)
    {
        if (box.W < MinRegionExtent || box.H < MinRegionExtent)
        {
            analysis.Ambiguous = true;
            AddReason(analysis.ReviewReasons, "region-too-small");
            return;
        }

        var fill = CountPaper(image, box) / (double)box.Area;
        if (fill < MinRectangularFill)
        {
            // A concave/non-rectangular paper blob (for example overlapping slips) cannot be
            // split safely; never emit it as one merged payment.
            analysis.Ambiguous = true;
            AddReason(analysis.ReviewReasons, "non-rectangular-region");
            return;
        }

        if (TrySplitSeparator(image, box, vertical: true, depth, analysis))
        {
            return;
        }

        if (TrySplitSeparator(image, box, vertical: false, depth, analysis))
        {
            return;
        }

        analysis.Regions.Add(box);
    }

    private static bool TrySplitSeparator(
        RasterImage image,
        RegionBox box,
        bool vertical,
        int depth,
        PageAnalysis analysis)
    {
        var length = vertical ? box.W : box.H;
        var span = vertical ? box.H : box.W;
        var fractions = new double[length];
        for (var index = 0; index < length; index++)
        {
            var paper = 0;
            for (var offset = 0; offset < span; offset++)
            {
                var x = vertical ? box.X + index : box.X + offset;
                var y = vertical ? box.Y + offset : box.Y + index;
                if (image.IsPaper(x, y))
                {
                    paper++;
                }
            }

            fractions[index] = paper / (double)span;
        }

        var separators = new List<(int Start, int End)>();
        var start = -1;
        for (var index = 0; index < length; index++)
        {
            if (fractions[index] <= SeparatorPaperFractionLimit)
            {
                if (start < 0)
                {
                    start = index;
                }
            }
            else if (start >= 0)
            {
                separators.Add((start, index));
                start = -1;
            }
        }

        if (start >= 0)
        {
            separators.Add((start, length));
        }

        var interior = new List<(int Start, int End)>();
        foreach (var separator in separators)
        {
            if (separator.Start < MinRegionExtent || length - separator.End < MinRegionExtent)
            {
                continue;
            }

            var leftFlank = true;
            for (var index = separator.Start - MinRegionExtent; index < separator.Start; index++)
            {
                if (fractions[index] <= SeparatorPaperFractionLimit)
                {
                    leftFlank = false;
                    break;
                }
            }

            var rightFlank = true;
            for (var index = separator.End; index < separator.End + MinRegionExtent; index++)
            {
                if (fractions[index] <= SeparatorPaperFractionLimit)
                {
                    rightFlank = false;
                    break;
                }
            }

            if (leftFlank && rightFlank)
            {
                interior.Add(separator);
            }
        }

        if (interior.Count == 0)
        {
            return false;
        }

        analysis.Ambiguous = true;
        AddReason(analysis.ReviewReasons, "unresolved-separator");
        if (depth >= MaxSplitDepth)
        {
            // Fail closed without emitting a merged region.
            return true;
        }

        var segments = new List<(int Start, int End)>();
        var cursor = 0;
        foreach (var separator in interior)
        {
            if (separator.Start > cursor)
            {
                segments.Add((cursor, separator.Start));
            }

            cursor = separator.End;
        }

        if (cursor < length)
        {
            segments.Add((cursor, length));
        }

        foreach (var (segmentStart, segmentEnd) in segments)
        {
            if (segmentEnd - segmentStart < MinRegionExtent)
            {
                analysis.Ambiguous = true;
                AddReason(analysis.ReviewReasons, "region-too-small");
                continue;
            }

            var candidate = vertical
                ? new RegionBox(box.X + segmentStart, box.Y, segmentEnd - segmentStart, box.H)
                : new RegionBox(box.X, box.Y + segmentStart, box.W, segmentEnd - segmentStart);
            var trimmed = TrimToPaper(image, candidate);
            if (trimmed is not null)
            {
                EmitRegionOrAmbiguity(image, trimmed, depth + 1, analysis);
            }
        }

        return true;
    }

    private static RegionBox? TrimToPaper(RasterImage image, RegionBox area)
    {
        var bounds = PaperBounds(image, area.X, area.Y, area.W, area.H);
        return bounds is null
            ? null
            : new RegionBox(area.X + bounds.Value.Left, area.Y + bounds.Value.Top, bounds.Value.Right - bounds.Value.Left, bounds.Value.Bottom - bounds.Value.Top);
    }

    private static (int Left, int Top, int Right, int Bottom)? PaperBounds(
        RasterImage image,
        int areaX,
        int areaY,
        int areaWidth,
        int areaHeight)
    {
        var left = areaWidth;
        var top = areaHeight;
        var right = -1;
        var bottom = -1;
        for (var y = 0; y < areaHeight; y++)
        {
            for (var x = 0; x < areaWidth; x++)
            {
                if (!image.IsPaper(areaX + x, areaY + y))
                {
                    continue;
                }

                left = Math.Min(left, x);
                right = Math.Max(right, x + 1);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y + 1);
            }
        }

        return right < 0 ? null : (left, top, right, bottom);
    }

    private static int CountPaper(RasterImage image, RegionBox box)
    {
        var count = 0;
        for (var y = box.Y; y < box.Bottom; y++)
        {
            for (var x = box.X; x < box.Right; x++)
            {
                if (image.IsPaper(x, y))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static (int Begin, int End)[] Runs(int[] counts, int threshold)
    {
        var runs = new List<(int Begin, int End)>();
        var first = -1;
        var last = -1;
        var gap = Math.Max(8, counts.Length / 45);
        for (var index = 0; index < counts.Length; index++)
        {
            if (counts[index] < threshold)
            {
                continue;
            }

            if (first < 0 || index - last > gap)
            {
                if (first >= 0 && last - first >= MinRegionExtent)
                {
                    runs.Add((first, last + 1));
                }

                first = index;
            }

            last = index;
        }

        if (first >= 0 && last - first >= MinRegionExtent)
        {
            runs.Add((first, last + 1));
        }

        return runs.ToArray();
    }

    private static void AddReason(List<string> reasons, string reason)
    {
        if (!reasons.Contains(reason, StringComparer.Ordinal))
        {
            reasons.Add(reason);
        }
    }

    private static IReadOnlyList<string> Sorted(List<string> reasons) =>
        reasons.Distinct(StringComparer.Ordinal).OrderBy(reason => reason, StringComparer.Ordinal).ToArray();

    private sealed class PageAnalysis
    {
        public List<RegionBox> Regions { get; } = new();
        public List<string> ReviewReasons { get; } = new();
        public bool Ambiguous { get; set; }
        public bool AnyPaper { get; set; }
    }

    private sealed class SlipBuilder
    {
        public int PageNumber { get; init; }
        public RegionBox Region { get; init; } = new(0, 0, 1, 1);
        public string SlipId { get; init; } = string.Empty;
        public string ParentProvenance { get; init; } = string.Empty;
        public string Digest { get; init; } = string.Empty;
        public bool PageAmbiguous { get; init; }
        public List<string> ReviewReasons { get; } = new();
        public string? DuplicateOf { get; set; }
    }

    private sealed record PageDraft(
        int Number,
        int Width,
        int Height,
        List<SlipBuilder> Slips,
        List<string> ReviewReasons);
}
