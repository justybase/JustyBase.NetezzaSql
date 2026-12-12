using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using JustyBase.Db2.Catalog;
using JustyBase.Db2.Models;

namespace JustyBase.Db2.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record Db2CatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;
}

/// <summary>
/// Shared Db2 LUW catalog loader. Reads <c>SYSCAT</c> over any ADO.NET
/// <see cref="DbConnection"/> (IBM-compatible managed driver, ODBC, test doubles)
/// and produces host-neutral <see cref="Db2SchemaSnapshot"/> values. The loader
/// performs no caching itself; pair it with <see cref="Db2SchemaCache"/>.
/// </summary>
public static partial class Db2SchemaLoader
{
    /// <summary>The single database of a Db2 connection is the connected database.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return [connection.Database];
    }

    /// <summary>Loads the complete catalog for one database (objects, eager-or-deferred columns).</summary>
    public static async Task<Db2SchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        Db2CatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new Db2CatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        }

        return new Db2SchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single table/view (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<Db2SchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<Db2SchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = Db2CatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader));
        }

        return columns;
    }

    /// <summary>
    /// Loads everything needed to render a faithful CREATE TABLE for one table:
    /// storage/distribution clauses, columns, PK/FK/checks, indexes, triggers and
    /// range partitions (mirrors the Avalonia plugin DDL builder queries).
    /// </summary>
    public static async Task<Db2TableDdl> LoadTableDdlPartsAsync(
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

        // --- storage row ---
        string organizeBy = "COLUMN";
        string? tablespace = null;
        string compression = "YES";
        short keyColumns = 0;
        string? remarks = null;
        string partitionMode = string.Empty;
        string property = string.Empty;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.TableStorageSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                organizeBy = string.Equals(ReadStringOrNull(reader, 0), "R", StringComparison.Ordinal) ? "ROW" : "COLUMN";
                tablespace = ReadStringOrNull(reader, 1);
                compression = string.Equals(ReadStringOrNull(reader, 2), "N", StringComparison.Ordinal) ? "NO" : "YES";
                keyColumns = ReadInt16(reader, 3);
                partitionMode = (ReadStringOrNull(reader, 7) ?? string.Empty).Trim();
                remarks = ReadStringOrNull(reader, 8);
                property = (ReadStringOrNull(reader, 9) ?? string.Empty).Trim();
            }
        }

        // --- distribution ---
        string? distributeClause;
        if (partitionMode.Length == 0)
        {
            distributeClause = null;
        }
        else if (partitionMode == "H" && property == "Y")
        {
            distributeClause = "DISTRIBUTE BY RANDOM";
        }
        else if (partitionMode == "H")
        {
            var hashColumns = await ReadSingleColumnAsync(connection, Db2CatalogSql.DistributeColumnsSql(schema, tableName), cancellationToken).ConfigureAwait(false);
            distributeClause = $"DISTRIBUTE BY HASH({string.Join(',', hashColumns)})";
        }
        else
        {
            distributeClause = "-- DISTIBUTE BY ... ";
        }

        // --- primary key ---
        Db2PrimaryKey? primaryKey = null;
        if (keyColumns >= 1)
        {
            var pkCols = new List<string>();
            string? pkName = null;
            string? pkComment = null;
            string pkEnforced = string.Empty;
            string pkTrusted = string.Empty;
            await using var command = connection.CreateCommand();
            command.CommandText = Db2CatalogSql.PrimaryKeySql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                pkName = ReadStringOrNull(reader, 0);
                pkCols.Add(ReadStringOrNull(reader, 1) ?? string.Empty);
                pkComment = ReadStringOrNull(reader, 2);
                pkEnforced = EnforcedSuffix(ReadStringOrNull(reader, 3));
                pkTrusted = TrustedSuffix(ReadStringOrNull(reader, 4));
            }

            if (pkName is not null)
                primaryKey = new Db2PrimaryKey(pkName, pkCols, pkComment, pkEnforced, pkTrusted);
        }

        // --- foreign keys (child columns + referenced targets) ---
        var fkOrder = new List<string>();
        var fkColumns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var fkComments = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var fkEnforced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fkTrusted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.ForeignKeyColumnsSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string constName = ReadStringOrNull(reader, 0) ?? string.Empty;
                if (!fkColumns.TryGetValue(constName, out var cols))
                {
                    cols = [];
                    fkColumns[constName] = cols;
                    fkOrder.Add(constName);
                }
                cols.Add(ReadStringOrNull(reader, 1) ?? string.Empty);
                fkComments[constName] = ReadStringOrNull(reader, 2);
                fkEnforced[constName] = EnforcedSuffix(ReadStringOrNull(reader, 3));
                fkTrusted[constName] = TrustedSuffix(ReadStringOrNull(reader, 4));
            }
        }

        var fkRefs = new Dictionary<string, (string RefSchema, string RefTable, string RefColumns, string DeleteRule)>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.ForeignKeyReferencesSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string constName = ReadStringOrNull(reader, 0) ?? string.Empty;
                string refSchema = (ReadStringOrNull(reader, 1) ?? string.Empty).Trim();
                string refTable = ReadStringOrNull(reader, 2) ?? string.Empty;
                string pkColNames = ReadStringOrNull(reader, 3) ?? string.Empty;
                string deleteRule = DeleteRuleText(ReadStringOrNull(reader, 4) ?? string.Empty);
                string joined = WhitespaceRunRegex().Replace(pkColNames.Trim(), ",");
                fkRefs[constName] = (refSchema, refTable, joined, deleteRule);
            }
        }

        var foreignKeys = new List<Db2ForeignKey>();
        foreach (var constName in fkOrder)
        {
            if (!fkRefs.TryGetValue(constName, out var reference))
                continue;
            foreignKeys.Add(new Db2ForeignKey(
                constName,
                fkColumns[constName],
                reference.RefSchema,
                reference.RefTable,
                reference.RefColumns,
                reference.DeleteRule,
                fkEnforced.GetValueOrDefault(constName, string.Empty),
                fkTrusted.GetValueOrDefault(constName, string.Empty),
                fkComments.GetValueOrDefault(constName)));
        }

        // --- checks ---
        var checks = new List<Db2CheckConstraint>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.ChecksSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                checks.Add(new Db2CheckConstraint(
                    ReadStringOrNull(reader, 0) ?? string.Empty,
                    ReadStringOrNull(reader, 1) ?? string.Empty,
                    EnforcedSuffix(ReadStringOrNull(reader, 2)),
                    TrustedSuffix(ReadStringOrNull(reader, 3))));
            }
        }

        // --- indexes ---
        var indexes = new List<Db2IndexInfo>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.TableIndexesSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string indSchema = (ReadStringOrNull(reader, 0) ?? string.Empty).Trim();
                string indName = ReadStringOrNull(reader, 1) ?? string.Empty;
                string colNames = ReadStringOrNull(reader, 2) ?? string.Empty;
                bool unique = string.Equals(ReadStringOrNull(reader, 3), "U", StringComparison.Ordinal);
                bool compress = string.Equals(ReadStringOrNull(reader, 5), "Y", StringComparison.Ordinal);
                var segments = colNames.Split('+').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
                indexes.Add(new Db2IndexInfo(indSchema, indName, segments, unique, compress));
            }
        }

        // --- triggers (definition is column 6 in the host shape) ---
        var triggerTexts = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.TriggersSql(schema, tableName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? text = ReadStringOrNull(reader, 6);
                if (!string.IsNullOrWhiteSpace(text))
                    triggerTexts.Add(text!);
            }
        }

        // --- range partitions ---
        var partitionExpressions = new List<string>();
        var rangePartitions = new List<Db2RangePartition>();
        var expressions = await ReadRowsAsync(connection, Db2CatalogSql.PartitionExpressionsSql(schema, tableName), cancellationToken).ConfigureAwait(false);
        foreach (var row in expressions)
        {
            string nullInfo = string.Equals(row[1], "N", StringComparison.Ordinal) ? " NULLS LAST" : string.Empty;
            partitionExpressions.Add(row[0] + nullInfo);
        }

        if (partitionExpressions.Count > 0)
        {
            bool multiKey = partitionExpressions.Count > 1;
            var entries = await ReadRowsAsync(connection, Db2CatalogSql.PartitionsSql(schema, tableName), cancellationToken).ConfigureAwait(false);
            foreach (var row in entries)
            {
                string low = multiKey ? $"({row[1]})" : row[1];
                string high = multiKey ? $"({row[2]})" : row[2];
                rangePartitions.Add(new Db2RangePartition(
                    row[0], low, high,
                    LowInclusive: row[3] == "Y",
                    HighInclusive: row[4] == "Y",
                    row[5]));
            }
        }

        // --- columns + table model ---
        var columns = await HydrateColumnsAsync(connection, schema, tableName, cancellationToken).ConfigureAwait(false);
        var table = new Db2SchemaTable(
            tableName, schema, database, Db2ObjectKind.Table,
            Columns: columns);

        return new Db2TableDdl(
            table,
            organizeBy,
            tablespace,
            compression,
            distributeClause,
            primaryKey,
            remarks,
            foreignKeys,
            checks,
            indexes,
            triggerTexts,
            partitionExpressions,
            rangePartitions);
    }

    /// <summary>Loads the definition (TEXT) of a view; null when not found.</summary>
    public static async Task<string?> LoadViewDefinitionAsync(
        DbConnection connection,
        string schema,
        string viewName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadSingleValueAsync(connection, Db2CatalogSql.ViewDefinitionSql(schema, viewName), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the SQL PL text of a procedure by schema + base/containing name; null when not found.</summary>
    public static async Task<string?> LoadRoutineDefinitionAsync(
        DbConnection connection,
        string schema,
        string routineName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = Db2CatalogSql.ProceduresSql();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!string.Equals(ReadStringOrNull(reader, 0), schema, StringComparison.OrdinalIgnoreCase))
                continue;
            string signature = ReadStringOrNull(reader, 6) ?? string.Empty;
            string baseName = signature.Split(" - ")[0].Trim();
            if (string.Equals(baseName, routineName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(signature, routineName, StringComparison.OrdinalIgnoreCase))
            {
                return ReadStringOrNull(reader, 1);
            }
        }

        return null;
    }

    /// <summary>Loads full parts for standalone CREATE INDEX rendering; null when the index does not exist.</summary>
    public static async Task<Db2IndexDdl?> LoadIndexDdlAsync(
        DbConnection connection,
        string schema,
        string indexName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        string indSchema, foundName, tableSchema, tableName;
        bool unique, cluster, compress;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.IndexSql(schema, indexName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            indSchema = ReadStringOrNull(reader, 0) ?? schema;
            foundName = ReadStringOrNull(reader, 1) ?? indexName;
            tableSchema = ReadStringOrNull(reader, 2) ?? string.Empty;
            tableName = ReadStringOrNull(reader, 3) ?? string.Empty;
            unique = string.Equals(ReadStringOrNull(reader, 4), "U", StringComparison.Ordinal);
            cluster = string.Equals(ReadStringOrNull(reader, 5), "CLUS", StringComparison.Ordinal);
            compress = string.Equals(ReadStringOrNull(reader, 6), "Y", StringComparison.Ordinal);
        }

        var columns = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.IndexColumnsSql(indSchema, foundName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string column = ReadStringOrNull(reader, 0) ?? string.Empty;
                string order = (ReadStringOrNull(reader, 1) ?? string.Empty).Trim();
                columns.Add(order == "D" ? column + " DESC" : column);
            }
        }

        return new Db2IndexDdl(indSchema, foundName, tableSchema, tableName, unique, cluster, compress, columns);
    }

    /// <summary>Loads the full text of one trigger; null when not found.</summary>
    public static async Task<string?> LoadTriggerTextAsync(
        DbConnection connection,
        string schema,
        string triggerName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadSingleValueAsync(connection, Db2CatalogSql.TriggerTextSql(schema, triggerName), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves a table/sequence alias target; null when the name is not an alias.</summary>
    public static async Task<Db2AliasTarget?> LoadAliasTargetAsync(
        DbConnection connection,
        string schema,
        string aliasName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.TableAliasSql(schema, aliasName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new Db2AliasTarget(false,
                    ReadStringOrNull(reader, 0) ?? string.Empty,
                    ReadStringOrNull(reader, 1) ?? string.Empty);
            }
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Db2CatalogSql.SequenceAliasSql(schema, aliasName);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new Db2AliasTarget(true,
                    ReadStringOrNull(reader, 0) ?? string.Empty,
                    ReadStringOrNull(reader, 1) ?? string.Empty);
            }
        }

        return null;
    }

    /// <summary>Loads one named partition ("TAB.PART" form) with bounds and tablespace; null when not found.</summary>
    public static async Task<Db2RangePartition?> LoadPartitionAsync(
        DbConnection connection,
        string schema,
        string partitionName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = Db2CatalogSql.PartitionSql(schema, partitionName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        // Columns: TABSCHEMA, TABNAME, DATAPARTITIONNAME, LOWVALUE, HIGHVALUE, LOWINCLUSIVE, HIGHINCLUSIVE, TBSPACE.
        // The partition name is carried in Name; the owning table is in the model caller's context.
        return new Db2RangePartition(
            ReadStringOrNull(reader, 2) ?? partitionName,
            reader.IsDBNull(3) ? "MINVALUE" : reader.GetValue(3).ToString() ?? "MINVALUE",
            reader.IsDBNull(4) ? "MAXVALUE" : reader.GetValue(4).ToString() ?? "MAXVALUE",
            LowInclusive: reader.IsDBNull(5) || string.Equals(ReadStringOrNull(reader, 5), "Y", StringComparison.Ordinal),
            HighInclusive: reader.IsDBNull(6) || string.Equals(ReadStringOrNull(reader, 6), "Y", StringComparison.Ordinal),
            ReadStringOrNull(reader, 7) ?? string.Empty);
    }

    private static bool IsColumnBearing(Db2ObjectKind kind) =>
        kind is Db2ObjectKind.Table or Db2ObjectKind.View;

    private static async Task<List<Db2SchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<Db2SchemaTable>();
        await using var command = connection.CreateCommand();
        command.CommandText = Db2CatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string name = (ReadStringOrNull(reader, 1) ?? string.Empty).Trim();
            if (name.Length == 0) continue;
            string schema = (ReadStringOrNull(reader, 3) ?? string.Empty).Trim();
            string type = (ReadStringOrNull(reader, 4) ?? "TABLE").Trim();
            var kind = MapKind(type);

            tables.Add(new Db2SchemaTable(
                name, schema, database, kind,
                IsView: kind == Db2ObjectKind.View,
                ParentTable: NullIfEmpty(ReadStringOrNull(reader, 7)),
                Description: NullIfEmpty(ReadStringOrNull(reader, 2)),
                Owner: NullIfEmpty(ReadStringOrNull(reader, 5)),
                ObjectType: type));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<Db2SchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<Db2SchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = Db2CatalogSql.ColumnsSql;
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

    private static Db2SchemaColumn ReadColumn(DbDataReader reader)
    {
        // full_type (host shape) = TYPE[(len[,scale])] [NOT NULL] [DEFAULT expr];
        // split it back into the neutral parts.
        string? fullType = ReadStringOrNull(reader, 3);
        string? defaultValue = ReadStringOrNull(reader, 5);
        string? dataType = fullType;
        if (dataType is not null)
        {
            if (defaultValue is not null)
            {
                string marker = " DEFAULT " + defaultValue;
                if (dataType.EndsWith(marker, StringComparison.Ordinal))
                    dataType = dataType[..^marker.Length];
            }
            if (dataType.EndsWith(" NOT NULL", StringComparison.OrdinalIgnoreCase))
                dataType = dataType[..^" NOT NULL".Length].TrimEnd();
        }

        return new Db2SchemaColumn(
            (ReadStringOrNull(reader, 1) ?? string.Empty).Trim(),
            DataType: dataType?.Trim(),
            Nullable: !ReadBool(reader, 4),
            IsPrimaryKey: reader.FieldCount > 8 && ReadBool(reader, 8),
            DefaultValue: defaultValue,
            Description: NullIfEmpty(ReadStringOrNull(reader, 2)));
    }

    private static Db2ObjectKind MapKind(string type) => type switch
    {
        "TABLE" or "TYPED TABLE" or "HIERARCHY TABLE" or "DETACHED TABLE" or "MATERIALIZED QUERY TABLE" => Db2ObjectKind.Table,
        "VIEW" or "TYPED VIEW" => Db2ObjectKind.View,
        "PROCEDURE" => Db2ObjectKind.Procedure,
        "FUNCTION" => Db2ObjectKind.Function,
        "METHOD" => Db2ObjectKind.Method,
        "SEQUENCE" or "IDENTITY SEQUENCE" => Db2ObjectKind.Sequence,
        "INDEX" => Db2ObjectKind.Index,
        "TRIGGER" => Db2ObjectKind.Trigger,
        "PARTITION" => Db2ObjectKind.Partition,
        "ALIAS" => Db2ObjectKind.Alias,
        "NICKNAME" => Db2ObjectKind.Nickname,
        _ => Db2ObjectKind.Other,
    };

    private static string EnforcedSuffix(string? value) => value?.Trim() switch
    {
        "Y" => " ENFORCED",
        "N" => " NOT ENFORCED",
        _ => string.Empty,
    };

    private static string TrustedSuffix(string? value) => value?.Trim() switch
    {
        "Y" => " TRUSTED",
        "N" => " NOT TRUSTED",
        _ => string.Empty,
    };

    private static string DeleteRuleText(string code) => code.Trim() switch
    {
        "R" => "ON DELETE RESTRICT",
        "C" => "ON DELETE CASCADE",
        "N" => "ON DELETE SET NULL",
        "A" => "ON DELETE NO ACTION",
        var other => $"ON DELETE {other} ???",
    };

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
                values.Add(value.Trim());
        }

        return values;
    }

    private static async Task<List<string[]>> ReadRowsAsync(
        DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        var rows = new List<string[]>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = ReadStringOrNull(reader, i) ?? string.Empty;
            rows.Add(row);
        }

        return rows;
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

    private static short ReadInt16(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return 0;
        return Convert.ToInt16(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static async Task EnsureOpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [GeneratedRegex(@"\s{3,}")]
    private static partial Regex WhitespaceRunRegex();
}
