namespace JustyBase.Postgres.Models;

/// <summary>Catalog object kind reported by the PostgreSQL catalog queries.</summary>
public enum PostgresObjectKind
{
    Table,
    View,
    MaterializedView,
    Partition,
    Procedure,
    Function,
    Sequence,
    Index,
    Trigger,
    Type,
    Extension,
    Other
}

/// <summary>
/// Immutable PostgreSQL metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All catalog objects (tables, views, routines, sequences, indexes, triggers, partitions, enum types, extensions) in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record PostgresSchemaSnapshot(
    IReadOnlyList<PostgresSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static PostgresSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single PostgreSQL catalog object.</summary>
/// <param name="Name">Object name (base name for routines; see <paramref name="Signature"/>).</param>
/// <param name="Schema">Owning schema (default <c>public</c>).</param>
/// <param name="Database">Owning database, if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view or materialized view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for indexes, triggers and partitions, when known.</param>
/// <param name="Sql">Original definition text (views/routines), when loaded.</param>
/// <param name="Description">Catalog comment (<c>obj_description</c>) of the object.</param>
/// <param name="Owner">Object owner role name.</param>
/// <param name="Signature">Full signature for routines (<c>name(argtypes)</c>) and index definitions where applicable.</param>
public sealed record PostgresSchemaTable(
    string Name,
    string Schema = "public",
    string? Database = null,
    PostgresObjectKind Kind = PostgresObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<PostgresSchemaColumn>? Columns = null,
    string? ParentTable = null,
    string? Sql = null,
    string? Description = null,
    string? Owner = null,
    string? Signature = null);

/// <summary>Metadata for a single PostgreSQL column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Full declared type string (e.g. <c>character varying(50)</c>, <c>numeric(18,2)</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="DefaultValue">Optional default expression.</param>
/// <param name="Description">Catalog column comment, when present.</param>
/// <param name="CollationSchema">Collation schema, when a non-default collation applies.</param>
/// <param name="CollationName">Collation name, when a non-default collation applies.</param>
public sealed record PostgresSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null,
    string? Description = null,
    string? CollationSchema = null,
    string? CollationName = null);

/// <summary>A named table constraint with its rendered definition (<c>pg_get_constraintdef</c>).</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="Definition">Rendered definition, e.g. <c>PRIMARY KEY (id)</c> or <c>FOREIGN KEY (a) REFERENCES ...</c>.</param>
/// <param name="Kind">Single-letter constraint kind (<c>p</c>/<c>u</c>/<c>f</c>/<c>x</c>/<c>c</c>).</param>
public sealed record PostgresConstraintDefinition(string Name, string Definition, string Kind);

/// <summary>
/// Everything needed to render a faithful PostgreSQL <c>CREATE TABLE</c>: the table
/// model (columns), inline constraints, and the follow-up index/trigger/partition
/// statements in execution order.
/// </summary>
/// <param name="Table">Table model with columns.</param>
/// <param name="Constraints">Inline constraints in pg_get_constraintdef order.</param>
/// <param name="IndexDdls">Standalone index definitions (<c>pg_get_indexdef</c>), without trailing semicolons.</param>
/// <param name="TriggerDdls">Standalone trigger definitions (<c>pg_get_triggerdef</c>), without trailing semicolons.</param>
/// <param name="PartitionBy">Partition key clause (<c>pg_get_partkeydef</c>), when the table is partitioned.</param>
/// <param name="PartitionChildDdls">Child-partition <c>CREATE TABLE ... PARTITION OF ...</c> statements.</param>
public sealed record PostgresTableDdl(
    PostgresSchemaTable Table,
    IReadOnlyList<PostgresConstraintDefinition> Constraints,
    IReadOnlyList<string> IndexDdls,
    IReadOnlyList<string> TriggerDdls,
    string? PartitionBy,
    IReadOnlyList<string> PartitionChildDdls);
