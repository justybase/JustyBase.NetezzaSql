using System.Text;
using JustyBase.Db2.Models;

namespace JustyBase.Db2.Ddl;

/// <summary>
/// Generates Db2 LUW DDL from loaded parts, mirroring the Avalonia plugin renderer:
/// ORGANIZE BY / DISTRIBUTE BY / COMPRESS clauses, range partitions, PK/FK/check
/// ALTER TABLE statements, comments, indexes and trigger blocks.
/// </summary>
public static class Db2DdlGenerator
{
    /// <summary>
    /// Builds the full CREATE TABLE script for <paramref name="parts"/> (the table is
    /// rendered with <paramref name="overrideTableName"/> when given). Column lines
    /// recompose type + NOT NULL + DEFAULT from the neutral column model.
    /// </summary>
    public static string CreateTable(
        Db2TableDdl parts,
        string? overrideTableName = null,
        string? middleCode = null,
        string? endingCode = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var table = parts.Table;
        string clearSchema = QuoteNameIfNeeded(table.Schema);
        string clearTableName = QuoteNameIfNeeded(overrideTableName ?? table.Name);
        string qualified = $"{clearSchema}.{clearTableName}";

        var sb = new StringBuilder();
        sb.AppendLine($"CREATE TABLE {qualified}");
        sb.AppendLine("(");
        var columns = table.Columns ?? [];
        sb.Append("    ");
        sb.AppendLine(string.Join($",{Environment.NewLine}    ",
            columns.Select(c => $"{QuoteNameIfNeeded(c.Name)} {ColumnTypeSuffix(c)}")));
        sb.AppendLine(")");

        if (parts.Tablespace is not null)
            sb.AppendLine($"ORGANIZE BY {parts.OrganizeBy} IN {parts.Tablespace}");
        else
            sb.AppendLine($"ORGANIZE BY {parts.OrganizeBy}");

        if (!string.IsNullOrWhiteSpace(parts.DistributeClause))
            sb.AppendLine(parts.DistributeClause);

        var partitionInfo = RenderPartitionInfo(parts);
        sb.AppendLine($"COMPRESS {parts.Compression}{Environment.NewLine}{partitionInfo};");

        if (!string.IsNullOrWhiteSpace(middleCode))
            sb.AppendLine(middleCode);

        if (parts.PrimaryKey is { } pk)
        {
            string clearPk = QuoteNameIfNeeded(pk.Name);
            sb.AppendLine($"ALTER TABLE {qualified} ADD CONSTRAINT {clearPk} PRIMARY KEY({string.Join(",", pk.Columns)}){pk.Enforced}{pk.Trusted};");
            if (pk.Comment is not null)
                sb.AppendLine($"COMMENT ON CONSTRAINT {qualified}.{clearPk}  IS '{EscapeLiteral(pk.Comment)}';");
        }

        if (parts.Remarks is not null)
            sb.AppendLine($"COMMENT ON TABLE {qualified} IS '{EscapeLiteral(parts.Remarks)}';");

        foreach (var fk in parts.ForeignKeys)
        {
            sb.AppendLine($"ALTER TABLE {qualified} ADD CONSTRAINT {fk.Name} FOREIGN KEY({string.Join(",", fk.Columns)}) REFERENCES {QuoteNameIfNeeded(fk.ReferencedSchema)}.{QuoteNameIfNeeded(fk.ReferencedTable)}({fk.ReferencedColumns}) {fk.DeleteRule}{fk.Enforced}{fk.Trusted};");
            if (fk.Comment is not null)
                sb.AppendLine($"COMMENT ON CONSTRAINT {qualified}.{QuoteNameIfNeeded(fk.Name)}  IS '{EscapeLiteral(fk.Comment)}';");
        }

        foreach (var check in parts.Checks)
        {
            sb.AppendLine($"ALTER TABLE {qualified} ADD CONSTRAINT {check.Name} CHECK({check.Text}){check.Enforced}{check.Trusted};");
        }

        foreach (var column in columns)
        {
            if (column.Description is not null)
                sb.AppendLine($"COMMENT ON COLUMN {qualified}.{column.Name} IS '{EscapeLiteral(column.Description)}';");
        }

        foreach (var index in parts.Indexes)
            sb.AppendLine(CreateIndexStatement(index, table.Schema, overrideTableName ?? table.Name));

        if (parts.TriggerTexts.Count > 0)
        {
            sb.AppendLine("--REGION TRIGGERS");
            foreach (var trigger in parts.TriggerTexts)
                sb.AppendLine(trigger);
            sb.AppendLine("--ENDREGION");
        }

        if (!string.IsNullOrWhiteSpace(endingCode))
            sb.AppendLine(endingCode);

        return sb.ToString();
    }

    /// <summary>Builds a CREATE TABLE from snapshot columns only (no storage/constraint parts).</summary>
    public static string CreateTable(Db2SchemaTable table, string? overrideTableName = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        var parts = new Db2TableDdl(
            table, "ROW", Tablespace: null, Compression: "YES", DistributeClause: null,
            PrimaryKey: null, Remarks: table.Description,
            [], [], [], [], [], []);
        return CreateTable(parts, overrideTableName);
    }

