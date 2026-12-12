using JustyBase.Core.Database;
using JustyBase.MsSql.Models;

namespace JustyBase.MsSql.Schema;

/// <summary>Converts the typed SQL Server snapshot onto the shared neutral engine model.</summary>
public static class MsSqlEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this MsSqlSchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            t.Schema,
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, c.Nullable, c.IsPrimaryKey, c.DefaultValue)).ToList(),
            t.ParentTable,
            ObjectType: t.Kind.ToString())).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(MsSqlObjectKind kind) => kind switch
    {
        MsSqlObjectKind.Table => EngineObjectKind.Table,
        MsSqlObjectKind.View => EngineObjectKind.View,
        MsSqlObjectKind.Procedure => EngineObjectKind.Procedure,
        MsSqlObjectKind.Function => EngineObjectKind.Function,
        MsSqlObjectKind.Trigger => EngineObjectKind.Trigger,
        MsSqlObjectKind.Index => EngineObjectKind.Index,
        MsSqlObjectKind.Sequence => EngineObjectKind.Sequence,
        _ => EngineObjectKind.Other,
    };
}
