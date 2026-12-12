using JustyBase.Core.Database;
using JustyBase.Netezza.Models;

namespace JustyBase.Netezza.Schema;

/// <summary>Converts the typed Netezza snapshot onto the shared neutral engine model.</summary>
public static class NetezzaEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this NetezzaSchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var tables = snapshot.Tables.Select(t => new EngineTable(
            t.Name,
            t.Schema ?? string.Empty,
            t.Database,
            MapKind(t.Kind),
            t.IsView,
            t.Columns?.Select(c => new EngineColumn(c.Name, c.DataType, c.Nullable, IsPrimaryKey: false, c.DefaultValue, c.Description)).ToList(),
            Description: t.Description,
            Owner: t.Owner,
            ObjectType: t.TextType ?? t.Kind.ToString())).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(NetezzaObjectKind kind) => kind switch
    {
        NetezzaObjectKind.Table => EngineObjectKind.Table,
        NetezzaObjectKind.View => EngineObjectKind.View,
        NetezzaObjectKind.Procedure => EngineObjectKind.Procedure,
        NetezzaObjectKind.Function => EngineObjectKind.Function,
        NetezzaObjectKind.Sequence => EngineObjectKind.Sequence,
        NetezzaObjectKind.Synonym => EngineObjectKind.Synonym,
        NetezzaObjectKind.ExternalTable => EngineObjectKind.ExternalTable,
        NetezzaObjectKind.Fluid => EngineObjectKind.Fluid,
        NetezzaObjectKind.Aggregate => EngineObjectKind.Aggregate,
        NetezzaObjectKind.Index => EngineObjectKind.Index,
        NetezzaObjectKind.Partition => EngineObjectKind.Partition,
        _ => EngineObjectKind.Other,
    };
}
