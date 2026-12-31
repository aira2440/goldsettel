using System.Text.Json.Serialization;

namespace GoldSettle.Ocr.Segmentation;

/// <summary>Synthetic/internal request accepted by the segmentation executable.</summary>
public sealed class SegmentationRequestDocument
{
    [JsonPropertyName("attachmentId")]
    public int? AttachmentId { get; set; }

    [JsonPropertyName("parentImageId")]
    public int? ParentImageId { get; set; }

    [JsonPropertyName("pages")]
    public List<SegmentationPageInput>? Pages { get; set; }
}

public sealed class SegmentationPageInput
{
    [JsonPropertyName("number")]
    public int? Number { get; set; }

    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("dataBase64")]
    public string? DataBase64 { get; set; }
}

/// <summary>
/// Segmentation-stage output. The <c>segmentation</c> block and per-slip identity fields align
/// with the frozen receipt-reading-v2 contract; no reading fields, template, confidence, approval
/// flag or financial outcome is fabricated here.
/// </summary>
public sealed record SegmentationResult(
    int SegmentationSchemaVersion,
    SegmentationSummary Segmentation,
    bool ReviewRequired,
    IReadOnlyList<SegmentationPageResult> Pages,
    IReadOnlyList<SegmentationDuplicateGroup> DuplicateGroups);

public sealed record SegmentationSummary(
    int ParentImageId,
    string Method,
    int Slips,
    bool Ambiguous);

public sealed record SegmentationPageResult(
    int Number,
    int Width,
    int Height,
    IReadOnlyList<SegmentationSlipResult> Slips,
    IReadOnlyList<string> ReviewReasons);

public sealed record SegmentationSlipResult(
    string SlipId,
    string ParentProvenance,
    RegionBox Region,
    int Rotation,
    string RegionDigest,
    string ValidationRoute,
    string? DuplicateOf,
    IReadOnlyList<string> ReviewReasons);

public sealed record SegmentationDuplicateGroup(
    string RegionDigest,
    IReadOnlyList<string> SlipIds);

internal sealed class SegmentationValidationException : Exception
{
    public SegmentationValidationException(string message) : base(message)
    {
    }
}