    /// <summary>Renders one standalone index definition.</summary>
    public static string CreateIndexStatement(Db2IndexInfo index, string tableSchema, string tableName) =>
        $"CREATE{(index.Unique ? " UNIQUE" : string.Empty)} INDEX {QuoteNameIfNeeded(index.Schema)}.{QuoteNameIfNeeded(index.Name)} ON {QuoteNameIfNeeded(tableSchema)}.{QuoteNameIfNeeded(tableName)}({string.Join(',', index.Columns.Select(QuoteNameIfNeeded))}){(index.Compress ? " COMPRESS YES" : string.Empty)};";

    /// <summary>Renders a loaded standalone index.</summary>
    public static string CreateIndex(Db2IndexDdl index)
    {
        ArgumentNullException.ThrowIfNull(index);
        string unique = index.Unique ? " UNIQUE" : string.Empty;
        string cluster = index.Cluster ? " CLUSTER" : string.Empty;
        string compress = index.Compress ? " COMPRESS YES" : string.Empty;
        string columns = string.Join(", ", index.Columns.Select(c =>
            c.EndsWith(" DESC", StringComparison.Ordinal)
                ? $"{QuoteNameIfNeeded(c[..^5].Trim())} DESC"
                : QuoteNameIfNeeded(c)));
        return $"CREATE{unique} INDEX {QuoteQualified(index.Schema, index.Name)} ON {QuoteQualified(index.TableSchema, index.TableName)}({columns}){cluster}{compress};";
    }

    /// <summary>Renders the informational partition comment block used by the hosts.</summary>
    public static string CreatePartitionComment(string tableSchema, string tableName, Db2RangePartition partition)
    {
        ArgumentNullException.ThrowIfNull(partition);
        string qualifiedTable = QuoteQualified(tableSchema, tableName);
        string tablespaceSuffix = string.IsNullOrWhiteSpace(partition.Tablespace) ? string.Empty : $" IN {partition.Tablespace}";
        string lowInclusive = partition.LowInclusive ? "INCLUSIVE" : "EXCLUSIVE";
        string highInclusive = partition.HighInclusive ? "INCLUSIVE" : "EXCLUSIVE";
        return
            $"-- Partition {partition.Name} of table {qualifiedTable}." + Environment.NewLine +
            $"-- Range: STARTING FROM {partition.LowValue} {lowInclusive} ENDING AT {partition.HighValue} {highInclusive}{tablespaceSuffix}." + Environment.NewLine +
            "-- Db2 creates range partitions through CREATE TABLE ... PARTITION BY RANGE or" + Environment.NewLine +
            "-- ALTER TABLE ... ATTACH PARTITION with a matching staging table." + Environment.NewLine;
    }

    /// <summary>Builds a CREATE ALIAS statement for a resolved alias target.</summary>
    public static string CreateAlias(string schema, string aliasName, Db2AliasTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        string alias = QuoteQualified(schema, aliasName);
        string referenced = QuoteQualified(target.Schema, target.Name);
        return target.IsSequence
            ? $"CREATE ALIAS {alias} FOR SEQUENCE {referenced};{Environment.NewLine}"
            : $"CREATE ALIAS {alias} FOR TABLE {referenced};{Environment.NewLine}";
    }

    private static string ColumnTypeSuffix(Db2SchemaColumn column)
    {
        var sb = new StringBuilder();
        sb.Append(string.IsNullOrWhiteSpace(column.DataType) ? "VARCHAR(255)" : column.DataType.Trim());
        if (!column.Nullable || column.IsPrimaryKey)
            sb.Append(" NOT NULL");
        if (!string.IsNullOrWhiteSpace(column.DefaultValue))
        {
            sb.Append(" DEFAULT ");
            sb.Append(column.DefaultValue);
        }
        return sb.ToString();
    }

    private static string RenderPartitionInfo(Db2TableDdl parts)
    {
        if (parts.PartitionKeyExpressions.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.Append($"PARTITION BY RANGE({string.Join(',', parts.PartitionKeyExpressions)}){Environment.NewLine}");
        sb.Append("(");
        sb.Append(string.Join($",{Environment.NewLine}", parts.RangePartitions.Select(p =>
            $"PARTITION {p.Name} STARTING FROM {p.LowValue} {(p.LowInclusive ? "INCLUSIVE" : "EXCLUSIVE")} ENDING AT {p.HighValue} {(p.HighInclusive ? "INCLUSIVE" : "EXCLUSIVE")} IN {p.Tablespace}")));
        sb.Append(")");
        return sb.ToString();
    }

    /// <summary>Trims and guarantees a trailing semicolon.</summary>
    public static string EnsureStatement(string sql)
    {
        var trimmed = sql.Trim();
        return trimmed.EndsWith(';') ? trimmed : trimmed + ";";
    }

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>
    /// Db2-style quote-if-needed for uppercase catalog names: plain
    /// <c>[A-Z][A-Z0-9_]*</c> identifiers stay bare, everything else is double-quoted.
    /// </summary>
    public static string QuoteNameIfNeeded(string word)
    {
        if (IsGoodName(word))
            return word;
        return "\"" + word.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Quotes a schema-qualified name with <see cref="QuoteNameIfNeeded"/> per part.</summary>
    public static string QuoteQualified(string schema, string name) =>
        $"{QuoteNameIfNeeded(schema)}.{QuoteNameIfNeeded(name)}";

    private static bool IsGoodName(string word)
    {
        if (word.Length == 0 || char.IsDigit(word[0]))
            return false;
        foreach (char c in word)
        {
            if (char.IsLower(c) || !char.IsLetter(c) && !char.IsDigit(c) && c != '_')
                return false;
        }
        return true;
    }
}
