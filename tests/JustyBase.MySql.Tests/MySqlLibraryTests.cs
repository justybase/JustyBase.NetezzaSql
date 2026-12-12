#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.MySql.Catalog;
using JustyBase.MySql.Ddl;
using JustyBase.MySql.Models;
using JustyBase.MySql.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.MySql.Tests;

public sealed class MySqlLibraryTests
{
    [Fact]
    public void CatalogSql_HostOrdinalShapesPreserved()
    {
        // Avalonia DatabaseService base reads ObjectsSql/ColumnsSql by ordinal.
        Assert.Contains("DENSE_RANK() OVER (ORDER BY TABLE_SCHEMA, TABLE_NAME)", MySqlCatalogSql.ObjectsSql);
        Assert.Contains("AS object_id", MySqlCatalogSql.ColumnsSql);
        Assert.Contains("AS full_type_name", MySqlCatalogSql.ColumnsSql);
        Assert.Contains("AS attnotnull", MySqlCatalogSql.ColumnsSql);
        Assert.Contains("information_schema.KEY_COLUMN_USAGE", MySqlCatalogSql.ForeignKeysSql("appdb", "t1"));
        Assert.Contains("SHOW CREATE TABLE `appdb`.`t1`", MySqlCatalogSql.ShowCreateTableSql("appdb", "t1"));
        Assert.Contains("GROUP_CONCAT", MySqlCatalogSql.ProceduresSql());
        Assert.Equal("`a``b`", MySqlDdlGenerator.QuoteIdentifier("a`b"));
        Assert.Contains("CREATE VIEW `appdb`.`v1` AS SELECT 1;", MySqlDdlGenerator.CreateView("appdb", "v1", "SELECT 1"));
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new MySqlSchemaSnapshot(
        [
            new MySqlSchemaTable("t1", "appdb", "appdb", MySqlObjectKind.Table,
                Columns: [new MySqlSchemaColumn("id", "int(11)", Nullable: false)]),
            new MySqlSchemaTable("v1", "appdb", "appdb", MySqlObjectKind.View, IsView: true,
                Columns: [new MySqlSchemaColumn("id", "int(11)")]),
            new MySqlSchemaTable("p1", "appdb", "appdb", MySqlObjectKind.Procedure),
        ]);

        MySqlSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("appdb", "appdb", "t1");
        Assert.NotNull(table);
        Assert.Equal("id", table!.Columns![0].Name);
        Assert.NotNull(provider.GetTable("appdb", "appdb", "v1"));
        Assert.Null(provider.GetTable("appdb", "appdb", "p1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new MySqlSchemaCache();
        cache.Put("conn1", "appdb", new MySqlSchemaSnapshot([new MySqlSchemaTable("t1")], Version: 4));

        Assert.True(cache.TryGet("conn1", "appdb", out var loaded));
        Assert.Equal(4, loaded.Version);

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "appdb", out _));
    }

    [Fact]
    public async Task Loader_ReadsCatalogAndShowCreateThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await MySqlSchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["appdb", "mysql"], databases);

        var snapshot = await MySqlSchemaLoader.LoadCatalogAsync(connection, "appdb");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "t1" && t.Kind == MySqlObjectKind.Table);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[0].Nullable);
        Assert.Equal("int(11)", table.Columns[0].DataType);
        Assert.Equal("auto_increment", table.Columns[0].Extra);
        Assert.Equal("varchar(50)", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == MySqlObjectKind.View && t.Name == "v1");
        Assert.Contains(snapshot.Tables, t => t.Kind == MySqlObjectKind.Procedure && t.Name == "do_it" && t.Signature == "do_it(int)");

        var create = await MySqlSchemaLoader.LoadCreateTableSqlAsync(connection, "appdb", "t1");
        Assert.Contains("CREATE TABLE `t1`", create);
        Assert.Contains("PRIMARY KEY (`id`)", create);

        var (definition, _) = await MySqlSchemaLoader.LoadViewDefinitionAsync(connection, "appdb", "v1");
        Assert.Contains("SELECT", definition);

        var routine = await MySqlSchemaLoader.LoadRoutineDefinitionAsync(connection, "appdb", "do_it");
        Assert.Equal("BEGIN END", routine);
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "appdb";
        public override string DataSource => "fake";
        public override string ServerVersion => "8.0.0";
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

        // Column order mirrors MySqlCatalogSql shapes.
        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("SHOW CREATE TABLE") =>
            [
                ["t1", "CREATE TABLE `t1` (\n  `id` int NOT NULL AUTO_INCREMENT,\n  `name` varchar(50) DEFAULT NULL,\n  PRIMARY KEY (`id`)\n) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4"],
            ],
            { } s when s.Contains("ROUTINE_DEFINITION") =>
            [
                ["appdb", "BEGIN END", 1L, null, 0L, "", "do_it(int)", "(int)", "SQL"],
            ],
            { } s when s.Contains("VIEW_DEFINITION") =>
            [
                ["SELECT id FROM t1", false],
            ],
            { } s when s.Contains("SCHEMATA") => [["appdb"], ["mysql"]],
            { } s when s.Contains("COLUMN_KEY") =>
            [
                [1, "id", "", "int(11)", 1, null, "appdb", "t1", 1, "auto_increment"],
                [1, "name", "the name", "varchar(50)", 0, "x", "appdb", "t1", 0, ""],
            ],
            { } s when s.Contains("all_objects") =>
            [
                [1, "t1", "first table", "appdb", "BASE TABLE", "", null, "def", null],
                [2, "v1", "", "appdb", "VIEW", "", null, "def", null],
                [1000001, "do_it", "", "appdb", "PROCEDURE", "", null, null, "do_it(int)"],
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
