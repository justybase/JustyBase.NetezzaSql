namespace JustyBase.DuckDb.Models;

/// <summary>Catalog object kind reported by the DuckDB catalog queries.</summary>
public enum DuckDbObjectKind
{
    Table,
    View,
    Sequence,
    Other
}

/// <summary>
/// Immutable DuckDB metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All catalog objects (tables, views, sequences) in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record DuckDbSchemaSnapshot(
    IReadOnlyList<DuckDbSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static DuckDbSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single DuckDB catalog object.</summary>
/// <param name="Name">Object name.</param>
/// <param name="Schema">Owning schema (default <c>main</c>).</param>
/// <param name="Database">Owning database (catalog name), if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="Sql">Server-rendered CREATE statement for the object, when loaded.</param>
/// <param name="Description">Catalog comment of the object.</param>
public sealed record DuckDbSchemaTable(
    string Name,
    string Schema = "main",
    string? Database = null,
    DuckDbObjectKind Kind = DuckDbObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<DuckDbSchemaColumn>? Columns = null,
    string? Sql = null,
    string? Description = null);

/// <summary>Metadata for a single DuckDB column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Declared type string (e.g. <c>INTEGER</c>, <c>VARCHAR</c>, <c>DECIMAL(18,2)</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="DefaultValue">Optional default expression.</param>
/// <param name="Description">Catalog column comment, when present.</param>
public sealed record DuckDbSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null,
    string? Description = null);
