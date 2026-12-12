using System.Text.RegularExpressions;

namespace JustyBase.MsSql.Diagnostics;

/// <summary>
/// Locates the SQL token to highlight from a SQL Server error message
/// (for example <c>Invalid object name 'dbo.t'</c> or <c>Invalid column name 'x'</c>).
/// </summary>
public static class MsSqlErrorLocator
{
    /// <param name="Word">Token to search for in the SQL statement.</param>
    /// <param name="UseRegexWordSearch">When true, hosts may use a looser word search.</param>
    public readonly record struct Location(string Word, bool UseRegexWordSearch = false);

    private static readonly Regex InvalidObjectRegex = new(
        @"invalid object name '(?<word>[^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex InvalidColumnRegex = new(
        @"invalid column name '(?<word>[^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CouldNotFindObjectRegex = new(
        @"could not find (?:stored procedure|function|object) '(?<word>[^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryLocate(string message, out Location location)
    {
        location = default;
        if (string.IsNullOrEmpty(message))
            return false;

        foreach (var regex in new[] { InvalidObjectRegex, InvalidColumnRegex, CouldNotFindObjectRegex })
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
    /// </summary>
    public static (int Offset, int Length) LocateInSql(string message, string sql)
    {
        if (!TryLocate(message, out var location) || string.IsNullOrEmpty(location.Word))
            return (-1, -1);

        int relative = sql.IndexOf(location.Word, StringComparison.OrdinalIgnoreCase);
        if (relative < 0)
            return (-1, -1);

        return (relative, location.Word.Length);
    }
}
