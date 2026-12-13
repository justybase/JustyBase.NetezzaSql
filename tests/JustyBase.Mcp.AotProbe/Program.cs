using System.Data.Common;
using JustyBase.Core.Database;
using JustyBase.Mcp;
using Microsoft.Data.Sqlite;

// NativeAOT smoke for the MCP tool surface: instantiates the tools exactly as the
// stdio host does (attribute-based discovery is exercised by the server itself;
// here we verify the tool implementations and their JSON-adjacent formatting
// paths survive trimming/publishing with reflection-based serialization off.

var dbPath = Path.Combine(Path.GetTempPath(), "jb-mcp-aot-" + Guid.NewGuid().ToString("N") + ".db");
try
{
    using (var setup = new SqliteConnection($"Data Source={dbPath}"))
    {
        setup.Open();
        using var cmd = setup.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO t VALUES (1, 'ala'), (2, 'bob');";
        cmd.ExecuteNonQuery();
    }

    var host = new ProbeHost(dbPath);
    var tools = new McpTools(host, new McpServerOptions());

    string connections = tools.ListConnections();
    string tables = await tools.ListTablesAsync("probe");
    string described = await tools.DescribeTableAsync("probe", "t");
    string rows = await tools.ExecuteQueryAsync("probe", "SELECT id, name FROM t ORDER BY id");
    string plan = await tools.ExplainQueryAsync("probe", "SELECT * FROM t WHERE name = 'ala'");
    string analysis = tools.AnalyzeSql("SELECT * FROM t");

    Console.WriteLine($"connections={connections.Split('\n')[0]}");
    Console.WriteLine($"tables={(tables.Contains("t", StringComparison.Ordinal) ? "ok" : "?")}");
    Console.WriteLine($"describe={(described.Contains("INTEGER", StringComparison.Ordinal) ? "ok" : "?")}");
    Console.WriteLine($"rows={(rows.Contains("ala", StringComparison.Ordinal) && rows.Contains("bob", StringComparison.Ordinal) ? "ok" : "?")}");
    Console.WriteLine($"plan={(plan.Contains("SCAN", StringComparison.OrdinalIgnoreCase) ? "ok" : "?")}");
    Console.WriteLine($"analysis={(analysis.Contains("statement: query", StringComparison.Ordinal) ? "ok" : "?")}");
    Console.WriteLine("AOT-MCP-OK");
}
finally
{
    SqliteConnection.ClearAllPools();
    try { File.Delete(dbPath); } catch { }
}

file sealed class ProbeHost(string dbPath) : IMcpHostContext
{
    public IReadOnlyList<McpConnectionInfo> Connections { get; } =
        [new("probe", EngineKind.Sqlite, "main")];

    public async Task<DbConnection> OpenConnectionAsync(string connectionName, string? database, CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    public Task<EngineSnapshot> GetSnapshotAsync(string connectionName, string? database, CancellationToken cancellationToken = default)
        => Task.FromResult(new EngineSnapshot(
        [
            new EngineTable("t", "main", "main", EngineObjectKind.Table,
                Columns:
                [
                    new EngineColumn("id", "INTEGER", Nullable: false, IsPrimaryKey: true),
                    new EngineColumn("name", "TEXT", Nullable: true),
                ]),
        ]));
}
