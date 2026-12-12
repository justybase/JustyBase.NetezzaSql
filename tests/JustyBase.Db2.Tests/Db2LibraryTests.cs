#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.Core.Database;
using JustyBase.Db2.Catalog;
using JustyBase.Db2.Ddl;
using JustyBase.Db2.Models;
using JustyBase.Db2.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Db2.Tests;

public sealed class Db2LibraryTests
{
    [Fact]
    public void CatalogSql_HostOrdinalShapesPreserved()
    {
        // Avalonia DatabaseService base reads ObjectsSql/ColumnsSql by ordinal.
        Assert.Contains("ROW_NUMBER() OVER (ORDER BY SCHEMA, TYPE, NAME)", Db2CatalogSql.ObjectsSql);
        Assert.Contains("SYSCAT.TABLES", Db2CatalogSql.ObjectsSql);
        Assert.Contains("SYSCAT.COLUMNS", Db2CatalogSql.ColumnsSql);
        Assert.Contains("AS TYPENAME", Db2CatalogSql.ColumnsSql);
        Assert.Contains("MON_GET_CONNECTION", Db2CatalogSql.MonitorSessionsSql);
        Assert.Contains("MON_GET_ACTIVITY", Db2CatalogSql.MonitorQueriesSql);
        Assert.Contains("O''Brien", Db2CatalogSql.TableStorageSql("APP", "O'Brien"));
        Assert.Equal("O''Brien", Db2CatalogSql.EscapeLiteral("O'Brien"));
        Assert.Equal("T1", Db2DdlGenerator.QuoteNameIfNeeded("T1"));
        Assert.Equal("\"t1\"", Db2DdlGenerator.QuoteNameIfNeeded("t1"));
        Assert.Equal("\"A B\"", Db2DdlGenerator.QuoteNameIfNeeded("A B"));
    }

    [Fact]
    public void EngineSnapshotConverter_MapsNeutralModel()
    {
        var snapshot = new Db2SchemaSnapshot(
        [
            new Db2SchemaTable("T1", "APP", "TESTDB", Db2ObjectKind.Table,
                Columns: [new Db2SchemaColumn("ID", "INTEGER", Nullable: false)]),
            new Db2SchemaTable("AL1", "APP", "TESTDB", Db2ObjectKind.Alias),
        ], Version: 4);

        var neutral = snapshot.ToEngineSnapshot();

        Assert.Equal(4, neutral.Version);
        var table = Assert.Single(neutral.Tables, t => t.Name == "T1");
        Assert.Equal(EngineObjectKind.Table, table.Kind);
        Assert.Equal("APP", table.Schema);
        Assert.Equal("INTEGER", table.Columns![0].DataType);
        Assert.Contains(neutral.Tables, t => t.Kind == EngineObjectKind.Synonym && t.Name == "AL1");
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new Db2SchemaSnapshot(
        [
            new Db2SchemaTable("T1", "APP", "TESTDB", Db2ObjectKind.Table,
                Columns: [new Db2SchemaColumn("ID", "INTEGER", Nullable: false)]),
            new Db2SchemaTable("V1", "APP", "TESTDB", Db2ObjectKind.View, IsView: true,
                Columns: [new Db2SchemaColumn("ID", "INTEGER")]),
            new Db2SchemaTable("P1", "APP", "TESTDB", Db2ObjectKind.Procedure),
        ]);

        Db2SchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("TESTDB", "APP", "T1");
        Assert.NotNull(table);
        Assert.Equal("ID", table!.Columns![0].Name);
        Assert.NotNull(provider.GetTable("TESTDB", "APP", "V1"));
        Assert.Null(provider.GetTable("TESTDB", "APP", "P1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new Db2SchemaCache();
        cache.Put("conn1", "TESTDB", new Db2SchemaSnapshot([new Db2SchemaTable("T1")], Version: 9));

        Assert.True(cache.TryGet("conn1", "TESTDB", out var loaded));
        Assert.Equal(9, loaded.Version);
        var gen = cache.Generation;

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "TESTDB", out _));
        Assert.True(cache.Generation > gen);
    }

