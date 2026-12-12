namespace JustyBase.MySql.Ddl;

/// <summary>
/// MySQL DDL helpers. Table DDL is rendered by the server (<c>SHOW CREATE TABLE</c>,
/// via <c>MySqlSchemaLoader.LoadCreateTableSqlAsync</c>); this generator owns quoting
/// and view assembly shared by both hosts.
/// </summary>
public static class MySqlDdlGenerator
{
    /// <summary>Builds a CREATE VIEW statement around a catalog definition.</summary>
    public static string CreateView(string schema, string viewName, string definition, string? database = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition);
        string qualified = database is { Length: > 0 }
            ? $"{QuoteIdentifier(database)}.{QuoteIdentifier(schema)}.{QuoteIdentifier(viewName)}"
            : QuoteQualified(schema, viewName);
        return $"CREATE VIEW {qualified} AS {definition.Trim().TrimEnd(';')};";
    }

    /// <summary>Trims and guarantees a trailing semicolon.</summary>
    public static string EnsureStatement(string sql)
    {
        var trimmed = sql.Trim();
        return trimmed.EndsWith(';') ? trimmed : trimmed + ";";
    }

    /// <summary>Quotes a MySQL identifier with backticks (doubling embedded backticks).</summary>
    public static string QuoteIdentifier(string value) =>
        "`" + value.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>Quotes a schema-qualified name (<c>`schema`.`name`</c>).</summary>
    public static string QuoteQualified(string schema, string name) =>
        $"{QuoteIdentifier(schema)}.{QuoteIdentifier(name)}";
}
