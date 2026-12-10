using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// INSERT phrase completion parity with the VS Code reference
/// (<c>completionInsertTemplates.ts</c>). The Avalonia host inserts plain text,
/// so value placeholders are plain <c>NULL</c> tokens instead of LSP tab stops.
/// </summary>
public sealed class CompletionInsertTemplateTests
{
    private readonly NzCompletionEngine _engine;

    public CompletionInsertTemplateTests()
    {
        var schema = (InMemorySchemaProvider)SqlTestHelpers.CreateStandardMockSchema();
        _engine = new NzCompletionEngine(schema);
    }

    private IReadOnlyList<CompletionItem> Complete(string sql) =>
        _engine.GetCompletions(sql, sql.Length);

    private static CompletionItem? Find(IReadOnlyList<CompletionItem> items, string label) =>
        items.FirstOrDefault(item => item.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void AfterTable_SuggestsColumnsAndValuesTemplate()
    {
        var items = Complete("INSERT INTO EMPLOYEES ");

        var template = items.FirstOrDefault(item =>
            item.Kind == CompletionKind.Snippet
            && item.Label.Contains("VALUES (", StringComparison.Ordinal));
        Assert.NotNull(template);
        Assert.Contains("EMPLOYEE_ID", template!.Label, StringComparison.Ordinal);
        Assert.Equal("(EMPLOYEE_ID, FIRST_NAME, LAST_NAME, DEPARTMENT_ID, SALARY, HIRE_DATE, MANAGER_ID, STATUS) VALUES (", template.InsertText);
        Assert.Contains(items, item => item.Label == "VALUES");
        Assert.Contains(items, item => item.Label == "SELECT");
        Assert.Contains(items, item => item.Label == "WITH");
    }

    [Fact]
    public void InsideColumnList_SuggestsAllColumnsItemAndColumns()
    {
        var items = Complete("INSERT INTO EMPLOYEES (");

        var allColumns = items.FirstOrDefault(item =>
            item.Kind == CompletionKind.Snippet
            && item.Label.Contains("EMPLOYEE_ID", StringComparison.Ordinal)
            && item.Label.Contains("STATUS", StringComparison.Ordinal));
        Assert.NotNull(allColumns);
        Assert.Equal("EMPLOYEE_ID, FIRST_NAME, LAST_NAME, DEPARTMENT_ID, SALARY, HIRE_DATE, MANAGER_ID, STATUS", allColumns!.Label);
        Assert.Contains(items, item => item.Label == "EMPLOYEE_ID" && item.Kind == CompletionKind.Column);
        Assert.DoesNotContain(items, item => item.Label == "VALUES");
    }

    [Fact]
    public void PartiallyFilledColumnList_DoesNotRepeatListedColumns()
    {
        var items = Complete("INSERT INTO EMPLOYEES (EMPLOYEE_ID, ");

        Assert.DoesNotContain(items, item =>
            item.Kind == CompletionKind.Column
            && item.Label.Equals("EMPLOYEE_ID", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(items, item =>
            item.Kind == CompletionKind.Column
            && item.Label.Equals("FIRST_NAME", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(items, item => item.Kind == CompletionKind.Snippet);
    }

    [Fact]
    public void ValuesClause_SuggestsOnePlaceholderPerListedColumn()
    {
        var items = Complete("INSERT INTO EMPLOYEES (EMPLOYEE_ID, FIRST_NAME) VALUES (");

        var placeholder = Find(items, "EMPLOYEE_ID, FIRST_NAME (values)");
        Assert.NotNull(placeholder);
        Assert.Equal("NULL, NULL", placeholder!.InsertText);
        Assert.Equal(CompletionKind.Snippet, placeholder.Kind);
    }

    [Fact]
    public void ValuesWithoutColumnList_DoesNotSuggestPlaceholders()
    {
        var items = Complete("INSERT INTO EMPLOYEES VALUES (");

        Assert.DoesNotContain(items, item =>
            item.Kind == CompletionKind.Snippet
            && item.Label.Contains("(values)", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void InsertIntoWithoutTarget_DoesNotSuggestTemplates()
    {
        var items = Complete("INSERT INTO ");

        Assert.DoesNotContain(items, item => item.Kind == CompletionKind.Snippet);
        Assert.Contains(items, item => item.Kind == CompletionKind.Table);
    }
}
