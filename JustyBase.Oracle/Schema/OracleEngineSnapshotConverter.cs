using JustyBase.Core.Database;
using JustyBase.Oracle.Models;

namespace JustyBase.Oracle.Schema;

/// <summary>Converts the typed Oracle snapshot onto the shared neutral engine model.</summary>
public static class OracleEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this OracleSchemaSnapshot snapshot)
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
            ObjectType: t.ObjectType ?? t.Kind.ToString(),
            Status: t.Status)).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(OracleObjectKind kind) => kind switch
    {
        OracleObjectKind.Table => EngineObjectKind.Table,
        OracleObjectKind.View => EngineObjectKind.View,
        OracleObjectKind.MaterializedView => EngineObjectKind.MaterializedView,
        OracleObjectKind.Procedure => EngineObjectKind.Procedure,
        OracleObjectKind.Function => EngineObjectKind.Function,
        OracleObjectKind.Package => EngineObjectKind.Package,
        OracleObjectKind.PackageBody => EngineObjectKind.PackageBody,
        OracleObjectKind.Type => EngineObjectKind.Type,
        OracleObjectKind.TypeBody => EngineObjectKind.TypeBody,
        OracleObjectKind.Sequence => EngineObjectKind.Sequence,
        OracleObjectKind.Synonym => EngineObjectKind.Synonym,
        OracleObjectKind.Trigger => EngineObjectKind.Trigger,
        OracleObjectKind.Index => EngineObjectKind.Index,
        OracleObjectKind.Partition => EngineObjectKind.Partition,
        OracleObjectKind.Subpartition => EngineObjectKind.Subpartition,
        _ => EngineObjectKind.Other,
    };
}
