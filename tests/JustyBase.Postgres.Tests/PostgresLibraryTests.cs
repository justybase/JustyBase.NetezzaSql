#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.Core.Database;
using JustyBase.Postgres.Catalog;
using JustyBase.Postgres.Ddl;
using JustyBase.Postgres.Diagnostics;
using JustyBase.Postgres.Models;
using JustyBase.Postgres.Schema;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Postgres.Tests;

public sealed class PostgresLibraryTests
{
    [Fact]
    public void DdlGenerator_PartsRenderConstraintsIndexesTriggersPartitions()
    {
        var parts = new PostgresTableDdl(
            new PostgresSchemaTable("orders", "app", "shop", PostgresObjectKind.Table,
                Columns:
                [
                    new PostgresSchemaColumn("id", "bigint", Nullable: false, IsPrimaryKey: true),
                    new PostgresSchemaColumn("note", "character varying(50)", DefaultValue: "'x'::character varying", CollationSchema: "pg_catalog", CollationName: "C"),
                    new PostgresSchemaColumn("created", "timestamp without time zone", Nullable: false, DefaultValue: "now()"),
                ]),
            Constraints:
            [
                new PostgresConstraintDefinition("orders_pkey", "PRIMARY KEY (id)", "p"),
                new PostgresConstraintDefinition("orders_note_key", "UNIQUE (note)", "u"),
            ],
            IndexDdls: ["CREATE INDEX ix_orders_created ON app.orders USING btree (created)"],
            TriggerDdls: ["CREATE TRIGGER trg_orders BEFORE INSERT ON app.orders FOR EACH ROW EXECUTE FUNCTION f()"],
            PartitionBy: "RANGE (created)",
            PartitionChildDdls: ["CREATE TABLE IF NOT EXISTS app.orders_2026 PARTITION OF app.orders FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');"]);

        var ddl = PostgresDdlGenerator.CreateTable(parts);

        Assert.Contains("CREATE TABLE \"app\".\"orders\"", ddl);
        Assert.Contains("\"id\" bigint NOT NULL", ddl);
        Assert.Contains("\"note\" character varying(50) COLLATE \"pg_catalog\".\"C\" DEFAULT 'x'::character varying", ddl);
        Assert.Contains("\"created\" timestamp without time zone DEFAULT now() NOT NULL", ddl);
        Assert.Contains("CONSTRAINT \"orders_pkey\" PRIMARY KEY (id)", ddl);
        Assert.Contains("CONSTRAINT \"orders_note_key\" UNIQUE (note)", ddl);
        Assert.Contains(") PARTITION BY RANGE (created);", ddl);
        Assert.Contains("CREATE INDEX ix_orders_created", ddl);
        Assert.Contains("CREATE TRIGGER trg_orders", ddl);
        Assert.Contains("PARTITION OF app.orders", ddl);
        Assert.Equal("\"a\"\"b\"", PostgresDdlGenerator.QuoteIdentifier("a\"b"));
    }

    [Fact]
    public void DdlGenerator_SnapshotSynthesizesPrimaryKey()
    {
        var table = new PostgresSchemaTable("t1", "public", "db", PostgresObjectKind.Table,
            Columns:
            [
                new PostgresSchemaColumn("id", "integer", Nullable: false, IsPrimaryKey: true),
                new PostgresSchemaColumn("name", "text"),
            ]);

        var ddl = PostgresDdlGenerator.CreateTable(table);

        Assert.Contains("CREATE TABLE \"public\".\"t1\"", ddl);
        Assert.Contains("CONSTRAINT \"PK_t1\" PRIMARY KEY (\"id\")", ddl);
    }

    [Fact]
    public void CatalogSql_HostOrdinalShapesPreserved()
    {
        // Avalonia DatabaseService base reads ObjectsSql/ColumnsSql by ordinal:
        // objects: id,name,desc,schema,type,owner,createdate[,parent[,status]]
        // columns: id,name,desc,full_type,notnull,default
        Assert.Contains("AS object_id", PostgresCatalogSql.ObjectsSql);
        Assert.Contains("AS table_type", PostgresCatalogSql.ObjectsSql);
        Assert.Contains("pg_get_function_identity_arguments", PostgresCatalogSql.ObjectsSql);
        Assert.Contains("AS full_type_name", PostgresCatalogSql.ColumnsSql);
        Assert.Contains("AS attnotnull", PostgresCatalogSql.ColumnsSql);
        Assert.Contains("is_primary_key", PostgresCatalogSql.ColumnsSql);
        Assert.Contains("pg_get_constraintdef", PostgresCatalogSql.ConstraintsSql("public", "t"));
        Assert.Contains("unnest(con.conkey, con.confkey)", PostgresCatalogSql.ForeignKeysSql("public"));
        Assert.Contains("pg_get_functiondef", PostgresCatalogSql.ProceduresSql());
        Assert.Contains("pg_stat_activity", PostgresCatalogSql.MonitorSessionsSql);
        Assert.Contains("O''Brien", PostgresCatalogSql.IndexesSql("public", "O'Brien"));
    }

