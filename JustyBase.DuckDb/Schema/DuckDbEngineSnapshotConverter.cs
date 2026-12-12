using JustyBase.Core.Database;
using JustyBase.DuckDb.Models;

namespace JustyBase.DuckDb.Schema;

/// <summary>Converts the typed DuckDB snapshot onto the shared neutral engine model.</summary>
public static class DuckDbEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this DuckDbSchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            t.Schema,
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, c.Nullable, c.IsPrimaryKey, c.DefaultValue, c.Description)).ToList(),
            Description: t.Description,
            ObjectType: t.Kind.ToString())).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(DuckDbObjectKind kind) => kind switch
    {
        DuckDbObjectKind.Table => EngineObjectKind.Table,
        DuckDbObjectKind.View => EngineObjectKind.View,
        DuckDbObjectKind.Sequence => EngineObjectKind.Sequence,
        _ => EngineObjectKind.Other,
    };
}
