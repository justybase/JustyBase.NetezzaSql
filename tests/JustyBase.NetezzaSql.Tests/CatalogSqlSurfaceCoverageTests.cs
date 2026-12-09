using JustyBase.NetezzaCatalogSql;
using CatalogSql = JustyBase.NetezzaCatalogSql.NetezzaCatalogSql;

namespace JustyBase.NetezzaSql.Tests;

public sealed class CatalogSqlSurfaceCoverageTests
{
    [Fact]
    public void CatalogQueries_GenerateQualifiedSqlForEveryPublicQuery()
    {
        const string database = "sample_db";

        var queries = new[]
        {
            CatalogSql.GetSqlTablesAndOtherObjects(database),
            CatalogSql.GetSqlOfColumns(database),
            CatalogSql.GetSchemasSql(database),
            CatalogSql.GetObjectTypesSql(database),
            CatalogSql.GetTableStorageStatsSql(database),
            CatalogSql.GetTableStorageStatsSql(database, "admin", "orders"),
            CatalogSql.GetObjectDescriptionsSql(database),
            CatalogSql.GetObjectDescriptionsSql(database, "admin"),
            CatalogSql.GetProceduresSql(database, string.Empty),
            CatalogSql.GetProceduresSql(database, "proc'name"),
            CatalogSql.GetSynonymSql(database),
            CatalogSql.GetViewsSql(database, string.Empty),
            CatalogSql.GetViewsSql(database, "view'name"),
            CatalogSql.GetExternalTableSql(database),
            CatalogSql.GetKeysSql(database),
            CatalogSql.GetDistributeSql(database),
            CatalogSql.GetOrganizeSql(database),
            CatalogSql.GetDescSql(database),
            CatalogSql.GetLegacyProcSql(database),
            CatalogSql.GetLegacyProcedureSourceSearchSql(database, "proc'name_%"),
            CatalogSql.GetLegacySynonymSql(database),
            CatalogSql.GetLegacyViewSql(database),
            CatalogSql.GetLegacyViewSourceSearchSql(database, "view'name_%"),
            CatalogSql.GetLegacyExternalSql(database),
            CatalogSql.GetTableColumnsSql(database, "admin", "orders"),
            CatalogSql.GetDistributionKeysSql(database, "admin", "orders"),
            CatalogSql.GetOrganizeColumnsSql(database, "admin", "orders"),
            CatalogSql.GetTableKeysSql(database, "admin", "orders"),
            CatalogSql.GetSchemaKeysSql(database, "admin"),
            CatalogSql.GetLegacyKeysSql(database),
            CatalogSql.GetBulkRelationKeysSql(database),
            CatalogSql.GetLegacyDistributionColumnsSql(database),
            CatalogSql.GetObjectCommentSql(database, "admin", "orders", "TABLE"),
            CatalogSql.GetObjectCommentSql(database, "admin", "orders"),
            CatalogSql.GetColumnMetadataSql(database, "admin", "orders"),
            CatalogSql.GetBatchColumnsSql(database),
            CatalogSql.GetBatchColumnsSql(database, "admin")
        };

        Assert.All(queries, sql =>
        {
            Assert.NotEmpty(sql);
            Assert.Contains("SAMPLE_DB", sql, StringComparison.Ordinal);
        });
        Assert.Contains("proc''name", queries[9], StringComparison.Ordinal);
        Assert.Contains("view''name", queries[12], StringComparison.Ordinal);
        Assert.Contains("PROC''NAME~_~%", queries[19], StringComparison.Ordinal);
        Assert.Contains("VIEW''NAME~_~%", queries[22], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void SourceSearchQueries_reject_empty_search_text(string searchText)
    {
        Assert.Throws<ArgumentException>(() => CatalogSql.GetLegacyViewSourceSearchSql("sample", searchText));
        Assert.Throws<ArgumentException>(() => CatalogSql.GetLegacyProcedureSourceSearchSql("sample", searchText));
    }

    [Fact]
    public void CatalogObjectQueries_HandleSystemAndQuotedDatabases()
    {
        var systemObjects = CatalogSql.GetSqlTablesAndOtherObjects("SYSTEM");
        var quoted = CatalogSql.GetExternalTableSql("\"Mixed Db\"");

        Assert.Contains("FROM SYSTEM.._V_OBJECT_DATA", systemObjects, StringComparison.Ordinal);
        Assert.Contains("\"Mixed Db\".._V_EXTERNAL", quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyHostQueries_CoverDistributionKeysAndKeysShape()
    {
        var dist = CatalogSql.GetLegacyDistributionColumnsSql("sample");
        var keys = CatalogSql.GetLegacyKeysSql("sample");
        var bulkKeys = CatalogSql.GetBulkRelationKeysSql("sample");

        Assert.Contains("_V_TABLE_DIST_MAP", dist, StringComparison.Ordinal);
        Assert.Contains("_V_TABLE_ORGANIZE_COLUMN", dist, StringComparison.Ordinal);
        Assert.Contains("DISTSEQNO", dist, StringComparison.Ordinal);
        Assert.Contains("ORGSEQNO", dist, StringComparison.Ordinal);
        Assert.Contains("_V_RELATION_KEYDATA", keys, StringComparison.Ordinal);
        Assert.Contains("PKOBJID", keys, StringComparison.Ordinal);
        Assert.Contains("CONSEQ", keys, StringComparison.Ordinal);
        Assert.Contains("UPDT_TYPE", keys, StringComparison.Ordinal);
        Assert.Contains("DEL_TYPE", keys, StringComparison.Ordinal);

        Assert.Contains("_V_RELATION_KEYDATA", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("PKDATABASE", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("PKSCHEMA", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("PKRELATION", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("PKATTNAME", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("X.SCHEMA", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("X.RELATION", bulkKeys, StringComparison.Ordinal);
        Assert.Contains("CONSEQ", bulkKeys, StringComparison.Ordinal);
    }

    [Fact]
    public void GetSqlOfColumns_UsesFormatTypeWithoutEmbeddedNotNull()
    {
        var sql = CatalogSql.GetSqlOfColumns("sample");

        Assert.Contains("X.FORMAT_TYPE", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("|| ' NOT NULL'", sql, StringComparison.Ordinal);
        Assert.Contains("ATTNOTNULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void GetTableColumnsAndColumnMetadataSql_MatchReferenceShape()
    {
        var columns = CatalogSql.GetTableColumnsSql("JUST_DATA", "ADMIN", "DIMDATE");
        var metadata = CatalogSql.GetColumnMetadataSql("JUST_DATA", "ADMIN", "DIMDATE");
        var batch = CatalogSql.GetBatchColumnsSql("JUST_DATA", "ADMIN");
        var dist = CatalogSql.GetDistributionKeysSql("JUST_DATA", "ADMIN", "DIMDATE");
        var organize = CatalogSql.GetOrganizeColumnsSql("JUST_DATA", "ADMIN", "DIMDATE");
        var keys = CatalogSql.GetTableKeysSql("JUST_DATA", "ADMIN", "DIMDATE");
        var comment = CatalogSql.GetObjectCommentSql("JUST_DATA", "ADMIN", "DIMDATE", "TABLE");

        Assert.Contains("FORMAT_TYPE AS FULL_TYPE", columns, StringComparison.Ordinal);
        Assert.Contains("ATTNOTNULL", columns, StringComparison.Ordinal);
        Assert.DoesNotContain("|| ' NOT NULL'", columns, StringComparison.Ordinal);
        Assert.Contains("IS_NOT_NULL", metadata, StringComparison.Ordinal);
        Assert.Contains("IS_PK", metadata, StringComparison.Ordinal);
        Assert.Contains("DIMDATE", metadata, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FULL_TYPE", batch, StringComparison.Ordinal);
        Assert.Contains("ADMIN", batch, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("_V_TABLE_DIST_MAP", dist, StringComparison.Ordinal);
        Assert.Contains("DISTSEQNO", dist, StringComparison.Ordinal);
        Assert.Contains("_V_TABLE_ORGANIZE_COLUMN", organize, StringComparison.Ordinal);
        Assert.Contains("ORGSEQNO", organize, StringComparison.Ordinal);
        Assert.Contains("_V_RELATION_KEYDATA", keys, StringComparison.Ordinal);
        Assert.Contains("CONTYPE", keys, StringComparison.Ordinal);
        Assert.Contains("OBJTYPE = 'TABLE'", comment, StringComparison.Ordinal);
        Assert.Contains("DESCRIPTION", comment, StringComparison.Ordinal);
    }

    [Fact]
    public void GetExternalTableSql_JoinsOnRelid()
    {
        var sql = CatalogSql.GetExternalTableSql("sample");

        Assert.Contains("E1.RELID = E2.OBJID", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("E1.DATABASE = E2.DATABASE", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1DATABASE")]
    [InlineData("DATABASE-NAME")]
    [InlineData("\"unterminated")]
    public void CatalogDatabaseQueries_RejectInvalidIdentifiers(string database)
    {
        Assert.Throws<ArgumentException>(() => CatalogSql.GetViewsSql(database, string.Empty));
    }

    [Fact]
    public void SystemQueries_GenerateAllPublicDiagnosticStatements()
    {
        var queries = new[]
        {
            NetezzaSystemSql.GetViewsForDdl("db"),
            NetezzaSystemSql.GetViewDefinitionLength(1),
            NetezzaSystemSql.GetViewDefinitionByObjectId(1),
            NetezzaSystemSql.GetExternalOptions(1),
            NetezzaSystemSql.GetExternalObjectName(1),
            NetezzaSystemSql.GetTableSizesReport("db"),
            NetezzaSystemSql.GetQueryHistory("db"),
            NetezzaSystemSql.GetUserSessions("db"),
            NetezzaSystemSql.GetGroomTableCandidates("db"),
            NetezzaSystemSql.GetDatabaseSize("db"),
            NetezzaSystemSql.GetTableStorageStatistics("orders"),
            NetezzaSystemSql.GetAggregateInfo("sum'name"),
            NetezzaSystemSql.GetEstimatedQueryCost(9),
            NetezzaSystemSql.GetEstimatedQueryCost(9, 10)
        };

        Assert.All(queries, Assert.NotEmpty);
        Assert.Contains("AGGREGATE = 'sum''name'", queries[11], StringComparison.Ordinal);
        Assert.Contains("QS_SESSIONID = 9", queries[12], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void SystemQueries_RejectInvalidObjectIds(int objectId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NetezzaSystemSql.GetViewDefinitionLength(objectId));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetezzaSystemSql.GetViewDefinitionByObjectId(objectId));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetezzaSystemSql.GetExternalOptions(objectId));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetezzaSystemSql.GetExternalObjectName(objectId));
    }

    [Theory]
    [InlineData("CHARACTER VARYING", "CHARACTER VARYING(ANY)")]
    [InlineData("NATIONAL CHARACTER VARYING", "NATIONAL CHARACTER VARYING(ANY)")]
    [InlineData("NATIONAL CHARACTER", "NATIONAL CHARACTER(ANY)")]
    [InlineData("CHARACTER", "CHARACTER(ANY)")]
    [InlineData("INTEGER", "INTEGER")]
    public void ProcedureReturnTypes_UseExpectedNetezzaForms(string input, string expected)
    {
        Assert.Equal(expected, NetezzaProcTypes.FixProcedureReturnType(input));
    }
}
