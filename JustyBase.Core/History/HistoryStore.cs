using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JustyBase.Core.History;

/// <summary>
/// Persistence port for SQL history shared by both hosts. Entries are kept in
/// chronological ascending order (oldest first); upserts key on <see cref="HistoryEntry.Id"/>.
/// Hosts supply only the backing location (the JSON-lines file store in production).
/// </summary>
public interface IHistoryStore
{
    /// <summary>All entries, oldest first.</summary>
    IReadOnlyList<HistoryEntry> Entries { get; }

    /// <summary>Inserts or replaces one entry by id and returns the stored entry.</summary>
    HistoryEntry Add(HistoryEntry entry);

    /// <summary>Bulk upsert (legacy-format migration), preserving entry order by timestamp.</summary>
    void Import(IEnumerable<HistoryEntry> entries);

    /// <summary>Sets the favorite flag; false when the id is unknown.</summary>
    bool SetFavorite(Guid id, bool favorite);

    /// <summary>Removes one entry; false when the id is unknown.</summary>
    bool Remove(Guid id);

    void Clear();

    /// <summary>
    /// Newest-first search over SQL text, connection name and database name
    /// (case-insensitive contains), capped at <paramref name="limit"/> rows
    /// (non-positive means no cap).
    /// </summary>
    IReadOnlyList<HistoryEntry> Search(string? text, int limit);
}

/// <summary>Deterministic history ids for legacy migration (stable across processes and runs).</summary>
public static class HistoryEntryIds
{
    /// <summary>Derives a stable <see cref="Guid"/> from a legacy stable key (e.g. a favorite key).</summary>
    public static Guid FromStableKey(string stableKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableKey);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(stableKey));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>
