using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace GoldSettle.Ocr.Storage;

/// <summary>Result of an idempotent OCR schema migration run.</summary>
public sealed record OcrMigrationResult(int StatementCount)
{
    public override string ToString() => $"OcrMigrationResult(statementCount={StatementCount})";
}

/// <summary>
/// Idempotent forward migration runner for the standalone <c>ocr</c> schema (migration 001 = <c>migrations/001_init.sql</c>).
/// Before any statement is executed the script is validated by <see cref="ValidateIdempotentOcrDdl"/>:
/// only idempotent <c>CREATE ... IF NOT EXISTS</c> / <c>COMMENT ON</c> statements targeting the <c>ocr</c> schema
/// are accepted; anything that could write to the GoldSettle application schema (<c>goldsettle</c>), another schema,
/// or is not idempotent fails closed with zero statements executed. The script runs inside a single transaction.
/// </summary>
public static class OcrSchemaMigration
{
    public const string InitMigrationResource = "001_init.sql";
    public const string OcrSchema = "ocr";

    public static readonly string[] RequiredTables =
    {
        "Jobs", "Readings", "Artifacts", "Annotations", "Reports", "CleanupRuns", "PolicySnapshots",
    };

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex ForbiddenSchemaReference = new(
        @"\b(goldsettle|public|information_schema|pg_[a-z0-9_]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ForbiddenKeyword = new(
        @"\b(DROP|TRUNCATE|DELETE|INSERT|UPDATE|ALTER|GRANT|REVOKE|COPY|EXECUTE|CALL|DO|VACUUM|ANALYZE|REINDEX|CLUSTER|REFRESH|SECURITY|OWNER|TABLESPACE|LANGUAGE|FUNCTION|PROCEDURE|TRIGGER|RULE|POLICY|EXTENSION|DATABASE|ROLE|USER|SEQUENCE|VIEW|MATERIALIZED|TYPE|DOMAIN|SET|RESET|SELECT|WITH)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CreateSchema = new(
        @"^CREATE SCHEMA IF NOT EXISTS ocr$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CreateTable = new(
        @"^CREATE TABLE IF NOT EXISTS ocr\.""(Jobs|Readings|Artifacts|Annotations|Reports|CleanupRuns|PolicySnapshots)""\s*\(.*\)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CreateIndex = new(
        @"^CREATE (UNIQUE )?INDEX IF NOT EXISTS ""[A-Za-z0-9_]+"" ON ocr\.""(Jobs|Readings|Artifacts|Annotations|Reports|CleanupRuns|PolicySnapshots)""\s*\(.*\)(\s+WHERE\s+.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CommentOn = new(
        @"^COMMENT ON (SCHEMA ocr|TABLE ocr\.""(Jobs|Readings|Artifacts|Annotations|Reports|CleanupRuns|PolicySnapshots)"") IS '[^']*'$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex UnqualifiedReference = new(
        @"\bREFERENCES\s+(?!ocr\.)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Reads the embedded 001_init.sql migration source (single source: ocr-service/migrations/001_init.sql).</summary>
    public static string ReadInitScript()
    {
        var assembly = typeof(OcrSchemaMigration).Assembly;
        using var stream = assembly.GetManifestResourceStream(InitMigrationResource)
            ?? throw new InvalidOperationException("Migration resource is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Validates that every statement in <paramref name="sql"/> is an idempotent CREATE ... IF NOT EXISTS /
    /// COMMENT ON statement that targets only the <c>ocr</c> schema. Returns structural errors (statement
    /// index + reason, never raw statement text); an empty list means the script may be executed.
    /// </summary>
    public static IReadOnlyList<string> ValidateIdempotentOcrDdl(string sql)
    {
        var issues = new List<string>();
        var statements = SplitStatements(sql);
        if (statements.Count == 0)
        {
            issues.Add("migration: script contains no statements");
            return issues;
        }

        for (var i = 0; i < statements.Count; i++)
        {
            var sanitized = Whitespace.Replace(statements[i].Sanitized, " ").Trim();
            var reason = ValidateStatement(sanitized);
            if (reason is not null)
            {
                issues.Add($"migration statement {i + 1}: {reason}");
            }
        }

        return issues;
    }

    /// <summary>Applies the embedded 001_init.sql migration (idempotent; single transaction).</summary>
    public static Task<OcrMigrationResult> ApplyInitAsync(OcrStorageSettings settings, CancellationToken cancellationToken = default) =>
        ApplyScriptAsync(settings, ReadInitScript(), cancellationToken);

    /// <summary>
    /// Validates and applies a migration script in a single transaction against the configured store.
    /// Validation failures throw <see cref="OcrMigrationValidationException"/> before any connection is opened.
    /// </summary>
    public static async Task<OcrMigrationResult> ApplyScriptAsync(OcrStorageSettings settings, string sql, CancellationToken cancellationToken = default)
    {
        var issues = ValidateIdempotentOcrDdl(sql);
        if (issues.Count > 0)
        {
            throw new OcrMigrationValidationException(issues);
        }

        var statements = SplitStatements(sql).Select(s => s.Original.Trim()).Where(s => s.Length > 0).ToArray();

        await using var connection = OcrStoreConnection.Create(settings.Store, pooling: false);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var statement in statements)
            {
                await using var command = new NpgsqlCommand(statement, connection, transaction)
                {
                    CommandTimeout = settings.Store.CommandTimeoutSeconds,
                };
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // The connection is disposed below; rollback failure must not hide the original error.
            }

            throw;
        }

        return new OcrMigrationResult(statements.Length);
    }

    private static string? ValidateStatement(string sanitized)
    {
        if (ForbiddenSchemaReference.IsMatch(sanitized))
        {
            return "references a schema other than ocr";
        }

        if (CreateSchema.IsMatch(sanitized))
        {
            return null;
        }

        if (CreateTable.IsMatch(sanitized))
        {
            if (ForbiddenKeyword.IsMatch(sanitized))
            {
                return "contains a disallowed keyword";
            }

            if (UnqualifiedReference.IsMatch(sanitized))
            {
                return "foreign key must target the ocr schema";
            }

            return null;
        }

        if (CreateIndex.IsMatch(sanitized))
        {
            return ForbiddenKeyword.IsMatch(sanitized) ? "contains a disallowed keyword" : null;
        }

        if (CommentOn.IsMatch(sanitized))
        {
            return null;
        }

        return "disallowed statement form (expected idempotent CREATE ... IF NOT EXISTS or COMMENT ON targeting ocr)";
    }

    /// <summary>
    /// Splits a SQL script into statements on top-level semicolons, stripping <c>--</c> comments and masking
    /// single-quoted string literals so their contents are never interpreted as SQL tokens.
    /// </summary>
    private static List<SqlStatement> SplitStatements(string sql)
    {
        var result = new List<SqlStatement>();
        var original = new StringBuilder();
        var sanitized = new StringBuilder();
        var inString = false;

        for (var i = 0; i < sql.Length; i++)
        {
            var ch = sql[i];

            if (inString)
            {
                original.Append(ch);
                if (ch == '\'')
                {
                    if (i + 1 < sql.Length && sql[i + 1] == '\'')
                    {
                        original.Append(sql[++i]);
                    }
                    else
                    {
                        inString = false;
                        sanitized.Append("'<string>'");
                    }
                }

                continue;
            }

            if (ch == '\'')
            {
                inString = true;
                original.Append(ch);
                continue;
            }

            if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }

                original.Append('\n');
                sanitized.Append('\n');
                continue;
            }

            if (ch == ';')
            {
                AddStatement(result, original, sanitized);
                continue;
            }

            original.Append(ch);
            sanitized.Append(ch);
        }

        AddStatement(result, original, sanitized);
        return result;

        static void AddStatement(List<SqlStatement> list, StringBuilder original, StringBuilder sanitized)
        {
            var text = original.ToString().Trim();
            var clean = sanitized.ToString().Trim();
            original.Clear();
            sanitized.Clear();
            if (text.Length > 0)
            {
                list.Add(new SqlStatement(text, clean));
            }
        }
    }

    private sealed record SqlStatement(string Original, string Sanitized);
}

/// <summary>Thrown before any database connection is opened when a migration script fails the idempotent-ocr-schema guard.</summary>
public sealed class OcrMigrationValidationException : Exception
{
    public IReadOnlyList<string> Issues { get; }

    public OcrMigrationValidationException(IReadOnlyList<string> issues)
        : base("Migration script rejected by the idempotent ocr-schema guard: " + string.Join("; ", issues))
    {
        Issues = issues;
    }
}
