using JustyBase.NetezzaSqlParser.Caching;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Formatter;
using JustyBase.Tests.NetezzaSqlParser;
using Xunit;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>
/// Local-only Oracle corpus checks, mirroring PostgreSqlSharedCorpusTests.
/// All cases come from the sibling JustyBase.SqlConformance checkout via
/// JUSTYBASE_SQL_CONFORMANCE_PATH; excluded from standard CI with the other
/// SqlConformance tests. Accepted cases must parse and survive a
/// format-then-reparse round trip with the same statement count.
/// </summary>
[Trait("Category", "SqlConformance")]
public sealed class OracleSharedCorpusTests
{
    public static IEnumerable<object[]> PositiveCases()
    {
        var rows = SharedSqlConformanceTests.SharedParserCases()
            .Where(data => (SqlDialect)data[1] == SqlDialect.Oracle && (string)data[7] == "True")
            .Select(data => new object[] { (string)data[0], ((string)data[5]).Replace("{{cf}}", "JB_CF_FIXTURE", StringComparison.Ordinal) })
            .ToArray();
        if (rows.Length == 0)
            yield return new object[] { SharedSqlConformanceTests.MissingRepoSentinelId, string.Empty };
        else
            foreach (var row in rows)
                yield return row;
    }

    [Theory]
    [MemberData(nameof(PositiveCases))]
    public void Formatting_preserves_accepted_Oracle_syntax(string id, string sql)
    {
        if (id == SharedSqlConformanceTests.MissingRepoSentinelId)
            throw SharedSqlConformanceTests.RequireConformanceRootException();
        using var parser = new ParsingRuntime(SqlDialect.Oracle);
        var before = parser.Parse(sql);
        Assert.True(before.Valid, id);
        var formatted = string.Join(";\n", before.Statements.Select(NzSqlFormatter.Format));
        var after = parser.Parse(formatted);
        Assert.True(after.Valid, $"{id}: {formatted}\n{string.Join(" | ", after.Errors.Select(error => error.Message))}");
        Assert.Equal(before.Statements.Count, after.Statements.Count);
    }
}
