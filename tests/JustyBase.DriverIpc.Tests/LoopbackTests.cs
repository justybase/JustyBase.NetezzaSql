using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace JustyBase.DriverIpc.Tests;

public sealed class LoopbackTests
{
    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"jb-driver-ipc-{Guid.NewGuid():N}.db");

    private static async Task<RemoteDbConnection> OpenSqliteAsync(LoopbackTestHost host, string path)
    {
        var connection = new RemoteDbConnection(host.Client, $"Data Source={path}");
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecAsync(RemoteDbConnection connection, string sql, CancellationToken ct = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    [Fact]
    public async Task PingReportsDriverIdentity()
    {
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection("Data Source=:memory:"));
        Assert.Equal("test", host.Client.DriverName);
    }

    [Fact]
    public async Task QueryWithParametersStreamsRows()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);
        await ExecAsync(connection, "CREATE TABLE t (name TEXT, n INTEGER, data BLOB)");

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO t VALUES (@name, @n, @data)";
            var p1 = insert.CreateParameter(); p1.ParameterName = "@name"; p1.Value = "alpha"; insert.Parameters.Add(p1);
            var p2 = insert.CreateParameter(); p2.ParameterName = "@n"; p2.Value = 42L; insert.Parameters.Add(p2);
            var p3 = insert.CreateParameter(); p3.ParameterName = "@data"; p3.Value = new byte[] { 1, 2, 3 }; insert.Parameters.Add(p3);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using var select = connection.CreateCommand();
        select.CommandText = "SELECT name, n, data FROM t";
        await using var reader = await select.ExecuteReaderAsync();
        Assert.Equal(3, reader.FieldCount);
        Assert.Equal("name", reader.GetName(0));
        Assert.True(await reader.ReadAsync());
        Assert.Equal("alpha", reader.GetString(0));
        Assert.Equal(42L, reader.GetInt64(1));
        Assert.Equal(new byte[] { 1, 2, 3 }, reader.GetFieldValue<byte[]>(2));
        Assert.False(await reader.ReadAsync());
    }

    [Fact]
    public async Task DelayedPullStillReceivesBufferedRows()
    {
        // Regression: a fast producer finishes (and used to unregister the exec)
        // before the host's first read_batch; buffered rows must survive.
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);
        await ExecAsync(connection, "CREATE TABLE t (n INTEGER)");
        await ExecAsync(connection, "INSERT INTO t VALUES (7)");

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT n FROM t";
        await using var reader = await command.ExecuteReaderAsync();
        await Task.Delay(300);
        Assert.True(await reader.ReadAsync());
        Assert.Equal(7, reader.GetInt32(0));
        Assert.False(await reader.ReadAsync());
    }

    [Fact]
    public async Task ScalarAndNonQueryAffectedCounts()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);
        await ExecAsync(connection, "CREATE TABLE t (n INTEGER)");
        await ExecAsync(connection, "INSERT INTO t VALUES (1), (2), (3)");

        await using var scalar = connection.CreateCommand();
        scalar.CommandText = "SELECT COUNT(*) FROM t";
        Assert.Equal(3L, Convert.ToInt64(await scalar.ExecuteScalarAsync()));

        await using var update = connection.CreateCommand();
        update.CommandText = "UPDATE t SET n = n + 10";
        Assert.Equal(3, await update.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task TransactionRollbackAndCommit()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);
        await ExecAsync(connection, "CREATE TABLE t (n INTEGER)");

        await using (var tx = await connection.BeginTransactionAsync())
        {
            await ExecAsync(connection, "INSERT INTO t VALUES (1)");
            await tx.RollbackAsync();
        }

        await using (var tx2 = await connection.BeginTransactionAsync())
        {
            await ExecAsync(connection, "INSERT INTO t VALUES (2)");
            await tx2.CommitAsync();
        }

        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM t";
        Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task CancelStopsLongQueryAndSessionStaysUsable()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "WITH RECURSIVE cnt(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM cnt LIMIT 100000000) SELECT x FROM cnt";
        using var cts = new CancellationTokenSource();
        await using var reader = await command.ExecuteReaderAsync(cts.Token);
        Assert.True(await reader.ReadAsync(cts.Token));
        Assert.True(await reader.ReadAsync(cts.Token));

        cts.Cancel();
        command.Cancel();
        // Buffered batches may still yield rows after cancel; the reader must
        // terminate (false or OperationCanceledException) promptly instead of
        // streaming all 100M rows.
        var terminated = false;
        for (var i = 0; i < 10000 && !terminated; i++)
        {
            try
            {
                terminated = !await reader.ReadAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                terminated = true;
            }
        }
        Assert.True(terminated, "Reader did not stop after cancel.");

        // The session must recover: a new command on the same connection works.
        await ExecAsync(connection, "SELECT 1");
        await using var check = connection.CreateCommand();
        check.CommandText = "SELECT 41 + 1";
        Assert.Equal(42L, Convert.ToInt64(await check.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task LargeResultStreamsInBatches()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        await using var connection = await OpenSqliteAsync(host, path);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "WITH RECURSIVE cnt(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM cnt LIMIT 5000) SELECT x FROM cnt";
        await using var reader = await command.ExecuteReaderAsync();
        var count = 0;
        long last = 0;
        while (await reader.ReadAsync())
        {
            count++;
            last = reader.GetInt64(0);
        }
        Assert.Equal(5000, count);
        Assert.Equal(5000, last);
    }

    [Fact]
    public async Task OpenFailureSurfacesDriverMessage()
    {
        var path = TempDbPath();
        await using var host = await LoopbackTestHost.StartAsync(() => new SqliteConnection($"Data Source={path}"));
        var connection = new RemoteDbConnection(host.Client, "Data Source=/nonexistent-dir-xyz/db.sqlite");
        var ex = await Assert.ThrowsAnyAsync<DbException>(async () => await connection.OpenAsync());
        Assert.Contains("unable to open", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
