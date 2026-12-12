using System.Data;
using System.Data.Common;
using JustyBase.MsSql.Catalog;
using JustyBase.MsSql.Models;

namespace JustyBase.MsSql.Schema;

/// <summary>Loader policy knobs. Defaults match host production behavior.</summary>
public sealed record MsSqlCatalogLoadOptions
{
    /// <summary>Hydrate columns eagerly unless the table-like object count reaches <see cref="LazyColumnThreshold"/>.</summary>
    public bool EagerColumns { get; init; } = true;

    /// <summary>Table-like object count at which column hydration is deferred.</summary>
    public int LazyColumnThreshold { get; init; } = 200;
}

/// <summary>
/// Shared SQL Server catalog loader. Reads <c>sys.databases</c>, <c>sys.objects</c>,
/// <c>sys.columns</c> and <c>sys.indexes</c> over any ADO.NET <see cref="DbConnection"/>
/// (Microsoft.Data.SqlClient, ODBC, test doubles) and produces host-neutral
/// <see cref="MsSqlSchemaSnapshot"/> values. The loader performs no caching itself;
/// pair it with <see cref="MsSqlSchemaCache"/>.
/// </summary>
public static class MsSqlSchemaLoader
{
    /// <summary>Lists all databases on the server.</summary>
    public static async Task<IReadOnlyList<string>> LoadDatabasesAsync(
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var databases = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = MsSqlCatalogSql.DatabasesSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? name = ReadStringOrNull(reader, 0);
            if (!string.IsNullOrWhiteSpace(name))
                databases.Add(name);
        }

        return databases;
    }

    /// <summary>Loads the complete catalog for the connection's current database (objects, eager-or-deferred columns, indexes).</summary>
    public static async Task<MsSqlSchemaSnapshot> LoadCatalogAsync(
        DbConnection connection,
        string database,
        MsSqlCatalogLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(database, nameof(database));
        options ??= new MsSqlCatalogLoadOptions();

        var tables = await LoadObjectsAsync(connection, database, cancellationToken).ConfigureAwait(false);

        bool deferColumns = tables.Count(t => t.Columns is null && IsColumnBearing(t.Kind)) >= options.LazyColumnThreshold;
        if (options.EagerColumns && !deferColumns)
        {
            await AttachColumnsAsync(connection, tables, cancellationToken).ConfigureAwait(false);
        }

        await AttachIndexesAsync(connection, database, tables, cancellationToken).ConfigureAwait(false);

        return new MsSqlSchemaSnapshot(
            tables,
            Version: DateTime.UtcNow.Ticks,
            IsPartial: false,
            LoadedAt: DateTimeOffset.UtcNow);
    }

    /// <summary>Loads columns for a single object (lazy hydration path).</summary>
    public static async Task<IReadOnlyList<MsSqlSchemaColumn>> HydrateColumnsAsync(
        DbConnection connection,
        string schema,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var columns = new List<MsSqlSchemaColumn>();
        await using var command = connection.CreateCommand();
        command.CommandText = MsSqlCatalogSql.TableColumnsSql(schema, tableName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(ReadColumn(reader));
        }

        return columns;
    }

    private static bool IsColumnBearing(MsSqlObjectKind kind) =>
        kind is MsSqlObjectKind.Table or MsSqlObjectKind.View or MsSqlObjectKind.Function;

    private static async Task<List<MsSqlSchemaTable>> LoadObjectsAsync(
        DbConnection connection, string database, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var tables = new List<MsSqlSchemaTable>();
        await using var command = connection.CreateCommand();
        command.CommandText = MsSqlCatalogSql.ObjectsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 0) ?? "dbo";
            string name = ReadStringOrNull(reader, 1) ?? string.Empty;
            if (name.Length == 0) continue;
            string type = ReadStringOrNull(reader, 2) ?? "U";
            string? parent = ReadStringOrNull(reader, 3);
            var kind = MapKind(type);
            tables.Add(new MsSqlSchemaTable(
                name, schema, database, kind,
                IsView: kind == MsSqlObjectKind.View,
                ParentTable: parent));
        }

        return tables;
    }

    private static async Task AttachColumnsAsync(
        DbConnection connection, List<MsSqlSchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        var grouped = new Dictionary<(string Schema, string Name), List<MsSqlSchemaColumn>>();
        await using var command = connection.CreateCommand();
        command.CommandText = MsSqlCatalogSql.ColumnsSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 0) ?? "dbo";
            string name = ReadStringOrNull(reader, 1) ?? string.Empty;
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

    private static async Task AttachIndexesAsync(
        DbConnection connection, string database, List<MsSqlSchemaTable> tables, CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = MsSqlCatalogSql.IndexesSql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string schema = ReadStringOrNull(reader, 0) ?? "dbo";
            string? tableName = ReadStringOrNull(reader, 1);
            string name = ReadStringOrNull(reader, 2) ?? string.Empty;
            if (name.Length == 0) continue;
            tables.Add(new MsSqlSchemaTable(
                name, schema, database, MsSqlObjectKind.Index, ParentTable: tableName));
        }
    }

    private static MsSqlSchemaColumn ReadColumn(DbDataReader reader) => new(
        ReadStringOrNull(reader, 2) ?? string.Empty,
        DataType: ReadStringOrNull(reader, 3),
        Nullable: ReadBool(reader, 4),
        IsPrimaryKey: ReadBool(reader, 5),
        IsIdentity: ReadBool(reader, 6),
        IdentitySeed: ReadInt64(reader, 7) ?? 1,
        IdentityIncrement: ReadInt64(reader, 8) ?? 1,
        DefaultValue: ReadStringOrNull(reader, 9));

    // sys.objects.type is char(2): single-letter codes arrive padded ("U ").
    private static MsSqlObjectKind MapKind(string type) => type.Trim() switch
    {
        "U" => MsSqlObjectKind.Table,
        "V" => MsSqlObjectKind.View,
        "P" or "X" => MsSqlObjectKind.Procedure,
        "IF" or "TF" or "FN" or "FS" or "FT" => MsSqlObjectKind.Function,
        "TR" => MsSqlObjectKind.Trigger,
        "SO" => MsSqlObjectKind.Sequence,
        _ => MsSqlObjectKind.Other,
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
            string s => bool.TryParse(s, out var parsed) ? parsed : s is "1" or "Y" or "y",
            var v => Convert.ToBoolean(v),
        };
    }

    private static long? ReadInt64(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        try
        {
            return Convert.ToInt64(reader.GetValue(ordinal));
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static async Task EnsureOpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
