namespace JustyBase.Core.DataCopy;

/// <summary>One mapped column of a data copy: source identity plus the resolved target name/type.</summary>
public sealed record DataCopyColumn(string SourceName, string TargetName, string SourceType, string TargetType, bool Nullable);

/// <summary>A column as described by a source reader or a catalog snapshot (host-neutral shape).</summary>
public sealed record DataCopySourceColumn(int Index, string Name, string TypeName, bool? Nullable);

/// <summary>Explicit per-column mapping supplied by a host UI (desktop data-copy dialog shape).</summary>
public sealed record DataCopyColumnMapping(int SourceIndex, string? TargetName, string? Conversion, string? TargetTypeOverride);

/// <summary>Resolved mapping triple handed to <see cref="DataCopyEngine.CopyAsync"/>'s aligned lists.</summary>
public sealed record DataCopyResolvedMapping(
    IReadOnlyList<DataCopyColumn> Columns,
    IReadOnlyList<int> SourceOrdinals,
    IReadOnlyList<string?> Conversions);
