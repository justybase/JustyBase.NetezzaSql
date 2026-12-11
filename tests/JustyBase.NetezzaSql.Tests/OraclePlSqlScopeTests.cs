using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Linter;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// Oracle PL/SQL scope diagnostics. Mirrors oracleValidator.test.ts from the
/// VS Code reference, with two deliberate renames: SQL042/SQL043 already mean
/// UPDATE/DELETE-without-WHERE in this codebase, so the record-field and
/// subscript rules are ORA006/ORA007 here.
/// </summary>
public class OraclePlSqlScopeTests
{
    private static List<LintIssue> RunOracle(string sql, ISchemaProvider? schema = null)
    {
        using var engine = new LintEngine(SqlDialect.Oracle);
        var result = engine.RunFullLint(new LintConfig(
            sql,
            schema ?? new InMemorySchemaProvider(),
            "file:///oracle-scope.sql",
            Dialect: SqlDialect.Oracle));
        return result.Issues.ToList();
    }

    private static List<string> RuleIds(string sql, ISchemaProvider? schema = null)
        => RunOracle(sql, schema).Select(i => i.RuleId).ToList();

    [Fact]
    public void AnonymousBlock_StandaloneSelectAndUnusedVariable()
    {
        var issues = RunOracle("""
            DECLARE
              v_unused NUMBER;
            BEGIN
              SELECT employee_id FROM employees;
            END;
            """);

        Assert.Contains(issues, i => i.RuleId == "SQL037");
        Assert.Contains(issues, i => i.RuleId == "SQL039");
    }

    [Fact]
    public void AnonymousBlock_SelectIntoTargetIsUsed()
    {
        var issues = RunOracle("""
            DECLARE
              v_count NUMBER;
            BEGIN
              SELECT 1 INTO v_count FROM dual;
            END;
            """);

        Assert.DoesNotContain(issues, i => i.RuleId == "SQL039");
    }

    [Fact]
    public void ExplicitCursor_UnusedReportedUsedSilent()
    {
        var unused = RunOracle("""
            CREATE OR REPLACE PROCEDURE p AS
              CURSOR c_unused IS SELECT 1 FROM DUAL;
            BEGIN
              NULL;
            END;
            """);
        Assert.Contains(unused, i => i.RuleId == "SQL039" && i.Message.Contains("C_UNUSED", StringComparison.Ordinal));

        var used = RunOracle("""
            CREATE OR REPLACE PROCEDURE p AS
              CURSOR c IS SELECT 1 FROM DUAL;
              v NUMBER;
            BEGIN
              OPEN c;
              FETCH c INTO v;
              CLOSE c;
            END;
            """);
        Assert.DoesNotContain(used, i => i.RuleId == "SQL039");
        Assert.DoesNotContain(used, i => i.RuleId == "PAR001");
    }

