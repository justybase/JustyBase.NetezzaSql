namespace JustyBase.Db2.Catalog;

/// <summary>
/// Reusable Db2 LUW catalog statements (<c>SYSCAT</c>). <see cref="ObjectsSql"/> and
/// <see cref="ColumnsSql"/> keep the ordinal layout the Avalonia <c>DatabaseService</c>
/// base reads (id, name, description, schema, type, owner, createdate[, parent[, status]])
/// with loader-only columns appended at the end, so one statement serves both hosts.
/// The numbered-object subquery in <see cref="ObjectsSql"/> (tables/routines/sequences
/// numbered, indexes/triggers/partitions at -1) stays aligned with the columns join.
/// </summary>
public static class Db2CatalogSql
{
    /// <summary>User schemas (excludes SYS* and SYSTOOLS). Column order: SCHEMA_NAME.</summary>
    public const string SchemasSql =
        """
        SELECT TRIM(SCHEMANAME) AS SCHEMA_NAME
        FROM SYSCAT.SCHEMATA
        WHERE SCHEMANAME NOT LIKE 'SYS%' AND SCHEMANAME <> 'SYSTOOLS'
        ORDER BY SCHEMANAME
        """;

    /// <summary>
    /// All catalog objects in one batch. Column order (host-base ordinals first):
    /// object_id, object_name, description, table_schema, table_type, owner,
    /// createdatetime, parent_object_name.
    /// </summary>
    public const string ObjectsSql =
        """
            SELECT
                   Y.NR
                   , Y.NAME
                   , Y.REMARKS
                   , Y.SCHEMA
                   , Y.TYPE
                   , Y.OWNER
                   , Y.CREATE_TIME
                   , Y.PARENT_NAME
             FROM
            (
                SELECT
                       CASE WHEN TYPE = 'PROCEDURE' THEN -1 ELSE ROW_NUMBER() OVER (ORDER BY SCHEMA, TYPE, NAME)::INT END AS NR
                       , NAME
                       , REMARKS
                       , SCHEMA
                       , TYPE
                       , TRIM(OWNER) AS OWNER
                       , CREATE_TIME
                       , CAST(NULL AS VARCHAR(257)) AS PARENT_NAME
                 FROM
                (
                    SELECT
                       TRIM(T.TABNAME) AS NAME
                       , T.REMARKS
                       , TRIM(T.TABSCHEMA) AS SCHEMA
                       , CASE
                            WHEN T.TYPE = 'T' THEN 'TABLE'
                            WHEN T.TYPE = 'U' THEN 'TYPED TABLE'
                            WHEN T.TYPE = 'H' THEN 'HIERARCHY TABLE'
                            WHEN T.TYPE = 'L' THEN 'DETACHED TABLE'
                            WHEN T.TYPE = 'S' THEN 'MATERIALIZED QUERY TABLE'
                            WHEN T.TYPE = 'V' THEN 'VIEW'
                            WHEN T.TYPE = 'W' THEN 'TYPED VIEW'
                            WHEN T.TYPE = 'N' THEN 'NICKNAME'
                            WHEN T.TYPE = 'A' THEN 'ALIAS'
                            WHEN T.TYPE = 'I' THEN 'INDEX'
                            ELSE 'OTHER TYPE'
                       END AS TYPE
                       , OWNER
                       , CREATE_TIME
                    FROM
                        SYSCAT.TABLES T

                UNION ALL

                select
                       TRIM(R.ROUTINENAME) || ' - ' ||R.PARM_COUNT::VARCHAR(5) AS NAME
                       , R.REMARKS
                       , TRIM(R.ROUTINESCHEMA) AS SCHEMA
                          , CASE
                            WHEN R.ROUTINETYPE = 'F' THEN 'FUNCTION'
                            WHEN R.ROUTINETYPE = 'M' THEN 'METHOD'
                            WHEN R.ROUTINETYPE = 'P' THEN 'PROCEDURE'
                            ELSE 'OTHER TYPE'
                       END AS TYPE
                       , OWNER
                       , CREATE_TIME
                from
                SYSCAT.ROUTINES R

                UNION ALL

                SELECT
                   TRIM(S.SEQNAME) AS NAME
                   , S.REMARKS
                   , TRIM(S.SEQSCHEMA) AS SCHEMA
                                      , CASE
                                        WHEN S.SEQTYPE = 'A' THEN 'ALIAS'
                                        WHEN S.SEQTYPE = 'I' THEN 'IDENTITY SEQUENCE'
                                        WHEN S.SEQTYPE = 'S' THEN 'SEQUENCE'
                                        ELSE 'OTHER TYPE'
                                   END AS TYPE
                    , OWNER
                    , CREATE_TIME
                FROM SYSCAT.SEQUENCES S
                WHERE S.SEQTYPE IN ('A','S','I')
                ) X

                UNION ALL

                SELECT
                       -1 AS NR
                       , TRIM(I.INDNAME) AS NAME
                       , CAST(NULL AS VARCHAR(254)) AS REMARKS
                       , TRIM(I.INDSCHEMA) AS SCHEMA
                       , 'INDEX' AS TYPE
                       , CAST('' AS VARCHAR(128)) AS OWNER
                       , CAST(NULL AS TIMESTAMP) AS CREATE_TIME
                       , TRIM(I.TABNAME) AS PARENT_NAME
                FROM SYSCAT.INDEXES I
                WHERE TRIM(I.INDSCHEMA) NOT LIKE 'SYS%'

                UNION ALL

                SELECT
                       -1 AS NR
                       , TRIM(T.TRIGNAME) AS NAME
                       , T.REMARKS
                       , TRIM(T.TRIGSCHEMA) AS SCHEMA
                       , 'TRIGGER' AS TYPE
                       , TRIM(T.OWNER) AS OWNER
                       , T.CREATE_TIME
                       , TRIM(T.TABNAME) AS PARENT_NAME
                FROM SYSCAT.TRIGGERS T
                WHERE TRIM(T.TRIGSCHEMA) NOT LIKE 'SYS%'

                UNION ALL

                SELECT
                       -1 AS NR
                       , TRIM(P.TABNAME) || '.' || TRIM(P.DATAPARTITIONNAME) AS NAME
                       , CAST(NULL AS VARCHAR(254)) AS REMARKS
                       , TRIM(P.TABSCHEMA) AS SCHEMA
                       , 'PARTITION' AS TYPE
                       , COALESCE(TRIM(TB.OWNER), CAST('' AS VARCHAR(128))) AS OWNER
                       , TB.CREATE_TIME
                       , TRIM(P.TABNAME) AS PARENT_NAME
                FROM SYSCAT.DATAPARTITIONS P
                LEFT JOIN SYSCAT.TABLES TB
                       ON TB.TABSCHEMA = P.TABSCHEMA AND TB.TABNAME = P.TABNAME
                WHERE TRIM(P.TABSCHEMA) NOT LIKE 'SYS%'
            ) Y
            ORDER BY Y.SCHEMA, Y.TYPE, Y.NAME
            WITH UR
        """;

