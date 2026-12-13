using JustyBase.Sqlite.Models;
using JustyBase.Sqlite.Schema;

namespace JustyBase.Sqlite.Tests;

public sealed class SqliteSchemaCacheTests
{
    private static SqliteSchemaSnapshot Snapshot() => new(
        [new SqliteSchemaTable("t", "main", Columns: [new SqliteSchemaColumn("id", "INTEGER")])],
        Version: 1,
        LoadedAt: DateTimeOffset.UtcNow);

    [Fact]
    public void PutThenGet_ReturnsSnapshot()
    {
        var cache = new SqliteSchemaCache(TimeSpan.FromMinutes(10));
        cache.Put("c1", "main", Snapshot());
        Assert.True(cache.TryGet("c1", "main", out var snapshot));
        Assert.Equal("t", snapshot.Tables[0].Name);
    }

    [Fact]
    public void ExpiredEntry_IsEvicted()
    {
        var cache = new SqliteSchemaCache(TimeSpan.FromMilliseconds(50));
        cache.Put("c1", "main", Snapshot());
        Thread.Sleep(80);
        Assert.False(cache.TryGet("c1", "main", out _));
    }

    [Fact]
    public void Generation_BumpsOnMutation()
    {
        var cache = new SqliteSchemaCache();
        int initial = cache.Generation;
        cache.Put("c1", "main", Snapshot());
        Assert.True(cache.Generation > initial);
    }

    [Fact]
    public void RemoveConnection_ClearsEntries()
    {
        var cache = new SqliteSchemaCache();
        cache.Put("c1", "main", Snapshot());
        cache.Put("c1", "aux", Snapshot());
        cache.RemoveConnection("c1");
        Assert.False(cache.TryGet("c1", "main", out _));
        Assert.False(cache.TryGet("c1", "aux", out _));
    }

    [Fact]
    public void GetFresh_ReturnsOnlyNonExpired()
    {
        var cache = new SqliteSchemaCache(TimeSpan.FromMilliseconds(50));
        cache.Put("c1", "main", Snapshot());
        Thread.Sleep(80);
        cache.Put("c1", "aux", Snapshot());
        var fresh = cache.GetFresh("c1");
        Assert.Single(fresh);
        Assert.Equal("aux", fresh[0].Database);
    }

    [Fact]
    public void Empty_IsStaticSingleton()
    {
        Assert.Same(SqliteSchemaSnapshot.Empty, SqliteSchemaSnapshot.Empty);
        Assert.Empty(SqliteSchemaSnapshot.Empty.Tables);
    }

    [Fact]
    public void Remove_EvictsEntryAndBumpsGeneration()
    {
        var cache = new SqliteSchemaCache();
        cache.Put("c1", "main", Snapshot());
        cache.Put("c1", "aux", Snapshot());
        int before = cache.Generation;

        cache.Remove("c1", "main");

        Assert.True(cache.Generation > before);
        Assert.False(cache.TryGet("c1", "main", out _));
        Assert.True(cache.TryGet("c1", "aux", out _));

        cache.Remove("c1", "aux"); // last database: the connection entry goes away too
        Assert.False(cache.TryGet("c1", "aux", out _));
    }

    [Fact]
    public void Remove_UnknownConnectionOrDatabase_IsNoOp()
    {
        var cache = new SqliteSchemaCache();
        cache.Put("c1", "main", Snapshot());
        int before = cache.Generation;

        cache.Remove("missing", "main");
        cache.Remove("c1", "missing");

        Assert.Equal(before, cache.Generation);
        Assert.True(cache.TryGet("c1", "main", out _));
    }

    [Fact]
    public void GetFresh_UnknownConnection_ReturnsEmpty()
    {
        var cache = new SqliteSchemaCache();
        Assert.Empty(cache.GetFresh("missing"));
    }

    [Fact]
    public void GetFresh_AllExpired_RemovesConnection()
    {
        var cache = new SqliteSchemaCache(TimeSpan.FromMilliseconds(50));
        cache.Put("c1", "main", Snapshot());
        Thread.Sleep(80);

        Assert.Empty(cache.GetFresh("c1"));
        int afterEvict = cache.Generation;
        Assert.Empty(cache.GetFresh("c1")); // already evicted: no second generation bump
        Assert.Equal(afterEvict, cache.Generation);
    }

    [Fact]
    public void Clear_EmptiesCacheAndBumpsGenerationOnlyWhenNonEmpty()
    {
        var cache = new SqliteSchemaCache();
        int initial = cache.Generation;
        cache.Clear();
        Assert.Equal(initial, cache.Generation);

        cache.Put("c1", "main", Snapshot());
        int populated = cache.Generation;
        cache.Clear();

        Assert.True(cache.Generation > populated);
        Assert.False(cache.TryGet("c1", "main", out _));
    }
}
