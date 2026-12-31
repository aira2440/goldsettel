namespace GoldSettle.Ocr.Jobs;

/// <summary>Ownership boundary for ocr-service/src/Jobs (downstream owner OCR-07A/OCR-07B). OCR-05A provides the skeleton boundary only; durable job logic is not implemented here.</summary>
public static class JobsBoundary
{
    public const string Area = "Jobs";
    public const string Folder = "ocr-service/src/Jobs";
}