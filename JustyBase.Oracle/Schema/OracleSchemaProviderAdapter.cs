using JustyBase.Oracle.Abstractions;
using JustyBase.Oracle.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Oracle.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class OracleSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IOracleSchemaProviderAdapter"/>.</summary>
    public static IOracleSchemaProviderAdapter Default { get; } = new DefaultOracleSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        OracleSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultOracleSchemaProviderAdapter : IOracleSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        OracleSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (OracleObjectKind.Table or OracleObjectKind.View or OracleObjectKind.MaterializedView))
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
