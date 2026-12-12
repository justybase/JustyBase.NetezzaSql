namespace JustyBase.Oracle.Catalog;

/// <summary>
/// Reusable Oracle catalog statements (<c>ALL_*</c> views). <see cref="ObjectsSql"/>
/// and the <c>ColumnsSql*</c> family keep the ordinal layout the Avalonia
/// <c>DatabaseService</c> base reads, with loader-only columns appended at the end,
/// so one statement serves both hosts. The 12.2+ IDENTITY suffix variant exists
/// because <c>IDENTITY_COLUMN</c> is absent on older releases.
/// </summary>
public static class OracleCatalogSql
{
    /// <summary>All schemas (users). Column order: USERNAME.</summary>
    public const string SchemasSql =
        """
        SELECT USERNAME FROM ALL_USERS ORDER BY USERNAME
        """;

    /// <summary>
    /// All catalog objects in one batch. Column order (host-base ordinals):
    /// object_id, object_name, description, schema, object_type, owner,
    /// created, parent_name, status.
    /// </summary>
    public const string ObjectsSql =
        """
            SELECT
                O.OBJECT_ID
                , O.OBJECT_NAME
                , C.COMMENTS AS DESC_
                , O.OWNER AS SCHEMA_
                , O.OBJECT_TYPE
                , O.OWNER AS SCHEMA_
                , O.CREATED
                , NULL AS PARENT_NAME
                , O.STATUS
            FROM
                ALL_OBJECTS O
            LEFT JOIN ALL_TAB_COMMENTS C
                ON C.OWNER = O.OWNER
               AND C.TABLE_NAME = O.OBJECT_NAME
               AND C.TABLE_TYPE = CASE O.OBJECT_TYPE
                        WHEN 'TABLE' THEN 'TABLE'
                        WHEN 'VIEW' THEN 'VIEW'
                        WHEN 'MATERIALIZED VIEW' THEN 'MATERIALIZED VIEW'
                        ELSE ''
                    END
            WHERE
                O.OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TYPE','SEQUENCE','SYNONYM','TRIGGER','INDEX')
                AND NOT (
                    O.OBJECT_TYPE = 'TABLE'
                    AND EXISTS (
                        SELECT 1 FROM ALL_OBJECTS MV
                        WHERE MV.OWNER = O.OWNER
                          AND MV.OBJECT_NAME = O.OBJECT_NAME
                          AND MV.OBJECT_TYPE = 'MATERIALIZED VIEW'
                    )
                )
            UNION ALL
            SELECT
                T.OBJECT_ID
                , P.TABLE_NAME || '.' || P.PARTITION_NAME
                , NULL AS DESC_
                , P.TABLE_OWNER AS SCHEMA_
                , 'PARTITION' AS OBJECT_TYPE
                , P.TABLE_OWNER AS OWNER
                , T.CREATED
                , P.TABLE_NAME AS PARENT_NAME
                , 'VALID' AS STATUS
            FROM ALL_TAB_PARTITIONS P
            JOIN ALL_OBJECTS T
                ON T.OWNER = P.TABLE_OWNER
               AND T.OBJECT_NAME = P.TABLE_NAME
               AND T.OBJECT_TYPE = 'TABLE'
            UNION ALL
            SELECT
                T.OBJECT_ID
                , S.TABLE_NAME || '.' || S.SUBPARTITION_NAME
                , NULL AS DESC_
                , S.TABLE_OWNER AS SCHEMA_
                , 'SUBPARTITION' AS OBJECT_TYPE
                , S.TABLE_OWNER AS OWNER
                , T.CREATED
                , S.TABLE_NAME AS PARENT_NAME
                , 'VALID' AS STATUS
            FROM ALL_TAB_SUBPARTITIONS S
            JOIN ALL_OBJECTS T
                ON T.OWNER = S.TABLE_OWNER
               AND T.OBJECT_NAME = S.TABLE_NAME
               AND T.OBJECT_TYPE = 'TABLE'
            ORDER BY
                4, 5, 2
        """;

