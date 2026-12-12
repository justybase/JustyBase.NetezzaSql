namespace JustyBase.Oracle.Models;

/// <summary>Catalog object kind reported by the Oracle catalog queries.</summary>
public enum OracleObjectKind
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
    Other
}

/// <summary>
/// Immutable Oracle metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All catalog objects in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record OracleSchemaSnapshot(
    IReadOnlyList<OracleSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static OracleSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single Oracle catalog object.</summary>
/// <param name="Name">Object name (partitions keep the host "TABLE.PARTITION" form).</param>
/// <param name="Schema">Owning schema (OWNER).</param>
/// <param name="Database">Owning database (service name), if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view or materialized view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for partitions/subpartitions, when known.</param>
/// <param name="Description">Catalog comment of the object.</param>
/// <param name="Owner">Object owner (same value as <paramref name="Schema"/>).</param>
/// <param name="ObjectType">Raw OBJECT_TYPE string (e.g. <c>TABLE</c>, <c>PACKAGE BODY</c>).</param>
/// <param name="Status">Catalog STATUS (e.g. <c>VALID</c>), when present.</param>
public sealed record OracleSchemaTable(
    string Name,
    string Schema = "",
    string? Database = null,
    OracleObjectKind Kind = OracleObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<OracleSchemaColumn>? Columns = null,
    string? ParentTable = null,
    string? Description = null,
    string? Owner = null,
    string? ObjectType = null,
    string? Status = null);

/// <summary>Metadata for a single Oracle column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Full declared type string (e.g. <c>VARCHAR2(50 CHAR)</c>, <c>NUMBER(18,2)</c>), without NOT NULL/IDENTITY suffixes.</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="IsIdentity"><see langword="true"/> when the column is an IDENTITY column (12.2+).</param>
/// <param name="DefaultValue">Optional default expression (raw catalog text).</param>
/// <param name="Description">Catalog column comment, when present.</param>
public sealed record OracleSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    bool IsIdentity = false,
    string? DefaultValue = null,
    string? Description = null);

/// <summary>Partition (or subpartition) metadata used to render an ADD PARTITION script.</summary>
/// <param name="Schema">Owning schema.</param>
/// <param name="Table">Owning table name.</param>
/// <param name="Partition">Partition name.</param>
/// <param name="Subpartition">Subpartition name, when <paramref name="IsSubpartition"/>.</param>
/// <param name="HighValue">Existing high bound text (or MAXVALUE).</param>
/// <param name="Tablespace">Target tablespace name, when set.</param>
/// <param name="PartitioningType">RANGE/LIST/HASH partitioning type.</param>
/// <param name="IsSubpartition">Whether this entry is a subpartition.</param>
public sealed record OraclePartitionInfo(
    string Schema,
    string Table,
    string Partition,
    string? Subpartition,
    string HighValue,
    string Tablespace,
    string PartitioningType,
    bool IsSubpartition);

/// <summary>One tablespace row with a host-ready description.</summary>
/// <param name="Name">Tablespace name.</param>
/// <param name="Description">Rendered description ("CONTENTS | STATUS" for DBA rows, "User tablespace" for the fallback).</param>
public sealed record OracleTablespaceInfo(string Name, string Description);
