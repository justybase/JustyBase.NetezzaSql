namespace JustyBase.MySql.Catalog;

/// <summary>
/// Reusable MySQL catalog statements (<c>information_schema</c>).
/// <see cref="ObjectsSql"/> and <see cref="ColumnsSql"/> keep the ordinal layout the
/// Avalonia <c>DatabaseService</c> base reads (id, name, description, schema, type,
/// owner, createdate[, parent[, status]]) with loader-only columns appended at the end,
/// so one statement serves both hosts. Table object_ids use the same DENSE_RANK over
/// (TABLE_SCHEMA, TABLE_NAME) in both statements — the base matches column intervals
/// to objects by that id.
/// </summary>
public static class MySqlCatalogSql
{
    /// <summary>All schemas (MySQL schemas are databases). Column order: SCHEMA_NAME.</summary>
    public const string DatabasesSql =
        """
        SELECT SCHEMA_NAME FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME
        """;

    /// <summary>Same as <see cref="DatabasesSql"/> (schema == database in MySQL).</summary>
    public const string SchemasSql = DatabasesSql;

    private const string RoutineParametersExpression =
        """
        (SELECT GROUP_CONCAT(CONCAT(p.PARAMETER_MODE, ' ', p.PARAMETER_NAME, ' ', p.DTD_IDENTIFIER)
                              ORDER BY p.ORDINAL_POSITION SEPARATOR ', ')
         FROM information_schema.PARAMETERS p
         WHERE p.SPECIFIC_SCHEMA = r.ROUTINE_SCHEMA AND p.SPECIFIC_NAME = r.SPECIFIC_NAME)
        """;

    /// <summary>
    /// All catalog objects in one batch. Column order (host-base ordinals first):
    /// object_id, object_name, description, table_schema, table_type, owner,
    /// createdatetime, parent_object_name [, signature].
    /// </summary>
    public const string ObjectsSql =
        """
        SELECT object_id, object_name, description, table_schema, table_type, owner,
               createdatetime, parent_object_name, signature
        FROM (
            SELECT
                DENSE_RANK() OVER (ORDER BY TABLE_SCHEMA, TABLE_NAME) AS object_id,
                TABLE_NAME AS object_name,
                TABLE_COMMENT AS description,
                TABLE_SCHEMA AS table_schema,
                TABLE_TYPE AS table_type,
                '' AS owner,
                CREATE_TIME AS createdatetime,
                TABLE_CATALOG AS parent_object_name,
                NULL AS signature
            FROM information_schema.TABLES

            UNION ALL

            SELECT
                1000000 + ROW_NUMBER() OVER (ORDER BY ROUTINE_SCHEMA, ROUTINE_NAME),
                ROUTINE_NAME,
                ROUTINE_COMMENT,
                ROUTINE_SCHEMA,
                ROUTINE_TYPE,
                '',
                CREATED,
                NULL,
                CONCAT(ROUTINE_NAME, '(', COALESCE(
        """ + RoutineParametersExpression + """
                , ''), ')')
            FROM information_schema.ROUTINES r

            UNION ALL

            SELECT
                2000000 + ROW_NUMBER() OVER (ORDER BY TABLE_SCHEMA, INDEX_NAME),
                INDEX_NAME,
                NULL,
                TABLE_SCHEMA,
                'INDEX',
                '',
                NULL,
                TABLE_NAME,
                NULL
            FROM (SELECT DISTINCT TABLE_SCHEMA, INDEX_NAME, TABLE_NAME FROM information_schema.STATISTICS) idx

            UNION ALL

            SELECT
                3000000 + ROW_NUMBER() OVER (ORDER BY TRIGGER_SCHEMA, TRIGGER_NAME),
                TRIGGER_NAME,
                NULL,
                TRIGGER_SCHEMA,
                'TRIGGER',
                '',
                CREATED,
                EVENT_OBJECT_TABLE,
                NULL
            FROM information_schema.TRIGGERS
        ) all_objects
        """;