    [Fact]
    public async Task Loader_ReadsCatalogAndDdlPartsThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await Db2SchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["TESTDB"], databases);

        var snapshot = await Db2SchemaLoader.LoadCatalogAsync(connection, "TESTDB");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "T1" && t.Kind == Db2ObjectKind.Table);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[0].Nullable);
        Assert.Equal("INTEGER", table.Columns[0].DataType);
        Assert.Equal("VARCHAR(50)", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == Db2ObjectKind.View && t.Name == "V1");
        Assert.Contains(snapshot.Tables, t => t.Kind == Db2ObjectKind.Index && t.Name == "IX1" && t.ParentTable == "T1");

        var parts = await Db2SchemaLoader.LoadTableDdlPartsAsync(connection, "APP", "T1", "TESTDB");
        Assert.Equal("ROW", parts.OrganizeBy);
        Assert.Equal("TS1", parts.Tablespace);
        Assert.Equal("NO", parts.Compression);
        Assert.NotNull(parts.PrimaryKey);
        Assert.Equal("T1PK", parts.PrimaryKey!.Name);
        Assert.Single(parts.ForeignKeys);
        Assert.Equal("ON DELETE CASCADE", parts.ForeignKeys[0].DeleteRule);
        Assert.Single(parts.Checks);
        Assert.Single(parts.Indexes);
        Assert.Single(parts.TriggerTexts);
        Assert.Single(parts.PartitionKeyExpressions);
        Assert.Contains("NULLS LAST", parts.PartitionKeyExpressions[0]);
        Assert.Single(parts.RangePartitions);

        var ddl = Db2DdlGenerator.CreateTable(parts);
        Assert.Contains("CREATE TABLE APP.T1", ddl);
        Assert.Contains("ORGANIZE BY ROW IN TS1", ddl);
        Assert.Contains("COMPRESS NO", ddl);
        Assert.Contains("PARTITION BY RANGE(ID NULLS LAST)", ddl);
        Assert.Contains("PARTITION P0 STARTING FROM MINVALUE INCLUSIVE ENDING AT 100 EXCLUSIVE IN TS1", ddl);
        Assert.Contains("ADD CONSTRAINT T1PK PRIMARY KEY(ID) ENFORCED TRUSTED", ddl);
        Assert.Contains("ADD CONSTRAINT FK1 FOREIGN KEY(PARENT_ID) REFERENCES APP.PARENT(PARENT_ID) ON DELETE CASCADE ENFORCED NOT TRUSTED", ddl);
        Assert.Contains("ADD CONSTRAINT CHK1 CHECK(ID > 0) ENFORCED TRUSTED", ddl);
        Assert.Contains("CREATE UNIQUE INDEX APP.IX1 ON APP.T1(ID,NAME) COMPRESS YES", ddl);
        Assert.Contains("--REGION TRIGGERS", ddl);
        Assert.Contains("CREATE TRIGGER TRG1", ddl);

        var indexDdl = await Db2SchemaLoader.LoadIndexDdlAsync(connection, "APP", "IX1");
        Assert.NotNull(indexDdl);
        Assert.True(indexDdl!.Unique);
        Assert.Contains("CREATE UNIQUE INDEX APP.IX1 ON APP.T1(ID, NAME DESC) COMPRESS YES", Db2DdlGenerator.CreateIndex(indexDdl));

        var triggerText = await Db2SchemaLoader.LoadTriggerTextAsync(connection, "APP", "TRG1");
        Assert.Contains("CREATE TRIGGER TRG1", triggerText);

        var view = await Db2SchemaLoader.LoadViewDefinitionAsync(connection, "APP", "V1");
        Assert.Contains("SELECT ID FROM T1", view);

        var routine = await Db2SchemaLoader.LoadRoutineDefinitionAsync(connection, "APP", "DOIT");
        Assert.Equal("BEGIN END", routine);

        var alias = await Db2SchemaLoader.LoadAliasTargetAsync(connection, "APP", "AL1");
        Assert.NotNull(alias);
        Assert.False(alias!.IsSequence);
        Assert.Contains("CREATE ALIAS APP.AL1 FOR TABLE APP.BASET;", Db2DdlGenerator.CreateAlias("APP", "AL1", alias));

        var partition = await Db2SchemaLoader.LoadPartitionAsync(connection, "APP", "T1.P0");
        Assert.NotNull(partition);
        Assert.Equal("MINVALUE", partition!.LowValue);
        Assert.Contains("-- Partition P0 of table APP.T1.", Db2DdlGenerator.CreatePartitionComment("APP", "T1", partition));
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "TESTDB";
        public override string DataSource => "fake";
        public override string ServerVersion => "11.5";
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

        // Column order mirrors Db2CatalogSql shapes.
        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("AS PARENT_NAME") =>
            [
                [1, "T1", "first table", "APP", "TABLE", "DB2INST1", null, null],
                [2, "V1", null, "APP", "VIEW", "DB2INST1", null, null],
                [-1, "IX1", null, "APP", "INDEX", "", null, "T1"],
                [-1, "DOIT - 1", null, "APP", "PROCEDURE", "DB2INST1", null, null],
            ],
            { } s when s.Contains("SYSCAT.COLUMNS") =>
            [
                [1, "ID", null, "INTEGER NOT NULL", 1, null, "APP", "T1", 1],
                [1, "NAME", "the name", "VARCHAR(50)", 0, null, "APP", "T1", 0],
            ],
            { } s when s.Contains("TABLEORG") =>
            [
                ["R", "TS1", "N", (short)1, null, null, 0, "", null, "Y"],
            ],
            { } s when s.Contains("c.type = 'P'") =>
            [
                ["T1PK", "ID", null, "Y", "Y"],
            ],
            { } s when s.Contains("c.type = 'F'") =>
            [
                ["FK1", "PARENT_ID", "fk comment", "Y", "N"],
            ],
            { } s when s.Contains("syscat.references") =>
            [
                ["FK1", "APP", "PARENT", "PARENT_ID", "C", "C"],
            ],
            { } s when s.Contains("syscat.checks") =>
            [
                ["CHK1", "ID > 0", "Y", "Y"],
            ],
            { } s when s.Contains("TRIM(I.INDSCHEMA)") =>
            [
                ["APP", "IX1", "APP", "T1", "U", "REG", "Y"],
            ],
            { } s when s.Contains("SYSCAT.INDEXCOLUSE") =>
            [
                ["ID", "A"],
                ["NAME", "D"],
            ],
            { } s when s.Contains("COLNAMES") =>
            [
                ["APP", "IX1", "ID+NAME", "U", "Regular index", "Y"],
            ],
            { } s when s.Contains("activation") =>
            [
                ["TRG1", "APP", "T1", "before", "insert", "active", "CREATE TRIGGER TRG1 BEFORE INSERT ON T1 FOR EACH ROW MODE DB2SQL BEGIN SET X = 1; END"],
            ],
            { } s when s.Contains("FROM SYSCAT.VIEWS") =>
            [
                ["SELECT ID FROM T1"],
            ],
            { } s when s.Contains("SELECT TEXT") =>
            [
                ["CREATE TRIGGER TRG1 BEFORE INSERT ON T1 FOR EACH ROW MODE DB2SQL BEGIN SET X = 1; END"],
            ],
            { } s when s.Contains("DATAPARTITIONEXPRESSION") =>
            [
                ["ID", "N"],
            ],
            { } s when s.Contains("ORDER BY SEQNO") =>
            [
                ["P0", "MINVALUE", "100", "Y", "N", "TS1"],
            ],
            { } s when s.Contains("DATAPARTITIONNAME") =>
            [
                ["APP", "T1", "P0", null, "100", "Y", "N", "TS1"],
            ],
            { } s when s.Contains("BASE_TABSCHEMA") =>
            [
                ["APP", "BASET"],
            ],
            { } s when s.Contains("SYSCAT.ROUTINES") =>
            [
                ["APP", "BEGIN END", -1, "", false, null, "DOIT - 1", "", "SQL", "DOIT1"],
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
