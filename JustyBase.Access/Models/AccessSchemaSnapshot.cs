namespace JustyBase.Access.Models;

/// <summary>Catalog object kind exposed by Access schema collections.</summary>
public enum AccessObjectKind
{
    Table,
    View,
    Other
}

/// <summary>The synthetic schema name hosts use to group Access objects (Access has no schemas).</summary>
public static class AccessSchemaNames
{
    public const string Main = "MAIN";
}

/// <summary>
/// Immutable Microsoft Access metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All table/view objects in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record AccessSchemaSnapshot(
    IReadOnlyList<AccessSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static AccessSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single Access table or saved query (view).</summary>
/// <param name="Name">Object name.</param>
/// <param name="Database">Owning database file path, if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a saved query.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="Sql">Saved-query SQL for views, when loaded.</param>
public sealed record AccessSchemaTable(
    string Name,
    string? Database = null,
    AccessObjectKind Kind = AccessObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<AccessSchemaColumn>? Columns = null,
    string? Sql = null);

/// <summary>Metadata for a single Access column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Declared type string (e.g. <c>TEXT(50)</c>, <c>LONG</c>, <c>DATETIME</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="DefaultValue">Optional default value expression.</param>
public sealed record AccessSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null);
