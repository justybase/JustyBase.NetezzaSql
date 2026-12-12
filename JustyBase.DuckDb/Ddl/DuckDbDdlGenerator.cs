namespace JustyBase.DuckDb.Ddl;

/// <summary>
/// DuckDB DDL helpers. CREATE statements are rendered by the server
/// (<c>duckdb_tables()</c>/<c>duckdb_views()</c>/<c>duckdb_sequences()</c> <c>sql</c>
/// columns, via the loader); this generator owns quoting and normalization shared
/// by both hosts.
/// </summary>
public static class DuckDbDdlGenerator
{
    /// <summary>Trims and guarantees a trailing semicolon.</summary>
    public static string EnsureStatement(string sql)
    {
        var trimmed = sql.Trim();
        return trimmed.EndsWith(';') ? trimmed : trimmed + ";";
    }

    /// <summary>Quotes a DuckDB identifier with double quotes.</summary>
    public static string QuoteIdentifier(string value) =>
        "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Quotes a schema-qualified name (<c>"schema"."name"</c>).</summary>
    public static string QuoteQualified(string schema, string name) =>
        $"{QuoteIdentifier(schema)}.{QuoteIdentifier(name)}";
}
