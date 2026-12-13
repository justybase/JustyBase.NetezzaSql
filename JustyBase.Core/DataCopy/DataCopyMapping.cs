namespace JustyBase.Core.DataCopy;

/// <summary>Pure column-mapping resolution shared by the hosts' data-copy flows.</summary>
public static class DataCopyMapping
{
    /// <summary>
    /// Maps source columns onto an existing target table by (case-insensitive) name.
    /// When the target does not exist the source columns map onto themselves.
    /// Unmatched source columns are skipped with a warning appended to <paramref name="warnings"/>.
    /// </summary>
    public static IReadOnlyList<DataCopyColumn> MapColumnsByName(
        IReadOnlyList<DataCopySourceColumn> sourceColumns,
        IReadOnlyList<DataCopySourceColumn> targetColumns,
        bool targetExists,
        List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(sourceColumns);
        ArgumentNullException.ThrowIfNull(targetColumns);

        if (!targetExists)
        {
            return sourceColumns
                .Select(column => new DataCopyColumn(column.Name, column.Name, column.TypeName, column.TypeName, column.Nullable ?? true))
                .ToArray();
        }

        var mapped = new List<DataCopyColumn>();
        foreach (var sourceColumn in sourceColumns)
        {
            var target = targetColumns.FirstOrDefault(
                column => string.Equals(column.Name, sourceColumn.Name, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                warnings?.Add($"Source column {sourceColumn.Name} has no target column with the same name and will be skipped.");
                continue;
            }

            mapped.Add(new DataCopyColumn(
                sourceColumn.Name,
                target.Name,
                sourceColumn.TypeName,
                target.TypeName,
                sourceColumn.Nullable ?? true));
        }

        return mapped;
    }

    /// <summary>Automatic (identity) mappings for every source column, as the desktop dialog defaults to.</summary>
    public static IReadOnlyList<DataCopyColumnMapping> AutomaticMappings(IReadOnlyList<DataCopySourceColumn> sourceColumns)
    {
        ArgumentNullException.ThrowIfNull(sourceColumns);
        return sourceColumns
            .Select(column => new DataCopyColumnMapping(column.Index, column.Name, "automatic", null))
            .ToArray();
    }

    /// <summary>
    /// Resolves explicit UI mappings against the described source columns.
    /// Target type is the UI override, else the source type (empty source types
    /// fall back to VARCHAR(255), matching the desktop dialog behavior).
    /// </summary>
    public static DataCopyResolvedMapping ResolveMappings(
        IReadOnlyList<DataCopySourceColumn> sourceColumns,
        IReadOnlyList<DataCopyColumnMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(sourceColumns);
        ArgumentNullException.ThrowIfNull(mappings);
        if (mappings.Count == 0)
        {
            throw new ArgumentException("No columns mapped for the new table.", nameof(mappings));
        }

        var columns = new List<DataCopyColumn>(mappings.Count);
        var ordinals = new List<int>(mappings.Count);
        var conversions = new List<string?>(mappings.Count);
        foreach (var mapping in mappings)
        {
            var source = sourceColumns.FirstOrDefault(c => c.Index == mapping.SourceIndex)
                ?? throw new ArgumentException($"Source column {mapping.SourceIndex} does not exist.");
            string type = mapping.TargetTypeOverride ?? source.TypeName;
            if (string.IsNullOrWhiteSpace(type)) type = "VARCHAR(255)";
            columns.Add(new DataCopyColumn(
                source.Name,
                mapping.TargetName ?? source.Name,
                source.TypeName,
                type,
                source.Nullable ?? true));
            ordinals.Add(mapping.SourceIndex);
            conversions.Add(mapping.Conversion);
        }

        return new DataCopyResolvedMapping(columns, ordinals, conversions);
    }

    /// <summary>Source ordinals for name-mapped columns, resolved against a live reader's field names (-1 when absent).</summary>
    public static int[] FindSourceOrdinals(System.Data.Common.DbDataReader reader, IReadOnlyList<DataCopyColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(columns);
        var ordinals = new int[columns.Count];
        for (var c = 0; c < columns.Count; c++)
        {
            ordinals[c] = -1;
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (string.Equals(reader.GetName(i), columns[c].SourceName, StringComparison.OrdinalIgnoreCase))
                {
                    ordinals[c] = i;
                    break;
                }
            }
        }
        return ordinals;
    }
}
