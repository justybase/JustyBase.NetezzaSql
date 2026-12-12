using System.Data;
using System.Data.Common;
using JustyBase.MySql.Catalog;
using JustyBase.MySql.Models;

namespace JustyBase.MySql.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record MySqlCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;
}

/// <summary>
/// Shared MySQL catalog loader. Reads <c>information_schema</c> over any ADO.NET
/// <see cref="DbConnection"/> (MySqlConnector, MySql.Data, ODBC, test doubles) and
/// produces host-neutral <see cref="MySqlSchemaSnapshot"/> values. The loader performs
/// no caching itself; pair it with <see cref="MySqlSchemaCache"/>.
/// </summary>
public static class MySqlSchemaLoader
{
    /// <summary>Lists all schemas (databases) on the server.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var databases = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.DatabasesSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? name = ReadStringOrNull(reader, 0);
            if (!string.IsNullOrWhiteSpace(name))
                databases.Add(name);
        }

        return databases;
    }

    /// <summary>Loads the complete catalog (objects, eager-or-deferred columns).</summary>
    public static async Task<MySqlSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        MySqlCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new MySqlCatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        }

        return new MySqlSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single table/view (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<MySqlSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<MySqlSchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader));
        }

        return columns;
    }

    /// <summary>
    /// Server-rendered CREATE TABLE statement (<c>SHOW CREATE TABLE</c>, second column),
    /// or <see langword="null"/> when the table does not exist.
    /// </summary>
    public static async Task<string?> LoadCreateTableSqlAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.ShowCreateTableSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.FieldCount > 1)
        {
            return ReadStringOrNull(reader, 1);
        }

        return null;
    }

    /// <summary>Loads the definition of a view; null when it does not exist.</summary>
    public static async Task<(string? Definition, bool IsMaterializedView)> LoadViewDefinitionAsync(
        DbConnection connection,
        string schema,
        string viewName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.ViewDefinitionSql(schema, viewName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (ReadStringOrNull(reader, 0), false);
        }

        return (null, false);
    }

    /// <summary>Loads the definition (ROUTINE_DEFINITION body) of a procedure/function by name in a schema; null when not found.</summary>
    public static async Task<string?> LoadRoutineDefinitionAsync(
        DbConnection connection,
        string schema,
        string routineName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.RoutinesSql(routineName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(ReadStringOrNull(reader, 0), schema, StringComparison.OrdinalIgnoreCase))
                return ReadStringOrNull(reader, 1);
        }

        return null;
    }

    private static bool IsColumnBearing(MySqlObjectKind kind) =>
        kind is MySqlObjectKind.Table or MySqlObjectKind.View;

    private static async Task<List<MySqlSchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<MySqlSchemaTable>();
        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = ReadStringOrNull(reader, 1) ?? string.Empty;
            if (name.Length == 0) continue;
            string schema = ReadStringOrNull(reader, 3) ?? string.Empty;
            string type = ReadStringOrNull(reader, 4) ?? "BASE TABLE";
            var kind = MapKind(type);
            string? signature = reader.FieldCount > 8 ? ReadStringOrNull(reader, 8) : null;
            string? parent = ReadStringOrNull(reader, 7);

            tables.Add(new MySqlSchemaTable(
                name, schema, schema.Length > 0 ? schema : database, kind,
                IsView: kind == MySqlObjectKind.View,
                ParentTable: kind is MySqlObjectKind.Index or MySqlObjectKind.Trigger ? parent : null,
                Description: NullIfEmpty(ReadStringOrNull(reader, 2)),
                Signature: signature));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<MySqlSchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<MySqlSchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = MySqlCatalogSql.ColumnsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 6) ?? string.Empty;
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

    private static MySqlSchemaColumn ReadColumn(DbDataReader reader) => new(
        ReadStringOrNull(reader, 1) ?? string.Empty,
        DataType: ReadStringOrNull(reader, 3),
        Nullable: !ReadBool(reader, 4),
        IsPrimaryKey: reader.FieldCount > 8 && ReadBool(reader, 8),
        DefaultValue: ReadStringOrNull(reader, 5),
        Description: NullIfEmpty(ReadStringOrNull(reader, 2)),
        Extra: reader.FieldCount > 9 ? NullIfEmpty(ReadStringOrNull(reader, 9)) : null);

    private static MySqlObjectKind MapKind(string type) => type.Trim() switch
    {
        "BASE TABLE" or "TABLE" => MySqlObjectKind.Table,
        "VIEW" => MySqlObjectKind.View,
        "PROCEDURE" => MySqlObjectKind.Procedure,
        "FUNCTION" => MySqlObjectKind.Function,
        "INDEX" => MySqlObjectKind.Index,
        "TRIGGER" => MySqlObjectKind.Trigger,
        _ => MySqlObjectKind.Other,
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
            string s => bool.TryParse(s, out var parsed) ? parsed : s is "1" or "Y" or "y" or "YES",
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