    private const string ColumnsSelectCore =
        """
                SELECT 
                    X.NR
                    , C.COLNAME
                    , C.REMARKS
                , CASE WHEN UPPER(TYPENAME) IN('BINARY','VARBINARY','BLOB', 'CLOB','DBCLOB','CHARACTER', 'VARCHAR','GRAPHIC','VARGRAPHIC') then TYPENAME || '(' || LENGTH ||')'
                       WHEN UPPER(TYPENAME) IN('DECIMAL') then TYPENAME || '(' || LENGTH || ',' || SCALE || ')'
                         ELSE TYPENAME
                         END 
                    || CASE WHEN C.NULLS = 'Y' THEN '' ELSE ' NOT NULL' END
                    || CASE WHEN C.DEFAULT IS NOT NULL THEN ' DEFAULT ' || DEFAULT ELSE '' END
                    AS TYPENAME
                    , CASE WHEN C.NULLS = 'N' THEN 1 ELSE 0 END::INT
                    , C.DEFAULT
                    , TRIM(C.TABSCHEMA) AS table_schema
                    , TRIM(C.TABNAME) AS table_name
                    , CASE WHEN EXISTS (
                        SELECT 1
                          FROM SYSCAT.TABCONST t, SYSCAT.KEYCOLUSE k
                         WHERE t.TYPE = 'P'
                           AND TRIM(t.TABSCHEMA) = TRIM(C.TABSCHEMA)
                           AND TRIM(t.TABNAME) = TRIM(C.TABNAME)
                           AND TRIM(k.TABSCHEMA) = TRIM(t.TABSCHEMA)
                           AND TRIM(k.TABNAME) = TRIM(t.TABNAME)
                           AND TRIM(k.CONSTNAME) = TRIM(t.CONSTNAME)
                           AND TRIM(k.COLNAME) = TRIM(C.COLNAME)
                      ) THEN 1 ELSE 0 END AS is_primary_key
                FROM 
                    SYSCAT.COLUMNS C
                    JOIN
                    (
                            SELECT 
                                   CASE WHEN  TYPE = 'PROCEDURE' THEN -1 ELSE ROW_NUMBER() OVER (ORDER BY SCHEMA, TYPE, NAME)::INT END AS NR
                                   , OBJDB
                                   , NAME
                                   , REMARKS
                                   ,SCHEMA
                                   , TYPE
                             FROM 
                            (
                                SELECT 
                                   NULL AS OBJDB
                                   , TRIM(T.TABNAME) AS NAME
                                   , T.REMARKS
                                   , TRIM(T.TABSCHEMA) AS SCHEMA
                                   , CASE 
                                        WHEN T.TYPE = 'T' THEN 'TABLE'
                                        WHEN T.TYPE = 'U' THEN 'TYPED TABLE'
                                        WHEN T.TYPE = 'H' THEN 'HIERARCHY TABLE'
                                        WHEN T.TYPE = 'L' THEN 'DETACHED TABLE'
                                        WHEN T.TYPE = 'S' THEN 'MATERIALIZED QUERY TABLE'
                                        WHEN T.TYPE = 'V' THEN 'VIEW'
                                        WHEN T.TYPE = 'W' THEN 'TYPED VIEW'
                                        WHEN T.TYPE = 'N' THEN 'NICKNAME'
                                        WHEN T.TYPE = 'A' THEN 'ALIAS'
                                        WHEN T.TYPE = 'I' THEN 'INDEX'
                                        ELSE 'OTHER TYPE'
                                   END AS TYPE
                                FROM 
                                    SYSCAT.TABLES T
                                UNION ALL 

                            select 
                                   NULL AS OBJDB
                                   , TRIM(R.SPECIFICNAME) AS NAME
                                   , R.REMARKS
                                   , TRIM(R.ROUTINESCHEMA) AS SCHEMA
                                      , CASE 
                                        WHEN R.ROUTINETYPE = 'F' THEN 'FUNCTION'
                                        WHEN R.ROUTINETYPE = 'M' THEN 'METHOD'      
                                        WHEN R.ROUTINETYPE = 'P' THEN 'PROCEDURE'      
                                        ELSE 'OTHER TYPE'
                                   END AS TYPE
                            from 
                            SYSCAT.ROUTINES R

                            UNION ALL
                            SELECT 
                               NULL AS OBJDB
                               , TRIM(S.SEQNAME) AS NAME
                               , S.REMARKS
                               , TRIM(S.SEQSCHEMA) AS SCHEMA
                                                  , CASE 
                                                    WHEN S.SEQTYPE = 'A' THEN 'ALIAS'
                                                    WHEN S.SEQTYPE = 'I' THEN 'IDENTITY SEQUENCE'
                                                    WHEN S.SEQTYPE = 'S' THEN 'SEQUENCE'                        
                                                    ELSE 'OTHER TYPE'
                                               END AS TYPE
                            FROM SYSCAT.SEQUENCES S
                            WHERE S.SEQTYPE IN ('A','S','I')
                            ) X 
                            ORDER BY SCHEMA, TYPE, NAME


                    ) X ON X.SCHEMA = C.TABSCHEMA AND X.NAME = C.TABNAME AND X.NR !=-1
        """;

