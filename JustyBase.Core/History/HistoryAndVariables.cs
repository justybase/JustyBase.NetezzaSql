namespace JustyBase.Core.History;

/// <summary>
/// One executed-SQL history row (host-neutral superset of both hosts' legacy shapes:
/// desktop SQLite columns and Avalonia framed-file + sidecar fields).
/// </summary>
/// <param name="Id">Stable identity (upsert key); migrators derive it deterministically from the legacy key.</param>
/// <param name="CreatedAt">Execution timestamp.</param>
/// <param name="Sql">Executed SQL text.</param>
/// <param name="ConnectionName">Saved connection/display name.</param>
/// <param name="DatabaseName">Database the statement ran against.</param>
/// <param name="IsFavorite">User-starred entry (exempt from pruning).</param>
/// <param name="ConnectionId">Host profile id (desktop); null where the host tracks names only.</param>
/// <param name="Server">Server/host label (desktop); null where the host tracks names only.</param>
/// <param name="DurationMs">Execution duration when measured.</param>
/// <param name="Status">Run outcome text (<see cref="HistoryRunStatusValues"/>); null when unknown.</param>
/// <param name="ErrorMessage">Failure message for failed runs.</param>
public sealed record HistoryEntry(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Sql,
    string? ConnectionName = null,
    string? DatabaseName = null,
    bool IsFavorite = false,
    string? ConnectionId = null,
    string? Server = null,
    long? DurationMs = null,
    string? Status = null,
    string? ErrorMessage = null);

/// <summary>Host-neutral run-outcome strings stored in <see cref="HistoryEntry.Status"/>.</summary>
public static class HistoryRunStatusValues
{
    public const string Success = "success";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// In-memory history facade over <see cref="InMemoryHistoryStore"/> (scaffold surface:
/// newest-first entries, SQL-text search, favorite-exempt pruning at <paramref name="maxEntries"/>).
/// Persisted hosts use <see cref="JsonLinesHistoryStore"/> through <see cref="IHistoryStore"/> instead.
/// </summary>
public sealed class HistoryService(int maxEntries = 1000)
{
    private readonly InMemoryHistoryStore _store = new(Math.Max(1, maxEntries));

    /// <summary>Newest first, as historically exposed.</summary>
    public IReadOnlyList<HistoryEntry> Entries => _store.Entries.Reverse().ToArray();

    public HistoryEntry Add(string sql, string? connectionName = null, string? databaseName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        var entry = new HistoryEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, sql, connectionName, databaseName);
        return _store.Add(entry);
    }

    public void SetFavorite(Guid id, bool favorite) => _store.SetFavorite(id, favorite);

    public IReadOnlyList<HistoryEntry> Search(string? text)
    {
        var entries = Entries;
        if (string.IsNullOrWhiteSpace(text))
            return entries;
        return entries.Where(entry => entry.Sql.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}

public sealed record Snippet(string Name, string Sql, string? Description = null);

public sealed class SessionVariableStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Values => _values;

    public void Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _values[name.TrimStart('&')] = value;
    }

    public bool Remove(string name) => _values.Remove(name.TrimStart('&'));

    public string Expand(string sql)
    {
        foreach (var pair in _values.OrderByDescending(pair => pair.Key.Length))
            sql = sql.Replace($"&{pair.Key}", pair.Value, StringComparison.OrdinalIgnoreCase);
        return sql;
    }
}
