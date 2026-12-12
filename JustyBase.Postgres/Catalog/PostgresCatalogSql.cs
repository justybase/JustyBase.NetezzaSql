namespace JustyBase.Postgres.Catalog;

/// <summary>
/// Reusable PostgreSQL catalog statements (<c>pg_catalog</c> / <c>information_schema</c>).
/// <see cref="ObjectsSql"/> and <see cref="ColumnsSql"/> keep the ordinal layout the
/// Avalonia <c>DatabaseService</c> base reads (id, name, description, schema, type,
/// owner, createdate[, parent[, status]]) with loader-only columns appended at the end,
/// so one statement serves both hosts.
/// </summary>
public static class PostgresCatalogSql
{
    /// <summary>All connectable, non-template databases. Column order: datname.</summary>
    public const string DatabasesSql =
        """
        SELECT datname
        FROM pg_catalog.pg_database
        WHERE datallowconn
          AND NOT datistemplate
        ORDER BY datname
        """;

    /// <summary>User schemas of the current database (excludes pg_catalog / information_schema / pg_toast*).</summary>
    public const string SchemasSql =
        """
        SELECT schema_name
        FROM information_schema.schemata
        WHERE schema_name NOT IN ('pg_catalog', 'information_schema')
          AND schema_name NOT LIKE 'pg_toast%'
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
            c.oid::int AS object_id,
            c.relname AS object_name,
            obj_description(c.oid) AS description,
            n.nspname AS table_schema,
            CASE c.relkind
                WHEN 'v' THEN 'VIEW'
                WHEN 'm' THEN 'MATERIALIZED VIEW'
                WHEN 'f' THEN 'TABLE'
                WHEN 'p' THEN 'TABLE'
                WHEN 'r' THEN 'TABLE'
                ELSE 'TABLE'
            END AS table_type,
            pg_get_userbyid(c.relowner) AS owner,
            NULL::timestamp AS createdatetime,
            NULL::text AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('v', 'm', 'p', 'r', 'f')
          AND NOT c.relispartition
          AND c.relname IS NOT NULL
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname !~ '^pg_toast'
          AND n.nspname !~ '^pg_temp'

        UNION ALL

        SELECT
            child.oid::int AS object_id,
            child.relname AS object_name,
            format('PARTITION OF %I.%I %s', parent_ns.nspname, parent.relname, pg_get_expr(child.relpartbound, child.oid, true)) AS description,
            child_ns.nspname AS table_schema,
            'PARTITION' AS table_type,
            pg_get_userbyid(child.relowner) AS owner,
            NULL::timestamp AS createdatetime,
            parent.relname AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_inherits inh
        JOIN pg_catalog.pg_class parent ON parent.oid = inh.inhparent
        JOIN pg_catalog.pg_namespace parent_ns ON parent_ns.oid = parent.relnamespace
        JOIN pg_catalog.pg_class child ON child.oid = inh.inhrelid
        JOIN pg_catalog.pg_namespace child_ns ON child_ns.oid = child.relnamespace
        WHERE child_ns.nspname NOT IN ('pg_catalog', 'information_schema')
          AND child_ns.nspname !~ '^pg_toast'
          AND child_ns.nspname !~ '^pg_temp'

        UNION ALL

        SELECT
            p.oid::int AS object_id,
            p.proname AS object_name,
            d.description AS description,
            n.nspname AS table_schema,
            CASE p.prokind
                WHEN 'p' THEN 'PROCEDURE'
                ELSE 'FUNCTION'
            END AS table_type,
            pg_get_userbyid(p.proowner) AS owner,
            NULL::timestamp AS createdatetime,
            NULL::text AS parent_object_name,
            p.proname || '(' || COALESCE(pg_get_function_identity_arguments(p.oid), '') || ')' AS signature
        FROM pg_catalog.pg_proc p
        JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
        LEFT JOIN pg_catalog.pg_description d
            ON d.objoid = p.oid
            AND d.classoid = 'pg_proc'::regclass
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND p.prokind IN ('p', 'f')

        UNION ALL

        SELECT
            c.oid::int AS object_id,
            c.relname AS object_name,
            obj_description(c.oid) AS description,
            n.nspname AS table_schema,
            'SEQUENCE' AS table_type,
            pg_get_userbyid(c.relowner) AS owner,
            NULL::timestamp AS createdatetime,
            NULL::text AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind = 'S'
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname !~ '^pg_toast'
          AND n.nspname !~ '^pg_temp'

        UNION ALL

        SELECT
            idx.oid::int AS object_id,
            idx.relname AS object_name,
            pg_get_indexdef(i.indexrelid) AS description,
            idx_ns.nspname AS table_schema,
            'INDEX' AS table_type,
            pg_get_userbyid(idx.relowner) AS owner,
            NULL::timestamp AS createdatetime,
            tbl.relname AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_index i
        JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
        JOIN pg_catalog.pg_class tbl ON tbl.oid = i.indrelid
        JOIN pg_catalog.pg_namespace idx_ns ON idx_ns.oid = idx.relnamespace
        LEFT JOIN pg_catalog.pg_constraint con ON con.conindid = i.indexrelid
        WHERE idx_ns.nspname NOT IN ('pg_catalog', 'information_schema')
          AND idx_ns.nspname !~ '^pg_toast'
          AND idx_ns.nspname !~ '^pg_temp'
          AND con.oid IS NULL

        UNION ALL

        SELECT
            t.oid::int AS object_id,
            t.tgname AS object_name,
            NULL::text AS description,
            tn.nspname AS table_schema,
            'TRIGGER' AS table_type,
            pg_get_userbyid(tc.relowner) AS owner,
            NULL::timestamp AS createdatetime,
            tc.relname AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_trigger t
        JOIN pg_catalog.pg_class tc ON tc.oid = t.tgrelid
        JOIN pg_catalog.pg_namespace tn ON tn.oid = tc.relnamespace
        WHERE NOT t.tgisinternal
          AND tn.nspname NOT IN ('pg_catalog', 'information_schema')
          AND tn.nspname !~ '^pg_toast'
          AND tn.nspname !~ '^pg_temp'

        UNION ALL

        SELECT
            ty.oid::int AS object_id,
            ty.typname AS object_name,
            obj_description(ty.oid) AS description,
            n.nspname AS table_schema,
            'TYPE' AS table_type,
            pg_get_userbyid(ty.typowner) AS owner,
            NULL::timestamp AS createdatetime,
            NULL::text AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_type ty
        JOIN pg_catalog.pg_namespace n ON n.oid = ty.typnamespace
        WHERE ty.typtype = 'e'
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')

        UNION ALL

        SELECT
            e.oid::int AS object_id,
            e.extname AS object_name,
            NULL::text AS description,
            n.nspname AS table_schema,
            'EXTENSION' AS table_type,
            pg_get_userbyid(e.extowner) AS owner,
            NULL::timestamp AS createdatetime,
            NULL::text AS parent_object_name,
            NULL::text AS signature
        FROM pg_catalog.pg_extension e
        JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace
        """;

