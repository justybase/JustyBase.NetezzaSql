using System.Data.Common;
using JustyBase.Core.Database;
using JustyBase.Mcp;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>
/// MCP tool surface over a fake host context backed by a real temporary SQLite
/// database: connection allowlist, schema browsing, guarded read-only execution
/// (shape + single-statement guards, row caps) and SQL analysis.
/// </summary>
public sealed class McpToolsTests : IDisposable
{
    private readonly string _dir;
    private readonly FakeHost _host;
    private readonly McpTools _tools;

    public McpToolsTests()
    {
        _dir = Directory.CreateTempSubdirectory("jb-mcp-test-").FullName;
        var dbPath = Path.Combine(_dir, "test.db");
        using (var connection = new SqliteConnection($"Data Source={dbPath}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT);
                INSERT INTO users VALUES (1, 'ala'), (2, 'bob'), (3, 'o''brien');
                CREATE TABLE orders (id INTEGER, total REAL);
                INSERT INTO orders VALUES (1, 10.5), (2, 20.0);
                """;
            cmd.ExecuteNonQuery();
        }

        _host = new FakeHost(dbPath);
        _tools = new McpTools(_host, new McpServerOptions());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void ListConnections_ReturnsAllowedConnections()
    {
        Assert.Contains("testdb", _tools.ListConnections(), StringComparison.Ordinal);
        Assert.Contains("other", _tools.ListConnections(), StringComparison.Ordinal);

        _host.AllowedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "other" };
        string filtered = _tools.ListConnections();
        Assert.DoesNotContain("testdb", filtered, StringComparison.Ordinal);
        Assert.Contains("other", filtered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListTables_ReturnsAndFiltersBySchema()
    {
        string all = await _tools.ListTablesAsync("testdb");
        Assert.Contains("main.users", all, StringComparison.Ordinal);
        Assert.Contains("main.orders", all, StringComparison.Ordinal);
        Assert.Contains("aux.events", all, StringComparison.Ordinal);

        string auxOnly = await _tools.ListTablesAsync("testdb", schema: "aux");
        Assert.Contains("aux.events", auxOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("main.users", auxOnly, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DescribeTable_ReturnsColumns()
    {
        string described = await _tools.DescribeTableAsync("testdb", "users");
        Assert.Contains("main.users", described, StringComparison.Ordinal);
        Assert.Contains("id", described, StringComparison.Ordinal);
        Assert.Contains("INTEGER", described, StringComparison.Ordinal);
        Assert.Contains("not-null", described, StringComparison.Ordinal);
        Assert.Contains("pk", described, StringComparison.Ordinal);
        Assert.Contains("nullable", described, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DescribeTable_UnknownTableThrows()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _tools.DescribeTableAsync("testdb", "ghost"));
    }

    [Fact]
    public async Task SearchObjects_FindsByColumnName()
    {
        string hits = await _tools.SearchObjectsAsync("testdb", "name");
        Assert.Contains("main.users.name", hits, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteQuery_SelectReturnsRowsIncludingQuotedText()
    {
        string result = await _tools.ExecuteQueryAsync("testdb", "SELECT id, name FROM users ORDER BY id");
        Assert.Contains("id\tname", result, StringComparison.Ordinal);
        Assert.Contains("1\tala", result, StringComparison.Ordinal);
        Assert.Contains("o'brien", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteQuery_RejectsNonQueryAndLeavesDataUnchanged()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _tools.ExecuteQueryAsync("testdb", "INSERT INTO users VALUES (9, 'eve')"));

        string count = await _tools.ExecuteQueryAsync("testdb", "SELECT COUNT(*) AS c FROM users");
        Assert.Contains("3", count, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteQuery_RejectsMultipleStatements()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _tools.ExecuteQueryAsync("testdb", "SELECT 1; SELECT 2"));
    }

    [Fact]
    public async Task ExecuteQuery_TruncatesAtMaxRows()
    {
        string result = await _tools.ExecuteQueryAsync("testdb", "SELECT id FROM users ORDER BY id", maxRows: 2);
        Assert.Contains("truncated at 2", result, StringComparison.Ordinal);
        Assert.DoesNotContain("3", result.Split('\n')[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteQuery_UnknownOrDisallowedConnectionThrows()
    {
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _tools.ExecuteQueryAsync("nope", "SELECT 1"));
        Assert.Contains("Available connections", unknown.Message, StringComparison.Ordinal);

        _host.AllowedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "other" };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _tools.ExecuteQueryAsync("testdb", "SELECT 1"));
    }

    [Fact]
    public async Task ExecuteQuery_OmittedConnectionUsesSingleAllowed()
    {
        _host.AllowedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "testdb" };
        string result = await _tools.ExecuteQueryAsync(null, "SELECT COUNT(*) AS c FROM users");
        Assert.Contains("3", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplainQuery_ReturnsPlanRows()
    {
        string plan = await _tools.ExplainQueryAsync("testdb", "SELECT * FROM users WHERE name = 'ala'");
        Assert.Contains("SCAN", plan, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnalyzeSql_SelectReportsQueryWithoutRisks()
    {
        string report = _tools.AnalyzeSql("SELECT * FROM users");
        Assert.Contains("statement: query", report, StringComparison.Ordinal);
        Assert.Contains("risks: none", report, StringComparison.Ordinal);
    }

    [Fact]
    public void AnalyzeSql_DeleteWithoutWhereReportsRisk()
    {
        string report = _tools.AnalyzeSql("DELETE FROM users");
        Assert.Contains("statement: non-query", report, StringComparison.Ordinal);
        Assert.Contains("UnsafeUpdateDelete", report, StringComparison.Ordinal);
    }

    private sealed class FakeHost(string dbPath) : IMcpHostContext
    {
        public HashSet<string>? AllowedNames { get; set; }

        public IReadOnlyList<McpConnectionInfo> Connections { get; } =
        [
            new("testdb", EngineKind.Sqlite, "main"),
            new("other", EngineKind.PostgreSql, "app"),
        ];

        public bool IsConnectionAllowed(string connectionName)
            => AllowedNames is null || AllowedNames.Contains(connectionName);

        public async Task<DbConnection> OpenConnectionAsync(string connectionName, string? database, CancellationToken cancellationToken = default)
        {
            var connection = new SqliteConnection($"Data Source={dbPath}");
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }

        public Task<EngineSnapshot> GetSnapshotAsync(string connectionName, string? database, CancellationToken cancellationToken = default)
        {
            var snapshot = new EngineSnapshot(
            [
                new EngineTable("users", "main", "main", EngineObjectKind.Table,
                    Columns:
                    [
                        new EngineColumn("id", "INTEGER", Nullable: false, IsPrimaryKey: true),
                        new EngineColumn("name", "TEXT", Nullable: true),
                    ]),
                new EngineTable("orders", "main", "main", EngineObjectKind.Table,
                    Columns: [new EngineColumn("id", "INTEGER", Nullable: false)]),
                new EngineTable("events", "aux", "aux", EngineObjectKind.Table,
                    Columns: [new EngineColumn("id", "INTEGER", Nullable: false)]),
            ]);
            return Task.FromResult(snapshot);
        }
    }
}
