namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Sizing formula for the 30-day derived OCR artifact store (plan §8.1). Derived artifacts live only in the
/// <c>ocr</c> schema; the formula is used to size database capacity for one retention window.
///
/// <para>Formula: <c>bytes/day ≈ receipts/day × (processed raster + crops + annotations)</c>; the steady-state
/// 30-day store is <c>daily bytes × 30</c> (plus a margin for in-flight jobs). Bytes are decimal (1 MB = 1,000,000
/// bytes, 1 GB = 1,000,000,000 bytes).</para>
///
/// <para>Worked examples (plan §8.1): 500 receipts/day × 1.5 MB per receipt × 30 days ≈ 22.5 GB;
/// 5,000 receipts/day × 1.5 MB per receipt × 30 days ≈ 225 GB. The capacity decision belongs to the owner.</para>
/// </summary>
public static class RetentionSizing
{
    public const long BytesPerMegabyte = 1_000_000;
    public const long BytesPerGigabyte = 1_000_000_000;

    /// <summary>Average derived bytes produced per receipt per day: raster + crops + annotations.</summary>
    public static long EstimateBytesPerDay(long receiptsPerDay, long rasterBytes, long cropBytes, long annotationBytes)
    {
        if (receiptsPerDay < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(receiptsPerDay), "receiptsPerDay: must be zero or positive");
        }

        if (rasterBytes < 0 || cropBytes < 0 || annotationBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rasterBytes), "derived byte components must be zero or positive");
        }

        var perReceipt = checked(rasterBytes + cropBytes + annotationBytes);
        return checked(receiptsPerDay * perReceipt);
    }

    /// <summary>Steady-state store size for one 30-day retention window: daily bytes × 30.</summary>
    public static long EstimateRetentionStoreBytes(long receiptsPerDay, long rasterBytes, long cropBytes, long annotationBytes) =>
        checked(EstimateBytesPerDay(receiptsPerDay, rasterBytes, cropBytes, annotationBytes) * RetentionPolicy.RetentionDays);
}
