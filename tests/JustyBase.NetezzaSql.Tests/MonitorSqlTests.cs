using JustyBase.NetezzaCatalogSql;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Monitor SQL templates served from the shared libraries (both hosts delegate here).</summary>
public sealed class MonitorSqlTests
{
    [Fact]
    public void NetezzaMonitorSessions_FilterByDatabaseLiteral()
    {
        string sql = NetezzaSystemSql.GetMonitorSessionsSql("JUST_DATA");
        Assert.Contains("FROM _V_SESSION", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE DBNAME = 'JUST_DATA'", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY CONNTIME DESC", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void NetezzaMonitorSessions_NoFilterWithoutDatabase()
    {
        string sql = NetezzaSystemSql.GetMonitorSessionsSql(null);
        Assert.DoesNotContain("WHERE", sql, StringComparison.Ordinal);
        Assert.Contains("FROM _V_SESSION", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void NetezzaMonitorSessions_EscapesQuotesInDatabaseLiteral()
    {
        string sql = NetezzaSystemSql.GetMonitorSessionsSql("JM'X");
        Assert.Contains("DBNAME = 'JM''X'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void NetezzaMonitorQueries_JoinsSessionAndCapsRows()
    {
        string sql = NetezzaSystemSql.GetMonitorQueriesSql("JUST_DATA");
        Assert.Contains("FROM _V_QRYSTAT Q LEFT JOIN _V_SESSION S ON Q.QS_SESSIONID = S.ID", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE S.DBNAME = 'JUST_DATA'", sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT 1000", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void NetezzaMonitorQueries_NoFilterWithoutDatabase()
    {
        string sql = NetezzaSystemSql.GetMonitorQueriesSql("");
        Assert.DoesNotContain("WHERE S.DBNAME", sql, StringComparison.Ordinal);
    }
}
