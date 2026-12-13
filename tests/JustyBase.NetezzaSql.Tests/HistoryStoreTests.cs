using JustyBase.Core.History;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Shared history persistence: JSON-lines store round-trip, append semantics,
/// pruning, search, corruption tolerance and deterministic migration ids.</summary>
public sealed class HistoryStoreTests
{
    private static HistoryEntry Entry(string sql, int minute, Guid? id = null, bool favorite = false) =>
        new(id ?? Guid.NewGuid(), new DateTimeOffset(2026, 1, 1, 12, minute, 0, TimeSpan.Zero), sql,
            ConnectionName: "conn", DatabaseName: "db", IsFavorite: favorite);

    private sealed class TempDir : IDisposable
    {
        public TempDir() => Path = Directory.CreateTempSubdirectory("jb-history-").FullName;
        public string Path { get; }
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    [Fact]
    public void JsonLines_RoundTripsAcrossInstances()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        var first = Entry("select 1", 1);
        var second = Entry("select 'zażółć\nmultiline'", 2) with { DurationMs = 42, Status = HistoryRunStatusValues.Success };

        using (var store = new JsonLinesHistoryStore(path))
        {
            store.Add(first);
            store.Add(second);
            store.SetFavorite(second.Id, true);
        }

        using var reopened = new JsonLinesHistoryStore(path);
        Assert.Equal(2, reopened.Entries.Count);
        Assert.Equal(first.Id, reopened.Entries[0].Id);
        var loaded = reopened.Entries[1];
        Assert.Equal(second.Sql, loaded.Sql);
        Assert.Equal(42, loaded.DurationMs);
        Assert.Equal(HistoryRunStatusValues.Success, loaded.Status);
        Assert.True(loaded.IsFavorite);
        Assert.Equal(second.CreatedAt, loaded.CreatedAt);
    }

    [Fact]
    public void JsonLines_AddAppendsOneLinePerEntry()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");

        using (var store = new JsonLinesHistoryStore(path))
        {
            store.Add(Entry("select 1", 1));
            store.Add(Entry("select 2", 2));
        }

        Assert.Equal(2, File.ReadAllLines(path).Count(l => l.Trim().Length > 0));
    }

    [Fact]
    public void JsonLines_SearchIsNewestFirstWithLimit()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        using var store = new JsonLinesHistoryStore(path);
        store.Add(Entry("select alpha", 1));
        store.Add(Entry("select beta", 2));
        store.Add(Entry("select alpha gamma", 3));

        var hits = store.Search("ALPHA", 1);
        Assert.Single(hits);
        Assert.Equal("select alpha gamma", hits[0].Sql);
        Assert.Equal(3, store.Search(null, 0).Count);
        Assert.Equal("select alpha gamma", store.Search(null, 0)[0].Sql);
    }

    [Fact]
    public void JsonLines_PruneKeepsFavorites()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        var favorite = Entry("select fav", 1, favorite: true);

        using (var store = new JsonLinesHistoryStore(path, maxEntries: 2))
        {
            store.Add(favorite);
            store.Add(Entry("select 2", 2));
            store.Add(Entry("select 3", 3));
            store.Add(Entry("select 4", 4));
        }

        using var reopened = new JsonLinesHistoryStore(path);
        Assert.Contains(reopened.Entries, e => e.Id == favorite.Id);
        Assert.Equal(2, reopened.Entries.Count);
    }

    [Fact]
    public void JsonLines_CorruptLineIsSkippedAndLaterRecordsLoad()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        var good1 = Entry("select 1", 1);
        var good2 = Entry("select 2", 2);

        using (var store = new JsonLinesHistoryStore(path))
        {
            store.Add(good1);
            store.Add(good2);
        }

        var lines = File.ReadAllLines(path);
        File.WriteAllLines(path, [lines[0], "{corrupt", lines[1]]);

        using var reopened = new JsonLinesHistoryStore(path);
        Assert.Equal(2, reopened.Entries.Count);
        Assert.Equal(good2.Sql, reopened.Entries[1].Sql);
    }

    [Fact]
    public void JsonLines_FullyCorruptFileStartsEmptyAndKeepsBackup()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        File.WriteAllText(path, "not json at all\nnor this\n");

        using var store = new JsonLinesHistoryStore(path);
        Assert.Empty(store.Entries);
        Assert.NotEmpty(Directory.GetFiles(dir.Path, "history.jsonl.corrupt-*.bak"));
    }

    [Fact]
    public void JsonLines_UpsertReplacesByIdAcrossReopen()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        var entry = Entry("select 1", 1);

        using (var store = new JsonLinesHistoryStore(path))
        {
            store.Add(entry);
            store.Add(entry with { Sql = "select updated", IsFavorite = true });
        }

        using var reopened = new JsonLinesHistoryStore(path);
        var loaded = Assert.Single(reopened.Entries);
        Assert.Equal("select updated", loaded.Sql);
        Assert.True(loaded.IsFavorite);
    }

    [Fact]
    public void JsonLines_ImportintoExistingStoreAppendsAndDeduplicates()
    {
        using var dir = new TempDir();
        var path = dir.File("history.jsonl");
        var existing = Entry("select existing", 5);

        using (var store = new JsonLinesHistoryStore(path))
        {
            store.Add(existing);
            store.Import([Entry("select migrated", 1), existing with { Sql = "select existing v2" }]);
        }

        using var reopened = new JsonLinesHistoryStore(path);
        Assert.Equal(2, reopened.Entries.Count);
        Assert.Equal("select migrated", reopened.Entries[0].Sql);
        Assert.Equal("select existing v2", reopened.Entries[1].Sql);
    }

    [Fact]
    public void DeterministicIds_AreStable()
    {
        var a = HistoryEntryIds.FromStableKey("123|conn|db|456");
        var b = HistoryEntryIds.FromStableKey("123|conn|db|456");
        var c = HistoryEntryIds.FromStableKey("124|conn|db|456");
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(Guid.Empty, a);
    }

    [Fact]
    public void ScaffoldHistoryService_KeepsNewestFirstAndPrunesOldestNonFavorite()
    {
        var service = new HistoryService(maxEntries: 2);
        var first = service.Add("select 1");
        var second = service.Add("select 2");
        service.SetFavorite(first.Id, true);
        var third = service.Add("select 3");

        Assert.Equal([third.Id, first.Id], service.Entries.Select(e => e.Id));
        Assert.DoesNotContain(service.Entries, e => e.Id == second.Id);
        Assert.Single(service.Search("select 3"));
        Assert.Equal(2, service.Search(null).Count);
    }
}
