using JustyBase.MySql.Abstractions;
using JustyBase.MySql.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.MySql.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class MySqlSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IMySqlSchemaProviderAdapter"/>.</summary>
    public static IMySqlSchemaProviderAdapter Default { get; } = new DefaultMySqlSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        MySqlSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultMySqlSchemaProviderAdapter : IMySqlSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        MySqlSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (MySqlObjectKind.Table or MySqlObjectKind.View))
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