    [Fact]
    public void ForLoopVariables_RegisteredAndCursorUseAttributed()
    {
        var issues = RunOracle("""
            CREATE OR REPLACE PROCEDURE p AS
              CURSOR c IS SELECT 1 AS id FROM DUAL;
              v NUMBER;
            BEGIN
              FOR r IN c LOOP
                v := r.id;
              END LOOP;
              FOR i IN 1..3 LOOP
                NULL;
              END LOOP;
            END;
            """);

        var unused = issues.Where(i => i.RuleId == "SQL039").Select(i => i.Message).ToList();
        Assert.Contains(unused, m => m.Contains("'I'", StringComparison.Ordinal));
        Assert.DoesNotContain(unused, m => m.Contains("'C'", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.RuleId == "PAR001");
    }

    private static string RecordWrap(string body) => $$"""
        CREATE OR REPLACE PROCEDURE p AS
          TYPE t_inner IS RECORD (x NUMBER);
          TYPE t_outer IS RECORD (inner1 t_inner, n NUMBER);
          SUBTYPE my_outer IS t_outer;
          v my_outer;
        BEGIN
          {{body}}
        END;
        """;

    [Fact]
    public void RecordFieldAccess_ValidatesNestedFields()
    {
        Assert.DoesNotContain("ORA006", RuleIds(RecordWrap("v.inner1.x := 1; v.n := 2;")));

        var typo = RunOracle(RecordWrap("v.inner1.y := 1;"));
        Assert.Contains(typo, i => i.RuleId == "ORA006" && i.Message.Contains("T_INNER", StringComparison.Ordinal));

        var unknownTop = RunOracle(RecordWrap("v.zzz := 1;"));
        Assert.Contains(unknownTop, i => i.RuleId == "ORA006" && i.Message.Contains("T_OUTER", StringComparison.Ordinal));
    }

    private static string CollectionWrap(string body) => $$"""
        CREATE OR REPLACE PROCEDURE p AS
          TYPE t_rec IS RECORD (a NUMBER);
          TYPE t_tab IS TABLE OF NUMBER INDEX BY PLS_INTEGER;
          rec t_rec;
          coll t_tab;
          n NUMBER;
        BEGIN
          {{body}}
        END;
        """;

    [Fact]
    public void CollectionSubscripts_Validated()
    {
        Assert.DoesNotContain("ORA007", RuleIds(CollectionWrap("coll(1) := 5; n := coll(2);")));
        Assert.Contains("ORA007", RuleIds(CollectionWrap("rec(1) := 5;")));
        Assert.Contains("ORA007", RuleIds(CollectionWrap("n := rec(1);")));
        Assert.Contains("ORA007", RuleIds(CollectionWrap("coll.x := 5;")));
    }

    [Fact]
    public void LocalTypesAndRowtype_DoNotReportUnknownDataType()
    {
        var issues = RunOracle("""
            CREATE OR REPLACE PROCEDURE p AS
              TYPE t_rec IS RECORD (a NUMBER);
              SUBTYPE pos IS NUMBER(10);
              v t_rec;
              w pos;
              r employees%ROWTYPE;
              big PLS_INTEGER;
            BEGIN
              v.a := w;
              big := 1;
            END;
            """);

        Assert.DoesNotContain(issues, i => i.RuleId == "SQL013");
        Assert.DoesNotContain(issues, i => i.RuleId == "PAR001");
    }

    [Fact]
    public void FunctionReturnAndOutParameterChecks()
    {
        var issues = RunOracle("""
            CREATE OR REPLACE FUNCTION missing_return RETURN NUMBER IS
            BEGIN
              NULL;
            END;
            CREATE OR REPLACE PROCEDURE missing_out(p OUT NUMBER) IS
            BEGIN
              NULL;
            END;
            """);

        Assert.Contains(issues, i => i.RuleId == "SQL038");
        Assert.Contains(issues, i => i.RuleId == "SQL040");
    }

    [Fact]
    public void TriggerBodyAndPackageBodyMembers_AreAnalyzed()
    {
        var triggerIssues = RunOracle("""
            CREATE OR REPLACE TRIGGER trg BEFORE INSERT ON employees FOR EACH ROW
            BEGIN
              SELECT employee_id FROM employees;
            END;
            """);
        Assert.Contains(triggerIssues, i => i.RuleId == "SQL037");

        var packageIssues = RunOracle("""
            CREATE OR REPLACE PACKAGE BODY pkg AS
              FUNCTION missing RETURN NUMBER IS
                v_unused NUMBER;
              BEGIN
                NULL;
              END missing;
            END pkg;
            """);
        Assert.Contains(packageIssues, i => i.RuleId == "SQL038");
        Assert.Contains(packageIssues, i => i.RuleId == "SQL039");
    }

    [Fact]
    public void EmbeddedSql_UnknownColumnReported()
    {
        var schema = new InMemorySchemaProvider();
        schema.AddTable(new TableInfo(
            "EMPLOYEES",
            Schema: "HR",
            Columns: [new ColumnInfo("EMPLOYEE_ID"), new ColumnInfo("MANAGER_ID")]));

        var issues = RunOracle("""
            BEGIN
              SELECT missing_column INTO v_result FROM HR.EMPLOYEES;
            END;
            """, schema);

        Assert.Contains(issues, i => i.RuleId == "SQL004");
    }

    [Fact]
    public void DeclarationConstructs_WalkCleanlyThroughValidator()
    {
        var issues = RunOracle("""
            CREATE OR REPLACE PROCEDURE p_cover AS
              TYPE t_rec IS RECORD (a NUMBER, b VARCHAR2(10));
              TYPE t_tab IS TABLE OF t_rec.a%TYPE INDEX BY PLS_INTEGER;
              TYPE t_var IS VARRAY(10) OF NUMBER;
              TYPE rc IS REF CURSOR;
              TYPE rc2 IS REF CURSOR RETURN t_rec;
              SUBTYPE pos IS NUMBER(10);
              CURSOR c IS SELECT employee_id FROM employees;
              CURSOR cp(p_id NUMBER) IS SELECT employee_id FROM employees WHERE employee_id = p_id;
              TYPE t_ts IS TABLE OF TIMESTAMP WITH TIME ZONE INDEX BY PLS_INTEGER;
              e EXCEPTION;
              PRAGMA EXCEPTION_INIT(e, -20001);
              r employees%ROWTYPE;
              v t_rec;
              n NUMBER := 0;
              result_cursor rc;
            BEGIN
              OPEN c;
              OPEN result_cursor FOR SELECT employee_id FROM employees;
              FETCH c INTO n;
              IF c%FOUND THEN
                <<lbl>> NULL;
                GOTO lbl;
              END IF;
              WHILE TRUE LOOP EXIT WHEN n > 10; CONTINUE WHEN n < 0; END LOOP;
              IF n < 0 THEN RAISE e; END IF;
              CASE WHEN n > 0 THEN NULL; ELSE NULL; END CASE;
              DBMS_OUTPUT.PUT_LINE('x');
              SAVEPOINT s1;
              ROLLBACK TO s1;
              SELECT employee_id BULK COLLECT INTO n FROM employees;
              OPEN cp(1);
              FETCH cp INTO n;
              CLOSE cp;
              CLOSE c;
              v.a := n;
            EXCEPTION
              WHEN e THEN RAISE;
              WHEN OTHERS THEN RAISE;
            END;
            """);

        Assert.DoesNotContain(issues, i => i.RuleId == "PAR001");
        Assert.DoesNotContain(issues, i => i.RuleId == "SQL013");
    }
}
