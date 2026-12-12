using JustyBase.Oracle.Models;

namespace JustyBase.Oracle.Ddl;

/// <summary>
/// Oracle DDL helpers. CREATE statements are rendered by the server
/// (<c>DBMS_METADATA.GET_DDL</c>, via <c>OracleSchemaLoader.LoadDdlAsync</c>); this
/// generator owns quoting, statement normalization and partition script rendering
/// shared by both hosts.
/// </summary>
public static class OracleDdlGenerator
{
    /// <summary>Renders an ADD PARTITION (or ADD SUBPARTITION) script from loaded partition metadata.</summary>
    public static string CreatePartitionScript(OraclePartitionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        string qualified = QuoteQualified(info.Schema, info.Table);
        string tablespaceSuffix = string.IsNullOrWhiteSpace(info.Tablespace)
            ? string.Empty
            : $" TABLESPACE {QuoteNameIfNeeded(info.Tablespace)}";

        if (info.IsSubpartition)
        {
            string valuesClause = info.PartitioningType switch
            {
                "LIST" => $" VALUES ({info.HighValue})",
                "HASH" => string.Empty,
                _ => $" VALUES LESS THAN ({info.HighValue})",
            };
            return
                $"-- Subpartition {info.Subpartition} of {qualified}.{QuoteNameIfNeeded(info.Partition)} ({info.PartitioningType} subpartitioning; existing bound: {info.HighValue}).\n" +
                $"ALTER TABLE {qualified} MODIFY PARTITION {QuoteNameIfNeeded(info.Partition)} ADD SUBPARTITION {QuoteNameIfNeeded(info.Subpartition ?? string.Empty)}{valuesClause}{tablespaceSuffix};\n";
        }

        string partitionValuesClause = info.PartitioningType switch
        {
            "LIST" => $"VALUES ({info.HighValue})",
            "HASH" => string.Empty,
            _ => $"VALUES LESS THAN ({info.HighValue})",
        };
        return
            $"-- Partition {info.Partition} of {qualified} ({info.PartitioningType} partitioning; existing bound: {info.HighValue}).\n" +
            $"ALTER TABLE {qualified} ADD PARTITION {QuoteNameIfNeeded(info.Partition)} {partitionValuesClause}{tablespaceSuffix};\n";
    }

    /// <summary>Maps an ALL_OBJECTS type to its DBMS_METADATA type spelling (null when not scriptable via GET_DDL dispatch).</summary>
    public static string? MapDbmsType(string objectType) => objectType switch
    {
        "PACKAGE" => "PACKAGE",
        "PACKAGE BODY" => "PACKAGE_BODY",
        "TYPE" => "TYPE",
        "TYPE BODY" => "TYPE_BODY",
        "FUNCTION" => "FUNCTION",
        "TRIGGER" => "TRIGGER",
        "MATERIALIZED VIEW" => "MATERIALIZED_VIEW",
        "VIEW" => "VIEW",
        "PROCEDURE" => "PROCEDURE",
        _ => null,
    };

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
    /// Oracle-style quote-if-needed for uppercase catalog names: plain
    /// <c>[A-Z][A-Z0-9_$]*</c> identifiers stay bare, everything else is double-quoted.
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
            if (char.IsLower(c) || !char.IsLetter(c) && !char.IsDigit(c) && c is not ('_' or '$'))
                return false;
        }
        return true;
    }
}
