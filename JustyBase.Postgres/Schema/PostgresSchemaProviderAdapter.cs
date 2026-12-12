using JustyBase.Postgres.Abstractions;
using JustyBase.Postgres.Models;
using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Postgres.Schema;

/// <summary>Loads a neutral metadata snapshot into the parser's schema provider.</summary>
public static class PostgresSchemaProviderAdapter
{
    /// <summary>Default singleton instance that implements <see cref="IPostgresSchemaProviderAdapter"/>.</summary>
    public static IPostgresSchemaProviderAdapter Default { get; } = new DefaultPostgresSchemaProviderAdapter();

    /// <summary>Applies the snapshot to the given <paramref name="provider"/>.</summary>
    public static void Apply(
        InMemorySchemaProvider provider,
        PostgresSchemaSnapshot snapshot,
        bool clear = true)
        => Default.Apply(provider, snapshot, clear);
}

internal sealed class DefaultPostgresSchemaProviderAdapter : IPostgresSchemaProviderAdapter
{
    public void Apply(
        InMemorySchemaProvider provider,
        PostgresSchemaSnapshot snapshot,
        bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (clear)
            provider.Clear();

        foreach (var table in snapshot.Tables)
        {
            if (table.Kind is not (PostgresObjectKind.Table or PostgresObjectKind.View
                or PostgresObjectKind.MaterializedView or PostgresObjectKind.Partition))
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
