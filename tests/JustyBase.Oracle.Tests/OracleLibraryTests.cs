#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.Oracle.Catalog;
using JustyBase.Oracle.Ddl;
using JustyBase.Oracle.Models;
using JustyBase.Oracle.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Oracle.Tests;

public sealed class OracleLibraryTests
{
    [Fact]
    public void CatalogSql_HostOrdinalShapesPreserved()
    {
        // Avalonia DatabaseService base reads ObjectsSql/ColumnsSql by ordinal.
        Assert.Contains("ALL_TAB_PARTITIONS", OracleCatalogSql.ObjectsSql);
        Assert.Contains("ALL_OBJECTS", OracleCatalogSql.ObjectsSql);
        Assert.Contains("FORMAT_TYPE", OracleCatalogSql.ColumnsSql);
        Assert.Contains("ALL_TAB_COLUMNS", OracleCatalogSql.ColumnsSql);
        Assert.Contains("IDENTITY_COLUMN", OracleCatalogSql.ColumnsSqlWithIdentity());
        Assert.DoesNotContain("IDENTITY_COLUMN", OracleCatalogSql.ColumnsSql);
        Assert.Contains("DBMS_METADATA.GET_DDL", OracleCatalogSql.ProceduresSql);
        Assert.Contains("ALL_ARGUMENTS", OracleCatalogSql.ProceduresSql);
        Assert.Contains("V$SESSION", OracleCatalogSql.MonitorSessionsSql);
        Assert.Contains("O''Brien", OracleCatalogSql.GetDdlSql("APP", "O'Brien", "TABLE"));
        Assert.Equal("T1", OracleDdlGenerator.QuoteNameIfNeeded("T1"));
        Assert.Equal("A$B", OracleDdlGenerator.QuoteNameIfNeeded("A$B"));
        Assert.Equal("\"t1\"", OracleDdlGenerator.QuoteNameIfNeeded("t1"));
        Assert.Equal("PACKAGE_BODY", OracleDdlGenerator.MapDbmsType("PACKAGE BODY"));
        Assert.Null(OracleDdlGenerator.MapDbmsType("TABLE"));
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new OracleSchemaSnapshot(
        [
            new OracleSchemaTable("T1", "APP", "FREEPDB1", OracleObjectKind.Table,
                Columns: [new OracleSchemaColumn("ID", "NUMBER", Nullable: false)]),
            new OracleSchemaTable("V1", "APP", "FREEPDB1", OracleObjectKind.View, IsView: true,
                Columns: [new OracleSchemaColumn("ID", "NUMBER")]),
            new OracleSchemaTable("P1", "APP", "FREEPDB1", OracleObjectKind.Procedure),
        ]);

        OracleSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("FREEPDB1", "APP", "T1");
        Assert.NotNull(table);
        Assert.Equal("ID", table!.Columns![0].Name);
        Assert.NotNull(provider.GetTable("FREEPDB1", "APP", "V1"));
        Assert.Null(provider.GetTable("FREEPDB1", "APP", "P1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new OracleSchemaCache();
        cache.Put("conn1", "FREEPDB1", new OracleSchemaSnapshot([new OracleSchemaTable("T1")], Version: 3));

        Assert.True(cache.TryGet("conn1", "FREEPDB1", out var loaded));
        Assert.Equal(3, loaded.Version);

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "FREEPDB1", out _));
    }

