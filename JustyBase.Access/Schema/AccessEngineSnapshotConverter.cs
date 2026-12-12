using JustyBase.Access.Models;
using JustyBase.Core.Database;

namespace JustyBase.Access.Schema;

/// <summary>Converts the typed Access snapshot onto the shared neutral engine model.</summary>
public static class AccessEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this AccessSchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            AccessSchemaNames.Main,
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, c.Nullable, c.IsPrimaryKey, c.DefaultValue)).ToList(),
            ObjectType: t.Kind.ToString())).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(AccessObjectKind kind) => kind switch
    {
        AccessObjectKind.Table => EngineObjectKind.Table,
        AccessObjectKind.View => EngineObjectKind.View,
        _ => EngineObjectKind.Other,
    };
}
