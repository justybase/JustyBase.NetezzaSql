using System.Data;
using System.Data.Common;
using JustyBase.Postgres.Catalog;
using JustyBase.Postgres.Models;

namespace JustyBase.Postgres.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record PostgresCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;
}

/// <summary>
/// Shared PostgreSQL catalog loader. Reads <c>pg_catalog</c>/<c>information_schema</c>
/// over any ADO.NET <see cref="DbConnection"/> (Npgsql, ODBC, test doubles) and
/// produces host-neutral <see cref="PostgresSchemaSnapshot"/> values. The loader
/// performs no caching itself; pair it with <see cref="PostgresSchemaCache"/>.
/// </summary>
public static class PostgresSchemaLoader
{
    /// <summary>Lists all connectable, non-template databases.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var databases = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.DatabasesSql;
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
    public static async Task<PostgresSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        PostgresCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new PostgresCatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        }

        return new PostgresSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single table/view (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<PostgresSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<PostgresSchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader, includeSchemaExtras: true));
        }

        return columns;
    }

    /// <summary>
    /// Loads everything needed to render a faithful CREATE TABLE for one table:
    /// columns (with collations), named constraints, standalone indexes/triggers and
    /// partition clause/children.
    /// </summary>
    public static async Task<PostgresTableDdl> LoadTableDdlPartsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        string? database = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<PostgresSchemaColumn>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = PostgresCatalogSql.ColumnDefinitionsSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(new PostgresSchemaColumn(
                    ReadStringOrNull(reader, 0) ?? string.Empty,
                    DataType: ReadStringOrNull(reader, 1),
                    Nullable: !string.Equals(ReadStringOrNull(reader, 2), "NO", StringComparison.OrdinalIgnoreCase),
                    DefaultValue: ReadStringOrNull(reader, 3),
                    CollationSchema: ReadStringOrNull(reader, 4),
                    CollationName: ReadStringOrNull(reader, 5)));
            }
        }

        var constraints = new List<PostgresConstraintDefinition>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = PostgresCatalogSql.ConstraintsSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                constraints.Add(new PostgresConstraintDefinition(
                    ReadStringOrNull(reader, 0) ?? string.Empty,
                    ReadStringOrNull(reader, 1) ?? string.Empty,
                    ReadStringOrNull(reader, 2) ?? string.Empty));
            }
        }

        // Mark PK columns from the primary-key constraint definition so snapshot-only
        // consumers (simple generator) also see them.
        var pkColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var constraint in constraints.Where(c => c.Kind == "p"))
        {
            foreach (var token in constraint.Definition.Split(
                         new[] { '(', ')', ',', ' ', '"' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (columns.Any(c => string.Equals(c.Name, token, StringComparison.OrdinalIgnoreCase)))
                    pkColumns.Add(token);
            }
        }
        if (pkColumns.Count > 0)
        {
            columns = columns
                .Select(c => pkColumns.Contains(c.Name) ? c with { IsPrimaryKey = true } : c)
                .ToList();
        }

        var indexDdls = await ReadSingleColumnAsync(connection, PostgresCatalogSql.IndexesSql(schema, tableName), cancellationToken).ConfigureAwait(false);
        var triggerDdls = await ReadSingleColumnAsync(connection, PostgresCatalogSql.TriggersSql(schema, tableName), cancellationToken).ConfigureAwait(false);
        var partitionChildren = await ReadSingleColumnAsync(connection, PostgresCatalogSql.PartitionChildrenSql(schema, tableName), cancellationToken).ConfigureAwait(false);

        string? partitionBy = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = PostgresCatalogSql.PartitionBySql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                partitionBy = ReadStringOrNull(reader, 0);
        }

        var table = new PostgresSchemaTable(
            tableName, schema, database, PostgresObjectKind.Table,
            Columns: columns);
        return new PostgresTableDdl(table, constraints, indexDdls, triggerDdls, partitionBy, partitionChildren);
    }

    /// <summary>Loads the definition of a view or materialized view; null when neither exists.</summary>
    public static async Task<(string? Definition, bool IsMaterializedView)> LoadViewDefinitionAsync(
        DbConnection connection,
        string schema,
        string viewName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.ViewDefinitionSql(schema, viewName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (ReadStringOrNull(reader, 0), ReadBool(reader, 1));
        }

        return (null, false);
    }

    /// <summary>Loads the definition (pg_get_functiondef) of a procedure/function by base name in a schema; null when not found.</summary>
    public static async Task<string?> LoadRoutineDefinitionAsync(
        DbConnection connection,
        string schema,
        string routineName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.RoutinesSql(routineName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(ReadStringOrNull(reader, 0), schema, StringComparison.OrdinalIgnoreCase))
                return ReadStringOrNull(reader, 1);
        }

        return null;
    }

    private static bool IsColumnBearing(PostgresObjectKind kind) =>
        kind is PostgresObjectKind.Table or PostgresObjectKind.View
            or PostgresObjectKind.MaterializedView or PostgresObjectKind.Partition;

    private static async Task<List<PostgresSchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<PostgresSchemaTable>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = ReadStringOrNull(reader, 1) ?? string.Empty;
            if (name.Length == 0) continue;
            string schema = ReadStringOrNull(reader, 3) ?? "public";
            string type = ReadStringOrNull(reader, 4) ?? "TABLE";
            var kind = MapKind(type);
            string? signature = reader.FieldCount > 8 ? ReadStringOrNull(reader, 8) : null;

            // Partition children also appear as TABLE rows (same relkind); keep the
            // first (table) row so snapshots never carry duplicates.
            string key = schema + "|" + name + "|" + (kind is PostgresObjectKind.Procedure or PostgresObjectKind.Function ? signature ?? name : kind.ToString());
            if (kind == PostgresObjectKind.Partition && !seen.Add(key))
                continue;
            if (kind == PostgresObjectKind.Partition &&
                tables.Any(t => string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;
            seen.Add(key);

            string baseName = name;
            if ((kind is PostgresObjectKind.Procedure or PostgresObjectKind.Function) &&
                signature is not null && signature.Contains('('))
            {
                baseName = signature[..signature.IndexOf('(')];
            }

            tables.Add(new PostgresSchemaTable(
                baseName, schema, database, kind,
                IsView: kind is PostgresObjectKind.View or PostgresObjectKind.MaterializedView,
                ParentTable: ReadStringOrNull(reader, 7),
                Description: ReadStringOrNull(reader, 2),
                Owner: ReadStringOrNull(reader, 5),
                Signature: signature));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<PostgresSchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<PostgresSchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = PostgresCatalogSql.ColumnsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 6) ?? "public";
            string name = ReadStringOrNull(reader, 7) ?? string.Empty;
            if (name.Length == 0) continue;
            var key = (schema, name);
            if (!grouped.TryGetValue(key, out var list))
                grouped[key] = list = [];
            list.Add(ReadColumn(reader, includeSchemaExtras: true));
        }

        for (var i = 0; i < tables.Count; i++)
        {
            var table = tables[i];
            if (grouped.TryGetValue((table.Schema, table.Name), out var columns))
                tables[i] = table with { Columns = columns };
        }
    }

    private static async Task<List<string>> ReadSingleColumnAsync(
        DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        var values = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? value = ReadStringOrNull(reader, 0);
            if (!string.IsNullOrWhiteSpace(value))
                values.Add(value);
        }

        return values;
    }

    private static PostgresSchemaColumn ReadColumn(DbDataReader reader, bool includeSchemaExtras)
    {
        // full_type_name carries a trailing " NOT NULL" marker (host-base shape);
        // the neutral model keeps the bare type plus the Nullable flag.
        string? fullType = ReadStringOrNull(reader, 3);
        bool notNull = ReadBool(reader, 4);
        string? dataType = fullType;
        if (dataType is not null && dataType.EndsWith(" NOT NULL", StringComparison.OrdinalIgnoreCase))
            dataType = dataType[..^" NOT NULL".Length].TrimEnd();

        return new PostgresSchemaColumn(
            ReadStringOrNull(reader, 1) ?? string.Empty,
            DataType: dataType,
            Nullable: !notNull,
            IsPrimaryKey: includeSchemaExtras && reader.FieldCount > 8 && ReadBool(reader, 8),
            DefaultValue: ReadStringOrNull(reader, 5),
            Description: ReadStringOrNull(reader, 2),
            CollationSchema: includeSchemaExtras && reader.FieldCount > 9 ? ReadStringOrNull(reader, 9) : null,
            CollationName: includeSchemaExtras && reader.FieldCount > 10 ? ReadStringOrNull(reader, 10) : null);
    }

    private static PostgresObjectKind MapKind(string type) => type switch
    {
        "TABLE" => PostgresObjectKind.Table,
        "VIEW" => PostgresObjectKind.View,
        "MATERIALIZED VIEW" => PostgresObjectKind.MaterializedView,
        "PARTITION" => PostgresObjectKind.Partition,
        "PROCEDURE" => PostgresObjectKind.Procedure,
        "FUNCTION" => PostgresObjectKind.Function,
        "SEQUENCE" => PostgresObjectKind.Sequence,
        "INDEX" => PostgresObjectKind.Index,
        "TRIGGER" => PostgresObjectKind.Trigger,
        "TYPE" => PostgresObjectKind.Type,
        "EXTENSION" => PostgresObjectKind.Extension,
        _ => PostgresObjectKind.Other,
    };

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
