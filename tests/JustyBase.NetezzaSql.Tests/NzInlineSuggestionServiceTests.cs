using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Authoring;
using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.NetezzaSql.Tests;

public sealed class NzInlineSuggestionServiceTests
{
    private static InMemorySchemaProvider CreateSchema()
    {
        var schema = new InMemorySchemaProvider();
        schema.AddTable(new TableInfo("EMPLOYEES", "PUBLIC", "TESTDB", Columns:
        [
            new ColumnInfo("EMPLOYEE_ID", DataType: "INT4"),
            new ColumnInfo("SALARY", DataType: "NUMERIC(10,2)"),
            new ColumnInfo("FIRST_NAME", DataType: "VARCHAR(50)")
        ]));
        schema.AddTable(new TableInfo("DEPARTMENTS", "PUBLIC", "TESTDB", Columns:
        [
            new ColumnInfo("DEPARTMENT_ID", DataType: "INT4"),
            new ColumnInfo("NAME", DataType: "VARCHAR(50)")
        ]));
        return schema;
    }

    private static Task<NzInlineSuggestion?> Suggest(string sql, ISchemaProvider? schema = null)
    {
        schema ??= CreateSchema();
        return NzInlineSuggestionService.GetSuggestionAsync(
            sql,
            sql.Length,
            schema,
            SqlDialect.Netezza,
            activeDatabase: "TESTDB");
    }

    [Fact]
    public async Task TablePrefix_ReturnsTableTail()
    {
        var suggestion = await Suggest("SELECT * FROM EMP");

        Assert.NotNull(suggestion);
        Assert.Equal("LOYEES", suggestion!.Text);
        Assert.Equal(CompletionKind.Table, suggestion.Kind);
    }

    [Fact]
    public async Task QualifiedColumnPrefix_ReturnsColumnTail()
    {
        var suggestion = await Suggest("SELECT * FROM EMPLOYEES e WHERE e.SAL");

        Assert.NotNull(suggestion);
        Assert.Equal("ARY", suggestion!.Text);
        Assert.Equal(CompletionKind.Column, suggestion.Kind);
    }

    [Fact]
    public async Task KeywordPrefix_ReturnsKeywordTail()
    {
        var suggestion = await Suggest("SEL");

        Assert.NotNull(suggestion);
        Assert.Equal("ECT", suggestion!.Text);
        Assert.Equal(CompletionKind.Keyword, suggestion.Kind);
    }

    [Fact]
    public async Task InsideString_ReturnsNoSuggestion()
    {
        Assert.Null(await Suggest("SELECT 'EMP"));
    }

    [Fact]
    public async Task InsideLineComment_ReturnsNoSuggestion()
    {
        Assert.Null(await Suggest("SELECT 1 -- EMP"));
    }

    [Fact]
    public async Task SingleCharacterPrefix_ReturnsNoSuggestion()
    {
        Assert.Null(await Suggest("SELECT * FROM E"));
    }

    [Fact]
    public async Task CaretInsideWord_ReturnsNoSuggestion()
    {
        const string sql = "SELECT * FROM EMPLOYEESX";
        var suggestion = await NzInlineSuggestionService.GetSuggestionAsync(
            sql,
            sql.Length - 1,
            CreateSchema(),
            SqlDialect.Netezza,
            activeDatabase: "TESTDB");

        Assert.Null(suggestion);
    }

    [Fact]
    public async Task UnknownPrefix_ReturnsNoSuggestion()
    {
        Assert.Null(await Suggest("SELECT * FROM ZZZ"));
    }

    [Fact]
    public async Task TrailingSpace_ReturnsNoSuggestion()
    {
        Assert.Null(await Suggest("SELECT * FROM EMPLOYEES "));
    }

    [Fact]
    public async Task OffsetOutsideDocument_ReturnsNoSuggestion()
    {
        Assert.Null(await NzInlineSuggestionService.GetSuggestionAsync(
            "SELECT 1", 99, CreateSchema(), SqlDialect.Netezza));
        Assert.Null(await NzInlineSuggestionService.GetSuggestionAsync(
            "SELECT 1", -1, CreateSchema(), SqlDialect.Netezza));
    }

    [Fact]
    public async Task CancelledToken_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NzInlineSuggestionService.GetSuggestionAsync(
                "SELECT * FROM EMP",
                17,
                CreateSchema(),
                SqlDialect.Netezza,
                activeDatabase: "TESTDB",
                cancellationToken: cts.Token));
    }

    [Theory]
    [InlineData("SELECT * FROM EMP", "EMP")]
    [InlineData("SELECT e.SAL", "SAL")]
    [InlineData("SELECT 1", "1")]
    [InlineData("SELECT * FROM \"x", "x")]
    [InlineData("a$b_2", "a$b_2")]
    public void ExtractPrefix_StopsAtNonIdentifierCharacters(string sql, string expected)
    {
        Assert.Equal(expected, NzInlineSuggestionService.ExtractPrefix(sql, sql.Length));
    }
}
