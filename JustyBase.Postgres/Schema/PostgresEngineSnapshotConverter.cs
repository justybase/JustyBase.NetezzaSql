using JustyBase.Core.Database;
using JustyBase.Postgres.Models;

namespace JustyBase.Postgres.Schema;

/// <summary>Converts the typed PostgreSQL snapshot onto the shared neutral engine model.</summary>
public static class PostgresEngineSnapshotConverter
{
    public static EngineSnapshot ToEngineSnapshot(this PostgresSchemaSnapshot snapshot)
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
            ObjectType: t.Kind.ToString(),
            Signature: t.Signature)).ToList();
        return new EngineSnapshot(tables, snapshot.Version, snapshot.IsPartial, snapshot.LoadedAt);
    }

    private static EngineObjectKind MapKind(PostgresObjectKind kind) => kind switch
    {
        PostgresObjectKind.Table => EngineObjectKind.Table,
        PostgresObjectKind.View => EngineObjectKind.View,
        PostgresObjectKind.MaterializedView => EngineObjectKind.MaterializedView,
        PostgresObjectKind.Partition => EngineObjectKind.Partition,
        PostgresObjectKind.Procedure => EngineObjectKind.Procedure,
        PostgresObjectKind.Function => EngineObjectKind.Function,
        PostgresObjectKind.Sequence => EngineObjectKind.Sequence,
        PostgresObjectKind.Index => EngineObjectKind.Index,
        PostgresObjectKind.Trigger => EngineObjectKind.Trigger,
        PostgresObjectKind.Type => EngineObjectKind.Type,
        PostgresObjectKind.Extension => EngineObjectKind.Extension,
        _ => EngineObjectKind.Other,
    };
}