    // Full Oracle type spelling for a COL/TAB_COLUMNS-shaped alias (alias "COL"):
    // CHAR/BYTE length semantics, NUMBER(p,s), TIMESTAMP(p) with time zone, RAW length.
    private const string ColumnTypeExpression = """
        CASE
            WHEN COL.DATA_TYPE LIKE 'TIMESTAMP%'
                AND INSTR(COL.DATA_TYPE, '(') > 0
                THEN COL.DATA_TYPE
            WHEN COL.DATA_TYPE LIKE 'TIMESTAMP%'
                AND COL.DATA_SCALE IS NOT NULL
                THEN CASE
                    WHEN COL.DATA_TYPE = 'TIMESTAMP'
                        THEN COL.DATA_TYPE || '(' || TO_CHAR(COL.DATA_SCALE) || ')'
                    ELSE 'TIMESTAMP(' || TO_CHAR(COL.DATA_SCALE) || ')' || SUBSTR(COL.DATA_TYPE, 10)
                END
            ELSE COL.DATA_TYPE ||
                CASE
                    WHEN COL.DATA_TYPE IN ('CHAR', 'NCHAR', 'VARCHAR2', 'NVARCHAR2')
                        AND COALESCE(COL.CHAR_LENGTH, 0) > 0
                        THEN '(' || TO_CHAR(COL.CHAR_LENGTH) ||
                            CASE WHEN COL.CHAR_USED = 'C' THEN ' CHAR' ELSE '' END || ')'
                    WHEN COL.DATA_TYPE = 'RAW'
                        AND COALESCE(COL.DATA_LENGTH, 0) > 0
                        THEN '(' || TO_CHAR(COL.DATA_LENGTH) || ')'
                    WHEN COL.DATA_TYPE = 'NUMBER'
                        AND COL.DATA_PRECISION IS NOT NULL
                        AND COALESCE(COL.DATA_SCALE, 0) > 0
                        THEN '(' || TO_CHAR(COL.DATA_PRECISION) || ',' || TO_CHAR(COL.DATA_SCALE) || ')'
                    WHEN COL.DATA_TYPE = 'NUMBER'
                        AND COL.DATA_PRECISION IS NOT NULL
                        THEN '(' || TO_CHAR(COL.DATA_PRECISION) || ')'
                    ELSE ''
                END
        END
        """;

    private const string ColumnsFromCore = """
            FROM
                ALL_TAB_COLUMNS COL
            JOIN ALL_OBJECTS OB
                ON COL.OWNER = OB.OWNER
               AND COL.TABLE_NAME = OB.OBJECT_NAME
               AND OB.OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW')
               AND NOT (
                    OB.OBJECT_TYPE = 'TABLE'
                    AND EXISTS (
                        SELECT 1 FROM ALL_OBJECTS MV
                        WHERE MV.OWNER = OB.OWNER
                          AND MV.OBJECT_NAME = OB.OBJECT_NAME
                          AND MV.OBJECT_TYPE = 'MATERIALIZED VIEW'
                    )
               )
            LEFT JOIN ALL_COL_COMMENTS CC
                ON CC.OWNER = COL.OWNER
               AND CC.TABLE_NAME = COL.TABLE_NAME
               AND CC.COLUMN_NAME = COL.COLUMN_NAME
        """;

