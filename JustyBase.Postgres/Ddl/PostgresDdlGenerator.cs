using System.Text;
using JustyBase.Postgres.Models;

namespace JustyBase.Postgres.Ddl;

/// <summary>
/// Generates PostgreSQL CREATE TABLE statements from loaded DDL parts (columns,
/// named constraints, standalone indexes/triggers, partition clause/children) or
/// from a plain snapshot table (columns + synthesized primary key).
/// </summary>
public static class PostgresDdlGenerator
{
    /// <summary>
    /// Builds a full CREATE TABLE script for <paramref name="parts"/>. When the table
    /// has no columns a "-- Table ... was not found." comment is produced instead.
    /// </summary>
    public static string CreateTable(
        PostgresTableDdl parts,
        string? overrideTableName = null,
        string? middleCode = null,
        string? endingCode = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var table = parts.Table;
        string outputName = overrideTableName ?? table.Name;

        if (table.Columns is not { Count: > 0 })
            return $"-- Table {QuoteQualified(table.Schema, table.Name)} was not found.{Environment.NewLine}";

        var sb = new StringBuilder();
        sb.AppendLine($"CREATE TABLE {QuoteQualified(table.Schema, outputName)}");
        sb.AppendLine("(");

        var lines = new List<string>();
        foreach (var column in table.Columns)
            lines.Add(ColumnLine(column));
        foreach (var constraint in parts.Constraints)
            lines.Add($"CONSTRAINT {QuoteIdentifier(constraint.Name)} {constraint.Definition}");

        sb.AppendLine("    " + string.Join("," + Environment.NewLine + "    ", lines));
        sb.Append(")");
        if (!string.IsNullOrWhiteSpace(parts.PartitionBy))
            sb.Append($" PARTITION BY {parts.PartitionBy}");
        sb.AppendLine(";");

        if (!string.IsNullOrWhiteSpace(middleCode))
            sb.AppendLine(middleCode);

        AppendStatements(sb, parts.IndexDdls);
        AppendStatements(sb, parts.TriggerDdls);
        AppendStatements(sb, parts.PartitionChildDdls);

        if (!string.IsNullOrWhiteSpace(endingCode))
            sb.AppendLine(endingCode);

        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Builds a CREATE TABLE from snapshot columns (PK synthesized from IsPrimaryKey flags).</summary>
    public static string CreateTable(PostgresSchemaTable table, string? overrideTableName = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        string outputName = overrideTableName ?? table.Name;
        var columns = table.Columns ?? [];

        if (columns.Count == 0)
            return $"-- Table {QuoteQualified(table.Schema, table.Name)} was not found.{Environment.NewLine}";

        var parts = new PostgresTableDdl(
            table,
            [],
            [],
            [],
            PartitionBy: null,
            []);
        var primaryKeys = columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToArray();
        if (primaryKeys.Length > 0)
        {
            parts = parts with
            {
                Constraints =
                [
                    new PostgresConstraintDefinition(
                        "PK_" + outputName,
                        $"PRIMARY KEY ({string.Join(", ", primaryKeys.Select(QuoteIdentifier))})",
                        "p"),
                ],
            };
        }

        return CreateTable(parts, outputName);
    }

    /// <summary>Builds a CREATE [MATERIALIZED] VIEW statement around a catalog definition.</summary>
    public static string CreateView(string schema, string viewName, string definition, bool isMaterializedView = false, string? database = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition);
        string qualified = database is { Length: > 0 }
            ? $"{QuoteIdentifier(database)}.{QuoteIdentifier(schema)}.{QuoteIdentifier(viewName)}"
            : QuoteQualified(schema, viewName);
        string keyword = isMaterializedView ? "CREATE MATERIALIZED VIEW" : "CREATE OR REPLACE VIEW";
        return $"{keyword} {qualified} AS {definition.Trim().TrimEnd(';')};";
    }

    /// <summary>Maintenance pack (ANALYZE/VACUUM/REINDEX) for one table; 3-part name when a database is given.</summary>
    public static string MaintenancePack(string schema, string table, string? database = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        string qualified = database is { Length: > 0 }
            ? $"{QuoteIdentifier(database)}.{QuoteIdentifier(schema)}.{QuoteIdentifier(table)}"
            : QuoteQualified(schema, table);
        return
            $"ANALYZE VERBOSE {qualified};{Environment.NewLine}" +
            $"VACUUM (VERBOSE, ANALYZE) {qualified};{Environment.NewLine}" +
            $"REINDEX TABLE {qualified};{Environment.NewLine}" +
            "-- Optional, less blocking but slower and only valid outside explicit transactions:" + Environment.NewLine +
            $"-- REINDEX TABLE CONCURRENTLY {qualified};{Environment.NewLine}";
    }

    private static string ColumnLine(PostgresSchemaColumn column)
    {
        var sb = new StringBuilder();
        sb.Append(QuoteIdentifier(column.Name));
        sb.Append(' ');
        sb.Append(string.IsNullOrWhiteSpace(column.DataType) ? "text" : column.DataType.Trim());
        if (!string.IsNullOrWhiteSpace(column.CollationName))
        {
            sb.Append(" COLLATE ");
            if (!string.IsNullOrWhiteSpace(column.CollationSchema))
                sb.Append(QuoteIdentifier(column.CollationSchema)).Append('.');
            sb.Append(QuoteIdentifier(column.CollationName));
        }
        if (!string.IsNullOrWhiteSpace(column.DefaultValue))
        {
            sb.Append(" DEFAULT ");
            sb.Append(column.DefaultValue);
        }
        if (!column.Nullable || column.IsPrimaryKey)
            sb.Append(" NOT NULL");
        return sb.ToString();
    }

    private static void AppendStatements(StringBuilder sb, IReadOnlyList<string> statements)
    {
        foreach (var statement in statements)
        {
            sb.AppendLine(EnsureStatement(statement));
        }
    }

    /// <summary>Trims and guarantees a trailing semicolon.</summary>
    public static string EnsureStatement(string sql)
    {
        var trimmed = sql.Trim();
        return trimmed.EndsWith(';') ? trimmed : trimmed + ";";
    }

    /// <summary>Quotes a PostgreSQL identifier with double quotes.</summary>
    public static string QuoteIdentifier(string value) =>
        "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Quotes a schema-qualified name (<c>"schema"."name"</c>).</summary>
    public static string QuoteQualified(string schema, string name) =>
        $"{QuoteIdentifier(schema)}.{QuoteIdentifier(name)}";
}
