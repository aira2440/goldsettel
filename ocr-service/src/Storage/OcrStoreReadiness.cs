using Npgsql;

namespace GoldSettle.Ocr.Storage;

public enum StoreReadinessReason
{
    Ready,
    StoreUnavailable,
    SchemaIncomplete,
}

/// <summary>Result of a store readiness check; safe to log/serialize (no connection details).</summary>
public sealed record StoreReadiness(bool IsReady, StoreReadinessReason Reason)
{
    public static readonly StoreReadiness ReadyResult = new(true, StoreReadinessReason.Ready);
    public static readonly StoreReadiness UnavailableResult = new(false, StoreReadinessReason.StoreUnavailable);
    public static readonly StoreReadiness SchemaIncompleteResult = new(false, StoreReadinessReason.SchemaIncomplete);

    public override string ToString() =>
        $"StoreReadiness(isReady={(IsReady ? "true" : "false")}, reason={Reason})";
}

/// <summary>
/// OCR store readiness probe (OCR-06B). Fail closed: the store is ready only when a fresh connection to the
/// configured database succeeds and every required <c>ocr</c> schema table from migration 001 exists.
/// Any connection failure or incomplete schema reports "not ready" without throwing or exposing connection details.
/// Host wiring note: <c>GoldSettle.Ocr.Host.IReadinessProbe</c> lives in the Host project, which OCR-06B does not own;
/// the Host adapter (IReadinessProbe -> OcrStoreReadinessProbe.IsReady) is a separate coordinated change.
/// </summary>
public sealed class OcrStoreReadinessProbe
{
    private const string RequiredTablesSql =
        "SELECT count(*)::int FROM unnest(@tables) AS t(name) WHERE to_regclass('ocr.' || quote_ident(t.name)) IS NOT NULL";

    private readonly OcrStorageSettings _settings;

    public OcrStoreReadinessProbe(OcrStorageSettings settings)
    {
        _settings = settings;
    }

    public static IReadOnlyList<string> RequiredTables => OcrSchemaMigration.RequiredTables;

    /// <summary>Evaluates store readiness; never throws.</summary>
    public StoreReadiness Check()
    {
        try
        {
            using var connection = OcrStoreConnection.Create(_settings.Store, pooling: false);
            connection.Open();
            using var command = new NpgsqlCommand(RequiredTablesSql, connection)
            {
                CommandTimeout = _settings.Store.CommandTimeoutSeconds,
            };
            command.Parameters.AddWithValue("tables", OcrSchemaMigration.RequiredTables);
            var present = command.ExecuteScalar();
            if (present is int count && count == OcrSchemaMigration.RequiredTables.Length)
            {
                return StoreReadiness.ReadyResult;
            }

            return StoreReadiness.SchemaIncompleteResult;
        }
        catch (Exception)
        {
            return StoreReadiness.UnavailableResult;
        }
    }

    /// <summary>Boolean form matching the readiness probe contract: true only when the store is ready.</summary>
    public bool IsReady() => Check().IsReady;
}
