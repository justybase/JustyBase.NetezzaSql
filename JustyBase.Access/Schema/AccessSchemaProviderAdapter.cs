using JustyBase.Access.Abstractions;
using JustyBase.Access.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Access.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class AccessSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IAccessSchemaProviderAdapter"/>.</summary>
    public static IAccessSchemaProviderAdapter Default { get; } = new DefaultAccessSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        AccessSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultAccessSchemaProviderAdapter : IAccessSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        AccessSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (AccessObjectKind.Table or AccessObjectKind.View))
                continue;

            var columns = table.Columns?.Select(column => new ColumnInfo(
                column.Name,
                DataType: column.DataType,
                Description: column.DefaultValue is null
                    ? null
                    : $"DEFAULT {column.DefaultValue}")).ToArray() ?? [];

            provider.AddTable(new TableInfo(
                table.Name,
                AccessSchemaNames.Main,
                table.Database,
                Columns: columns,
                IsView: table.IsView));
        }

        provider.BumpMetadataEpoch();
    }
}
