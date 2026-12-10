using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Authoring;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// Inlay-hint parity with the VS Code reference (<c>inlayHintEngine.ts</c>).
/// Hints are emitted only for qualified column references whose alias resolves
/// to a cached table column with a known data type.
/// </summary>
public sealed class NzInlayHintServiceTests
{
    private readonly InMemorySchemaProvider _schema;

    public NzInlayHintServiceTests()
    {
        _schema = new InMemorySchemaProvider();
        _schema.AddTable(new TableInfo(
            "EMPLOYEES",
            "PUBLIC",
            "TESTDB",
            Columns:
            [
                new ColumnInfo("EMPLOYEE_ID", DataType: "INT4"),
                new ColumnInfo("FIRST_NAME", DataType: "VARCHAR(100)"),
                new ColumnInfo("SALARY", DataType: "NUMERIC(12,2)")
            ]));
    }

    private IReadOnlyList<NzInlayHint> Hints(
        string sql,
        int rangeStart = 0,
        int rangeEnd = -1) =>
        NzInlayHintService.GetHints(
            sql,
            _schema,
            activeDatabase: "TESTDB",
            rangeStart: rangeStart,
            rangeEnd: rangeEnd);

    [Fact]
    public void QualifiedColumns_EmitTypeHintsAtColumnEnd()
    {
        const string sql = "SELECT e.EMPLOYEE_ID, e.SALARY FROM EMPLOYEES e";

        var hints = Hints(sql);

        Assert.Equal(2, hints.Count);
        Assert.Contains(hints, hint =>
            hint.Offset == sql.IndexOf("EMPLOYEE_ID", StringComparison.Ordinal) + "EMPLOYEE_ID".Length
            && hint.Label == " INT4"
            && hint.Tooltip == "e.EMPLOYEE_ID: INT4");
        Assert.Contains(hints, hint =>
            hint.Offset == sql.IndexOf("SALARY", StringComparison.Ordinal) + "SALARY".Length
            && hint.Label == " NUMERIC(12,2)");
        Assert.Equal(hints.OrderBy(hint => hint.Offset), hints);
    }

    [Fact]
    public void AliasWithAsAndThreePartSource_Resolves()
    {
        const string sql = "SELECT e.SALARY FROM TESTDB..EMPLOYEES AS e";

        var hint = Assert.Single(Hints(sql));
        Assert.Equal("e.SALARY: NUMERIC(12,2)", hint.Tooltip);
    }

    [Fact]
    public void UpdateAlias_Resolves()
    {
        const string sql = "UPDATE EMPLOYEES e SET e.SALARY = 1";

        var hint = Assert.Single(Hints(sql));
        Assert.Equal("e.SALARY: NUMERIC(12,2)", hint.Tooltip);
    }

    [Fact]
    public void UnknownColumn_EmitsNoHint()
    {
        Assert.Empty(Hints("SELECT e.NOPE FROM EMPLOYEES e"));
    }

    [Fact]
    public void UnknownQualifier_EmitsNoHint()
    {
        Assert.Empty(Hints("SELECT x.SALARY FROM EMPLOYEES e"));
    }

    [Fact]
    public void StringLiteral_EmitsNoHint()
    {
        Assert.Empty(Hints("SELECT 'e.SALARY' FROM EMPLOYEES e"));
    }

    [Fact]
    public void ThreePartObjectName_EmitsNoHint()
    {
        Assert.Empty(Hints("SELECT * FROM TESTDB.PUBLIC.EMPLOYEES"));
    }

    [Fact]
    public void UnqualifiedColumn_EmitsNoHint()
    {
        Assert.Empty(Hints("SELECT SALARY FROM EMPLOYEES"));
    }

    [Fact]
    public void DuplicateReference_EmitsOneHintPerOccurrence()
    {
        var hints = Hints("SELECT e.SALARY, e.SALARY FROM EMPLOYEES e");

        Assert.Equal(2, hints.Count);
        Assert.All(hints, hint => Assert.Equal("e.SALARY: NUMERIC(12,2)", hint.Tooltip));
    }

    [Fact]
    public void Range_FiltersHintsOutsideTheRequestedWindow()
    {
        const string sql = "SELECT e.EMPLOYEE_ID, e.SALARY FROM EMPLOYEES e";
        var salaryStart = sql.IndexOf("SALARY", StringComparison.Ordinal);

        var hints = Hints(sql, salaryStart, sql.Length);

        var hint = Assert.Single(hints);
        Assert.Contains("SALARY", hint.Tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void Cancellation_IsObserved()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => NzInlayHintService.GetHints(
            "SELECT e.SALARY FROM EMPLOYEES e",
            _schema,
            activeDatabase: "TESTDB",
            cancellationToken: cancellation.Token));
    }

    [Fact]
    public void NoSchema_ReturnsEmpty()
    {
        Assert.Empty(NzInlayHintService.GetHints("SELECT e.SALARY FROM EMPLOYEES e", schema: null));
    }
}
