namespace JustyBase.DuckDb.Catalog;

/// <summary>
/// Reusable DuckDB catalog statements (<c>duckdb_*()</c> functions).
/// <see cref="ObjectsSql"/> and <see cref="ColumnsSql"/> keep the ordinal layout the
/// Avalonia <c>DatabaseService</c> base reads (id, name, description, schema, type,
/// owner, createdate[, parent[, status]]) with loader-only columns appended at the end,
/// so one statement serves both hosts.
/// </summary>
public static class DuckDbCatalogSql
{
    /// <summary>Current catalog name. Column order: current_database.</summary>
    public const string CurrentDatabaseSql = "SELECT current_database()";

    /// <summary>User schemas of the current database (excludes internal ones). Column order: schema_name.</summary>
    public const string SchemasSql =
        """
        SELECT schema_name
        FROM duckdb_schemas()
        WHERE NOT internal
          AND database_name = current_database()
        ORDER BY schema_name
        """;

    /// <summary>
    /// All catalog objects in one batch. Column order (host-base ordinals first):
    /// object_id, object_name, description, table_schema, table_type, owner,
    /// createdatetime, parent_object_name [, signature].
    /// </summary>
    public const string ObjectsSql =
        """
        SELECT
            table_oid AS object_id,
            table_name AS object_name,
            comment AS description,
            schema_name AS table_schema,
            'BASE TABLE' AS table_type,
            '' AS owner,
            NULL AS createdatetime,
            NULL AS parent_object_name,
            NULL AS signature
        FROM duckdb_tables()
        WHERE NOT internal AND database_name = current_database()

        UNION ALL

        SELECT
            view_oid AS object_id,
            view_name AS object_name,
            comment AS description,
            schema_name AS table_schema,
            'VIEW' AS table_type,
            '' AS owner,
            NULL AS createdatetime,
            NULL AS parent_object_name,
            NULL AS signature
        FROM duckdb_views()
        WHERE NOT internal AND database_name = current_database()

        UNION ALL

        SELECT
            sequence_oid AS object_id,
            sequence_name AS object_name,
            comment AS description,
            schema_name AS table_schema,
            'SEQUENCE' AS table_type,
            '' AS owner,
            NULL AS createdatetime,
            NULL AS parent_object_name,
            NULL AS signature
        FROM duckdb_sequences()
        WHERE NOT temporary AND database_name = current_database()
        """;

    private const string ColumnsSelectCore =
        """
        SELECT
            table_oid AS object_id
            , column_name
            , comment AS description
            , data_type AS full_type_name
            , NOT is_nullable AS attnotnull
            , column_default
            , schema_name AS table_schema
            , table_name AS table_name
            , EXISTS (
                SELECT 1
                FROM duckdb_constraints() dc
                WHERE dc.table_oid = c.table_oid
                  AND dc.constraint_type = 'PRIMARY KEY'
                  AND list_contains(dc.constraint_column_names, c.column_name)
              ) AS is_primary_key
        FROM duckdb_columns() c
        WHERE NOT internal AND database_name = current_database()
        """;

    /// <summary>
    /// All table/view columns in one batch. Column order (host-base ordinals first):
    /// object_id, column_name, description, full_type_name, attnotnull, column_default
    /// [, table_schema, table_name, is_primary_key].
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCore + "\nORDER BY table_oid, column_index;";

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCore +
               $"\n  AND schema_name = '{EscapeLiteral(schema)}' AND table_name = '{EscapeLiteral(table)}'\n" +
               "ORDER BY column_index;";
    }

    /// <summary>All view definitions. Column order: schema_name, view_name, sql.</summary>
    public const string ViewsSql =
        """
        SELECT schema_name, view_name, sql
        FROM duckdb_views()
        WHERE NOT internal AND database_name = current_database()
        """;

    /// <summary>Server-rendered CREATE TABLE statement of one table (duckdb_tables().sql), current database preferred.</summary>
    public static string CreateTableSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT sql
            FROM duckdb_tables()
            WHERE NOT internal
              AND schema_name = '{{EscapeLiteral(schema)}}'
              AND table_name = '{{EscapeLiteral(table)}}'
            ORDER BY (database_name = current_database()) DESC
            LIMIT 1
            """;
    }

    /// <summary>Server-rendered CREATE VIEW statement of one view (duckdb_views().sql is a full CREATE VIEW).</summary>
    public static string ViewDefinitionSql(string schema, string viewName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        return
            $$"""
            SELECT sql
            FROM duckdb_views()
            WHERE NOT internal
              AND schema_name = '{{EscapeLiteral(schema)}}'
              AND view_name = '{{EscapeLiteral(viewName)}}'
            """;
    }

    /// <summary>Server-rendered CREATE SEQUENCE statement of one sequence (duckdb_sequences().sql).</summary>
    public static string SequenceSql(string schema, string sequenceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(sequenceName);
        return
            $$"""
            SELECT sql
            FROM duckdb_sequences()
            WHERE schema_name = '{{EscapeLiteral(schema)}}'
              AND sequence_name = '{{EscapeLiteral(sequenceName)}}'
            """;
    }

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
