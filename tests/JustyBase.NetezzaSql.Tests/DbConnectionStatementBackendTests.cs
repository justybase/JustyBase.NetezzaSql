using System.Data.Common;
using JustyBase.Core.Execution;
using Microsoft.Data.Sqlite;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>
/// Shared ADO.NET statement backend (both hosts): chunking, metadata, multi-result,
/// non-query shortcut, value conversion, reconnect-once and command callbacks,
/// exercised over in-memory SQLite.
/// </summary>
public sealed class DbConnectionStatementBackendTests
{
    private static SqliteConnection CreateDb(int rows = 5)
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (id INTEGER, name TEXT);";
        cmd.ExecuteNonQuery();
        for (var i = 1; i <= rows; i++)
        {
            using var insert = conn.CreateCommand();
            insert.CommandText = $"INSERT INTO t VALUES ({i}, 'n{i}');";
            insert.ExecuteNonQuery();
        }
        return conn;
    }

    private static async Task<List<SqlExecutionEvent>> RunAsync(ISqlExecutionBackend backend, params string[] statements)
    {
        var runner = new SqlExecutionRunner(backend);
        var events = new List<SqlExecutionEvent>();
        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest(statements)))
        {
            if (ev is SqlExecutionEvent.Failed failed)
                throw failed.Error;
            events.Add(ev);
        }
        return events;
    }

    [Fact]
    public async Task Query_ChunksRowsAndCarriesMetadataOnFirstBatch()
    {
        using var conn = CreateDb();
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            ChunkSize = 2,
        });

        var events = await RunAsync(backend, "SELECT id, name FROM t ORDER BY id");
        var batches = events.OfType<SqlExecutionEvent.Batch>().ToList();

        Assert.Equal([2, 2, 1], batches.Select(b => b.Rows.Count).ToArray());
        Assert.Equal(["id", "name"], batches[0].ColumnNames);
        Assert.NotNull(batches[0].ColumnTypes);
        Assert.Equal(typeof(long), batches[0].FieldTypes![0]);
        Assert.Null(batches[1].ColumnNames);
        Assert.Single(events.OfType<SqlExecutionEvent.Completed>());
    }

    [Fact]
    public async Task NonQuery_ReportsRecordsAffected()
    {
        using var conn = CreateDb();
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions { OwnsConnection = false });

        var events = await RunAsync(backend, "INSERT INTO t VALUES (99, 'x')");
        var batch = Assert.Single(events.OfType<SqlExecutionEvent.Batch>());
        Assert.Equal(1, batch.RecordsAffected);
        Assert.Empty(batch.Rows);
        Assert.Null(batch.ColumnNames);
    }

    [Fact]
    public async Task UseNonQueryWhen_ExecutesThroughNonQueryPath()
    {
        using var conn = CreateDb();
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            UseNonQueryWhen = sql => !SqlStatementShape.IsQueryStatement(sql),
        });

        var events = await RunAsync(backend, "UPDATE t SET name = 'z' WHERE id = 1");
        var batch = Assert.Single(events.OfType<SqlExecutionEvent.Batch>());
        Assert.Equal(1, batch.RecordsAffected);

        using var check = conn.CreateCommand();
        check.CommandText = "SELECT name FROM t WHERE id = 1";
        Assert.Equal("z", check.ExecuteScalar());
    }

    [Fact]
    public async Task ConvertValue_IsAppliedPerCell()
    {
        using var conn = CreateDb(rows: 1);
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            ConvertValue = value => value is string s ? s.ToUpperInvariant() : value,
        });

        var events = await RunAsync(backend, "SELECT name FROM t");
        var batch = events.OfType<SqlExecutionEvent.Batch>().First(b => b.ColumnNames is not null);
        Assert.Equal("N1", batch.Rows[0][0]);
    }

    [Fact]
    public async Task MultiResult_YieldsOneColumnCarryingBatchPerSet()
    {
        using var conn = CreateDb(rows: 1);
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions { OwnsConnection = false });

        var events = await RunAsync(backend, "SELECT id FROM t; SELECT name FROM t");
        var queryBatches = events.OfType<SqlExecutionEvent.Batch>().Where(b => b.ColumnNames is not null).ToList();

        Assert.Equal(2, queryBatches.Count);
        Assert.Equal(["id"], queryBatches[0].ColumnNames);
        Assert.Equal(["name"], queryBatches[1].ColumnNames);
    }

    [Fact]
    public async Task IncludeSubsequentResultSetsFalse_StreamsOnlyFirstSet()
    {
        using var conn = CreateDb(rows: 1);
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            IncludeSubsequentResultSets = false,
        });

        var events = await RunAsync(backend, "SELECT id FROM t; SELECT name FROM t");
        var queryBatches = events.OfType<SqlExecutionEvent.Batch>().Where(b => b.ColumnNames is not null).ToList();

        Assert.Single(queryBatches);
        Assert.Equal(["id"], queryBatches[0].ColumnNames);
    }

    [Fact]
    public async Task ReconnectsOnce_WhenFirstConnectionIsBroken()
    {
        using var good = CreateDb(rows: 1);
        using var empty = new SqliteConnection("Data Source=:memory:");
        empty.Open();
        var calls = 0;
        DbConnection Factory() => Interlocked.Increment(ref calls) == 1 ? empty : good;
        var backend = new DbConnectionStatementBackend(Factory, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            ReconnectFactory = () => Task.FromResult<DbConnection>(Factory()),
            IsBrokenConnection = ex => ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase),
        });

        var events = await RunAsync(backend, "SELECT id FROM t");
        var batch = events.OfType<SqlExecutionEvent.Batch>().First(b => b.ColumnNames is not null);

        Assert.Single(batch.Rows);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CommandCompleted_FiresOncePerStatement()
    {
        using var conn = CreateDb(rows: 1);
        var completed = 0;
        DbCommand? lastCommand = null;
        var backend = new DbConnectionStatementBackend(() => conn, new DbConnectionStatementBackendOptions
        {
            OwnsConnection = false,
            ConfigureCommand = cmd => lastCommand = cmd,
            CommandCompleted = _ => completed++,
        });

        await RunAsync(backend, "SELECT id FROM t", "SELECT name FROM t");
        Assert.Equal(2, completed);
        // ConfigureCommand runs before CommandText is assigned; the assignment happens right after.
        Assert.Equal("SELECT name FROM t", ((SqliteCommand)lastCommand!).CommandText);
    }

    [Theory]
    [InlineData("SELECT 1", true)]
    [InlineData("  with x as (select 1) select * from x", true)]
    [InlineData("VALUES (1)", true)]
    [InlineData("PRAGMA table_info(t)", true)]
    [InlineData("INSERT INTO t VALUES (1)", false)]
    [InlineData("/* comment */ SELECT 1", false)] // leading comment is not a query prefix (conservative)
    public void IsQueryStatement_MatchesLeadingKeywords(string sql, bool expected)
    {
        Assert.Equal(expected, SqlStatementShape.IsQueryStatement(sql));
    }

    [Fact]
    public void DbValueConvert_WireShapesValues()
    {
        Assert.Equal(7L, DbValueConvert.ToWire((byte)7));
        Assert.Equal(7L, DbValueConvert.ToWire((uint)7));
        Assert.Equal(1.5d, DbValueConvert.ToWire(1.5m));
        Assert.Equal("2024-01-15T00:00:00.0000000", DbValueConvert.ToWire(new DateTime(2024, 1, 15)));
        Assert.Equal(Convert.ToBase64String([1, 2]), DbValueConvert.ToWire(new byte[] { 1, 2 }));
        Assert.Null(DbValueConvert.ToWire(DBNull.Value));
        Assert.Null(DbValueConvert.ToWire(null));
    }
}