    private static string ColumnsSelectCore(string identitySuffix, string identityFlag) =>
        $"""
            SELECT
                OB.OBJECT_ID
                , COL.COLUMN_NAME
                , CC.COMMENTS AS DESC_
                , {ColumnTypeExpression} || CASE WHEN COL.NULLABLE = 'N' THEN ' NOT NULL' ELSE '' END || {identitySuffix} AS FORMAT_TYPE
                , CASE WHEN COL.NULLABLE = 'N' THEN 1 ELSE 0 END AS ATTNOTNULL
                , COL.DATA_DEFAULT AS COLDEFAULT
                , COL.OWNER AS TABLE_SCHEMA
                , COL.TABLE_NAME AS TABLE_NAME
                , CASE WHEN EXISTS (
                    SELECT 1
                      FROM ALL_CONSTRAINTS AC
                      JOIN ALL_CONS_COLUMNS ACC
                        ON ACC.OWNER = AC.OWNER
                       AND ACC.CONSTRAINT_NAME = AC.CONSTRAINT_NAME
                     WHERE AC.CONSTRAINT_TYPE = 'P'
                       AND AC.OWNER = COL.OWNER
                       AND AC.TABLE_NAME = COL.TABLE_NAME
                       AND ACC.COLUMN_NAME = COL.COLUMN_NAME
                  ) THEN 1 ELSE 0 END AS IS_PRIMARY_KEY
                , {identityFlag} AS IS_IDENTITY
        """ + ColumnsFromCore;

    /// <summary>
    /// All table/view columns in one batch (no IDENTITY suffix; safe on every
    /// release). Column order (host-base ordinals first): object_id, column_name,
    /// description, format_type, attnotnull, column_default
    /// [, table_schema, table_name, is_primary_key, is_identity].
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCoreValue + """
            ORDER BY
                OB.OBJECT_ID, COL.COLUMN_ID
        """;

    private const string ColumnsSelectCoreValue =
        """
            SELECT
                OB.OBJECT_ID
                , COL.COLUMN_NAME
                , CC.COMMENTS AS DESC_
        """ + "                , " + ColumnTypeExpression + """
                || CASE WHEN COL.NULLABLE = 'N' THEN ' NOT NULL' ELSE '' END AS FORMAT_TYPE
                , CASE WHEN COL.NULLABLE = 'N' THEN 1 ELSE 0 END AS ATTNOTNULL
                , COL.DATA_DEFAULT AS COLDEFAULT
                , COL.OWNER AS TABLE_SCHEMA
                , COL.TABLE_NAME AS TABLE_NAME
                , CASE WHEN EXISTS (
                    SELECT 1
                      FROM ALL_CONSTRAINTS AC
                      JOIN ALL_CONS_COLUMNS ACC
                        ON ACC.OWNER = AC.OWNER
                       AND ACC.CONSTRAINT_NAME = AC.CONSTRAINT_NAME
                     WHERE AC.CONSTRAINT_TYPE = 'P'
                       AND AC.OWNER = COL.OWNER
                       AND AC.TABLE_NAME = COL.TABLE_NAME
                       AND ACC.COLUMN_NAME = COL.COLUMN_NAME
                  ) THEN 1 ELSE 0 END AS IS_PRIMARY_KEY
                , 0 AS IS_IDENTITY
        """ + ColumnsFromCore;

    /// <summary>
    /// Columns batch with the 12.2+ IDENTITY marker appended to the type string
    /// (host-base behavior when the connected release supports it).
    /// </summary>
    public static string ColumnsSqlWithIdentity() =>
        ColumnsSelectCore(
            "CASE WHEN COL.IDENTITY_COLUMN = 'YES' THEN ' IDENTITY' ELSE '' END",
            "CASE WHEN COL.IDENTITY_COLUMN = 'YES' THEN 1 ELSE 0 END") +
        """
            ORDER BY
                OB.OBJECT_ID, COL.COLUMN_ID
        """;

