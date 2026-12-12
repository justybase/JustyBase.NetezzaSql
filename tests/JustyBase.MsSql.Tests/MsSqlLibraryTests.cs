#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.MsSql.Catalog;
using JustyBase.MsSql.Ddl;
using JustyBase.MsSql.Diagnostics;
using JustyBase.MsSql.Models;
using JustyBase.MsSql.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.MsSql.Tests;

public sealed class MsSqlLibraryTests
{
    [Fact]
    public void DdlGenerator_IdentityPrimaryKeyAndQuoting()
    {
        var table = new MsSqlSchemaTable(
            "Orders", "dbo", "app", MsSqlObjectKind.Table,
            Columns:
            [
                new MsSqlSchemaColumn("Id", "INT", Nullable: false, IsPrimaryKey: true, IsIdentity: true, IdentitySeed: 1, IdentityIncrement: 1),
                new MsSqlSchemaColumn("Note", "NVARCHAR(100)"),
                new MsSqlSchemaColumn("Created", "DATETIME2(7)", Nullable: false, DefaultValue: "(sysutcdatetime())"),
            ]);

        var ddl = MsSqlDdlGenerator.CreateTable(table);

        Assert.Contains("CREATE TABLE [app].[dbo].[Orders]", ddl);
        Assert.Contains("[Id] INT IDENTITY(1,1) NOT NULL", ddl);
        Assert.Contains("[Note] NVARCHAR(100)", ddl);
        Assert.Contains("[Created] DATETIME2(7) NOT NULL DEFAULT (sysutcdatetime())", ddl);
        Assert.Contains("CONSTRAINT [PK_Orders] PRIMARY KEY ([Id])", ddl);
        Assert.Equal("[a]]b]", MsSqlDdlGenerator.QuoteIdentifier("a]b"));
    }

    [Fact]
    public void CatalogSql_UsesSysCatalogViews()
    {
        Assert.Contains("sys.databases", MsSqlCatalogSql.DatabasesSql);
        Assert.Contains("sys.objects", MsSqlCatalogSql.ObjectsSql);
        Assert.Contains("sys.columns", MsSqlCatalogSql.ColumnsSql);
        Assert.Contains("sys.foreign_keys", MsSqlCatalogSql.ForeignKeysSql);
        Assert.Contains("sys.sql_modules", MsSqlCatalogSql.DefinitionSql("dbo", "V1"));

        var filtered = MsSqlCatalogSql.TableColumnsSql("dbo", "O'Brien");
        Assert.Contains("s.name = 'dbo'", filtered);
        Assert.Contains("o.name = 'O''Brien'", filtered);
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new MsSqlSchemaSnapshot(
        [
            new MsSqlSchemaTable("T1", "dbo", "app", MsSqlObjectKind.Table,
                Columns: [new MsSqlSchemaColumn("Id", "INT", Nullable: false)]),
            new MsSqlSchemaTable("V1", "dbo", "app", MsSqlObjectKind.View, IsView: true,
                Columns: [new MsSqlSchemaColumn("Id", "INT")]),
            new MsSqlSchemaTable("P1", "dbo", "app", MsSqlObjectKind.Procedure),
        ]);

        MsSqlSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("app", "dbo", "T1");
        Assert.NotNull(table);
        Assert.Equal("Id", table!.Columns![0].Name);
        Assert.Equal("INT", table.Columns![0].DataType);
        Assert.NotNull(provider.GetTable("app", "dbo", "V1"));
        Assert.Null(provider.GetTable("app", "dbo", "P1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new MsSqlSchemaCache();
        var snapshot = new MsSqlSchemaSnapshot([new MsSqlSchemaTable("T1")], Version: 7);

        cache.Put("conn1", "app", snapshot);

        Assert.True(cache.TryGet("conn1", "app", out var loaded));
        Assert.Equal(7, loaded.Version);
        var gen = cache.Generation;

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "app", out _));
        Assert.True(cache.Generation > gen);
    }

    [Fact]
    public void ErrorLocator_FindsInvalidObjectAndColumn()
    {
        Assert.True(MsSqlErrorLocator.TryLocate("Invalid object name 'dbo.Missing'.", out var loc1));
        Assert.Equal("dbo.Missing", loc1.Word);
        Assert.True(MsSqlErrorLocator.TryLocate("Invalid column name 'Foo'.", out var loc2));
        Assert.Equal("Foo", loc2.Word);

        var (offset, length) = MsSqlErrorLocator.LocateInSql(
            "Invalid column name 'Foo'.", "SELECT Foo FROM dbo.T1");
        Assert.Equal(7, offset);
        Assert.Equal(3, length);
    }

