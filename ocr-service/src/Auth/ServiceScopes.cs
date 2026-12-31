namespace GoldSettle.Ocr.Auth;

/// <summary>Service credential scopes defined by the frozen OCR contract v1.</summary>
public static class ServiceScopes
{
    /// <summary>Scope required for service-to-service operations (create/get jobs, readings, metrics).</summary>
    public const string GoldSettleEngine = "goldsettle-engine";
}