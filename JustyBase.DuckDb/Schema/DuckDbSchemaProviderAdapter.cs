using JustyBase.DuckDb.Abstractions;
using JustyBase.DuckDb.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.DuckDb.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class DuckDbSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IDuckDbSchemaProviderAdapter"/>.</summary>
    public static IDuckDbSchemaProviderAdapter Default { get; } = new DefaultDuckDbSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        DuckDbSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultDuckDbSchemaProviderAdapter : IDuckDbSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        DuckDbSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (DuckDbObjectKind.Table or DuckDbObjectKind.View))
                continue;

            var columns = table.Columns?.Select(column => new ColumnInfo(
                column.Name,
                DataType: column.DataType,
                Description: column.Description ?? (column.DefaultValue is null
                    ? null
                    : $"DEFAULT {column.DefaultValue}"))).ToArray() ?? [];

            provider.AddTable(new TableInfo(
                table.Name,
                table.Schema,
                table.Database,
                Columns: columns,
                IsView: table.IsView));
        }

        provider.BumpMetadataEpoch();
    }
}