    /// <summary>Columns batch for the given identity support (12.2+).</summary>
    public static string ColumnsSqlFor(bool includeIdentitySuffix) =>
        includeIdentitySuffix ? ColumnsSqlWithIdentity() : ColumnsSql;

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCoreValue +
               $"\nWHERE COL.OWNER = '{EscapeLiteral(schema)}' AND COL.TABLE_NAME = '{EscapeLiteral(table)}'\nORDER BY COL.COLUMN_ID";
    }

    // Argument/return type spelling for an ALL_ARGUMENTS alias "A".
    private const string ArgumentTypeExpression = """
        CASE
            WHEN A.DATA_TYPE IN ('CHAR', 'NCHAR', 'VARCHAR2', 'NVARCHAR2')
                AND COALESCE(A.CHAR_LENGTH, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.CHAR_LENGTH) || ')'
            WHEN A.DATA_TYPE = 'RAW'
                AND COALESCE(A.DATA_LENGTH, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_LENGTH) || ')'
            WHEN A.DATA_TYPE = 'NUMBER'
                AND A.DATA_PRECISION IS NOT NULL
                AND COALESCE(A.DATA_SCALE, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_PRECISION) || ',' || TO_CHAR(A.DATA_SCALE) || ')'
            WHEN A.DATA_TYPE = 'NUMBER'
                AND A.DATA_PRECISION IS NOT NULL
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_PRECISION) || ')'
            WHEN A.DATA_TYPE IS NOT NULL
                THEN A.DATA_TYPE
            WHEN A.TYPE_OWNER IS NOT NULL AND A.TYPE_NAME IS NOT NULL
                THEN A.TYPE_OWNER || '.' || A.TYPE_NAME
            ELSE 'UNKNOWN'
        END
        """;

    /// <summary>
    /// Procedure/function definitions for the host procedure cache (standalone
    /// routines). Column order: schema, source text, id, return type,
    /// execute-as-owner, description, signature, arguments, language.
    /// Owned routines take source from DBMS_METADATA.GET_DDL inside the query.
    /// </summary>
    public const string ProceduresSql =
        """
            WITH ROUTINE_ARGUMENTS AS (
                SELECT
                    A.OWNER
                    , A.OBJECT_NAME
                    , LISTAGG(
                        TRIM(
                            CASE
                                WHEN UPPER(COALESCE(A.IN_OUT, 'IN')) = 'OUT' THEN 'OUT '
                                WHEN UPPER(COALESCE(A.IN_OUT, 'IN')) IN ('IN/OUT', 'IN OUT') THEN 'IN OUT '
                                ELSE ''
                            END ||
                            CASE
                                WHEN A.ARGUMENT_NAME IS NOT NULL THEN A.ARGUMENT_NAME || ' '
                                ELSE ''
                            END ||
        """ + ArgumentTypeExpression + """
                        ),
                        ', '
                    ) WITHIN GROUP (ORDER BY A.POSITION, A.SEQUENCE) AS ARGUMENT_SIGNATURE
                FROM ALL_ARGUMENTS A
                WHERE A.PACKAGE_NAME IS NULL
                  AND A.DATA_LEVEL = 0
                  AND A.POSITION > 0
                GROUP BY A.OWNER, A.OBJECT_NAME
            ),
            ROUTINE_RETURNS AS (
                SELECT
                    A.OWNER
                    , A.OBJECT_NAME
                    , 
        """ + ArgumentTypeExpression + """
                    AS RETURN_TYPE
                FROM ALL_ARGUMENTS A
                JOIN ALL_OBJECTS O
                    ON O.OWNER = A.OWNER
                   AND O.OBJECT_NAME = A.OBJECT_NAME
                   AND O.OBJECT_TYPE = 'FUNCTION'
                WHERE A.PACKAGE_NAME IS NULL
                  AND A.DATA_LEVEL = 0
                  AND A.POSITION = 0
            )
            SELECT
                O.OWNER
                , CASE
                    WHEN O.OWNER = SYS_CONTEXT('USERENV', 'SESSION_USER')
                        THEN DBMS_METADATA.GET_DDL(O.OBJECT_TYPE, O.OBJECT_NAME, O.OWNER)
                    ELSE (
                        SELECT LISTAGG(S.TEXT, CHR(10)) WITHIN GROUP (ORDER BY S.LINE)
                        FROM ALL_SOURCE S
                        WHERE S.OWNER = O.OWNER
                          AND S.NAME = O.OBJECT_NAME
                          AND S.TYPE = O.OBJECT_TYPE
                    )
                  END AS SOURCE_TEXT
                , CAST(-1 AS NUMBER(9)) AS OBJECT_ID
                , R.RETURN_TYPE
                , CASE WHEN P.AUTHID = 'CURRENT_USER' THEN 1 ELSE 0 END AS EXECUTE_AS_OWNER
                , CAST(NULL AS VARCHAR2(4000)) AS DESC_
                , O.OBJECT_NAME || '(' || NVL(A.ARGUMENT_SIGNATURE, '') || ')' AS SIGNATURE
                , A.ARGUMENT_SIGNATURE
                , 'PL/SQL' AS LANGUAGE
            FROM ALL_OBJECTS O
            LEFT JOIN ALL_PROCEDURES P
                ON P.OWNER = O.OWNER
               AND P.OBJECT_NAME = O.OBJECT_NAME
               AND P.OBJECT_TYPE = O.OBJECT_TYPE
            LEFT JOIN ROUTINE_ARGUMENTS A
                ON A.OWNER = O.OWNER
               AND A.OBJECT_NAME = O.OBJECT_NAME
            LEFT JOIN ROUTINE_RETURNS R
                ON R.OWNER = O.OWNER
               AND R.OBJECT_NAME = O.OBJECT_NAME
            WHERE O.OBJECT_TYPE IN ('PROCEDURE', 'FUNCTION')
            ORDER BY O.OWNER, O.OBJECT_NAME
        """;

    /// <summary>All view/materialized-view definitions. Column order: schema, name, source text.</summary>
    public const string ViewsSql =
        """
            SELECT OWNER, VIEW_NAME, CAST(NVL(TEXT_VC, '') AS CLOB) AS SOURCE_TEXT
            FROM ALL_VIEWS
            UNION ALL
            SELECT OWNER, MVIEW_NAME, CAST(DBMS_METADATA.GET_DDL('MATERIALIZED VIEW', MVIEW_NAME, OWNER) AS CLOB) AS SOURCE_TEXT
            FROM ALL_MVIEWS
            ORDER BY 1, 2
        """;

    /// <summary>Synonyms for the host synonym cache. Column order: schema, name, referenced object, ref part 1, ref part 2.</summary>
    public const string SynonymSql =
        """
            SELECT OWNER
                 , SYNONYM_NAME
                 , TABLE_NAME
                 , TABLE_OWNER
                 , DB_LINK
              FROM ALL_SYNONYMS
        """;

    /// <summary>Definition text of one view (ALL_VIEWS.TEXT). Column order: TEXT.</summary>
    public static string ViewDefinitionSql(string schema, string viewName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        return
            $$"""
            SELECT TEXT FROM ALL_VIEWS
             WHERE OWNER = UPPER('{{EscapeLiteral(schema)}}') AND VIEW_NAME = UPPER('{{EscapeLiteral(viewName)}}')
            """;
    }

    /// <summary>
    /// Foreign keys of one schema (optionally one child table). Column order:
    /// constraint_name, table_name, column_name, referenced_table_name,
    /// referenced_column_name, referenced_database, referenced_schema.
    /// </summary>
    public static string ForeignKeysSql(string schema, string? table = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        var tableFilter = string.IsNullOrWhiteSpace(table)
            ? string.Empty
            : $"AND UPPER(src.TABLE_NAME) = UPPER('{EscapeLiteral(table)}')";
        return
            $$"""
            SELECT
                src.CONSTRAINT_NAME
                , src.TABLE_NAME
                , scc.COLUMN_NAME
                , ref.TABLE_NAME
                , rcc.COLUMN_NAME
                , CAST(NULL AS VARCHAR2(128))
                , ref.OWNER
            FROM ALL_CONSTRAINTS src
            JOIN ALL_CONS_COLUMNS scc
                ON scc.OWNER = src.OWNER
               AND scc.CONSTRAINT_NAME = src.CONSTRAINT_NAME
            JOIN ALL_CONSTRAINTS ref
                ON ref.OWNER = src.R_OWNER
               AND ref.CONSTRAINT_NAME = src.R_CONSTRAINT_NAME
            JOIN ALL_CONS_COLUMNS rcc
                ON rcc.OWNER = ref.OWNER
               AND rcc.CONSTRAINT_NAME = ref.CONSTRAINT_NAME
               AND rcc.POSITION = scc.POSITION
            WHERE src.CONSTRAINT_TYPE = 'R'
              AND UPPER(src.OWNER) = UPPER('{{EscapeLiteral(schema)}}')
              {{tableFilter}}
            ORDER BY src.CONSTRAINT_NAME, scc.POSITION
            """;
    }

    /// <summary>
    /// Relation edges for schema browsers. Column order: CONSTRAINT_NAME, OTHER_TABLE.
    /// When <paramref name="byReferencedTable"/> is true, <paramref name="table"/> is the
    /// referenced (parent) table and OTHER_TABLE is each referencing child; otherwise
    /// the reverse (child-side match includes the owner filter, matching the desktop host).
    /// </summary>
    public static string RelationsSql(string schema, string table, bool byReferencedTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var filter = byReferencedTable
            ? $"rc.TABLE_NAME = UPPER('{EscapeLiteral(table)}')"
            : $"c.TABLE_NAME = UPPER('{EscapeLiteral(table)}') AND c.OWNER = UPPER('{EscapeLiteral(schema)}')";
        var other = byReferencedTable ? "c.TABLE_NAME" : "rc.TABLE_NAME";
        return
            $$"""
            SELECT DISTINCT c.CONSTRAINT_NAME AS CONSTRAINT_NAME,
                   {{other}} AS OTHER_TABLE
              FROM ALL_CONSTRAINTS c
              JOIN ALL_CONSTRAINTS rc ON rc.CONSTRAINT_NAME = c.R_CONSTRAINT_NAME AND rc.OWNER = c.R_OWNER
             WHERE c.CONSTRAINT_TYPE = 'R' AND {{filter}}
            """;
    }

    /// <summary>Tablespaces visible via DBA_TABLESPACES. Column order: TABLESPACE_NAME, CONTENTS, STATUS.</summary>
    public const string TablespacesSql =
        """
        SELECT TABLESPACE_NAME, CONTENTS, STATUS
        FROM DBA_TABLESPACES
        ORDER BY TABLESPACE_NAME
        """;

    /// <summary>Fallback tablespace list from objects visible to the current user. Column order: TABLESPACE_NAME, CONTENTS, STATUS.</summary>
    public const string UserTablespacesSql =
        """
        SELECT TABLESPACE_NAME, 'USER', 'ONLINE'
        FROM (
            SELECT TABLESPACE_NAME FROM ALL_TABLES
            UNION
            SELECT TABLESPACE_NAME FROM ALL_INDEXES
        )
        WHERE TABLESPACE_NAME IS NOT NULL
        ORDER BY TABLESPACE_NAME
        """;

    /// <summary>All object types sharing one name, dispatch order (spec before body). Column order: OBJECT_TYPE.</summary>
    public static string ObjectTypesSql(string schema, string objectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        return
            $$"""
            SELECT OBJECT_TYPE
            FROM ALL_OBJECTS
            WHERE UPPER(OWNER) = UPPER('{{EscapeLiteral(schema)}}')
              AND UPPER(OBJECT_NAME) = UPPER('{{EscapeLiteral(objectName)}}')
              AND OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TYPE','TYPE BODY','TRIGGER','INDEX','SEQUENCE','SYNONYM')
            ORDER BY CASE OBJECT_TYPE
                WHEN 'PACKAGE' THEN 0
                WHEN 'PACKAGE BODY' THEN 1
                WHEN 'TYPE' THEN 2
                WHEN 'TYPE BODY' THEN 3
                ELSE 4
            END, OBJECT_TYPE
            """;
    }

    /// <summary>DBMS_METADATA DDL of one object. Column order: DDL text (CLOB).</summary>
    public static string GetDdlSql(string schema, string objectName, string dbmsType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbmsType);
        return $"SELECT DBMS_METADATA.GET_DDL('{EscapeLiteral(dbmsType)}', '{EscapeLiteral(objectName)}', '{EscapeLiteral(schema)}') FROM DUAL";
    }

    /// <summary>Session transform parameters for pretty, semicolon-terminated GET_DDL output.</summary>
    public const string SetTransformParametersSql =
        """
        BEGIN
            DBMS_METADATA.SET_TRANSFORM_PARAM(DBMS_METADATA.SESSION_TRANSFORM, 'PRETTY', TRUE);
            DBMS_METADATA.SET_TRANSFORM_PARAM(DBMS_METADATA.SESSION_TRANSFORM, 'SQLTERMINATOR', TRUE);
        END;
        """;

    /// <summary>Partition row lookup. Column order: TABLE_NAME, PARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME.</summary>
    public static string PartitionSql(string schema, string? tableFilter, string partitionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        var tableCondition = string.IsNullOrWhiteSpace(tableFilter)
            ? string.Empty
            : $"AND UPPER(TABLE_NAME) = UPPER('{EscapeLiteral(tableFilter)}')";
        return
            $$"""
            SELECT TABLE_NAME, PARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME
            FROM ALL_TAB_PARTITIONS
            WHERE UPPER(TABLE_OWNER) = UPPER('{{EscapeLiteral(schema)}}')
              {{tableCondition}}
              AND UPPER(PARTITION_NAME) = UPPER('{{EscapeLiteral(partitionName)}}')
            """;
    }

    /// <summary>Subpartition row lookup. Column order: TABLE_NAME, PARTITION_NAME, SUBPARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME.</summary>
    public static string SubpartitionSql(string schema, string? tableFilter, string partitionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        var tableCondition = string.IsNullOrWhiteSpace(tableFilter)
            ? string.Empty
            : $"AND UPPER(TABLE_NAME) = UPPER('{EscapeLiteral(tableFilter)}')";
        return
            $$"""
            SELECT TABLE_NAME, PARTITION_NAME, SUBPARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME
            FROM ALL_TAB_SUBPARTITIONS
            WHERE UPPER(TABLE_OWNER) = UPPER('{{EscapeLiteral(schema)}}')
              {{tableCondition}}
              AND UPPER(SUBPARTITION_NAME) = UPPER('{{EscapeLiteral(partitionName)}}')
            """;
    }

    /// <summary>Partitioning type of one table (PARTITIONING_TYPE or SUBPARTITIONING_TYPE). Column order: type text.</summary>
    public static string PartitioningTypeSql(string schema, string table, bool subpartition = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        string column = subpartition ? "SUBPARTITIONING_TYPE" : "PARTITIONING_TYPE";
        return
            $$"""
            SELECT {{column}} FROM ALL_PART_TABLES
             WHERE UPPER(OWNER) = UPPER('{{EscapeLiteral(schema)}}') AND UPPER(TABLE_NAME) = UPPER('{{EscapeLiteral(table)}}')
            """;
    }

    /// <summary>Session monitor rows (V$SESSION).</summary>
    public const string MonitorSessionsSql =
        """
                    SELECT SID, SERIAL#, PROCESS, USERNAME, SCHEMANAME, STATUS, TYPE,
                           TO_CHAR(LOGON_TIME, 'YYYY-MM-DD HH24:MI:SS') AS LOGON_TIME, PROGRAM, OSUSER, MACHINE
                    FROM V$SESSION ORDER BY LOGON_TIME DESC
        """;

    /// <summary>Running-query monitor rows (V$SESSION joined to V$SQLAREA).</summary>
    public const string MonitorQueriesSql =
        """
                    SELECT s.SID AS SID, s.SQL_ID AS SQL_ID, s.PROCESS AS PROCESS,
                           s.USERNAME AS USERNAME, s.STATUS AS STATUS,
                           SUBSTR(q.SQL_FULLTEXT, 1, 300) AS SQL_TEXT,
                           TO_CHAR(s.LOGON_TIME, 'YYYY-MM-DD HH24:MI:SS') AS STARTED
                    FROM V$SESSION s LEFT JOIN V$SQLAREA q ON q.SQL_ID = s.SQL_ID
                    WHERE s.SQL_ID IS NOT NULL
                    ORDER BY s.LOGON_TIME DESC
        """;

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