    /// <summary>
    /// All table/view columns in one batch. Column order (host-base ordinals first):
    /// object_id (NR), column_name, description, full_type_name, attnotnull, column_default
    /// [, table_schema, table_name, is_primary_key].
    /// </summary>
    public const string ColumnsSql = ColumnsSelectCore +
        """
                ORDER BY 
                    C.TABSCHEMA, C.TABNAME, C.COLNO
                WITH UR;
        """;

    /// <summary>Columns of one object (same shape as <see cref="ColumnsSql"/>).</summary>
    public static string TableColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return ColumnsSelectCore +
               $"\n                WHERE TRIM(C.TABSCHEMA) = '{EscapeLiteral(schema)}' AND TRIM(C.TABNAME) = '{EscapeLiteral(table)}'\n" +
               "                ORDER BY C.COLNO\n                WITH UR;";
    }

    /// <summary>
    /// Procedure definitions for the host procedure cache (SYSCAT.ROUTINES keeps the
    /// specific name and SQL PL text). Column order: schema, TEXT, id, returns,
    /// executedasowner, description, procedure_signature, arguments, language,
    /// specificname. The name filter is accepted for contract compatibility and
    /// intentionally not applied (host behavior).
    /// </summary>
    public static string ProceduresSql(string? objectFilterName = null)
    {
        _ = objectFilterName;
        return
            """
                SELECT TRIM(ROUTINESCHEMA), TEXT, -1
                    , '' AS RETURNS
                    , FALSE AS EXECUTEDASOWNER
                    , REMARKS
                    , TRIM(ROUTINENAME) || ' - ' || PARM_COUNT::VARCHAR(5) AS PROCEDURESIGNATURE
                    , '' AS ARGUMENTS
                    , LANGUAGE
                    , TRIM(SPECIFICNAME) AS SPECIFICNAME
                FROM SYSCAT.ROUTINES
                WHERE ROUTINETYPE = 'P'
                ORDER BY ROUTINESCHEMA, ROUTINENAME, PARM_COUNT, SPECIFICNAME
                WITH UR;
            """;
    }

    /// <summary>All view definitions. Column order: schema, name, TEXT.</summary>
    public const string ViewsSql =
        """
                SELECT TRIM(VIEWSCHEMA),TRIM(VIEWNAME), TEXT FROM SYSCAT.VIEWS
                    ORDER BY VIEWSCHEMA,VIEWNAME;
        """;

    /// <summary>Definition of one view. Column order: TEXT.</summary>
    public static string ViewDefinitionSql(string schema, string viewName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewName);
        return
            $$"""
                SELECT TEXT FROM SYSCAT.VIEWS
                 WHERE VIEWSCHEMA = '{{EscapeLiteral(schema)}}' AND VIEWNAME = '{{EscapeLiteral(viewName)}}'
            """;
    }

    /// <summary>
    /// Synonym-like objects (table aliases, sequence aliases, nicknames). Column order:
    /// SCHEMA, NAME, REMOTE_TABLE, SERVERNAME, REMOTE_SCHEMA, REMARKS.
    /// </summary>
    public const string SynonymSql =
        """
            SELECT TRIM(TABSCHEMA) AS SCHEMA
                 , TRIM(TABNAME) AS NAME
                 , CAST(TRIM(BASE_TABNAME) AS VARCHAR(128)) AS REMOTE_TABLE
                 , CAST('' AS VARCHAR(128)) AS SERVERNAME
                 , CAST(TRIM(BASE_TABSCHEMA) AS VARCHAR(128)) AS REMOTE_SCHEMA
                 , REMARKS
              FROM SYSCAT.TABLES
             WHERE TYPE = 'A'
            UNION ALL
            SELECT TRIM(SEQSCHEMA) AS SCHEMA
                 , TRIM(SEQNAME) AS NAME
                 , CAST(TRIM(BASE_SEQNAME) AS VARCHAR(128)) AS REMOTE_TABLE
                 , CAST('' AS VARCHAR(128)) AS SERVERNAME
                 , CAST(TRIM(BASE_SEQSCHEMA) AS VARCHAR(128)) AS REMOTE_SCHEMA
                 , REMARKS
              FROM SYSCAT.SEQUENCES
             WHERE SEQTYPE = 'A'
            UNION ALL
            SELECT TRIM(A.TABSCHEMA) AS SCHEMA
                 , TRIM(A.TABNAME) AS NAME
                 , A.REMOTE_TABLE
                 , A.SERVERNAME
                 , NVL(A.REMOTE_SCHEMA, 'ADMIN') AS REMOTE_SCHEMA
                 , A.REMARKS
              FROM SYSCAT.NICKNAMES A;
        """;

    /// <summary>Tablespace rows. Column order: TBSPACE, TBSPACEID, OWNER, TBSPACETYPE, PAGESIZE, REMARKS.</summary>
    public const string TablespacesSql =
        """
                SELECT TRIM(T.TBSPACE) AS TBSPACE
                     , T.TBSPACEID
                     , TRIM(T.OWNER) AS OWNER
                     , T.TBSPACETYPE
                     , T.PAGESIZE
                     , COALESCE(T.REMARKS, '') AS REMARKS
                  FROM SYSCAT.TABLESPACES T
                 ORDER BY T.TBSPACE
                 WITH UR
        """;

    /// <summary>Storage row of one table. Column order: TABLEORG, TBSPACE, COMPRESSION, KEYCOLUMNS, KEYINDEXID, KEYUNIQUE, CHECKCOUNT, PARTITION_MODE, REMARKS, PROPERTY.</summary>
    public static string TableStorageSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT TABLEORG, TBSPACE, COMPRESSION, KEYCOLUMNS, KEYINDEXID, KEYUNIQUE, CHECKCOUNT, PARTITION_MODE, REMARKS, PROPERTY
              FROM SYSCAT.TABLES
             WHERE TABNAME = '{{EscapeLiteral(table)}}' AND TABSCHEMA = '{{EscapeLiteral(schema)}}'
            """;
    }

    /// <summary>Distribution (hash) columns of one table, in partkeyseq order. Column order: COLNAME.</summary>
    public static string DistributeColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT colname FROM syscat.columns 
             WHERE TABSCHEMA = '{{EscapeLiteral(schema)}}' AND TABNAME = '{{EscapeLiteral(table)}}' AND partkeyseq != 0
             ORDER BY partkeyseq WITH UR
            """;
    }

    /// <summary>Primary key columns of one table. Column order: CONSTNAME, COLNAME, REMARKS, ENFORCED, TRUSTED.</summary>
    public static string PrimaryKeySql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT c.CONSTNAME, kcu.colname, c.remarks, c.ENFORCED, c.TRUSTED
              FROM syscat.tabconst c, syscat.keycoluse kcu
             WHERE c.tabschema = '{{EscapeLiteral(schema)}}'
               AND c.TABNAME = '{{EscapeLiteral(table)}}'
               AND c.type = 'P'
               AND kcu.constname = c.constname
               AND kcu.tabschema = c.tabschema
               AND kcu.tabname = c.tabname
             ORDER BY c.constname, kcu.colseq
             WITH UR;
            """;
    }

    /// <summary>Child columns of foreign keys of one table. Column order: CONSTNAME, COLNAME, REMARKS, ENFORCED, TRUSTED.</summary>
    public static string ForeignKeyColumnsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT c.constname, kcu.colname, c.remarks, c.ENFORCED, c.TRUSTED
              FROM syscat.tabconst c, syscat.keycoluse kcu
             WHERE c.tabschema = '{{EscapeLiteral(schema)}}'
               AND c.TABNAME = '{{EscapeLiteral(table)}}'
               AND c.type = 'F'
               AND kcu.constname = c.constname
               AND kcu.tabschema = c.tabschema
               AND kcu.tabname = c.tabname
             ORDER BY c.constname, kcu.colseq
             WITH UR
            """;
    }

    /// <summary>Referenced targets of foreign keys of one table. Column order: CONSTNAME, REFTABSCHEMA, REFTABNAME, PK_COLNAMES, DELETERULE, UPDATERULE.</summary>
    public static string ForeignKeyReferencesSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT r.CONSTNAME, REFTABSCHEMA, REFTABNAME, PK_COLNAMES, DELETERULE, UPDATERULE
              FROM syscat.references r
             WHERE R.TABSCHEMA = '{{EscapeLiteral(schema)}}'
               AND r.tabname = '{{EscapeLiteral(table)}}'
            """;
    }

    /// <summary>CHECK constraints of one table. Column order: CONSTNAME, TEXT, ENFORCED, TRUSTED.</summary>
    public static string ChecksSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT con.CONSTNAME, con.text, tcu.ENFORCED, tcu.TRUSTED
              FROM syscat.checks con
              JOIN syscat.tabconst tcu ON tcu.CONSTNAME = con.CONSTNAME AND tcu.TABSCHEMA = '{{EscapeLiteral(schema)}}' AND con.tabname = '{{EscapeLiteral(table)}}'
             WHERE con.TABSCHEMA = '{{EscapeLiteral(schema)}}'
               AND con.tabname = '{{EscapeLiteral(table)}}'
            """;
    }

    /// <summary>Indexes of one table. Column order: INDSCHEMA, INDNAME, COLNAMES, UNIQUERULE, INDEXTYPE, COMPRESSION.</summary>
    public static string TableIndexesSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT INDSCHEMA, INDNAME, COLNAMES, UNIQUERULE,
                   CASE indextype 
                       WHEN 'BLOK' THEN 'Block index'
                       WHEN 'CLUS' THEN 'Clustering index'
                       WHEN 'DIM' THEN 'Dimension block index'
                       WHEN 'REG' THEN 'Regular index'
                       WHEN 'XPTH' THEN 'XML path index'
                       WHEN 'XRGN' THEN 'XML region index'
                       WHEN 'XVIL' THEN 'Index over XML column (logical)'
                       WHEN 'XVIP' THEN 'Index over XML column (physical)'
                   END AS index_type
                   , COMPRESSION
              FROM syscat.indexes
             WHERE indschema NOT LIKE 'SYS%' AND TABSCHEMA = '{{EscapeLiteral(schema)}}' AND TABNAME = '{{EscapeLiteral(table)}}'
             WITH UR;
            """;
    }

    /// <summary>Trigger definitions of one table. The definition text is column 6 (host-base shape).</summary>
    public static string TriggersSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT trigname AS trigger_name,
                   tabschema, 
                   tabname, 
                   CASE trigtime 
                        WHEN 'B' THEN 'before'
                        WHEN 'A' THEN 'after'
                        WHEN 'I' THEN 'instead of' 
                   END AS activation,
                   rtrim(case when eventupdate ='Y' then  'update ' else '' end 
                         concat 
                         case when eventdelete ='Y' then  'delete ' else '' end
                         concat
                         case when eventinsert ='Y' then  'insert ' else '' end)
                   AS event,   
                   CASE WHEN ENABLED = 'N' THEN 'disabled'
                   ELSE 'active' END AS status,
                   text AS definition
              FROM syscat.triggers t
             WHERE tabschema = '{{EscapeLiteral(schema)}}'
               AND TABNAME = '{{EscapeLiteral(table)}}'
             ORDER BY trigname
            """;
    }

    /// <summary>Full text of one trigger. Column order: TEXT.</summary>
    public static string TriggerTextSql(string schema, string triggerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(triggerName);
        return
            $$"""
            SELECT TEXT
              FROM SYSCAT.TRIGGERS
             WHERE TRIGSCHEMA = '{{EscapeLiteral(schema)}}'
               AND TRIGNAME = '{{EscapeLiteral(triggerName)}}'
             WITH UR
            """;
    }

    /// <summary>Range partition key expressions of one table. Column order: DATAPARTITIONEXPRESSION, NULLSFIRST.</summary>
    public static string PartitionExpressionsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT DATAPARTITIONEXPRESSION, NULLSFIRST
              FROM SYSCAT.DATAPARTITIONEXPRESSION
             WHERE TABSCHEMA = '{{EscapeLiteral(schema)}}' AND TABNAME = '{{EscapeLiteral(table)}}'
             ORDER BY DATAPARTITIONKEYSEQ
            """;
    }

    /// <summary>Range partition entries of one table. Column order: DATAPARTITIONNAME, LOWVALUE, HIGHVALUE, LOWINCLUSIVE, HIGHINCLUSIVE, TBSPACE.</summary>
    public static string PartitionsSql(string schema, string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return
            $$"""
            SELECT P.DATAPARTITIONNAME, P.LOWVALUE, P.HIGHVALUE, P.LOWINCLUSIVE, P.HIGHINCLUSIVE, S.TBSPACE
              FROM SYSCAT.DATAPARTITIONS P 
              LEFT JOIN syscat.tablespaces S ON S.TBSPACEID = P.TBSPACEID
             WHERE P.TABSCHEMA = '{{EscapeLiteral(schema)}}' AND P.TABNAME = '{{EscapeLiteral(table)}}'
             ORDER BY SEQNO 
             WITH UR
            """;
    }

    /// <summary>One named partition ("TAB.PART" form). Column order: TABSCHEMA, TABNAME, DATAPARTITIONNAME, LOWVALUE, HIGHVALUE, LOWINCLUSIVE, HIGHINCLUSIVE, TBSPACE.</summary>
    public static string PartitionSql(string schema, string partitionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionName);
        return
            $$"""
            SELECT TRIM(P.TABSCHEMA), TRIM(P.TABNAME), TRIM(P.DATAPARTITIONNAME),
                   P.LOWVALUE, P.HIGHVALUE, P.LOWINCLUSIVE, P.HIGHINCLUSIVE,
                   COALESCE(TRIM(S.TBSPACE), '')
              FROM SYSCAT.DATAPARTITIONS P
              LEFT JOIN SYSCAT.TABLESPACES S ON S.TBSPACEID = P.TBSPACEID
             WHERE P.TABSCHEMA = '{{EscapeLiteral(schema)}}'
               AND TRIM(P.TABNAME) || '.' || TRIM(P.DATAPARTITIONNAME) = '{{EscapeLiteral(partitionName)}}'
             WITH UR
            """;
    }

    /// <summary>One index row. Column order: INDSCHEMA, INDNAME, TABSCHEMA, TABNAME, UNIQUERULE, INDEXTYPE, COMPRESSION.</summary>
    public static string IndexSql(string schema, string indexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexName);
        return
            $$"""
            SELECT TRIM(I.INDSCHEMA), TRIM(I.INDNAME), TRIM(I.TABSCHEMA), TRIM(I.TABNAME),
                   I.UNIQUERULE, I.INDEXTYPE, I.COMPRESSION
              FROM SYSCAT.INDEXES I
             WHERE I.INDSCHEMA = '{{EscapeLiteral(schema)}}'
               AND I.INDNAME = '{{EscapeLiteral(indexName)}}'
             WITH UR
            """;
    }

    /// <summary>Columns of one index. Column order: COLNAME, COLORDER.</summary>
    public static string IndexColumnsSql(string schema, string indexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexName);
        return
            $$"""
            SELECT TRIM(COLNAME), COLORDER
              FROM SYSCAT.INDEXCOLUSE
             WHERE INDSCHEMA = '{{EscapeLiteral(schema)}}'
               AND INDNAME = '{{EscapeLiteral(indexName)}}'
             ORDER BY COLSEQ
             WITH UR
            """;
    }

    /// <summary>Target of one table alias. Column order: BASE_TABSCHEMA, BASE_TABNAME.</summary>
    public static string TableAliasSql(string schema, string aliasName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        return
            $$"""
            SELECT TRIM(BASE_TABSCHEMA), TRIM(BASE_TABNAME)
              FROM SYSCAT.TABLES
             WHERE TYPE = 'A'
               AND TABSCHEMA = '{{EscapeLiteral(schema)}}'
               AND TABNAME = '{{EscapeLiteral(aliasName)}}'
             WITH UR
            """;
    }

    /// <summary>Target of one sequence alias. Column order: BASE_SEQSCHEMA, BASE_SEQNAME.</summary>
    public static string SequenceAliasSql(string schema, string aliasName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        return
            $$"""
            SELECT TRIM(BASE_SEQSCHEMA), TRIM(BASE_SEQNAME)
              FROM SYSCAT.SEQUENCES
             WHERE SEQTYPE = 'A'
               AND SEQSCHEMA = '{{EscapeLiteral(schema)}}'
               AND SEQNAME = '{{EscapeLiteral(aliasName)}}'
             WITH UR
            """;
    }

    /// <summary>
    /// Relation edges for schema browsers. Column order: CONSTRAINT_NAME, OTHER_TABLE.
    /// When <paramref name="byReferencedTable"/> is true, <paramref name="table"/> is the
    /// referenced (parent) table and OTHER_TABLE is each referencing child; otherwise
    /// the reverse (only the child-side filter is applied, matching the desktop host).
    /// </summary>
    public static string RelationsSql(string schema, string table, bool byReferencedTable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var filter = byReferencedTable
            ? $"r.REFTABNAME = '{EscapeLiteral(table)}'"
            : $"r.TABSCHEMA = '{EscapeLiteral(schema)}' AND r.TABNAME = '{EscapeLiteral(table)}'";
        var other = byReferencedTable ? "TRIM(r.TABNAME)" : "TRIM(r.REFTABNAME)";
        return
            $$"""
            SELECT DISTINCT TRIM(r.CONSTNAME) AS CONSTRAINT_NAME,
                   {{other}} AS OTHER_TABLE
              FROM SYSCAT.REFERENCES r
             WHERE {{filter}}
             ORDER BY r.CONSTNAME
            """;
    }

    /// <summary>Session monitor rows (MON_GET_CONNECTION, excluding self). Columns aliased A1..A9 for the desktop host mapping.</summary>
    public const string MonitorSessionsSql =
        """
                SELECT C.APPLICATION_HANDLE AS A1, C.CLIENT_PID AS A2, TRIM(C.SESSION_AUTH_ID) AS A3,
                       TRIM(C.APPLICATION_NAME) AS A4, VARCHAR(C.CONNECTION_START_TIME) AS A5,
                       TRIM(C.WORKLOAD_OCCURRENCE_STATE) AS A6, TRIM(C.CLIENT_APPLNAME) AS A7,
                       TRIM(C.CLIENT_IPADDR) AS A8, TRIM(C.CLIENT_USERID) AS A9
                FROM TABLE(SYSPROC.MON_GET_CONNECTION(CAST(NULL AS BIGINT), -2)) AS C
                WHERE C.APPLICATION_HANDLE <> SYSPROC.MON_GET_APPLICATION_HANDLE()
                ORDER BY C.CONNECTION_START_TIME DESC
                FETCH FIRST 1000 ROWS ONLY
        """;

    /// <summary>Running-activity monitor rows (MON_GET_ACTIVITY joined to connection). Columns aliased A1..A12 for the desktop host mapping.</summary>
    public const string MonitorQueriesSql =
        """
                SELECT A.APPLICATION_HANDLE AS A1,
                       VARCHAR(A.UOW_ID) || ':' || VARCHAR(A.ACTIVITY_ID) AS A2,
                       C.CLIENT_PID AS A3, TRIM(C.CLIENT_IPADDR) AS A4, SUBSTR(A.STMT_TEXT, 1, 300) AS A5,
                       A.ACTIVITY_STATE AS A6, VARCHAR(A.ENTRY_TIME) AS A7, VARCHAR(A.LOCAL_START_TIME) AS A8,
                       A.ACTIVITY_TYPE AS A9, A.QUERY_COST_ESTIMATE AS A10, A.ROWS_RETURNED AS A11,
                       TRIM(C.SESSION_AUTH_ID) AS A12
                FROM TABLE(SYSPROC.MON_GET_ACTIVITY(CAST(NULL AS BIGINT), -2)) AS A
                LEFT JOIN TABLE(SYSPROC.MON_GET_CONNECTION(CAST(NULL AS BIGINT), -2)) AS C
                  ON C.APPLICATION_HANDLE = A.APPLICATION_HANDLE
                 AND C.COORD_MEMBER = A.COORD_PARTITION_NUM
                WHERE A.IS_SYSTEM_APPL = 0
                  AND A.APPLICATION_HANDLE <> SYSPROC.MON_GET_APPLICATION_HANDLE()
                ORDER BY A.LOCAL_START_TIME DESC
                FETCH FIRST 1000 ROWS ONLY
        """;

    /// <summary>Escape a single-quoted literal value (without adding the quotes).</summary>
    public static string EscapeLiteral(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
