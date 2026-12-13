using JustyBase.MsSql.Catalog;

namespace JustyBase.MsSql.Tests;

/// <summary>Monitor SQL templates served from the shared library (desktop host delegates here).</summary>
public sealed class MsSqlMonitorSqlTests
{
    [Fact]
    public void MonitorSessions_UsesDmExecViewsForUserSessions()
    {
        Assert.Contains("sys.dm_exec_sessions", MsSqlCatalogSql.MonitorSessionsSql, StringComparison.Ordinal);
        Assert.Contains("sys.dm_exec_connections", MsSqlCatalogSql.MonitorSessionsSql, StringComparison.Ordinal);
        Assert.Contains("s.session_id > 50", MsSqlCatalogSql.MonitorSessionsSql, StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorQueries_UsesDmExecRequestsWithSqlText()
    {
        Assert.Contains("sys.dm_exec_requests", MsSqlCatalogSql.MonitorQueriesSql, StringComparison.Ordinal);
        Assert.Contains("sys.dm_exec_sql_text(r.sql_handle)", MsSqlCatalogSql.MonitorQueriesSql, StringComparison.Ordinal);
        Assert.Contains("r.session_id > 50", MsSqlCatalogSql.MonitorQueriesSql, StringComparison.Ordinal);
    }

    [Fact]
    public void KillSessionSql_FormatsPositiveSessionId()
    {
        Assert.Equal("KILL 57", MsSqlCatalogSql.KillSessionSql(57));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void KillSessionSql_RejectsNonPositiveSessionId(int sessionId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MsSqlCatalogSql.KillSessionSql(sessionId));
    }
}
