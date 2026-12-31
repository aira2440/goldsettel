namespace GoldSettle.Ocr.Segmentation;

/// <summary>Ownership boundary for ocr-service/src/Segmentation (owner OCR-08). Implements deterministic multi-receipt segmentation with parent provenance, per-slip identity, duplicate flags and ambiguous-to-review routing. No OCR, bank rules, approval logic, financial actions or database access lives here.</summary>
public static class SegmentationBoundary
{
    public const string Area = "Segmentation";
    public const string Folder = "ocr-service/src/Segmentation";
    public const int ResultSchemaVersion = SegmentationEngine.SchemaVersion;
}
