using System.Text.RegularExpressions;

namespace JustyBase.Postgres.Diagnostics;

/// <summary>
/// Locates the SQL token to highlight from a PostgreSQL error message
/// (for example <c>relation "dbo.t" does not exist</c> or
/// <c>column "x" does not exist</c>).
/// </summary>
public static class PostgresErrorLocator
{
    /// <param name="Word">Token to search for in the SQL statement.</param>
    /// <param name="UseRegexWordSearch">When true, hosts may use a looser word search.</param>
    public readonly record struct Location(string Word, bool UseRegexWordSearch = false);

    private static readonly Regex[] Patterns =
    [
        new(@"relation ""(?<word>[^""]+)"" does not exist", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"column ""(?<word>[^""]+)"" does not exist", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"missing FROM-clause entry for table ""(?<word>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"function (?<word>[a-zA-Z_][\w.]*)\([^)]*\) does not exist", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"syntax error at or near ""(?<word>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
    ];

    public static bool TryLocate(string message, out Location location)
    {
        location = default;
        if (string.IsNullOrEmpty(message))
            return false;

        foreach (var regex in Patterns)
        {
            var m = regex.Match(message);
            if (m.Success)
            {
                location = new Location(m.Groups["word"].Value);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves a 0-based char span in <paramref name="sql"/> for host highlighters that need (offset, length).
    /// For qualified names (<c>schema.table</c>) the last segment is searched first.
    /// </summary>
    public static (int Offset, int Length) LocateInSql(string message, string sql)
    {
        if (!TryLocate(message, out var location) || string.IsNullOrEmpty(location.Word))
            return (-1, -1);

        var candidates = new[] { location.Word, location.Word.Split('.').LastOrDefault() ?? location.Word };
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (candidate.Length == 0) continue;
            int relative = sql.IndexOf(candidate, StringComparison.OrdinalIgnoreCase);
            if (relative >= 0)
                return (relative, candidate.Length);
        }

        return (-1, -1);
    }
}
