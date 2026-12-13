using JustyBase.Core.Database;

namespace JustyBase.Core.DataCopy;

/// <summary>
/// Pure SQL/type mapping for <see cref="DataCopyEngine"/>; hosts supply only the
/// identifier quoting of their target engine. Column types in
/// <see cref="DataCopyColumn.TargetType"/> are used verbatim — hosts resolve them
/// beforehand (explicit UI override, catalog type, or <see cref="MapType"/>).
/// </summary>
public static class DataCopySqlBuilder
{
    /// <summary>Standard double-quote identifier quoting (embedded quotes doubled).</summary>
    public static string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public static string Qualify(Func<string, string> quote, string schema, string table)
        => string.IsNullOrWhiteSpace(schema)
            ? quote(table)
            : $"{quote(schema)}.{quote(table)}";

    public static string BuildCreateTable(
        string schema,
        string table,
        IReadOnlyList<DataCopyColumn> columns,
        Func<string, string> quote)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        var definitions = columns.Select(column =>
        {
            string type = string.IsNullOrWhiteSpace(column.TargetType) ? "VARCHAR(4000)" : column.TargetType.Trim();
            string nullability = column.Nullable ? "" : " NOT NULL";
            return $"{quote(column.TargetName)} {type}{nullability}";
        });

        return $"CREATE TABLE {Qualify(quote, schema, table)} ({string.Join(", ", definitions)});";
    }

    public static string BuildInsert(
        string schema,
        string table,
        IReadOnlyList<DataCopyColumn> columns,
        EngineKind targetKind,
        Func<string, string> quote)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one column is required.", nameof(columns));
        }

        string names = string.Join(", ", columns.Select(column => quote(column.TargetName)));
        string values = string.Join(
            ", ",
            Enumerable.Range(0, columns.Count).Select(index => targetKind switch
            {
                EngineKind.Db2 or EngineKind.DuckDb => "?",
                EngineKind.Oracle => $":p{index}",
                _ => $"@p{index}",
            }));
        return $"INSERT INTO {Qualify(quote, schema, table)} ({names}) VALUES ({values})";
    }

    /// <summary>
    /// Maps a source column type to a portable target type. The mapping is deliberately
    /// coarse: the target engine validates the final type when the table is created.
    /// </summary>
    public static string MapType(string sourceType, EngineKind targetKind)
    {
        string type = (sourceType ?? "").Trim().ToUpperInvariant();
        int parenthesis = type.IndexOf('(');
        string baseType = parenthesis > 0 ? type[..parenthesis].Trim() : type;

        if (baseType is "SMALLINT" or "INT2")
        {
            return "SMALLINT";
        }

        if (baseType is "INTEGER" or "INT" or "INT4" or "SERIAL" or "MEDIUMINT")
        {
            return "INTEGER";
        }

        if (baseType is "BIGINT" or "INT8" or "BIGSERIAL")
        {
            return "BIGINT";
        }

        if (baseType is "DECIMAL" or "NUMERIC" or "NUMBER" or "MONEY")
        {
            return parenthesis > 0 ? type : "DECIMAL(38, 10)";
        }

        if (baseType is "REAL" or "FLOAT4")
        {
            return "REAL";
        }

        if (baseType is "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" or "FLOAT")
        {
            return targetKind == EngineKind.Sqlite ? "REAL" : "DOUBLE";
        }

        if (baseType is "BOOLEAN" or "BOOL" or "BIT")
        {
            return targetKind switch
            {
                EngineKind.NotSupported or EngineKind.Sqlite => "INTEGER",
                EngineKind.Db2 => "SMALLINT",
                _ => "BOOLEAN",
            };
        }

        if (baseType is "DATE")
        {
            return "DATE";
        }

        if (baseType is "TIME" or "TIME WITHOUT TIME ZONE")
        {
            return "TIME";
        }

        if (baseType.StartsWith("TIMESTAMP", StringComparison.Ordinal)
            || baseType is "DATETIME" or "DATETIME2" or "SMALLDATETIME")
        {
            return targetKind == EngineKind.Sqlite ? "TEXT" : "TIMESTAMP";
        }

        if (baseType is "BLOB" or "BYTEA" or "BINARY" or "VARBINARY" or "IMAGE")
        {
            return targetKind switch
            {
                EngineKind.PostgreSql => "BYTEA",
                EngineKind.Sqlite => "BLOB",
                _ => "BLOB",
            };
        }

        if (baseType is "CLOB" or "NCLOB" or "TEXT" or "NTEXT" or "LONG VARCHAR" or "XML" or "JSON" or "JSONB")
        {
            return targetKind == EngineKind.Db2 ? "CLOB" : "TEXT";
        }

        if (baseType is "CHAR" or "NCHAR" or "CHARACTER")
        {
            return parenthesis > 0 ? type : "CHAR(1)";
        }

        if (baseType is "VARCHAR" or "NVARCHAR" or "VARCHAR2" or "CHARACTER VARYING" or "STRING")
        {
            return parenthesis > 0 ? type : "VARCHAR(4000)";
        }

        if (baseType is "UUID" or "UNIQUEIDENTIFIER")
        {
            return targetKind == EngineKind.PostgreSql ? "UUID" : "VARCHAR(36)";
        }

        return targetKind == EngineKind.Sqlite ? "TEXT" : "VARCHAR(4000)";
    }
}