    private const string ColumnsSelectCore =
        """
        SELECT
            c.oid::int AS object_id,
            col.column_name,
            pg_catalog.col_description(c.oid, att.attnum) AS description,
            pg_catalog.format_type(att.atttypid, att.atttypmod)
                || CASE WHEN col.is_nullable = 'NO' THEN ' NOT NULL' ELSE '' END AS full_type_name,
            CASE WHEN col.is_nullable = 'NO' THEN TRUE ELSE FALSE END AS attnotnull,
            col.column_default,
            col.table_schema AS table_schema,
            col.table_name AS table_name,
            EXISTS (
                SELECT 1
                FROM pg_catalog.pg_index i
                WHERE i.indrelid = c.oid
                  AND i.indisprimary
                  AND att.attnum = ANY (string_to_array(i.indkey::text, ' ')::int[])
            ) AS is_primary_key,
            col.collation_schema,
            col.collation_name
        FROM information_schema.columns col
        JOIN pg_catalog.pg_class c
            ON c.relname = col.table_name
        JOIN pg_catalog.pg_namespace n
            ON n.oid = c.relnamespace
            AND n.nspname = col.table_schema
        JOIN pg_catalog.pg_attribute att
            ON att.attrelid = c.oid
            AND att.attname = col.column_name
            AND att.attnum > 0
            AND NOT att.attisdropped
        WHERE col.table_schema NOT IN ('pg_catalog', 'information_schema')
          AND col.table_schema !~ '^pg_toast'
          AND col.table_schema !~ '^pg_temp'
        """;

