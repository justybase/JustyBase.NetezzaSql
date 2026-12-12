using JustyBase.Core.Database;
using JustyBase.Sqlite.Models;

namespace JustyBase.Sqlite.Schema;

/// <summary>Converts the typed SQLite snapshot onto the shared neutral engine model.</summary>
public static class SqliteEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this SqliteSchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            t.Database ?? "main",
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, !c.NotNull, c.IsPrimaryKey, c.DefaultValue)).ToList(),
            ObjectType: t.Kind.ToString())).ToList();

        if (snapshot.Triggers is { Count: > 0 } triggers)
        {
            tables.AddRange(triggers.Select(tr => new EngineTable(
                tr.Name,
                tr.Database ?? "main",
                tr.Database,
                EngineObjectKind.Trigger,
                ObjectType: nameof(SqliteObjectKind.Trigger))));
        }

        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(SqliteObjectKind kind) => kind switch
    {
        SqliteObjectKind.Table => EngineObjectKind.Table,
        SqliteObjectKind.View => EngineObjectKind.View,
        SqliteObjectKind.Trigger => EngineObjectKind.Trigger,
        SqliteObjectKind.Index => EngineObjectKind.Index,
        _ => EngineObjectKind.Other,
    };
}