    private const string ColumnsSelectCore =
        """
        SELECT
            RF.REF_ID AS object_id
            , C.COLUMN_NAME
            , C.COLUMN_COMMENT AS description
            , C.COLUMN_TYPE AS full_type_name
            , CASE WHEN C.IS_NULLABLE = 'NO' THEN 1 ELSE 0 END AS attnotnull
            , C.COLUMN_DEFAULT
            , C.TABLE_SCHEMA AS table_schema
            , C.TABLE_NAME AS table_name
            , CASE WHEN C.COLUMN_KEY = 'PRI' THEN 1 ELSE 0 END AS is_primary_key
            , C.EXTRA AS extra
        FROM INFORMATION_SCHEMA.COLUMNS C
        JOIN
        (
            SELECT
                DENSE_RANK() OVER (ORDER BY I.TABLE_SCHEMA, I.TABLE_NAME) AS REF_ID
                , I.TABLE_NAME
                , I.TABLE_SCHEMA
            FROM INFORMATION_SCHEMA.TABLES I
        ) RF ON RF.TABLE_SCHEMA = C.TABLE_SCHEMA AND RF.TABLE_NAME = C.TABLE_NAME
        """;

    /// <summary>
    /// All table/view columns in one batch. Column order (host-base ordinals first):
    /// object_id, column_name, description, full_type_name, attnotnull, column_default
    /// [, table_schema, table_name, is_primary_key, extra].
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCore + "\nORDER BY RF.REF_ID, C.ORDINAL_POSITION;";

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCore +
               $"\nWHERE C.TABLE_SCHEMA = '{EscapeLiteral(schema)}' AND C.TABLE_NAME = '{EscapeLiteral(table)}'\n" +
               "ORDER BY C.ORDINAL_POSITION;";
    }

    /// <summary>
    /// Foreign keys of one schema (optionally one child table). Column order:
    /// constraint_name, table_name, column_name, referenced_table_name,
    /// referenced_column_name, referenced_table_schema.
    /// </summary>
    public static string ForeignKeysSql(string schema, string? table = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        var tableFilter = string.IsNullOrWhiteSpace(table)
            ? string.Empty
            : $"AND kcu.table_name = '{EscapeLiteral(table)}'";
        return
            $$"""
            SELECT kcu.constraint_name, kcu.table_name, kcu.column_name,
                   kcu.referenced_table_name, kcu.referenced_column_name,
                   kcu.referenced_table_schema
            FROM information_schema.KEY_COLUMN_USAGE kcu
            JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
              ON rc.constraint_name = kcu.constraint_name
             AND rc.constraint_schema = kcu.constraint_schema
            WHERE kcu.constraint_schema = '{{EscapeLiteral(schema)}}'
              AND kcu.referenced_table_name IS NOT NULL
              {{tableFilter}}
            ORDER BY kcu.table_name, kcu.constraint_name, kcu.ordinal_position;
            """;
    }

    /// <summary>
    /// Relation edges for schema browsers. Column order: CONSTRAINT_NAME, OTHER_TABLE.
    /// When <paramref name="byReferencedTable"/> is true, <paramref name="table"/> is the
    /// referenced (parent) table and OTHER_TABLE is each referencing child; otherwise
    /// the reverse.
    /// </summary>
    public static string RelationsSql(string schema, string table, bool byReferencedTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var otherExpression = byReferencedTable ? "kcu.TABLE_NAME" : "rc.REFERENCED_TABLE_NAME";
        var where = byReferencedTable
            ? $"rc.REFERENCED_TABLE_NAME = '{EscapeLiteral(table)}' AND rc.TABLE_SCHEMA = '{EscapeLiteral(schema)}'"
            : $"kcu.TABLE_NAME = '{EscapeLiteral(table)}' AND kcu.TABLE_SCHEMA = '{EscapeLiteral(schema)}'";
        return
            $$"""
            SELECT DISTINCT kcu.CONSTRAINT_NAME AS CONSTRAINT_NAME,
                   {{otherExpression}} AS OTHER_TABLE
            FROM information_schema.KEY_COLUMN_USAGE kcu
            JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
              ON rc.CONSTRAINT_NAME = kcu.CONSTRAINT_NAME AND rc.CONSTRAINT_SCHEMA = kcu.TABLE_SCHEMA
            WHERE {{where}}
            """;
    }

    /// <summary>
    /// Routine definitions for the host procedure cache (procedures and functions).
    /// Column order: procedure_schema, routine_definition, id, returns,
    /// executedasowner, description, procedure_signature, arguments, external_language.
    /// The definition is the routine body (ROUTINE_DEFINITION), matching what the
    /// Avalonia procedure cache stores as ProcedureSource.
    /// </summary>
    public static string ProceduresSql(string? objectFilterName = null)
    {
        var filterCondition = string.IsNullOrWhiteSpace(objectFilterName)
            ? string.Empty
            : $"AND r.ROUTINE_NAME LIKE '%{EscapeLiteral(objectFilterName)}%'";

        return
            $$"""
            SELECT
                r.ROUTINE_SCHEMA AS procedure_schema,
                r.ROUTINE_DEFINITION AS routine_definition,
                CAST(ROW_NUMBER() OVER (ORDER BY r.ROUTINE_SCHEMA, r.ROUTINE_NAME) AS SIGNED) AS id,
                NULL AS returns,
                CAST(0 AS SIGNED) AS executedasowner,
                r.ROUTINE_COMMENT AS description,
                CONCAT(r.ROUTINE_NAME, '(', COALESCE(
            """ + RoutineParametersExpression + """
                , ''), ')') AS procedure_signature,
                CONCAT('(', COALESCE(
            """ + RoutineParametersExpression + """
                , ''), ')') AS arguments,
                r.EXTERNAL_LANGUAGE AS external_language
            FROM information_schema.ROUTINES r
            WHERE r.ROUTINE_TYPE = 'PROCEDURE'
              {{filterCondition}};
            """;
    }

    /// <summary>Routine definitions (procedures and functions), same shape as <see cref="ProceduresSql"/>.</summary>
    public static string RoutinesSql(string? objectFilterName = null)
    {
        var filterCondition = string.IsNullOrWhiteSpace(objectFilterName)
            ? string.Empty
            : $"AND r.ROUTINE_NAME LIKE '%{EscapeLiteral(objectFilterName)}%'";

        return
            $$"""
            SELECT
                r.ROUTINE_SCHEMA AS procedure_schema,
                r.ROUTINE_DEFINITION AS routine_definition,
                CAST(ROW_NUMBER() OVER (ORDER BY r.ROUTINE_SCHEMA, r.ROUTINE_NAME) AS SIGNED) AS id,
                NULL AS returns,
                CAST(0 AS SIGNED) AS executedasowner,
                r.ROUTINE_COMMENT AS description,
                CONCAT(r.ROUTINE_NAME, '(', COALESCE(
            """ + RoutineParametersExpression + """
                , ''), ')') AS procedure_signature,
                CONCAT('(', COALESCE(
            """ + RoutineParametersExpression + """
                , ''), ')') AS arguments,
                r.EXTERNAL_LANGUAGE AS external_language
            FROM information_schema.ROUTINES r
              {{filterCondition}};
            """;
    }

    /// <summary>Definition of one view. Column order: definition, is_matview (always false for MySQL).</summary>
    public static string ViewDefinitionSql(string schema, string viewName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        return
            $$"""
            SELECT VIEW_DEFINITION AS definition, false AS is_matview
            FROM information_schema.VIEWS
            WHERE TABLE_SCHEMA = '{{EscapeLiteral(schema)}}' AND TABLE_NAME = '{{EscapeLiteral(viewName)}}'
            """;
    }

    /// <summary>
    /// <c>SHOW CREATE TABLE</c> for one table with backtick-quoted identifiers.
    /// Column order: Table, Create Table.
    /// </summary>
    public static string ShowCreateTableSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return $"SHOW CREATE TABLE {QuoteIdentifier(schema)}.{QuoteIdentifier(table)}";
    }

    /// <summary>Quotes a MySQL identifier with backticks (doubling embedded backticks).</summary>
    public static string QuoteIdentifier(string value) =>
        "`" + value.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
