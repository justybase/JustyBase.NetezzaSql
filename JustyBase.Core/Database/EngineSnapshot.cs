namespace JustyBase.Core.Database;

/// <summary>Catalog object kind in the host-neutral engine snapshot model.</summary>
public enum EngineObjectKind
{
    Table,
    View,
    MaterializedView,
    Procedure,
    Function,
    Package,
    PackageBody,
    Type,
    TypeBody,
    Sequence,
    Synonym,
    Trigger,
    Index,
    Partition,
    Subpartition,
    ExternalTable,
    Extension,
    Fluid,
    Aggregate,
    Other
}

/// <summary>
/// Host-neutral catalog snapshot shared by both JustyBase hosts. Each per-engine
/// library converts its typed snapshot onto this shape
/// (<c>ToEngineSnapshot()</c>); hosts browse/search/complete over this model
/// instead of branching per engine. Engine-specific detail that does not fit
/// (identity seeds, collations, DDL texts) stays on the typed snapshots.
/// </summary>
/// <param name="Tables">All catalog objects in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record EngineSnapshot(
    IReadOnlyList<EngineTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static EngineSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single catalog object in the neutral model.</summary>
/// <param name="Name">Object name (partitions keep the host "TABLE.PARTITION" form).</param>
/// <param name="Schema">Owning schema (Access/SQLite use their synthetic schema names).</param>
/// <param name="Database">Owning database, if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view or materialized view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for indexes, triggers and partitions, when known.</param>
/// <param name="Description">Catalog comment of the object.</param>
/// <param name="Owner">Object owner, when known.</param>
/// <param name="ObjectType">Raw catalog type string, when the engine model carries one.</param>
/// <param name="Status">Catalog status (e.g. Oracle VALID), when present.</param>
/// <param name="Signature">Full signature for routines (<c>name(args)</c>), when known.</param>
public sealed record EngineTable(
    string Name,
    string Schema = "",
    string? Database = null,
    EngineObjectKind Kind = EngineObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<EngineColumn>? Columns = null,
    string? ParentTable = null,
    string? Description = null,
    string? Owner = null,
    string? ObjectType = null,
    string? Status = null,
    string? Signature = null);

/// <summary>Metadata for a single column in the neutral model.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Declared type string, without nullability/default suffixes.</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="DefaultValue">Optional default expression.</param>
/// <param name="Description">Catalog column comment, when present.</param>
public sealed record EngineColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null,
    string? Description = null);
