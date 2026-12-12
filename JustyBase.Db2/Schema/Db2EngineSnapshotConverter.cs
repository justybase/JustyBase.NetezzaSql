using JustyBase.Core.Database;
using JustyBase.Db2.Models;

namespace JustyBase.Db2.Schema;

/// <summary>Converts the typed Db2 snapshot onto the shared neutral engine model.</summary>
public static class Db2EngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this Db2SchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            t.Schema,
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, c.Nullable, c.IsPrimaryKey, c.DefaultValue, c.Description)).ToList(),
            t.ParentTable,
            t.Description,
            t.Owner,
            ObjectType: t.ObjectType ?? t.Kind.ToString())).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(Db2ObjectKind kind) => kind switch
    {
        Db2ObjectKind.Table => EngineObjectKind.Table,
        Db2ObjectKind.View => EngineObjectKind.View,
        Db2ObjectKind.Procedure => EngineObjectKind.Procedure,
        Db2ObjectKind.Function => EngineObjectKind.Function,
        Db2ObjectKind.Method => EngineObjectKind.Function,
        Db2ObjectKind.Sequence => EngineObjectKind.Sequence,
        Db2ObjectKind.Index => EngineObjectKind.Index,
        Db2ObjectKind.Trigger => EngineObjectKind.Trigger,
        Db2ObjectKind.Partition => EngineObjectKind.Partition,
        Db2ObjectKind.Alias => EngineObjectKind.Synonym,
        Db2ObjectKind.Nickname => EngineObjectKind.Synonym,
        _ => EngineObjectKind.Other,
    };
}