/// In-memory <see cref="IHistoryStore"/> with favorite-exempt pruning (oldest
/// non-favorites go first), matching the historical scaffold behavior.
/// </summary>
public sealed class InMemoryHistoryStore(int maxEntries = 0) : IHistoryStore
{
    private readonly List<HistoryEntry> _entries = [];
    private readonly object _sync = new();

    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_sync) return _entries.ToArray(); }
    }

    public HistoryEntry Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_sync)
        {
            UpsertLocked(entry);
            PruneLocked();
            return entry;
        }
    }

    public void Import(IEnumerable<HistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_sync)
        {
            foreach (var entry in entries)
            {
                UpsertLocked(entry);
            }

            _entries.Sort(static (a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
            PruneLocked();
        }
    }

    public bool SetFavorite(Guid id, bool favorite)
    {
        lock (_sync)
        {
            int index = _entries.FindIndex(e => e.Id == id);
            if (index < 0) return false;
            _entries[index] = _entries[index] with { IsFavorite = favorite };
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_sync)
        {
            int index = _entries.FindIndex(e => e.Id == id);
            if (index < 0) return false;
            _entries.RemoveAt(index);
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync) _entries.Clear();
    }

    public IReadOnlyList<HistoryEntry> Search(string? text, int limit)
    {
        lock (_sync)
        {
            IEnumerable<HistoryEntry> query = _entries;
            if (!string.IsNullOrWhiteSpace(text))
            {
                query = query.Where(e =>
                    e.Sql.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || (e.ConnectionName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)
                    || (e.DatabaseName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
            }

            query = query.Reverse();
            if (limit > 0) query = query.Take(limit);
            return query.ToArray();
        }
    }

    private void UpsertLocked(HistoryEntry entry)
    {
        int existing = _entries.FindIndex(e => e.Id == entry.Id);
        if (existing >= 0)
        {
            _entries[existing] = entry;
            return;
        }

        // Keep chronological ascending order; equal timestamps keep insertion order.
        int insertAt = _entries.FindLastIndex(e => e.CreatedAt <= entry.CreatedAt) + 1;
        _entries.Insert(insertAt, entry);
    }

    private void PruneLocked()
    {
        if (maxEntries <= 0) return;
        while (_entries.Count > maxEntries)
        {
            int index = _entries.FindIndex(e => !e.IsFavorite);
            if (index < 0) break;
            _entries.RemoveAt(index);
        }
    }
}

/// <summary>
/// Append-mostly JSON-lines <see cref="IHistoryStore"/> (one entry JSON object per line):
/// the unified persisted history format for both hosts. Appending a new entry — the hot
/// path, one per executed query — is O(1) like the hosts' previous stores (Avalonia's
/// framed append file / desktop's SQLite insert); structural changes (favorite toggle,
/// remove, clear, upsert-replace, pruning) rewrite the file atomically (temp + move).
/// Loading skips corrupt lines individually (a truncated tail loses only its own record);
/// a file with no valid records at all is copied aside to
/// <c>&lt;path&gt;.corrupt-&lt;token&gt;.bak</c> and the store starts empty. Thread-safe;
/// load is lazy on first use.
/// </summary>
public sealed class JsonLinesHistoryStore : IHistoryStore, IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly InMemoryHistoryStore _inner;
    private readonly object _sync = new();
    private bool _loaded;
    private bool _disposed;

    public JsonLinesHistoryStore(string path, int maxEntries = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _inner = new InMemoryHistoryStore(maxEntries);
    }

    /// <summary>Backing JSON-lines file path.</summary>
    public string FilePath => _path;

    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_sync) { EnsureLoadedLocked(); return _inner.Entries; } }
    }

    public HistoryEntry Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_sync)
        {
            EnsureLoadedLocked();
            int before = _inner.Entries.Count;
            bool replaces = _inner.Entries.Any(e => e.Id == entry.Id);
            var stored = _inner.Add(entry);
            if (replaces || _inner.Entries.Count != before + 1)
            {
                // Upsert-replace or pruning changed existing content: rewrite.
                RewriteLocked();
            }
            else
            {
                AppendLocked(stored);
            }

            return stored;
        }
    }

    public void Import(IEnumerable<HistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_sync)
        {
            EnsureLoadedLocked();
            var list = entries.ToList();
            int before = _inner.Entries.Count;
            _inner.Import(list);
            if (before == 0 && !File.Exists(_path))
            {
                // Fresh store: write the imported entries as the initial file content.
                RewriteLocked();
            }
            else if (_inner.Entries.Count >= before)
            {
                // Append-only effect: later lines win over earlier ones for the same id
                // on the next load, which matches the in-memory upsert result.
                foreach (var entry in list)
                {
                    AppendLocked(entry);
                }

                if (_inner.Entries.Count < before + list.Count)
                {
                    // Pruning or duplicate ids collapsed rows: normalize the file.
                    RewriteLocked();
                }
            }
            else
            {
                RewriteLocked();
            }
        }
    }

    public bool SetFavorite(Guid id, bool favorite)
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (!_inner.SetFavorite(id, favorite)) return false;
            RewriteLocked();
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (!_inner.Remove(id)) return false;
            RewriteLocked();
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            _inner.Clear();
            RewriteLocked();
        }
    }

    public IReadOnlyList<HistoryEntry> Search(string? text, int limit)
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _inner.Search(text, limit);
        }
    }

    public void Dispose()
    {
        lock (_sync) _disposed = true;
    }

    private void EnsureLoadedLocked()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loaded) return;
        _loaded = true;

        if (!File.Exists(_path)) return;

        try
        {
            var entries = new List<HistoryEntry>();
            int totalLines = 0;
            using var reader = new StreamReader(_path, Utf8NoBom);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                totalLines++;
                try
                {
                    var dto = JsonSerializer.Deserialize(line, HistoryStoreJsonContext.Default.HistoryEntryDto);
                    if (dto is not null) entries.Add(FromDto(dto));
                }
                catch (JsonException)
                {
                    // Skip the corrupt line; later records stay readable (framing by newline).
                }
            }

            if (totalLines > 0 && entries.Count == 0)
            {
                // Nothing salvageable: keep a copy for forensics and start empty.
                try
                {
                    string backup = $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.bak";
                    File.Copy(_path, backup, overwrite: false);
                }
                catch (Exception)
                {
                    // Best effort only.
                }
                return;
            }

            _inner.Import(entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable store: start empty rather than failing the host.
        }
    }

    private void AppendLocked(HistoryEntry entry)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string line = JsonSerializer.Serialize(ToDto(entry), HistoryStoreJsonContext.Default.HistoryEntryDto);
        File.AppendAllText(_path, line + "\n", Utf8NoBom);
    }

    private void RewriteLocked()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var writer = new StreamWriter(tempPath, append: false, Utf8NoBom))
            {
                foreach (var entry in _inner.Entries)
                {
                    writer.WriteLine(JsonSerializer.Serialize(ToDto(entry), HistoryStoreJsonContext.Default.HistoryEntryDto));
                }
            }

            File.Move(tempPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static HistoryEntryDto ToDto(HistoryEntry entry) => new()
    {
        Id = entry.Id.ToString("D"),
        CreatedAtUtcTicks = entry.CreatedAt.UtcTicks,
        Sql = entry.Sql,
        ConnectionName = entry.ConnectionName,
        DatabaseName = entry.DatabaseName,
        IsFavorite = entry.IsFavorite,
        ConnectionId = entry.ConnectionId,
        Server = entry.Server,
        DurationMs = entry.DurationMs,
        Status = entry.Status,
        ErrorMessage = entry.ErrorMessage,
    };

    private static HistoryEntry FromDto(HistoryEntryDto dto)
    {
        var id = Guid.TryParse(dto.Id, out var parsed) ? parsed : HistoryEntryIds.FromStableKey(dto.Id ?? "");
        return new HistoryEntry(
            id,
            new DateTimeOffset(dto.CreatedAtUtcTicks, TimeSpan.Zero),
            dto.Sql ?? "",
            dto.ConnectionName,
            dto.DatabaseName,
            dto.IsFavorite,
            dto.ConnectionId,
            dto.Server,
            dto.DurationMs,
            dto.Status,
            dto.ErrorMessage);
    }

    /// <summary>Serialized entry shape (a class, not a record, so trimming keeps a parameterless shape).</summary>
    internal sealed class HistoryEntryDto
    {
        public string Id { get; set; } = "";
        public long CreatedAtUtcTicks { get; set; }
        public string Sql { get; set; } = "";
        public string? ConnectionName { get; set; }
        public string? DatabaseName { get; set; }
        public bool IsFavorite { get; set; }
        public string? ConnectionId { get; set; }
        public string? Server { get; set; }
        public long? DurationMs { get; set; }
        public string? Status { get; set; }
        public string? ErrorMessage { get; set; }
    }

}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(JsonLinesHistoryStore.HistoryEntryDto))]
internal partial class HistoryStoreJsonContext : JsonSerializerContext
{
}
