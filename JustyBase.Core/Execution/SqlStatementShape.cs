namespace JustyBase.Core.Execution;

/// <summary>
/// Minimal statement-shape heuristics shared by the hosts (leading-keyword based;
/// not a parse). Used to pick execution paths that differ per statement kind,
/// e.g. drivers that only accept DDL/DML through ExecuteNonQuery.
/// </summary>
public static class SqlStatementShape
{
    private static readonly string[] QueryPrefixes = ["SELECT", "WITH", "VALUES", "EXPLAIN", "TABLE", "SHOW", "PRAGMA"];

    /// <summary>True when the statement looks like it returns rows (SELECT/WITH/VALUES/EXPLAIN/TABLE/SHOW/PRAGMA).</summary>
    public static bool IsQueryStatement(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var trimmed = sql.TrimStart();
        foreach (var prefix in QueryPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