    /// <summary>
    /// All table/view columns in one batch. Column order (host-base ordinals first):
    /// object_id, column_name, description, full_type_name, attnotnull, column_default
    /// [, table_schema, table_name, is_primary_key, collation_schema, collation_name].
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCore + "ORDER BY c.oid, col.ordinal_position;";

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCore +
               $"\n  AND col.table_schema = '{EscapeLiteral(schema)}' AND col.table_name = '{EscapeLiteral(table)}'\n" +
               "ORDER BY col.ordinal_position;";
    }

    /// <summary>
    /// Column definitions for DDL rendering. Column order:
    /// column_name, data_type (format_type), is_nullable (YES/NO), column_default,
    /// collation_schema, collation_name.
    /// </summary>
    public static string ColumnDefinitionsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT
                col.column_name,
                pg_catalog.format_type(att.atttypid, att.atttypmod) AS data_type,
                col.is_nullable,
                col.column_default,
                col.collation_schema,
                col.collation_name
            FROM information_schema.columns col
            JOIN pg_catalog.pg_class c
                ON c.relname = col.table_name
            JOIN pg_catalog.pg_namespace n
                ON n.oid = c.relnamespace
                AND n.nspname = col.table_schema
            JOIN pg_catalog.pg_attribute att
                ON att.attrelid = c.oid
                AND att.attname = col.column_name
                AND att.attnum > 0
                AND NOT att.attisdropped
            WHERE col.table_schema = '{{EscapeLiteral(schema)}}'
              AND col.table_name = '{{EscapeLiteral(table)}}'
            ORDER BY col.ordinal_position;
            """;
    }

    /// <summary>Named constraints of one table. Column order: constraint_name, definition, constraint_kind.</summary>
    public static string ConstraintsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT
                con.conname,
                pg_catalog.pg_get_constraintdef(con.oid, true) AS definition,
                con.contype::text AS constraint_kind
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_class rel ON rel.oid = con.conrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = rel.relnamespace
            WHERE n.nspname = '{{EscapeLiteral(schema)}}'
              AND rel.relname = '{{EscapeLiteral(table)}}'
            ORDER BY
                CASE con.contype
                    WHEN 'p' THEN 0
                    WHEN 'u' THEN 1
                    WHEN 'f' THEN 2
                    WHEN 'x' THEN 3
                    WHEN 'c' THEN 4
                    ELSE 5
                END,
                con.conname;
            """;
    }

    /// <summary>Standalone trigger definitions of one table (pg_get_triggerdef, no semicolon handling).</summary>
    public static string TriggersSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT pg_catalog.pg_get_triggerdef(t.oid, true) AS trigger_ddl
            FROM pg_catalog.pg_trigger t
            JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = '{{EscapeLiteral(schema)}}'
              AND c.relname = '{{EscapeLiteral(table)}}'
              AND NOT t.tgisinternal
            ORDER BY t.tgname;
            """;
    }

    /// <summary>Standalone (non-constraint) index definitions of one table (pg_get_indexdef).</summary>
    public static string IndexesSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT pg_catalog.pg_get_indexdef(i.indexrelid) AS index_ddl
            FROM pg_catalog.pg_index i
            JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
            JOIN pg_catalog.pg_class tbl ON tbl.oid = i.indrelid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = tbl.relnamespace
            LEFT JOIN pg_catalog.pg_constraint con ON con.conindid = i.indexrelid
            WHERE ns.nspname = '{{EscapeLiteral(schema)}}'
              AND tbl.relname = '{{EscapeLiteral(table)}}'
              AND con.oid IS NULL
            ORDER BY idx.relname;
            """;
    }

    /// <summary>Definition of one named index (pg_get_indexdef), filtered by schema/name literals.</summary>
    public static string IndexDefinitionSql(string schema, string indexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexName);
        return
            $$"""
            SELECT pg_catalog.pg_get_indexdef(i.indexrelid)
            FROM pg_catalog.pg_index i
            JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = idx.relnamespace
            WHERE ns.nspname = '{{EscapeLiteral(schema)}}'
              AND idx.relname = '{{EscapeLiteral(indexName)}}';
            """;
    }

    /// <summary>Partition key clause of one partitioned table (pg_get_partkeydef); one row, empty when not partitioned.</summary>
    public static string PartitionBySql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT pg_catalog.pg_get_partkeydef(c.oid)
            FROM pg_catalog.pg_partitioned_table pt
            JOIN pg_catalog.pg_class c ON c.oid = pt.partrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = '{{EscapeLiteral(schema)}}'
              AND c.relname = '{{EscapeLiteral(table)}}';
            """;
    }

    /// <summary>Child-partition CREATE TABLE statements of one partitioned table.</summary>
    public static string PartitionChildrenSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT
                format(
                    'CREATE TABLE IF NOT EXISTS %I.%I PARTITION OF %I.%I %s;',
                    child_ns.nspname,
                    child.relname,
                    parent_ns.nspname,
                    parent.relname,
                    pg_get_expr(child.relpartbound, child.oid, true)) AS ddl
            FROM pg_catalog.pg_inherits inh
            JOIN pg_catalog.pg_class parent ON parent.oid = inh.inhparent
            JOIN pg_catalog.pg_namespace parent_ns ON parent_ns.oid = parent.relnamespace
            JOIN pg_catalog.pg_class child ON child.oid = inh.inhrelid
            JOIN pg_catalog.pg_namespace child_ns ON child_ns.oid = child.relnamespace
            WHERE parent_ns.nspname = '{{EscapeLiteral(schema)}}'
              AND parent.relname = '{{EscapeLiteral(table)}}'
            ORDER BY child.relname;
            """;
    }

    /// <summary>Definition of one named partition-lite entry (CREATE TABLE ... PARTITION OF ...).</summary>
    public static string PartitionDefinitionSql(string schema, string partitionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        return
            $$"""
            SELECT
                format(
                    'CREATE TABLE IF NOT EXISTS %I.%I PARTITION OF %I.%I %s;',
                    child_ns.nspname,
                    child.relname,
                    parent_ns.nspname,
                    parent.relname,
                    pg_get_expr(child.relpartbound, child.oid, true)) AS ddl
            FROM pg_catalog.pg_inherits inh
            JOIN pg_catalog.pg_class parent ON parent.oid = inh.inhparent
            JOIN pg_catalog.pg_namespace parent_ns ON parent_ns.oid = parent.relnamespace
            JOIN pg_catalog.pg_class child ON child.oid = inh.inhrelid
            JOIN pg_catalog.pg_namespace child_ns ON child_ns.oid = child.relnamespace
            WHERE child_ns.nspname = '{{EscapeLiteral(schema)}}'
              AND child.relname = '{{EscapeLiteral(partitionName)}}';
            """;
    }

    /// <summary>
    /// Foreign keys of one schema (optionally one child table). Column order:
    /// constraint_name, table_name, column_name, referenced_table, referenced_column,
    /// referenced_schema. Composite keys stay paired via positional unnest of
    /// conkey/confkey.
    /// </summary>
    public static string ForeignKeysSql(string schema, string? table = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        var tableFilter = string.IsNullOrWhiteSpace(table)
            ? string.Empty
            : $"AND child.relname = '{EscapeLiteral(table)}'";
        return
            $$"""
            SELECT con.conname,
                   child.relname,
                   att.attname,
                   parent.relname,
                   patt.attname,
                   pn.nspname
            FROM pg_constraint con
            JOIN pg_class child ON child.oid = con.conrelid
            JOIN pg_namespace nsp ON nsp.oid = child.relnamespace
            JOIN pg_class parent ON parent.oid = con.confrelid
            JOIN pg_namespace pn ON pn.oid = parent.relnamespace
            JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY
                 AS keys(child_attnum, parent_attnum, ord) ON TRUE
            JOIN pg_attribute att ON att.attrelid = con.conrelid AND att.attnum = keys.child_attnum
            JOIN pg_attribute patt ON patt.attrelid = con.confrelid AND patt.attnum = keys.parent_attnum
            WHERE con.contype = 'f'
              AND nsp.nspname = '{{EscapeLiteral(schema)}}'
              {{tableFilter}}
            ORDER BY child.relname, con.conname, keys.ord;
            """;
    }

    /// <summary>
    /// Relation edges for schema browsers. Column order: constraint_name, other_table.
    /// When <paramref name="byReferencedTable"/> is true, <paramref name="table"/> is the
    /// referenced (parent) table and other_table is each referencing child; otherwise
    /// the reverse.
    /// </summary>
    public static string RelationsSql(string schema, string table, bool byReferencedTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var otherExpression = byReferencedTable ? "child.relname" : "parent.relname";
        var where =
            $"WHERE con.contype = 'f' AND {(byReferencedTable
                ? $"pn.nspname = '{EscapeLiteral(schema)}' AND parent.relname = '{EscapeLiteral(table)}'"
                : $"nsp.nspname = '{EscapeLiteral(schema)}' AND child.relname = '{EscapeLiteral(table)}'")}";
        return
            $$"""
            SELECT DISTINCT con.conname AS constraint_name,
                   {{otherExpression}} AS other_table
            FROM pg_constraint con
            JOIN pg_class child ON child.oid = con.conrelid
            JOIN pg_namespace nsp ON nsp.oid = child.relnamespace
            JOIN pg_class parent ON parent.oid = con.confrelid
            JOIN pg_namespace pn ON pn.oid = parent.relnamespace
            {{where}}
            ORDER BY con.conname;
            """;
    }

    /// <summary>
    /// Procedure definitions for the host procedure cache (prokind = 'p' only).
    /// Column order: procedure_schema, routine_definition, id, returns,
    /// executedasowner, description, procedure_signature, arguments, external_language.
    /// </summary>
    public static string ProceduresSql(string? objectFilterName = null)
    {
        var filterCondition = string.IsNullOrWhiteSpace(objectFilterName)
            ? string.Empty
            : $"AND p.proname ILIKE '%{EscapeLiteral(objectFilterName)}%'";

        return
            $$"""
            SELECT
                n.nspname AS procedure_schema,
                pg_get_functiondef(p.oid) AS routine_definition,
                p.oid::int AS id,
                pg_catalog.format_type(p.prorettype, NULL) AS returns,
                p.prosecdef AS executedasowner,
                d.description AS description,
                p.proname || '(' || COALESCE(pg_get_function_identity_arguments(p.oid), '') || ')' AS procedure_signature,
                '(' || COALESCE(pg_get_function_identity_arguments(p.oid), '') || ')' AS arguments,
                l.lanname AS external_language
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            JOIN pg_catalog.pg_language l ON l.oid = p.prolang
            LEFT JOIN pg_catalog.pg_description d
                ON d.objoid = p.oid
                AND d.classoid = 'pg_proc'::regclass
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND p.prokind = 'p'
              {{filterCondition}};
            """;
    }

    /// <summary>
    /// Routine definitions (procedures and functions). Same column shape as
    /// <see cref="ProceduresSql"/>, filtered by an optional name substring.
    /// </summary>
    public static string RoutinesSql(string? objectFilterName = null)
    {
        var filterCondition = string.IsNullOrWhiteSpace(objectFilterName)
            ? string.Empty
            : $"AND p.proname ILIKE '%{EscapeLiteral(objectFilterName)}%'";

        return
            $$"""
            SELECT
                n.nspname AS procedure_schema,
                pg_get_functiondef(p.oid) AS routine_definition,
                p.oid::int AS id,
                pg_catalog.format_type(p.prorettype, NULL) AS returns,
                p.prosecdef AS executedasowner,
                d.description AS description,
                p.proname || '(' || COALESCE(pg_get_function_identity_arguments(p.oid), '') || ')' AS procedure_signature,
                '(' || COALESCE(pg_get_function_identity_arguments(p.oid), '') || ')' AS arguments,
                l.lanname AS external_language
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            JOIN pg_catalog.pg_language l ON l.oid = p.prolang
            LEFT JOIN pg_catalog.pg_description d
                ON d.objoid = p.oid
                AND d.classoid = 'pg_proc'::regclass
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND p.prokind IN ('p', 'f')
              {{filterCondition}};
            """;
    }

    /// <summary>All view/materialized-view definitions. Column order: schema_name, view_name, definition.</summary>
    public const string ViewsSql =
        """
        SELECT schemaname, viewname, definition FROM pg_views
        UNION ALL
        SELECT schemaname, matviewname, definition FROM pg_matviews
        """;

    /// <summary>Definition of one view or materialized view. Column order: definition, is_matview.</summary>
    public static string ViewDefinitionSql(string schema, string viewName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        return
            $$"""
            SELECT definition, false AS is_matview
            FROM pg_views
            WHERE schemaname = '{{EscapeLiteral(schema)}}' AND viewname = '{{EscapeLiteral(viewName)}}'
            UNION ALL
            SELECT definition, true AS is_matview
            FROM pg_matviews
            WHERE schemaname = '{{EscapeLiteral(schema)}}' AND matviewname = '{{EscapeLiteral(viewName)}}'
            """;
    }

    /// <summary>Session monitor rows (pg_stat_activity) for host session grids.</summary>
    public const string MonitorSessionsSql =
        """
        SELECT pid, usename, datname, backend_type, backend_start, state, wait_event_type, client_addr, application_name
        FROM pg_stat_activity ORDER BY pid
        """;

    /// <summary>Running-query monitor rows (pg_stat_activity, non-idle backends with text).</summary>
    public const string MonitorQueriesSql =
        """
        SELECT pid, query, state, query_start, xact_start, usename, client_addr, wait_event_type
        FROM pg_stat_activity
        WHERE query IS NOT NULL AND query <> '' AND state <> 'idle'
        ORDER BY query_start
        """;

    /// <summary>Index/partition overview queries (3 statements) for one table, schema/name as literals.</summary>
    public static string IndexPartitionOverviewSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var schemaLiteral = EscapeLiteral(schema);
        var tableLiteral = EscapeLiteral(table);
        return
            $$"""
            -- 1) Indexes for selected table (including partition index descendants)
            SELECT
                ns.nspname AS table_schema,
                tbl.relname AS table_name,
                idx.relname AS index_name,
                pg_get_indexdef(i.indexrelid) AS index_ddl,
                CASE WHEN idx_inh.inhparent IS NULL THEN 'root_or_regular' ELSE 'partition_child' END AS index_scope
            FROM pg_catalog.pg_index i
            JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
            JOIN pg_catalog.pg_class tbl ON tbl.oid = i.indrelid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = tbl.relnamespace
            LEFT JOIN pg_catalog.pg_inherits idx_inh ON idx_inh.inhrelid = idx.oid
            WHERE ns.nspname = '{{schemaLiteral}}'
              AND tbl.relname = '{{tableLiteral}}'
            ORDER BY index_scope, index_name;

            -- 2) Partition hierarchy and bounds for selected table
            SELECT
                parent_ns.nspname AS parent_schema,
                parent.relname AS parent_table,
                child_ns.nspname AS partition_schema,
                child.relname AS partition_table,
                pg_get_expr(child.relpartbound, child.oid, true) AS partition_bound
            FROM pg_catalog.pg_inherits inh
            JOIN pg_catalog.pg_class parent ON parent.oid = inh.inhparent
            JOIN pg_catalog.pg_namespace parent_ns ON parent_ns.oid = parent.relnamespace
            JOIN pg_catalog.pg_class child ON child.oid = inh.inhrelid
            JOIN pg_catalog.pg_namespace child_ns ON child_ns.oid = child.relnamespace
            WHERE parent_ns.nspname = '{{schemaLiteral}}'
              AND parent.relname = '{{tableLiteral}}'
            ORDER BY partition_schema, partition_table;

            -- 3) Indexes on partition tables
            SELECT
                child_ns.nspname AS partition_schema,
                child.relname AS partition_table,
                idx.relname AS partition_index,
                pg_get_indexdef(i.indexrelid) AS partition_index_ddl
            FROM pg_catalog.pg_inherits inh
            JOIN pg_catalog.pg_class parent ON parent.oid = inh.inhparent
            JOIN pg_catalog.pg_namespace parent_ns ON parent_ns.oid = parent.relnamespace
            JOIN pg_catalog.pg_class child ON child.oid = inh.inhrelid
            JOIN pg_catalog.pg_namespace child_ns ON child_ns.oid = child.relnamespace
            JOIN pg_catalog.pg_index i ON i.indrelid = child.oid
            JOIN pg_catalog.pg_class idx ON idx.oid = i.indexrelid
            WHERE parent_ns.nspname = '{{schemaLiteral}}'
              AND parent.relname = '{{tableLiteral}}'
            ORDER BY partition_schema, partition_table, partition_index;
            """;
    }

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
