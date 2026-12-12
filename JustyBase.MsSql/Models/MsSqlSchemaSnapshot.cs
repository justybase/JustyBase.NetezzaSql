namespace JustyBase.MsSql.Models;

/// <summary>Catalog object kind reported by <c>sys.objects.type</c>.</summary>
public enum MsSqlObjectKind
{
    Table,
    View,
    Procedure,
    Function,
    Trigger,
    Index,
    Sequence,
    Other
}

/// <summary>
/// Immutable SQL Server metadata passed from a host-specific cache to SQL authoring.
/// It deliberately contains no ADO.NET, UI, or application-cache types.
/// </summary>
/// <param name="Tables">All catalog objects (tables, views, procedures, functions, triggers, indexes, sequences) in the snapshot.</param>
/// <param name="Version">Monotonically increasing version number for cache invalidation.</param>
/// <param name="IsPartial"><see langword="true"/> when loading was cancelled or one database failed and the snapshot is incomplete.</param>
/// <param name="LoadedAt">Moment the snapshot was produced (cache freshness bookkeeping).</param>
public sealed record MsSqlSchemaSnapshot(
    IReadOnlyList<MsSqlSchemaTable> Tables,
    long Version = 0,
    bool IsPartial = false,
    DateTimeOffset LoadedAt = default)
{
    /// <summary>A static empty snapshot singleton.</summary>
    public static MsSqlSchemaSnapshot Empty { get; } = new([], Version: 0);
}

/// <summary>Metadata for a single SQL Server catalog object.</summary>
/// <param name="Name">Object name.</param>
/// <param name="Schema">Owning schema (default <c>dbo</c>).</param>
/// <param name="Database">Owning database, if known.</param>
/// <param name="Kind">Catalog object kind.</param>
/// <param name="IsView"><see langword="true"/> when this object is a view.</param>
/// <param name="Columns">Column definitions; <see langword="null"/> when unknown.</param>
/// <param name="ParentTable">Owning table for indexes and triggers, when known.</param>
/// <param name="Sql">Original definition text (views/routines), when loaded.</param>
public sealed record MsSqlSchemaTable(
    string Name,
    string Schema = "dbo",
    string? Database = null,
    MsSqlObjectKind Kind = MsSqlObjectKind.Table,
    bool IsView = false,
    IReadOnlyList<MsSqlSchemaColumn>? Columns = null,
    string? ParentTable = null,
    string? Sql = null);

/// <summary>Metadata for a single SQL Server column.</summary>
/// <param name="Name">Column name.</param>
/// <param name="DataType">Full declared type string (e.g. <c>NVARCHAR(100)</c>, <c>DECIMAL(18,2)</c>).</param>
/// <param name="Nullable"><see langword="true"/> when the column allows <see langword="null"/>.</param>
/// <param name="IsPrimaryKey"><see langword="true"/> when the column is part of the primary key.</param>
/// <param name="IsIdentity"><see langword="true"/> when the column is an IDENTITY column.</param>
/// <param name="IdentitySeed">IDENTITY seed value, when known.</param>
/// <param name="IdentityIncrement">IDENTITY increment value, when known.</param>
/// <param name="DefaultValue">Optional default constraint definition (e.g. <c>((0))</c>).</param>
public sealed record MsSqlSchemaColumn(
    string Name,
    string? DataType = null,
    bool Nullable = true,
    bool IsPrimaryKey = false,
    bool IsIdentity = false,
    long IdentitySeed = 1,
    long IdentityIncrement = 1,
    string? DefaultValue = null);
