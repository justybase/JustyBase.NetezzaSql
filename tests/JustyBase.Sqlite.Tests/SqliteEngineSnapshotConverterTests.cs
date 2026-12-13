using JustyBase.Core.Database;
using JustyBase.Sqlite.Models;
using JustyBase.Sqlite.Schema;

namespace JustyBase.Sqlite.Tests;

public sealed class SqliteEngineSnapshotConverterTests
{
    [Fact]
    public void ToEngineSnapshot_MapsTablesViewsIndexesTriggersAndMetadata()
    {
        var loadedAt = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.Zero);
        var snapshot = new SqliteSchemaSnapshot(
        [
            new SqliteSchemaTable("users", Database: null, SqliteObjectKind.Table,
                Columns:
                [
                    new SqliteSchemaColumn("id", "INTEGER", NotNull: true, IsPrimaryKey: true),
                    new SqliteSchemaColumn("name", "TEXT", DefaultValue: "'anon'"),
                ]),
            new SqliteSchemaTable("v_users", Database: "aux", SqliteObjectKind.View, IsView: true),
            new SqliteSchemaTable("ix_users_name", Database: "main", SqliteObjectKind.Index),
            new SqliteSchemaTable("odd_object", Database: "main", SqliteObjectKind.Other),
            new SqliteSchemaTable("t_table", Database: "main", SqliteObjectKind.Trigger),
        ],
        Triggers: [new SqliteTriggerDefinition("trg_users", "CREATE TRIGGER trg_users ...", Database: null)],
        Version: 7,
        IsPartial: true,
        LoadedAt: loadedAt);

        var neutral = snapshot.ToEngineSnapshot();

        Assert.Equal(7, neutral.Version);
        Assert.True(neutral.IsPartial);
        Assert.Equal(loadedAt, neutral.LoadedAt);
        Assert.Equal(6, neutral.Tables.Count);

        var users = Assert.Single(neutral.Tables, t => t.Name == "users");
        Assert.Equal(EngineObjectKind.Table, users.Kind);
        Assert.Equal("main", users.Schema); // null database defaults to the synthetic main schema
        Assert.Null(users.Database);
        Assert.Equal("Table", users.ObjectType);
        Assert.False(users.IsView);
        Assert.Equal(2, users.Columns!.Count);
        Assert.Equal("id", users.Columns[0].Name);
        Assert.Equal("INTEGER", users.Columns[0].DataType);
        Assert.False(users.Columns[0].Nullable);
        Assert.True(users.Columns[0].IsPrimaryKey);
        Assert.True(users.Columns[1].Nullable);
        Assert.Equal("'anon'", users.Columns[1].DefaultValue);

        var view = Assert.Single(neutral.Tables, t => t.Name == "v_users");
        Assert.Equal(EngineObjectKind.View, view.Kind);
        Assert.True(view.IsView);
        Assert.Equal("aux", view.Schema);
        Assert.Equal("aux", view.Database);
        Assert.Null(view.Columns);

        Assert.Equal(EngineObjectKind.Index, Assert.Single(neutral.Tables, t => t.Name == "ix_users_name").Kind);
        Assert.Equal(EngineObjectKind.Other, Assert.Single(neutral.Tables, t => t.Name == "odd_object").Kind);
        Assert.Equal(EngineObjectKind.Trigger, Assert.Single(neutral.Tables, t => t.Name == "t_table").Kind);

        var trigger = Assert.Single(neutral.Tables, t => t.Name == "trg_users");
        Assert.Equal(EngineObjectKind.Trigger, trigger.Kind);
        Assert.Equal("main", trigger.Schema);
        Assert.Equal("Trigger", trigger.ObjectType);
    }

    [Fact]
    public void ToEngineSnapshot_WithoutTriggers_AddsNoTriggerTables()
    {
        var withoutTriggers = new SqliteSchemaSnapshot(
            [new SqliteSchemaTable("t", "main")],
            Triggers: null,
            Version: 1);
        var withEmptyTriggers = new SqliteSchemaSnapshot(
            [new SqliteSchemaTable("t", "main")],
            Triggers: [],
            Version: 1);

        Assert.Single(withoutTriggers.ToEngineSnapshot().Tables);
        Assert.Single(withEmptyTriggers.ToEngineSnapshot().Tables);
    }

    [Fact]
    public void ToEngineSnapshot_NullSnapshotThrows()
    {
        Assert.Throws<ArgumentNullException>(() => SqliteEngineSnapshotConverter.ToEngineSnapshot(null!));
    }
}
