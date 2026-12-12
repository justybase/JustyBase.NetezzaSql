using System.Data;
using System.Data.Common;
using System.Globalization;
using JustyBase.Access.Models;

namespace JustyBase.Access.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record AccessCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;

    /// <summary>Include system tables (<c>MSys*</c>) when the provider exposes them.</summary>
    public bool IncludeSystemObjects { get; init; }
}

/// <summary>
/// Shared Microsoft Access catalog loader. Reads the ADO.NET schema collections
/// (<c>Tables</c>, <c>Columns</c>, <c>PrimaryKeys</c>, <c>Views</c>) of any Access
/// <see cref="DbConnection"/> (UCanAccess-CSharp, OleDb/Jet, test doubles) and
/// produces host-neutral <see cref="AccessSchemaSnapshot"/> values. The loader
/// performs no caching itself; pair it with <see cref="AccessSchemaCache"/>.
/// </summary>
public static class AccessSchemaLoader
{
    /// <summary>The single database of an Access connection is its file.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return [connection.Database];
    }

    /// <summary>Loads the complete catalog for one Access database file (objects, eager-or-deferred columns, view SQL).</summary>
    public static async Task<AccessSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        AccessCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new AccessCatalogLoadOptions();
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return LoadCatalogCore(connection, database, options);
    }

    /// <summary>Synchronous catalog load for hosts with sync schema pipelines (Avalonia plugin base).</summary>
    public static AccessSchemaSnapshot LoadCatalog(
        DbConnection connection,
        string database,
        AccessCatalogLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new AccessCatalogLoadOptions();
        if (connection.State != ConnectionState.Open)
            connection.Open();
        return LoadCatalogCore(connection, database, options);
    }

    /// <summary>Loads columns for a single table (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<AccessSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return HydrateColumnsCore(connection, tableName);
    }

    /// <summary>Saved-query definitions by name (best effort; empty when the provider lacks the Views collection).</summary>
    public static IReadOnlyDictionary<string, string> LoadViewDefinitions(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return LoadViewDefinitionsCore(connection);
    }

    private static AccessSchemaSnapshot LoadCatalogCore(
        DbConnection connection, string database, AccessCatalogLoadOptions options)
    {
        var tables = LoadObjectsCore(connection, database, options);

        bool deferColumns = tables.Count(t => t.Columns is null && t.Kind is AccessObjectKind.Table) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            var grouped = LoadColumnsCore(connection);
            var primaryKeys = LoadPrimaryKeysCore(connection);
            for (var i = 0; i < tables.Count; i++)
            {
                var table = tables[i];
                if (table.Kind != AccessObjectKind.Table) continue;
                if (grouped.TryGetValue(table.Name, out var columns))
                {
                    primaryKeys.TryGetValue(table.Name, out var pkColumns);
                    tables[i] = table with { Columns = ApplyPrimaryKeys(columns, pkColumns) };
                }
            }
        }
        else
        {
            var primaryKeys = LoadPrimaryKeysCore(connection);
            for (var i = 0; i < tables.Count; i++)
            {
                var table = tables[i];
                if (table.Kind == AccessObjectKind.Table && table.Columns is { } existing &&
                    primaryKeys.TryGetValue(table.Name, out var pkColumns))
                {
                    tables[i] = table with { Columns = ApplyPrimaryKeys(existing, pkColumns) };
                }
            }
        }

        var viewDefinitions = LoadViewDefinitionsCore(connection);
        for (var i = 0; i < tables.Count; i++)
        {
            var table = tables[i];
            if (table.IsView && viewDefinitions.TryGetValue(table.Name, out var sql))
                tables[i] = table with { Sql = sql };
        }

        return new AccessSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    private static List<AccessSchemaTable> LoadObjectsCore(
        DbConnection connection, string database, AccessCatalogLoadOptions options)
    {
        var tables = new List<AccessSchemaTable>();
        using var schema = connection.GetSchema("Tables", Array.Empty<string>());
        foreach (DataRow row in schema.Rows)
        {
            string? name = ReadString(row, "TABLE_NAME");
            if (string.IsNullOrWhiteSpace(name)) continue;
            string type = ReadString(row, "TABLE_TYPE") ?? "TABLE";
            if (!options.IncludeSystemObjects &&
                type.Equals("SYSTEM TABLE", StringComparison.OrdinalIgnoreCase))
                continue;
            bool isView = type.Equals("VIEW", StringComparison.OrdinalIgnoreCase);
            tables.Add(new AccessSchemaTable(
                name, database,
                isView ? AccessObjectKind.View : AccessObjectKind.Table,
                IsView: isView));
        }

        return tables;
    }

    private static Dictionary<string, List<AccessSchemaColumn>> LoadColumnsCore(DbConnection connection)
    {
        var grouped = new Dictionary<string, List<AccessSchemaColumn>>(StringComparer.OrdinalIgnoreCase);
        using var schema = connection.GetSchema("Columns", Array.Empty<string>());
        foreach (var group in schema.Rows.Cast<DataRow>()
                     .Select(row => (Row: row, Name: ReadString(row, "TABLE_NAME")))
                     .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                     .GroupBy(item => item.Name!, StringComparer.OrdinalIgnoreCase))
        {
            var result = new List<AccessSchemaColumn>();
            foreach (var item in group.OrderBy(item => ReadInt32(item.Row, "ORDINAL_POSITION")))
            {
                DataRow row = item.Row;
                string columnName = ReadString(row, "COLUMN_NAME") ?? "COLUMN";
                string typeName = ComposeTypeName(row);
                bool notNull = string.Equals(ReadString(row, "IS_NULLABLE"), "NO", StringComparison.OrdinalIgnoreCase);
                result.Add(new AccessSchemaColumn(
                    columnName, typeName, Nullable: !notNull,
                    DefaultValue: ReadString(row, "COLUMN_DEFAULT")));
            }

            grouped[group.Key] = result;
        }

        return grouped;
    }

    private static IReadOnlyList<AccessSchemaColumn> HydrateColumnsCore(DbConnection connection, string tableName)
    {
        var grouped = LoadColumnsCore(connection);
        grouped.TryGetValue(tableName, out var columns);
        var primaryKeys = LoadPrimaryKeysCore(connection);
        primaryKeys.TryGetValue(tableName, out var pkColumns);
        return ApplyPrimaryKeys(columns ?? [], pkColumns);
    }

    private static Dictionary<string, HashSet<string>> LoadPrimaryKeysCore(DbConnection connection)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var schema = connection.GetSchema("PrimaryKeys", Array.Empty<string>());
            foreach (DataRow row in schema.Rows)
            {
                string? table = ReadString(row, "TABLE_NAME");
                string? column = ReadString(row, "COLUMN_NAME");
                if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(column)) continue;
                if (!result.TryGetValue(table, out var set))
                    result[table] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(column);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Provider without a PrimaryKeys collection: PK flags stay unset.
        }

        return result;
    }

    private static Dictionary<string, string> LoadViewDefinitionsCore(DbConnection connection)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var schema = connection.GetSchema("Views", Array.Empty<string>());
            foreach (DataRow row in schema.Rows)
            {
                string? name = ReadString(row, "TABLE_NAME");
                string? definition = ReadString(row, "VIEW_DEFINITION");
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(definition))
                    result[name] = definition;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Provider without a Views collection: view SQL stays unknown.
        }

        return result;
    }

    private static IReadOnlyList<AccessSchemaColumn> ApplyPrimaryKeys(
        IReadOnlyList<AccessSchemaColumn> columns, HashSet<string>? primaryKeyColumns) =>
        primaryKeyColumns is null or { Count: 0 }
            ? columns
            : columns.Select(c => primaryKeyColumns.Contains(c.Name) ? c with { IsPrimaryKey = true } : c).ToList();

    private static string ComposeTypeName(DataRow row)
    {
        string typeName = ReadString(row, "DATA_TYPE_NAME")
            ?? ReadString(row, "DATA_TYPE")
            ?? "TEXT";
        var upper = typeName.ToUpperInvariant();
        if (upper is "TEXT" or "SHORT_TEXT" or "SHORT TEXT")
        {
            var length = ReadInt32(row, "CHARACTER_MAXIMUM_LENGTH");
            return length > 0 ? $"TEXT({length})" : "TEXT(255)";
        }

        return typeName;
    }

    private static string? ReadString(DataRow row, string columnName)
    {
        if (!row.Table.Columns.Contains(columnName) || row[columnName] is DBNull)
            return null;
        string value = Convert.ToString(row[columnName], CultureInfo.InvariantCulture) ?? string.Empty;
        return value.Length == 0 ? null : value;
    }

    private static int ReadInt32(DataRow row, string columnName)
    {
        if (!row.Table.Columns.Contains(columnName) || row[columnName] is DBNull)
            return 0;
        return Convert.ToInt32(row[columnName], CultureInfo.InvariantCulture);
    }

    private static async Task EnsureOpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