    [Fact]
    public async Task Loader_ReadsCatalogThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await MsSqlSchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["appdb", "master"], databases);

        var snapshot = await MsSqlSchemaLoader.LoadCatalogAsync(connection, "appdb");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "T1");
        Assert.Equal(MsSqlObjectKind.Table, table.Kind);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.True(table.Columns[0].IsIdentity);
        Assert.Equal("NVARCHAR(50)", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == MsSqlObjectKind.View && t.Name == "V1");
        Assert.Contains(snapshot.Tables, t => t.Kind == MsSqlObjectKind.Index && t.Name == "PK_T1");
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "appdb";
        public override string DataSource => "fake";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => _state;
        public override void Open() => _state = ConnectionState.Open;
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        protected override DbCommand CreateDbCommand() => new FakeCommand();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
    }

    private sealed class FakeCommand : DbCommand
    {
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => new FakeParameterCollection();
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new FakeReader(RowsFor(CommandText));

        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("sys.databases") => [["appdb"], ["master"]],
            { } s when s.Contains("sys.columns") =>
            [
                ["dbo", "T1", "Id", "INT", false, true, true, 1L, 1L, null],
                ["dbo", "T1", "Name", "NVARCHAR(50)", true, false, false, 1L, 1L, null],
            ],
            { } s when s.Contains("sys.indexes") => [["dbo", "T1", "PK_T1", "NONCLUSTERED"]],
            { } s when s.Contains("sys.objects") =>
            [
                ["dbo", "T1", "U", null],
                ["dbo", "V1", "V", null],
                ["dbo", "P1", "P", null],
            ],
            _ => [],
        };
    }

    private sealed class FakeParameterCollection : DbParameterCollection
    {
        private readonly List<object> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => this;
        public override int Add(object value) { _items.Add(value); return _items.Count - 1; }
        public override void AddRange(Array values) { }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains(value);
        public override bool Contains(string value) => false;
        public override void CopyTo(Array array, int index) { }
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf(value);
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object value) => _items.Insert(index, value);
        public override void Remove(object value) => _items.Remove(value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) { }
        protected override DbParameter GetParameter(int index) => (DbParameter)_items[index];
        protected override DbParameter GetParameter(string parameterName) => throw new NotSupportedException();
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) { }
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override int Size { get; set; }
        public override string SourceColumn { get; set; } = string.Empty;
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeReader(IReadOnlyList<object?[]> rows) : DbDataReader
    {
        private int _position = -1;
        public override int FieldCount => rows.Count > 0 ? rows[0].Length : 0;
        public override int Depth => 0;
        public override bool HasRows => rows.Count > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => throw new NotSupportedException();

        public override IEnumerator GetEnumerator() => throw new NotSupportedException();

        public override bool Read()
        {
            _position++;
            return _position < rows.Count;
        }

        public override bool NextResult() => false;
        public override void Close() { }
        public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal)!;
        public override byte GetByte(int ordinal) => (byte)GetValue(ordinal)!;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => (char)GetValue(ordinal)!;
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => GetValue(ordinal)?.GetType().Name ?? "null";
        public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal)!;
        public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal)!;
        public override double GetDouble(int ordinal) => (double)GetValue(ordinal)!;
        public override Type GetFieldType(int ordinal) => GetValue(ordinal)?.GetType() ?? typeof(object);
        public override float GetFloat(int ordinal) => (float)GetValue(ordinal)!;
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal)!;
        public override short GetInt16(int ordinal) => (short)GetValue(ordinal)!;
        public override int GetInt32(int ordinal) => (int)GetValue(ordinal)!;
        public override long GetInt64(int ordinal) => (long)GetValue(ordinal)!;
        public override string GetName(int ordinal) => "col" + ordinal;
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override string GetString(int ordinal) => (string)GetValue(ordinal)!;
        public override object GetValue(int ordinal) => rows[_position][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            for (var i = 0; i < FieldCount; i++) values[i] = GetValue(i);
            return FieldCount;
        }
        public override bool IsDBNull(int ordinal) => rows[_position][ordinal] is null;
    }
}