    [Fact]
    public void EngineSnapshotConverter_MapsNeutralModel()
    {
        var snapshot = new PostgresSchemaSnapshot(
        [
            new PostgresSchemaTable("t1", "public", "app", PostgresObjectKind.Table,
                Columns: [new PostgresSchemaColumn("id", "integer", Nullable: false, DefaultValue: "0")]),
            new PostgresSchemaTable("v1", "public", "app", PostgresObjectKind.MaterializedView, IsView: true),
            new PostgresSchemaTable("do_it", "public", "app", PostgresObjectKind.Procedure, Signature: "do_it(integer)"),
        ], Version: 7);

        var neutral = snapshot.ToEngineSnapshot();

        Assert.Equal(7, neutral.Version);
        var table = Assert.Single(neutral.Tables, t => t.Name == "t1");
        Assert.Equal(EngineObjectKind.Table, table.Kind);
        Assert.Equal("public", table.Schema);
        Assert.Equal("integer", table.Columns![0].DataType);
        Assert.Equal("0", table.Columns[0].DefaultValue);
        Assert.Contains(neutral.Tables, t => t.Kind == EngineObjectKind.MaterializedView && t.IsView);
        Assert.Contains(neutral.Tables, t => t.Kind == EngineObjectKind.Procedure && t.Signature == "do_it(integer)");
    }

    [Fact]
    public void ProviderAdapter_LoadsTablesAndColumns()
    {
        var provider = new InMemorySchemaProvider();
        var snapshot = new PostgresSchemaSnapshot(
        [
            new PostgresSchemaTable("t1", "public", "app", PostgresObjectKind.Table,
                Columns: [new PostgresSchemaColumn("id", "integer", Nullable: false)]),
            new PostgresSchemaTable("v1", "public", "app", PostgresObjectKind.View, IsView: true,
                Columns: [new PostgresSchemaColumn("id", "integer")]),
            new PostgresSchemaTable("p1", "public", "app", PostgresObjectKind.Procedure),
        ]);

        PostgresSchemaProviderAdapter.Apply(provider, snapshot);

        var table = provider.GetTable("app", "public", "t1");
        Assert.NotNull(table);
        Assert.Equal("id", table!.Columns![0].Name);
        Assert.NotNull(provider.GetTable("app", "public", "v1"));
        Assert.Null(provider.GetTable("app", "public", "p1"));
    }

    [Fact]
    public void Cache_PutGetRemoveConnection()
    {
        var cache = new PostgresSchemaCache();
        cache.Put("conn1", "app", new PostgresSchemaSnapshot([new PostgresSchemaTable("t1")], Version: 5));

        Assert.True(cache.TryGet("conn1", "app", out var loaded));
        Assert.Equal(5, loaded.Version);
        var gen = cache.Generation;

        cache.RemoveConnection("conn1");
        Assert.False(cache.TryGet("conn1", "app", out _));
        Assert.True(cache.Generation > gen);
    }

    [Fact]
    public void ErrorLocator_FindsRelationAndColumn()
    {
        Assert.True(PostgresErrorLocator.TryLocate("relation \"app.missing\" does not exist", out var loc1));
        Assert.Equal("app.missing", loc1.Word);
        Assert.True(PostgresErrorLocator.TryLocate("column \"Foo\" does not exist", out var loc2));
        Assert.Equal("Foo", loc2.Word);

        var (offset, length) = PostgresErrorLocator.LocateInSql(
            "column \"Foo\" does not exist", "SELECT Foo FROM app.t1");
        Assert.Equal(7, offset);
        Assert.Equal(3, length);
    }

