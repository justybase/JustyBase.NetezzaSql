using JustyBase.Core.Database;
using JustyBase.MySql.Models;

namespace JustyBase.MySql.Schema;

/// <summary>Converts the typed MySQL snapshot onto the shared neutral engine model.</summary>
public static class MySqlEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this MySqlSchemaSnapshot snapshot)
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
            ObjectType: t.Kind.ToString(),
            Signature: t.Signature)).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(MySqlObjectKind kind) => kind switch
    {
        MySqlObjectKind.Table => EngineObjectKind.Table,
        MySqlObjectKind.View => EngineObjectKind.View,
        MySqlObjectKind.Procedure => EngineObjectKind.Procedure,
        MySqlObjectKind.Function => EngineObjectKind.Function,
        MySqlObjectKind.Index => EngineObjectKind.Index,
        MySqlObjectKind.Trigger => EngineObjectKind.Trigger,
        _ => EngineObjectKind.Other,
    };
}
