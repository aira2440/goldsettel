using Npgsql;

namespace GoldSettle.Ocr.Storage;

/// <summary>Builds Npgsql connections from validated store settings. Connection strings never leave this type.</summary>
public static class OcrStoreConnection
{
    public const string ApplicationName = "goldsettle-ocr";

    /// <summary>
    /// Creates the effective connection string with configured timeouts and pooling mode.
    /// Readiness/migration checks use <paramref name="pooling"/> = false so a stale pooled socket can never
    /// mask an unavailable store.
    /// </summary>
    public static string BuildConnectionString(OcrStoreSettings store, bool pooling)
    {
        var builder = new NpgsqlConnectionStringBuilder(store.ConnectionString)
        {
            Timeout = store.ConnectTimeoutSeconds,
            CommandTimeout = store.CommandTimeoutSeconds,
            Pooling = pooling,
            ApplicationName = ApplicationName,
        };
        return builder.ConnectionString;
    }

    public static NpgsqlConnection Create(OcrStoreSettings store, bool pooling) =>
        new(BuildConnectionString(store, pooling));
}
