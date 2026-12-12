#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.DuckDb.Catalog;
using JustyBase.DuckDb.Ddl;
using JustyBase.DuckDb.Models;
using JustyBase.DuckDb.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.DuckDb.Tests;

public sealed class DuckDbLibraryTests
{
    [Fact]
    public void CatalogSql_HostOrdinalShapesPreserved()
    {
        // Avalonia DatabaseService base reads ObjectsSql/ColumnsSql by ordinal.
        Assert.Contains("table_oid AS object_id", DuckDbCatalogSql.ObjectsSql);
        Assert.Contains("duckdb_tables()", DuckDbCatalogSql.ObjectsSql);
        Assert.Contains("'BASE TABLE' AS table_type", DuckDbCatalogSql.ObjectsSql);
        Assert.Contains("AS attnotnull", DuckDbCatalogSql.ColumnsSql);
        Assert.Contains("duckdb_constraints()", DuckDbCatalogSql.ColumnsSql);
        Assert.Contains("list_contains", DuckDbCatalogSql.ColumnsSql);
        Assert.Contains("FROM duckdb_tables()", DuckDbCatalogSql.CreateTableSql("main", "t1"));
        Assert.Equal("\"a\"\"b\"", DuckDbDdlGenerator.QuoteIdentifier("a\"b"));
        Assert.Equal("SELECT 1;", DuckDbDdlGenerator.EnsureStatement("SELECT 1"));
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new DuckDbSchemaSnapshot(
        [
            new DuckDbSchemaTable("t1", "main", "memory", DuckDbObjectKind.Table,
                Columns: [new DuckDbSchemaColumn("id", "INTEGER", Nullable: false)]),
            new DuckDbSchemaTable("seq1", "main", "memory", DuckDbObjectKind.Sequence),
        ]);

        DuckDbSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("memory", "main", "t1");
        Assert.NotNull(table);
        Assert.Equal("id", table!.Columns![0].Name);
        Assert.Null(provider.GetTable("memory", "main", "seq1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new DuckDbSchemaCache();
        cache.Put("conn1", "memory", new DuckDbSchemaSnapshot([new DuckDbSchemaTable("t1")], Version: 2));

        Assert.True(cache.TryGet("conn1", "memory", out var loaded));
        Assert.Equal(2, loaded.Version);

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "memory", out _));
    }

    [Fact]
    public async Task Loader_ReadsCatalogAndServerDdlThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await DuckDbSchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["memory"], databases);

        var snapshot = await DuckDbSchemaLoader.LoadCatalogAsync(connection, "memory");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "t1" && t.Kind == DuckDbObjectKind.Table);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[0].Nullable);
        Assert.Equal("INTEGER", table.Columns[0].DataType);
        Assert.Equal("VARCHAR", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == DuckDbObjectKind.View && t.Name == "v1");
        Assert.Contains(snapshot.Tables, t => t.Kind == DuckDbObjectKind.Sequence && t.Name == "seq1");

        var create = await DuckDbSchemaLoader.LoadCreateTableSqlAsync(connection, "main", "t1");
        Assert.Contains("CREATE TABLE t1", create);

        var view = await DuckDbSchemaLoader.LoadViewDefinitionAsync(connection, "main", "v1");
        Assert.Contains("CREATE VIEW v1", view);

        var sequence = await DuckDbSchemaLoader.LoadSequenceSqlAsync(connection, "main", "seq1");
        Assert.Contains("CREATE SEQUENCE seq1", sequence);

        var hydrated = await DuckDbSchemaLoader.HydrateColumnsAsync(connection, "main", "t1");
        Assert.Equal(2, hydrated.Count);
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "memory";
        public override string DataSource => "fake";
        public override string ServerVersion => "1.5.6";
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

        // Column order mirrors DuckDbCatalogSql shapes.
        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("FROM duckdb_tables()") && s.Contains("SELECT sql") =>
            [
                ["CREATE TABLE t1(id INTEGER PRIMARY KEY, name VARCHAR)"],
            ],
            { } s when s.Contains("FROM duckdb_views()") && s.Contains("view_name =") =>
            [
                ["CREATE VIEW v1 AS SELECT id FROM t1"],
            ],
            { } s when s.Contains("FROM duckdb_sequences()") && s.Contains("sequence_name =") =>
            [
                ["CREATE SEQUENCE seq1 START 10"],
            ],
            { } s when s.Contains("FROM duckdb_schemas()") => [["main"]],
            { } s when s.Contains("FROM duckdb_columns()") =>
            [
                [100, "id", null, "INTEGER", true, null, "main", "t1", true],
                [100, "name", "the name", "VARCHAR", false, null, "main", "t1", false],
            ],
            { } s when s.Trim() == "SELECT current_database()" => [["memory"]],
            { } s when s.Contains("FROM duckdb_tables()") =>
            [
                [100, "t1", "first table", "main", "BASE TABLE", "", null, null, null],
                [101, "v1", null, "main", "VIEW", "", null, null, null],
                [102, "seq1", null, "main", "SEQUENCE", "", null, null, null],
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
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferoffset, int length) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => GetValue(ordinal)?.GetType().Name ?? "null";
        public override Type GetFieldType(int ordinal) => GetValue(ordinal)?.GetType() ?? typeof(object);
        public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal)!;
        public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal)!;
        public override double GetDouble(int ordinal) => (double)GetValue(ordinal)!;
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
