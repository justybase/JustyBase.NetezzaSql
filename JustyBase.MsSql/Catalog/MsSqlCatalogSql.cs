namespace JustyBase.MsSql.Catalog;

/// <summary>Reusable SQL Server catalog statements (<c>sys.*</c> views).</summary>
public static class MsSqlCatalogSql
{
    /// <summary>All databases on the server.</summary>
    public const string DatabasesSql =
        """
        SELECT name FROM sys.databases ORDER BY name
        """;

    /// <summary>User schemas of the current database (excludes sys / INFORMATION_SCHEMA / guest).</summary>
    public const string SchemasSql =
        """
        SELECT name FROM sys.schemas
        WHERE name NOT IN ('sys', 'INFORMATION_SCHEMA', 'guest')
        ORDER BY name
        """;

    /// <summary>
    /// Catalog objects of the current database. Column order:
    /// schema_name, object_name, type (sys.objects code), parent_name.
    /// </summary>
    public const string ObjectsSql =
        """
        SELECT s.name AS schema_name,
               o.name AS object_name,
               o.type AS object_type,
               OBJECT_NAME(o.parent_object_id) AS parent_name
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE o.is_ms_shipped = 0
        ORDER BY s.name, o.name
        """;

    /// <summary>
    /// Named indexes (including primary keys) with their owning table. Column order:
    /// schema_name, table_name, index_name, index_type_desc.
    /// </summary>
    public const string IndexesSql =
        """
        SELECT s.name AS schema_name,
               OBJECT_NAME(i.object_id) AS table_name,
               i.name AS index_name,
               i.type_desc AS index_type_desc
        FROM sys.indexes i
        JOIN sys.objects o ON o.object_id = i.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE i.name IS NOT NULL AND i.index_id > 0
        ORDER BY s.name, OBJECT_NAME(i.object_id), i.name
        """;

    private const string ColumnTypeExpression = """
        CASE
            WHEN t.name IN ('decimal', 'numeric')
                THEN t.name + '(' + CAST(c.precision AS varchar(10)) + ',' + CAST(c.scale AS varchar(10)) + ')'
            WHEN t.name IN ('char', 'varchar', 'binary', 'varbinary')
                THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length AS varchar(10)) END + ')'
            WHEN t.name IN ('nchar', 'nvarchar')
                THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length / 2 AS varchar(10)) END + ')'
            WHEN t.name IN ('datetime2', 'time', 'datetimeoffset')
                THEN t.name + '(' + CAST(c.scale AS varchar(10)) + ')'
            WHEN t.name = 'float'
                THEN 'float(' + CAST(c.precision AS varchar(10)) + ')'
            ELSE t.name
        END
        """;

    private const string ColumnsSelectCore =
        """
        SELECT s.name AS schema_name,
               o.name AS object_name,
               c.name AS column_name,
        """ + ColumnTypeExpression + """
               AS full_type,
               c.is_nullable,
               CASE WHEN ic.object_id IS NOT NULL THEN 1 ELSE 0 END AS is_primary_key,
               c.is_identity,
               ISNULL(idc.seed_value, 1) AS identity_seed,
               ISNULL(idc.increment_value, 1) AS identity_increment,
               dc.definition AS default_definition
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        JOIN sys.columns c ON c.object_id = o.object_id
        JOIN sys.types t ON t.user_type_id = c.user_type_id
        LEFT JOIN sys.index_columns ic
               ON ic.object_id = o.object_id AND ic.column_id = c.column_id
        LEFT JOIN sys.indexes ixi
               ON ixi.object_id = ic.object_id AND ixi.index_id = ic.index_id AND ixi.is_primary_key = 1
        LEFT JOIN sys.identity_columns idc
               ON idc.object_id = o.object_id AND idc.column_id = c.column_id
        OUTER APPLY (
            SELECT TOP (1) d.definition
            FROM sys.default_constraints d
            WHERE d.parent_object_id = o.object_id AND d.parent_column_id = c.column_id
        ) dc
        WHERE o.is_ms_shipped = 0 AND o.type IN ('U', 'V', 'IF', 'TF')
        """;

    /// <summary>
    /// All table/view columns in one batch. Column order: schema_name, object_name,
    /// column_name, full_type, is_nullable, is_primary_key, is_identity,
    /// identity_seed, identity_increment, default_definition.
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCore + "ORDER BY s.name, o.name, c.column_id";

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCore +
               $"AND s.name = '{EscapeLiteral(schema)}' AND o.name = '{EscapeLiteral(table)}'\n" +
               "ORDER BY c.column_id";
    }

    /// <summary>
    /// Foreign keys of the current database. Column order: constraint_name,
    /// table_schema, table_name, column_name, referenced_schema, referenced_table,
    /// referenced_column.
    /// </summary>
    public const string ForeignKeysSql =
        """
        SELECT fk.name AS constraint_name,
               OBJECT_SCHEMA_NAME(fk.parent_object_id) AS table_schema,
               OBJECT_NAME(fk.parent_object_id) AS table_name,
               pc.name AS column_name,
               OBJECT_SCHEMA_NAME(fk.referenced_object_id) AS referenced_schema,
               OBJECT_NAME(fk.referenced_object_id) AS referenced_table,
               rc.name AS referenced_column
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.columns pc ON pc.object_id = fk.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.columns rc ON rc.object_id = fk.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        ORDER BY table_schema, table_name, fk.name, fkc.constraint_column_id
        """;

    /// <summary>Definition text of a view/routine (from sys.sql_modules).</summary>
    public static string DefinitionSql(string schema, string objectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        return $"""
            SELECT m.definition
            FROM sys.sql_modules m
            JOIN sys.objects o ON o.object_id = m.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = '{EscapeLiteral(schema)}' AND o.name = '{EscapeLiteral(objectName)}'
            """;
    }

    /// <summary>
    /// Session monitor rows (sys.dm_exec_sessions joined to dm_exec_connections,
    /// user sessions only) for host session grids. Column order: session_id,
    /// host_process_id, login_name, program_name, login_time, status, host_name,
    /// client_net_address, nt_user_name, db_name.
    /// </summary>
    public const string MonitorSessionsSql =
        """
        SELECT s.session_id, s.host_process_id, s.login_name, s.program_name,
               s.login_time, s.status, s.host_name, c.client_net_address, s.nt_user_name,
               DB_NAME(s.database_id) AS db_name
        FROM sys.dm_exec_sessions s
        JOIN sys.dm_exec_connections c ON c.session_id = s.session_id
        WHERE s.session_id > 50
        ORDER BY s.login_time DESC
        """;

    /// <summary>
    /// Running-request monitor rows (sys.dm_exec_requests with session/connection
    /// and SQL text, user sessions only) for host query grids. Column order:
    /// session_id, client_net_address, login_name, sql_text (300 chars),
    /// req_status, start_time, wait_type, wait_time.
    /// </summary>
    public const string MonitorQueriesSql =
        """
        SELECT r.session_id, c.client_net_address, s.login_name,
               SUBSTRING(t.text, 1, 300) AS sql_text,
               r.status AS req_status, r.start_time, r.wait_type, r.wait_time
        FROM sys.dm_exec_requests r
        JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
        JOIN sys.dm_exec_connections c ON c.session_id = s.session_id
        CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) t
        WHERE r.session_id > 50
        ORDER BY r.start_time
        """;

    /// <summary>Terminates a SQL Server session (KILL).</summary>
    public static string KillSessionSql(int sessionId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sessionId);
        return $"KILL {sessionId}";
    }

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
