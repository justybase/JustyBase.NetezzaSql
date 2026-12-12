using JustyBase.MsSql.Abstractions;
using JustyBase.MsSql.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.MsSql.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class MsSqlSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IMsSqlSchemaProviderAdapter"/>.</summary>
    public static IMsSqlSchemaProviderAdapter Default { get; } = new DefaultMsSqlSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        MsSqlSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultMsSqlSchemaProviderAdapter : IMsSqlSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        MsSqlSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (MsSqlObjectKind.Table or MsSqlObjectKind.View))
                continue;

            var columns = table.Columns?.Select(column => new ColumnInfo(
                column.Name,
                DataType: column.DataType,
                Description: column.DefaultValue is null
                    ? null
                    : $"DEFAULT {column.DefaultValue}")).ToArray() ?? [];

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
