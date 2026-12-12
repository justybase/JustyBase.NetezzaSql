#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Data;
using System.Data.Common;
using JustyBase.Access.Ddl;
using JustyBase.Access.Models;
using JustyBase.Access.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Access.Tests;

public sealed class AccessLibraryTests
{
    [Fact]
    public async Task Loader_GroupsTablesColumnsKeysAndViews()
    {
        using var connection = new FakeConnection();
        var snapshot = await AccessSchemaLoader.LoadCatalogAsync(connection, @"C:\data\app.accdb");

        Assert.DoesNotContain(snapshot.Tables, t => t.Name == "MSysObjects");

        var orders = Assert.Single(snapshot.Tables, t => t.Name == "Orders");
        Assert.Equal(AccessObjectKind.Table, orders.Kind);
        Assert.Equal(2, orders.Columns!.Count);
        Assert.Equal("Id", orders.Columns[0].Name);
        Assert.True(orders.Columns[0].IsPrimaryKey);
        Assert.False(orders.Columns[0].Nullable);
        Assert.Equal("TEXT(50)", orders.Columns[1].DataType);

        var view = Assert.Single(snapshot.Tables, t => t.Name == "OrderView");
        Assert.True(view.IsView);
        Assert.Contains("SELECT", view.Sql);
    }

    [Fact]
    public void ProviderAdapter_LoadsMainSchemaTables()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new AccessSchemaSnapshot(
        [
            new AccessSchemaTable("Orders", @"C:\data\app.accdb", AccessObjectKind.Table,
                Columns: [new AccessSchemaColumn("Id", "LONG", Nullable: false)]),
        ]);

        AccessSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable(@"C:\data\app.accdb", "MAIN", "Orders");
        Assert.NotNull(table);
        Assert.Equal("Id", table!.Columns![0].Name);
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new AccessSchemaCache();
        cache.Put("conn1", @"C:\data\app.accdb", new AccessSchemaSnapshot([new AccessSchemaTable("T1")], Version: 3));

        Assert.True(cache.TryGet("conn1", @"C:\data\app.accdb", out var loaded));
        Assert.Equal(3, loaded.Version);

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", @"C:\data\app.accdb", out _));
    }

    [Fact]
    public void DdlGenerator_PrimaryKeyNotNullAndQuoting()
    {
        var table = new AccessSchemaTable("Orders", null, AccessObjectKind.Table,
            Columns:
            [
                new AccessSchemaColumn("Id", "LONG", Nullable: false, IsPrimaryKey: true),
                new AccessSchemaColumn("Note", "TEXT(100)"),
            ]);

        var ddl = AccessDdlGenerator.CreateTable(table);

        Assert.Contains("CREATE TABLE [Orders]", ddl);
        Assert.Contains("[Id] LONG NOT NULL", ddl);
        Assert.Contains("[Note] TEXT(100)", ddl);
        Assert.Contains("CONSTRAINT [PK_Orders] PRIMARY KEY ([Id])", ddl);
        Assert.Equal("[a]]b]", AccessDdlGenerator.QuoteIdentifier("a]b"));
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;

        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => @"C:\data\app.accdb";
        public override string DataSource => @"C:\data\app.accdb";
        public override string ServerVersion => "fake";
        public override ConnectionState State => _state;

        public override void Open() => _state = ConnectionState.Open;
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        public override DataTable GetSchema(string collectionName, string?[]? restrictionValues) =>
            collectionName.ToUpperInvariant() switch
            {
                "TABLES" => Tables(),
                "COLUMNS" => Columns(),
                "PRIMARYKEYS" => PrimaryKeys(),
                "VIEWS" => Views(),
                _ => throw new ArgumentException($"Unsupported metadata collection '{collectionName}'."),
            };

        private static DataTable Tables()
        {
            var table = new DataTable();
            table.Columns.Add("TABLE_NAME", typeof(object));
            table.Columns.Add("TABLE_TYPE", typeof(object));
            table.Rows.Add("Orders", "TABLE");
            table.Rows.Add("OrderView", "VIEW");
            table.Rows.Add("MSysObjects", "SYSTEM TABLE");
            return table;
        }

        private static DataTable Columns()
        {
            var table = new DataTable();
            foreach (var name in new[] { "TABLE_NAME", "COLUMN_NAME", "ORDINAL_POSITION", "COLUMN_DEFAULT", "IS_NULLABLE", "DATA_TYPE", "CHARACTER_MAXIMUM_LENGTH", "DATA_TYPE_NAME" })
                table.Columns.Add(name, typeof(object));
            table.Rows.Add("Orders", "Name", 2, DBNull.Value, "YES", "System.String", 50, "TEXT");
            table.Rows.Add("Orders", "Id", 1, DBNull.Value, "NO", "System.Int32", DBNull.Value, "LONG");
            return table;
        }

        private static DataTable PrimaryKeys()
        {
            var table = new DataTable();
            table.Columns.Add("TABLE_NAME", typeof(object));
            table.Columns.Add("COLUMN_NAME", typeof(object));
            table.Rows.Add("Orders", "Id");
            return table;
        }

        private static DataTable Views()
        {
            var table = new DataTable();
            table.Columns.Add("TABLE_NAME", typeof(object));
            table.Columns.Add("VIEW_DEFINITION", typeof(object));
            table.Rows.Add("OrderView", "SELECT * FROM Orders");
            return table;
        }
    }
}
