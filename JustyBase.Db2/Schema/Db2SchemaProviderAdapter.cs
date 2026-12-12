using JustyBase.Db2.Abstractions;
using JustyBase.Db2.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Db2.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class Db2SchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IDb2SchemaProviderAdapter"/>.</summary>
    public static IDb2SchemaProviderAdapter Default { get; } = new DefaultDb2SchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        Db2SchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultDb2SchemaProviderAdapter : IDb2SchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        Db2SchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (Db2ObjectKind.Table or Db2ObjectKind.View))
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
