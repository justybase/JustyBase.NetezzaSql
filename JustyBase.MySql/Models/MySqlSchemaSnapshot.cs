namespace JustyBase.MySql.Models;

/// <summary>Catalog object kind reported by the MySQL catalog queries.</summary>
public enum MySqlObjectKind
{
    Table,
    View,
    Procedure,
    Function,
    Index,
    Trigger,
    Other
}

/// <summary>
/// Immutable MySQL metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// In MySQL a "schema" is a database; <c>Schema</c> fields carry the schema
/// (database) name of each object.
/// </summary>
/// <param name="Tables">All catalog objects (tables, views, routines, indexes, triggers) in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record MySqlSchemaSnapshot(
    IReadOnlyList<MySqlSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static MySqlSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single MySQL catalog object.</summary>
/// <param name="Name">Object name.</param>
/// <param name="Schema">Owning schema (database) name.</param>
/// <param name="Database">Owning database (same value as <paramref name="Schema"/> in MySQL, when known).</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for indexes and triggers, when known.</param>
/// <param name="Sql">Original definition text (views/routines), when loaded.</param>
/// <param name="Description">Catalog comment (<c>TABLE_COMMENT</c> / <c>ROUTINE_COMMENT</c>) of the object.</param>
/// <param name="Signature">Full signature for routines (<c>name(params)</c>) where applicable.</param>
public sealed record MySqlSchemaTable(
    string Name,
    string Schema = "",
    string? Database = null,
    MySqlObjectKind Kind = MySqlObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<MySqlSchemaColumn>? Columns = null,
    string? ParentTable = null,
    string? Sql = null,
    string? Description = null,
    string? Signature = null);

/// <summary>Metadata for a single MySQL column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Full declared type string (<c>COLUMN_TYPE</c>, e.g. <c>varchar(50)</c>, <c>int(11) unsigned</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key (<c>COLUMN_KEY = 'PRI'</c>).</param>
/// <param name="DefaultValue">Optional default value.</param>
/// <param name="Description">Catalog column comment, when present.</param>
/// <param name="Extra">Column extras from <c>COLUMN_EXTRA</c> (e.g. <c>auto_increment</c>, <c>on update CURRENT_TIMESTAMP</c>).</param>
public sealed record MySqlSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    string? DefaultValue = null,
    string? Description = null,
    string? Extra = null);
