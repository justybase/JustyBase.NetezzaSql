using System.Data;
using System.Data.Common;
using System.Globalization;
using JustyBase.Oracle.Catalog;
using JustyBase.Oracle.Models;

namespace JustyBase.Oracle.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record OracleCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;

    /// <summary>
    /// Include the 12.2+ IDENTITY marker in column type strings (requires
    /// <c>IDENTITY_COLUMN</c>; enable only on 12.2+ databases).
    /// </summary>
    public bool IncludeIdentitySuffix { get; init; }
}

/// <summary>
/// Shared Oracle catalog loader. Reads <c>ALL_*</c> views over any ADO.NET
/// <see cref="DbConnection"/> (Oracle.ManagedDataAccess, ODBC, test doubles) and
/// produces host-neutral <see cref="OracleSchemaSnapshot"/> values; DDL comes from
/// <c>DBMS_METADATA.GET_DDL</c>. The loader performs no caching itself; pair it with
/// <see cref="OracleSchemaCache"/>.
/// </summary>
public static class OracleSchemaLoader
{
    /// <summary>The single database of an Oracle connection is the connected service.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return [connection.Database];
    }

    /// <summary>Loads the complete catalog (objects, eager-or-deferred columns).</summary>
    public static async Task<OracleSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        OracleCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new OracleCatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, options, cancellationToken).ConfigureAwait(false);
        }

        return new OracleSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single table/view (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<OracleSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        OracleCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        options ??= new OracleCatalogLoadOptions();
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<OracleSchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = OracleCatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader));
        }

        return columns;
    }

    /// <summary>
    /// Server-rendered DDL via <c>DBMS_METADATA.GET_DDL</c> (pretty-printed,
    /// semicolon-terminated), or <see langword="null"/> when nothing is returned.
    /// Driver errors propagate to the caller.
    /// </summary>
    public static async Task<string?> LoadDdlAsync(
        DbConnection connection,
        string schema,
        string objectName,
        string dbmsType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbmsType);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        // Pretty, semicolon-terminated output for the editor tab. These are session
        // transform parameters; hosts that pool connections use dedicated DDL
        // connections, so the settings cannot leak into other work.
        try
        {
            await using var transform = connection.CreateCommand();
            transform.CommandText = OracleCatalogSql.SetTransformParametersSql;
            await transform.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // The GET_DDL below is the authoritative operation; a rejected
            // transform block still exits with valid (less pretty) DDL.
        }

        await using var command = connection.CreateCommand();
        command.CommandText = OracleCatalogSql.GetDdlSql(schema, objectName, dbmsType);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? text = ReadStringOrNull(reader, 0);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        return null;
    }

    /// <summary>
    /// Dispatches DDL over every scriptable ALL_OBJECTS type sharing the name
    /// (package/type specs before their bodies), falling back to
    /// <paramref name="fallbackDbmsType"/> when the lookup finds nothing.
    /// </summary>
    public static async Task<string?> LoadDispatchedDdlAsync(
        DbConnection connection,
        string schema,
        string objectName,
        string fallbackDbmsType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var objectTypes = await LoadObjectTypesAsync(connection, schema, objectName, cancellationToken).ConfigureAwait(false);
        if (objectTypes.Count == 0)
            return await LoadDdlAsync(connection, schema, objectName, fallbackDbmsType, cancellationToken).ConfigureAwait(false);

        var parts = new List<string>();
        foreach (string objectType in objectTypes)
        {
            string? dbmsType = objectType switch
            {
                "PACKAGE" => "PACKAGE",
                "PACKAGE BODY" => "PACKAGE_BODY",
                "TYPE" => "TYPE",
                "TYPE BODY" => "TYPE_BODY",
                "FUNCTION" => "FUNCTION",
                "TRIGGER" => "TRIGGER",
                "MATERIALIZED VIEW" => "MATERIALIZED_VIEW",
                "VIEW" => "VIEW",
                "PROCEDURE" => "PROCEDURE",
                _ => null,
            };
            if (dbmsType is null) continue;
            string? ddl = await LoadDdlAsync(connection, schema, objectName, dbmsType, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ddl))
                parts.Add(ddl);
        }

        return parts.Count == 0
            ? await LoadDdlAsync(connection, schema, objectName, fallbackDbmsType, cancellationToken).ConfigureAwait(false)
            : string.Join("\n\n", parts);
    }

    /// <summary>Loads every ALL_OBJECTS type sharing the name, in dispatch order (best effort; empty on failure).</summary>
    public static async Task<IReadOnlyList<string>> LoadObjectTypesAsync(
        DbConnection connection,
        string schema,
        string objectName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var objectTypes = new List<string>();
        try
        {
            await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = OracleCatalogSql.ObjectTypesSql(schema, objectName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? type = ReadStringOrNull(reader, 0);
                if (!string.IsNullOrWhiteSpace(type))
                    objectTypes.Add(type!.Trim());
            }
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            objectTypes.Clear();
        }

        return objectTypes;
    }

    /// <summary>Loads the definition text of a view (ALL_VIEWS.TEXT); null when not found.</summary>
    public static async Task<(string? Definition, bool IsMaterializedView)> LoadViewDefinitionAsync(
        DbConnection connection,
        string schema,
        string viewName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = OracleCatalogSql.ViewDefinitionSql(schema, viewName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (ReadStringOrNull(reader, 0), false);
        }

        return (null, false);
    }

    /// <summary>Loads dispatched DDL for a routine (procedure/function), stripping any "(args)" signature suffix.</summary>
    public static async Task<string?> LoadRoutineDefinitionAsync(
        DbConnection connection,
        string schema,
        string routineName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string baseName = routineName;
        int paren = baseName.IndexOf('(');
        if (paren >= 0)
            baseName = baseName[..paren].Trim();
        return await LoadDispatchedDdlAsync(connection, schema, baseName, "PROCEDURE", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads partition (or subpartition) metadata for an ADD PARTITION script; null when not found.</summary>
    public static async Task<OraclePartitionInfo?> LoadPartitionAsync(
        DbConnection connection,
        string schema,
        string partitionName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        string? tableFilter = null;
        string partitionFilter = partitionName;
        int dot = partitionName.IndexOf('.');
        if (dot > 0)
        {
            tableFilter = partitionName[..dot].Trim('"');
            partitionFilter = partitionName[(dot + 1)..].Trim('"');
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = OracleCatalogSql.PartitionSql(schema, tableFilter, partitionFilter);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string table = ReadStringOrNull(reader, 0) ?? string.Empty;
                string partition = ReadStringOrNull(reader, 1) ?? partitionFilter;
                string highValue = ReadStringOrNull(reader, 2) ?? "MAXVALUE";
                string tablespace = ReadStringOrNull(reader, 3) ?? string.Empty;
                string partitioningType = await LoadPartitioningTypeAsync(connection, schema, table, subpartition: false, cancellationToken).ConfigureAwait(false);
                return new OraclePartitionInfo(schema, table, partition, null, highValue, tablespace, partitioningType, IsSubpartition: false);
            }
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = OracleCatalogSql.SubpartitionSql(schema, tableFilter, partitionFilter);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string table = ReadStringOrNull(reader, 0) ?? string.Empty;
                string partition = ReadStringOrNull(reader, 1) ?? string.Empty;
                string subpartition = ReadStringOrNull(reader, 2) ?? partitionFilter;
                string highValue = ReadStringOrNull(reader, 3) ?? "MAXVALUE";
                string tablespace = ReadStringOrNull(reader, 4) ?? string.Empty;
                string partitioningType = await LoadPartitioningTypeAsync(connection, schema, table, subpartition: true, cancellationToken).ConfigureAwait(false);
                return new OraclePartitionInfo(schema, table, partition, subpartition, highValue, tablespace, partitioningType, IsSubpartition: true);
            }
        }

        return null;
    }

    /// <summary>Loads tablespaces (DBA_TABLESPACES, falling back to user-visible tablespaces; empty when both fail).</summary>
    public static async Task<IReadOnlyList<OracleTablespaceInfo>> LoadTablespacesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        try
        {
            return await ReadTablespacesAsync(connection, OracleCatalogSql.TablespacesSql, describe: reader =>
                $"{ReadStringOrNull(reader, 1)} | {ReadStringOrNull(reader, 2)}", cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            // DBA_TABLESPACES needs catalog privileges; fall back to the distinct
            // tablespaces holding objects visible to this user.
            try
            {
                return await ReadTablespacesAsync(connection, OracleCatalogSql.UserTablespacesSql, describe: _ => "User tablespace", cancellationToken).ConfigureAwait(false);
            }
            catch (DbException)
            {
                return [];
            }
        }
    }

    private static bool IsColumnBearing(OracleObjectKind kind) =>
        kind is OracleObjectKind.Table or OracleObjectKind.View or OracleObjectKind.MaterializedView;

    private static async Task<List<OracleSchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<OracleSchemaTable>();
        await using var command = connection.CreateCommand();
        command.CommandText = OracleCatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = (ReadStringOrNull(reader, 1) ?? string.Empty).Trim();
            if (name.Length == 0) continue;
            string schema = (ReadStringOrNull(reader, 3) ?? string.Empty).Trim();
            string type = (ReadStringOrNull(reader, 4) ?? "TABLE").Trim();
            var kind = MapKind(type);

            tables.Add(new OracleSchemaTable(
                name, schema, database, kind,
                IsView: kind is OracleObjectKind.View or OracleObjectKind.MaterializedView,
                ParentTable: NullIfEmpty(ReadStringOrNull(reader, 7)),
                Description: NullIfEmpty(ReadStringOrNull(reader, 2)),
                Owner: NullIfEmpty(ReadStringOrNull(reader, 5)),
                ObjectType: type,
                Status: NullIfEmpty(ReadStringOrNull(reader, 8))));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<OracleSchemaTable> tables, OracleCatalogLoadOptions options, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<OracleSchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = OracleCatalogSql.ColumnsSqlFor(options.IncludeIdentitySuffix);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = (ReadStringOrNull(reader, 6) ?? string.Empty).Trim();
            string name = (ReadStringOrNull(reader, 7) ?? string.Empty).Trim();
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

    private static async Task<IReadOnlyList<OracleTablespaceInfo>> ReadTablespacesAsync(
        DbConnection connection, string sql, Func<DbDataReader, string> describe, CancellationToken cancellationToken)
    {
        var tablespaces = new List<OracleTablespaceInfo>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = ReadStringOrNull(reader, 0) ?? string.Empty;
            if (name.Length == 0) continue;
            tablespaces.Add(new OracleTablespaceInfo(name, describe(reader)));
        }

        return tablespaces;
    }

    private static async Task<string> LoadPartitioningTypeAsync(
        DbConnection connection, string schema, string table, bool subpartition, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = OracleCatalogSql.PartitioningTypeSql(schema, table, subpartition);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? type = ReadStringOrNull(reader, 0);
                return string.IsNullOrWhiteSpace(type) ? "RANGE" : type.Trim();
            }
        }
        catch (DbException)
        {
            return "RANGE";
        }

        return "RANGE";
    }

    private static OracleSchemaColumn ReadColumn(DbDataReader reader)
    {
        // format_type (host shape) may carry " NOT NULL" and (12.2+) " IDENTITY"
        // suffixes; the neutral model keeps the bare type plus flags.
        string? dataType = ReadStringOrNull(reader, 3);
        bool isIdentity = reader.FieldCount > 9 && ReadBool(reader, 9);
        if (dataType is not null)
        {
            string trimmed = dataType.TrimEnd();
            if (trimmed.EndsWith(" IDENTITY", StringComparison.OrdinalIgnoreCase))
            {
                isIdentity = true;
                trimmed = trimmed[..^" IDENTITY".Length].TrimEnd();
            }
            if (trimmed.EndsWith(" NOT NULL", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^" NOT NULL".Length].TrimEnd();
            dataType = trimmed;
        }

        return new OracleSchemaColumn(
            (ReadStringOrNull(reader, 1) ?? string.Empty).Trim(),
            DataType: dataType,
            Nullable: !ReadBool(reader, 4),
            IsPrimaryKey: reader.FieldCount > 8 && ReadBool(reader, 8),
            IsIdentity: isIdentity,
            DefaultValue: ReadStringOrNull(reader, 5),
            Description: NullIfEmpty(ReadStringOrNull(reader, 2)));
    }

    private static OracleObjectKind MapKind(string type) => type switch
    {
        "TABLE" => OracleObjectKind.Table,
        "VIEW" => OracleObjectKind.View,
        "MATERIALIZED VIEW" => OracleObjectKind.MaterializedView,
        "PROCEDURE" => OracleObjectKind.Procedure,
        "FUNCTION" => OracleObjectKind.Function,
        "PACKAGE" => OracleObjectKind.Package,
        "PACKAGE BODY" => OracleObjectKind.PackageBody,
        "TYPE" => OracleObjectKind.Type,
        "TYPE BODY" => OracleObjectKind.TypeBody,
        "SEQUENCE" => OracleObjectKind.Sequence,
        "SYNONYM" => OracleObjectKind.Synonym,
        "TRIGGER" => OracleObjectKind.Trigger,
        "INDEX" => OracleObjectKind.Index,
        "PARTITION" => OracleObjectKind.Partition,
        "SUBPARTITION" => OracleObjectKind.Subpartition,
        _ => OracleObjectKind.Other,
    };

    private static string? NullIfEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static string? ReadStringOrNull(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return false;
        return reader.GetValue(ordinal) switch
        {
            bool b => b,
            byte v => v != 0,
            int v => v != 0,
            long v => v != 0,
            short v => v != 0,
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
