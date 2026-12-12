namespace JustyBase.Db2.Models;

/// <summary>Catalog object kind reported by the Db2 catalog queries.</summary>
public enum Db2ObjectKind
{
    Table,
    View,
    Procedure,
    Function,
    Method,
    Sequence,
    Index,
    Trigger,
    Partition,
    Alias,
    Nickname,
    Other
}

/// <summary>
/// Immutable Db2 metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All catalog objects in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record Db2SchemaSnapshot(
    IReadOnlyList<Db2SchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static Db2SchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single Db2 catalog object.</summary>
/// <param name="Name">Object name (routines keep the host "NAME - PARM_COUNT" key form).</param>
/// <param name="Schema">Owning schema.</param>
/// <param name="Database">Owning database, if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for indexes, triggers and partitions, when known.</param>
/// <param name="Description">Catalog remarks of the object.</param>
/// <param name="Owner">Object owner.</param>
/// <param name="ObjectType">Raw catalog type string (e.g. <c>TABLE</c>, <c>BASE TABLE</c>, <c>IDENTITY SEQUENCE</c>).</param>
public sealed record Db2SchemaTable(
    string Name,
    string Schema = "",
    string? Database = null,
    Db2ObjectKind Kind = Db2ObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<Db2SchemaColumn>? Columns = null,
    string? ParentTable = null,
    string? Description = null,
    string? Owner = null,
    string? ObjectType = null);

/// <summary>Metadata for a single Db2 column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Composed type without nullability/default suffixes (e.g. <c>VARCHAR(50)</c>, <c>DECIMAL(18,2)</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="DefaultValue">Optional default expression (raw catalog text).</param>
/// <param name="Description">Catalog column remarks, when present.</param>
public sealed record Db2SchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null,
    string? Description = null);

/// <summary>Primary key constraint of a table.</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="Columns">Key columns in key order.</param>
/// <param name="Comment">Constraint remarks, when present.</param>
/// <param name="Enforced">Rendered <c>ENFORCED</c>/<c>NOT ENFORCED</c> suffix (empty when unknown).</param>
/// <param name="Trusted">Rendered <c>TRUSTED</c>/<c>NOT TRUSTED</c> suffix (empty when unknown).</param>
public sealed record Db2PrimaryKey(
    string Name,
    IReadOnlyList<string> Columns,
    string? Comment,
    string Enforced,
    string Trusted);

/// <summary>Foreign key constraint of a table.</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="Columns">Child columns in key order.</param>
/// <param name="ReferencedSchema">Referenced schema.</param>
/// <param name="ReferencedTable">Referenced table.</param>
/// <param name="ReferencedColumns">Referenced columns text (catalog padded list joined with commas).</param>
/// <param name="DeleteRule">Rendered ON DELETE clause (e.g. <c>ON DELETE CASCADE</c>).</param>
/// <param name="Enforced">Rendered enforced suffix (empty when unknown).</param>
/// <param name="Trusted">Rendered trusted suffix (empty when unknown).</param>
/// <param name="Comment">Constraint remarks, when present.</param>
public sealed record Db2ForeignKey(
    string Name,
    IReadOnlyList<string> Columns,
    string ReferencedSchema,
    string ReferencedTable,
    string ReferencedColumns,
    string DeleteRule,
    string Enforced,
    string Trusted,
    string? Comment);

/// <summary>CHECK constraint of a table.</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="Text">Check condition text.</param>
/// <param name="Enforced">Rendered enforced suffix (empty when unknown).</param>
/// <param name="Trusted">Rendered trusted suffix (empty when unknown).</param>
public sealed record Db2CheckConstraint(
    string Name,
    string Text,
    string Enforced,
    string Trusted);

/// <summary>Index of a table (non-rendered parts; see the DDL generator).</summary>
/// <param name="Schema">Index schema.</param>
/// <param name="Name">Index name.</param>
/// <param name="Columns">Indexed columns (raw names, first empty CATALOG placeholder removed).</param>
/// <param name="Unique"><see langword="true"/> for unique indexes.</param>
/// <param name="Compress"><see langword="true"/> when index compression is enabled.</param>
public sealed record Db2IndexInfo(
    string Schema,
    string Name,
    IReadOnlyList<string> Columns,
    bool Unique,
    bool Compress);