    [Fact]
    public async Task Loader_ReadsCatalogAndDdlPartsThroughFakeConnection()
    {
        using var connection = new FakeConnection();

        var databases = await PostgresSchemaLoader.LoadDatabasesAsync(connection);
        Assert.Equal(["appdb", "postgres"], databases);

        var snapshot = await PostgresSchemaLoader.LoadCatalogAsync(connection, "appdb");
        var table = Assert.Single(snapshot.Tables, t => t.Name == "t1" && t.Kind == PostgresObjectKind.Table);
        Assert.Equal(2, table.Columns!.Count);
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[0].Nullable);
        Assert.Equal("integer", table.Columns[0].DataType);
        Assert.Equal("character varying(50)", table.Columns[1].DataType);
        Assert.Contains(snapshot.Tables, t => t.Kind == PostgresObjectKind.View && t.Name == "v1");
        Assert.Contains(snapshot.Tables, t => t.Kind == PostgresObjectKind.Index && t.Name == "ix_t1");
        Assert.Contains(snapshot.Tables, t => t.Kind == PostgresObjectKind.Procedure && t.Name == "do_it" && t.Signature == "do_it(integer)");

        var parts = await PostgresSchemaLoader.LoadTableDdlPartsAsync(connection, "public", "t1", "appdb");
        Assert.Equal(2, parts.Table.Columns!.Count);
        Assert.Single(parts.Constraints);
        Assert.Equal("PRIMARY KEY (id)", parts.Constraints[0].Definition);
        Assert.True(parts.Table.Columns[0].IsPrimaryKey);
        Assert.Single(parts.IndexDdls);
        Assert.Single(parts.TriggerDdls);

        var (definition, isMat) = await PostgresSchemaLoader.LoadViewDefinitionAsync(connection, "public", "v1");
        Assert.Contains("SELECT", definition);
        Assert.False(isMat);

        var routine = await PostgresSchemaLoader.LoadRoutineDefinitionAsync(connection, "public", "do_it");
        Assert.Contains("CREATE OR REPLACE PROCEDURE public.do_it", routine);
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

        // Column order mirrors PostgresCatalogSql shapes.
        private static IReadOnlyList<object?[]> RowsFor(string sql) => sql switch
        {
            { } s when s.Contains("pg_get_constraintdef") =>
            [
                ["t1_pkey", "PRIMARY KEY (id)", "p"],
            ],
            { } s when s.Contains("pg_get_triggerdef") =>
            [
                ["CREATE TRIGGER trg_t1 BEFORE INSERT ON public.t1 FOR EACH ROW EXECUTE FUNCTION f()"],
            ],
            { } s when s.Contains("pg_get_partkeydef") => [],
            { } s when s.Contains("relpartbound") && s.Contains("CREATE TABLE IF NOT EXISTS") => [],
            { } s when s.Contains("full_type_name") =>
            [
                [100, "id", null, "integer NOT NULL", true, null, "public", "t1", true, null, null],
                [100, "name", "the name", "character varying(50)", false, null, "public", "t1", false, null, null],
            ],
            { } s when s.Contains("AS object_id") =>
            [
                [100, "t1", "first table", "public", "TABLE", "alice", null, null, null],
                [101, "v1", null, "public", "VIEW", "alice", null, null, null],
                [200, "ix_t1", "CREATE INDEX ix_t1 ...", "public", "INDEX", "alice", null, "t1", null],
                [-1, "do_it", null, "public", "PROCEDURE", "alice", null, null, "do_it(integer)"],
            ],
            { } s when s.Contains("pg_get_indexdef(i.indexrelid)") && s.Contains("tbl.relname") =>
            [
                ["CREATE INDEX ix_t1 ON public.t1 USING btree (id)"],
            ],
            { } s when s.Contains("pg_get_functiondef") =>
            [
                ["public", "CREATE OR REPLACE PROCEDURE public.do_it(integer) LANGUAGE plpgsql AS $$ BEGIN END; $$", 42, "void", false, null, "do_it(integer)", "(integer)", "plpgsql"],
            ],
            { } s when s.Contains("FROM pg_views") =>
            [
                ["SELECT id FROM public.t1", false],
            ],
            { } s when s.Contains("pg_database") => [["appdb"], ["postgres"]],
            { } s when s.Contains("format_type(att.atttypid") =>
            [
                ["id", "integer", "NO", null, null, null],
                ["name", "character varying(50)", "YES", null, null, null],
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