    [Fact]
    public async Task Loader_ReadsCatalogDdlAndPartitionsThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await OracleSchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["FREEPDB1"], databases);

        var snapshot = await OracleSchemaLoader.LoadCatalogAsync(connection, "FREEPDB1");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "T1" && t.Kind == OracleObjectKind.Table);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[0].Nullable);
        Assert.Equal("NUMBER", table.Columns[0].DataType);
        Assert.Equal("VARCHAR2(50 CHAR)", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == OracleObjectKind.View && t.Name == "V1");
        Assert.Contains(snapshot.Tables, t => t.Kind == OracleObjectKind.Partition && t.Name == "T1.P0" && t.ParentTable == "T1");

        var ddl = await OracleSchemaLoader.LoadDdlAsync(connection, "APP", "T1", "TABLE");
        Assert.Contains("CREATE TABLE \"APP\".\"T1\"", ddl);

        var routine = await OracleSchemaLoader.LoadRoutineDefinitionAsync(connection, "APP", "DOIT(INTEGER)");
        Assert.Contains("CREATE OR REPLACE PROCEDURE \"APP\".\"DOIT\"", routine);

        var (viewDefinition, isMat) = await OracleSchemaLoader.LoadViewDefinitionAsync(connection, "APP", "V1");
        Assert.Contains("SELECT ID FROM T1", viewDefinition);
        Assert.False(isMat);

        var partition = await OracleSchemaLoader.LoadPartitionAsync(connection, "APP", "T1.P0");
        Assert.NotNull(partition);
        Assert.Equal("RANGE", partition!.PartitioningType);
        var script = OracleDdlGenerator.CreatePartitionScript(partition);
        Assert.Contains("ALTER TABLE APP.T1 ADD PARTITION P0 VALUES LESS THAN (MAXVALUE) TABLESPACE TS1;", script);

        var tablespaces = await OracleSchemaLoader.LoadTablespacesAsync(connection);
        var ts = Assert.Single(tablespaces);
        Assert.Equal("TS1", ts.Name);
        Assert.Equal("PERMANENT | ONLINE", ts.Description);

        var hydrated = await OracleSchemaLoader.HydrateColumnsAsync(connection, "APP", "T1");
        Assert.Equal(2, hydrated.Count);
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "FREEPDB1";
        public override string DataSource => "fake";
        public override string ServerVersion => "23.26.0.0.0";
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
        public override int ExecuteNonQuery() => 0;
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new FakeReader(RowsFor(CommandText));

        // Column order mirrors OracleCatalogSql shapes.
        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("DBMS_METADATA.GET_DDL('PROCEDURE'") =>
            [
                ["CREATE OR REPLACE PROCEDURE \"APP\".\"DOIT\" (P_ID INTEGER) IS BEGIN NULL; END;"],
            ],
            { } s when s.Contains("DBMS_METADATA.GET_DDL") =>
            [
                ["CREATE TABLE \"APP\".\"T1\" (\"ID\" NUMBER, \"NAME\" VARCHAR2(50 CHAR))"],
            ],
            { } s when s.Contains("WHEN 'PACKAGE' THEN 0") =>
            [
                ["PROCEDURE"],
            ],
            { } s when s.Contains("FROM ALL_VIEWS") =>
            [
                ["SELECT ID FROM T1"],
            ],
            { } s when s.Contains("ALL_PART_TABLES") =>
            [
                ["RANGE"],
            ],
            { } s when s.Contains("ALL_TAB_COMMENTS") =>
            [
                [100, "T1", "first table", "APP", "TABLE", "APP", null, null, "VALID"],
                [101, "V1", null, "APP", "VIEW", "APP", null, null, "VALID"],
                [102, "T1.P0", null, "APP", "PARTITION", "APP", null, "T1", "VALID"],
            ],
            { } s when s.Contains("FROM ALL_TAB_PARTITIONS") =>
            [
                ["T1", "P0", "MAXVALUE", "TS1"],
            ],
            { } s when s.Contains("DBA_TABLESPACES") =>
            [
                ["TS1", "PERMANENT", "ONLINE"],
            ],
            { } s when s.Contains("FORMAT_TYPE") =>
            [
                [100, "ID", null, "NUMBER NOT NULL", 1, null, "APP", "T1", 1, 0],
                [100, "NAME", "the name", "VARCHAR2(50 CHAR)", 0, null, "APP", "T1", 0, 0],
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
        public override float GetFloat(int ordinal) => (float)GetValue(ordinal)!;
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal)!;
        public override short GetInt16(int ordinal) => (short)GetValue(ordinal)!;
        public override int GetInt32(int ordinal) => (int)GetValue(ordinal)!;
        public override long GetInt64(int ordinal) => (long)GetValue(ordinal)!;
        public override string GetName(int ordinal) => "col" + ordinal;
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override string GetString(int ordinal) => (string)GetValue(ordinal)!;
        public override Type GetFieldType(int ordinal) => GetValue(ordinal)?.GetType() ?? typeof(object);
        public override object GetValue(int ordinal) => rows[_position][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            for (var i = 0; i < FieldCount; i++) values[i] = GetValue(i);
            return FieldCount;
        }
        public override bool IsDBNull(int ordinal) => rows[_position][ordinal] is null;
    }
}