/// <summary>One range-partition entry of a partitioned table.</summary>
/// <param name="Name">Partition name.</param>
/// <param name="LowValue">Rendered low bound (parenthesized for multi-key partitions).</param>
/// <param name="HighValue">Rendered high bound.</param>
/// <param name="LowInclusive"><see langword="true"/> for INCLUSIVE low bound.</param>
/// <param name="HighInclusive"><see langword="true"/> for INCLUSIVE high bound.</param>
/// <param name="Tablespace">Target tablespace name.</param>
public sealed record Db2RangePartition(
    string Name,
    string LowValue,
    string HighValue,
    bool LowInclusive,
    bool HighInclusive,
    string Tablespace);

/// <summary>
/// Everything needed to render a faithful Db2 <c>CREATE TABLE</c>: the table model,
/// storage/distribution clauses and the follow-up ALTER/CREATE statements.
/// </summary>
/// <param name="Table">Table model with columns.</param>
/// <param name="OrganizeBy">Rendered organize clause value (<c>ROW</c>/<c>COLUMN</c>).</param>
/// <param name="Tablespace">Tablespace name, when set.</param>
/// <param name="Compression">Rendered compression value (<c>YES</c>/<c>NO</c>).</param>
/// <param name="DistributeClause">Rendered DISTRIBUTE BY clause (or the legacy comment placeholder), null when not appended.</param>
/// <param name="PrimaryKey">Primary key, when the table has one.</param>
/// <param name="Remarks">Table remarks, when present.</param>
/// <param name="ForeignKeys">Foreign keys in catalog order.</param>
/// <param name="Checks">CHECK constraints in catalog order.</param>
/// <param name="Indexes">Standalone indexes.</param>
/// <param name="TriggerTexts">Full trigger definition texts.</param>
/// <param name="PartitionKeyExpressions">Range partition key expressions (with NULLS LAST suffixes applied).</param>
/// <param name="RangePartitions">Range partition entries.</param>
public sealed record Db2TableDdl(
    Db2SchemaTable Table,
    string OrganizeBy,
    string? Tablespace,
    string Compression,
    string? DistributeClause,
    Db2PrimaryKey? PrimaryKey,
    string? Remarks,
    IReadOnlyList<Db2ForeignKey> ForeignKeys,
    IReadOnlyList<Db2CheckConstraint> Checks,
    IReadOnlyList<Db2IndexInfo> Indexes,
    IReadOnlyList<string> TriggerTexts,
    IReadOnlyList<string> PartitionKeyExpressions,
    IReadOnlyList<Db2RangePartition> RangePartitions);

/// <summary>Details of one index (for standalone CREATE INDEX rendering).</summary>
/// <param name="Schema">Index schema.</param>
/// <param name="Name">Index name.</param>
/// <param name="TableSchema">Owning table schema.</param>
/// <param name="TableName">Owning table name.</param>
/// <param name="Unique">Whether the index is unique.</param>
/// <param name="Cluster">Whether it is a clustering index.</param>
/// <param name="Compress">Whether index compression is enabled.</param>
/// <param name="Columns">Indexed columns with optional DESC suffixes.</param>
public sealed record Db2IndexDdl(
    string Schema,
    string Name,
    string TableSchema,
    string TableName,
    bool Unique,
    bool Cluster,
    bool Compress,
    IReadOnlyList<string> Columns);

/// <summary>Alias target resolved from SYSCAT (table alias or sequence alias).</summary>
/// <param name="IsSequence">True for sequence aliases, false for table aliases.</param>
/// <param name="Schema">Target schema.</param>
/// <param name="Name">Target name.</param>
public sealed record Db2AliasTarget(bool IsSequence, string Schema, string Name);

/// <summary>One tablespace row.</summary>
/// <param name="Name">Tablespace name.</param>
/// <param name="Id">Tablespace id.</param>
/// <param name="Owner">Owner.</param>
/// <param name="Type">Management type code (<c>D</c>/<c>S</c>).</param>
/// <param name="PageSize">Page size in bytes.</param>
/// <param name="Remarks">Tablespace remarks.</param>
public sealed record Db2TablespaceInfo(
    string Name,
    int Id,
    string Owner,
    string Type,
    int PageSize,
    string Remarks);
