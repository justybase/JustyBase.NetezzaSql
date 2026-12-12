using System.Data;
using System.Data.Common;
using JustyBase.DuckDb.Catalog;
using JustyBase.DuckDb.Models;

namespace JustyBase.DuckDb.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record DuckDbCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;
}

/// <summary>
/// Shared DuckDB catalog loader. Reads the <c>duckdb_*()</c> catalog functions over
/// any ADO.NET <see cref="DbConnection"/> (DuckDB.NET.Data, ODBC, test doubles) and
/// produces host-neutral <see cref="DuckDbSchemaSnapshot"/> values. The loader
/// performs no caching itself; pair it with <see cref="DuckDbSchemaCache"/>.
/// </summary>
public static class DuckDbSchemaLoader
{
    /// <summary>Loads the single current database (catalog) name.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var databases = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = DuckDbCatalogSql.CurrentDatabaseSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? name = ReadStringOrNull(reader, 0);
            if (!string.IsNullOrWhiteSpace(name))
                databases.Add(name);
        }

        return databases;
    }

    /// <summary>Loads the complete catalog for the connection's current database (objects, eager-or-deferred columns).</summary>
    public static async Task<DuckDbSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        DuckDbCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new DuckDbCatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        }

        return new DuckDbSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single table/view (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<DuckDbSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<DuckDbSchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = DuckDbCatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader));
        }

        return columns;
    }

    /// <summary>Server-rendered CREATE TABLE statement (duckdb_tables().sql), or null when not found.</summary>
    public static async Task<string?> LoadCreateTableSqlAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadSingleValueAsync(connection, DuckDbCatalogSql.CreateTableSql(schema, tableName), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Server-rendered CREATE VIEW statement (duckdb_views().sql is already a full CREATE VIEW), or null when not found.</summary>
    public static async Task<string?> LoadViewDefinitionAsync(
        DbConnection connection,
        string schema,
        string viewName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadSingleValueAsync(connection, DuckDbCatalogSql.ViewDefinitionSql(schema, viewName), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Server-rendered CREATE SEQUENCE statement (duckdb_sequences().sql), or null when not found.</summary>
    public static async Task<string?> LoadSequenceSqlAsync(
        DbConnection connection,
        string schema,
        string sequenceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadSingleValueAsync(connection, DuckDbCatalogSql.SequenceSql(schema, sequenceName), cancellationToken).ConfigureAwait(false);
    }

    private static bool IsColumnBearing(DuckDbObjectKind kind) =>
        kind is DuckDbObjectKind.Table or DuckDbObjectKind.View;

    private static async Task<List<DuckDbSchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<DuckDbSchemaTable>();
        await using var command = connection.CreateCommand();
        command.CommandText = DuckDbCatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = ReadStringOrNull(reader, 1) ?? string.Empty;
            if (name.Length == 0) continue;
            string schema = ReadStringOrNull(reader, 3) ?? "main";
            string type = ReadStringOrNull(reader, 4) ?? "BASE TABLE";
            var kind = MapKind(type);

            tables.Add(new DuckDbSchemaTable(
                name, schema, database, kind,
                IsView: kind == DuckDbObjectKind.View,
                Description: NullIfEmpty(ReadStringOrNull(reader, 2))));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<DuckDbSchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<DuckDbSchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = DuckDbCatalogSql.ColumnsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 6) ?? "main";
            string name = ReadStringOrNull(reader, 7) ?? string.Empty;
            if (name.Length == 0) continue;
            var key = (schema, name);
            if (!grouped.TryGetValue(key, out var list))
                grouped[key] = list = [];
            list.Add(ReadColumn(reader));
        }

        for (var i = 0; i < tables.Count; i++)
        {
            var table = tables[i];
            if (grouped.TryGetValue((table.Schema, table.Name), out var columns))
                tables[i] = table with { Columns = columns };
        }
    }

    private static async Task<string?> ReadSingleValueAsync(
        DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return ReadStringOrNull(reader, 0);
        return null;
    }

    private static DuckDbSchemaColumn ReadColumn(DbDataReader reader) => new(
        ReadStringOrNull(reader, 1) ?? string.Empty,
        DataType: ReadStringOrNull(reader, 3),
        Nullable: !ReadBool(reader, 4),
        IsPrimaryKey: reader.FieldCount > 8 && ReadBool(reader, 8),
        DefaultValue: ReadStringOrNull(reader, 5),
        Description: NullIfEmpty(ReadStringOrNull(reader, 2)));

    private static DuckDbObjectKind MapKind(string type) => type.Trim() switch
    {
        "BASE TABLE" or "TABLE" => DuckDbObjectKind.Table,
        "VIEW" => DuckDbObjectKind.View,
        "SEQUENCE" => DuckDbObjectKind.Sequence,
        _ => DuckDbObjectKind.Other,
    };

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? ReadStringOrNull(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal));

    private static bool ReadBool(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return false;
        return reader.GetValue(ordinal) switch
        {
            bool b => b,
            byte v => v != 0,
            int v => v != 0,
            long v => v != 0,
            string s => bool.TryParse(s, out var parsed) ? parsed : s is "1" or "Y" or "y" or "YES" or "true",
            var v => Convert.ToBoolean(v),
        };
    }

    private static async Task EnsureOpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
