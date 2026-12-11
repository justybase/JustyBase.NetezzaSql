using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Lexer;
using JustyBase.NetezzaSqlParser.Parser;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// Structured PL/SQL analysis tests. Positive cases mirror the live-verified
/// corpus in justybase-vscode (oracleMatrixCases.ts); negative cases are the
/// CREATE-unit garbage forms the strict path must reject. Anonymous blocks
/// stay lenient, matching the reference token-soup decision.
/// </summary>
public class OraclePlSqlAnalyzerTests
{
    private static (IReadOnlyList<Statement> Statements, IReadOnlyList<ValidationError> Errors) ParseOracle(string sql)
    {
        var tokens = OracleLexer.Tokenize(sql).ToArray();
        var parser = new OracleSqlParser(tokens);
        var statements = new List<Statement>();
        var errors = new List<ValidationError>();
        while (parser.Position < tokens.Length)
        {
            var before = parser.Errors.Count;
            var stmt = parser.Parse();
            for (var i = before; i < parser.Errors.Count; i++)
                errors.Add(parser.Errors[i]);
            if (stmt is null) break;
            statements.Add(stmt);
        }

        return (statements, errors);
    }

    [Theory]
    // Explicit cursors and cursor attributes.
    [InlineData("DECLARE CURSOR c IS SELECT id FROM t; v NUMBER; BEGIN OPEN c; FETCH c INTO v; CLOSE c; END;")]
    [InlineData("DECLARE CURSOR c IS SELECT id FROM t; BEGIN FOR r IN c LOOP NULL; END LOOP; END;")]
    [InlineData("DECLARE CURSOR c IS SELECT id FROM t; v NUMBER; BEGIN OPEN c; FETCH c INTO v; IF c%FOUND THEN NULL; END IF; CLOSE c; END;")]
    [InlineData("DECLARE CURSOR c(p_id NUMBER) IS SELECT id FROM t WHERE id = p_id; v NUMBER; BEGIN OPEN c(1); FETCH c INTO v; CLOSE c; END;")]
    [InlineData("DECLARE CURSOR c(p_id t.id%TYPE) IS SELECT id FROM t WHERE id = p_id; v NUMBER; BEGIN OPEN c(1); FETCH c INTO v; CLOSE c; END;")]
    // Local types.
    [InlineData("DECLARE TYPE t_rec IS RECORD (a NUMBER, b VARCHAR2(10)); v t_rec; BEGIN v.a := 1; v.b := 'x'; END;")]
    [InlineData("DECLARE r t%ROWTYPE; BEGIN SELECT * INTO r FROM t WHERE id = 1; END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF NUMBER INDEX BY PLS_INTEGER; v t_tab; BEGIN v(1) := 5; END;")]
    [InlineData("DECLARE TYPE t_var IS VARRAY(10) OF NUMBER; v t_var := t_var(1, 2); BEGIN NULL; END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF t.id%TYPE; v t_tab; BEGIN SELECT id BULK COLLECT INTO v FROM t; END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF TIMESTAMP WITH TIME ZONE INDEX BY PLS_INTEGER; v t_tab; BEGIN v(1) := SYSTIMESTAMP; END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF DOUBLE PRECISION INDEX BY PLS_INTEGER; v t_tab; BEGIN v(1) := 1.5; END;")]
    [InlineData("DECLARE TYPE rc IS REF CURSOR; v rc; BEGIN OPEN v FOR SELECT id FROM t; CLOSE v; END;")]
    [InlineData("DECLARE SUBTYPE pos IS NUMBER(10); v pos := 1; BEGIN NULL; END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF NUMBER; v t_tab := t_tab(99); BEGIN FORALL i IN 1..1 INSERT INTO t VALUES (v(i), 'x'); END;")]
    [InlineData("DECLARE TYPE t_tab IS TABLE OF NUMBER; v t_tab := t_tab(98); BEGIN FORALL i IN 1..1 SAVE EXCEPTIONS INSERT INTO t VALUES (v(i), 'x'); END;")]
    // Declarations: CONSTANT/NOT NULL/DEFAULT, nested subprograms, pragmas, exceptions.
    [InlineData("DECLARE c1 CONSTANT NUMBER := 5; c2 NUMBER NOT NULL DEFAULT 3; BEGIN NULL; END;")]
    [InlineData("DECLARE v NUMBER; FUNCTION f(x NUMBER) RETURN NUMBER IS BEGIN RETURN x; END; BEGIN v := f(1); END;")]
    [InlineData("DECLARE e EXCEPTION; PRAGMA EXCEPTION_INIT(e, -20001); BEGIN RAISE e; EXCEPTION WHEN e THEN NULL; END;")]
    [InlineData("DECLARE a PLS_INTEGER := 1; b BOOLEAN := TRUE; BEGIN NULL; END;")]
    // Labels, GOTO, loops, CASE.
    [InlineData("<<outer>> BEGIN NULL; END outer;")]
    [InlineData("BEGIN GOTO lbl; <<lbl>> NULL; END;")]
    [InlineData("DECLARE v NUMBER := 1; BEGIN DECLARE v NUMBER := 2; BEGIN NULL; END; END;")]
    [InlineData("BEGIN WHILE TRUE LOOP EXIT WHEN 1 = 1; END LOOP; END;")]
    [InlineData("BEGIN FOR i IN 1..3 LOOP CONTINUE WHEN i = 2; NULL; END LOOP; END;")]
    [InlineData("BEGIN CASE WHEN 1 = 1 THEN NULL; ELSE NULL; END CASE; END;")]
    [InlineData("BEGIN CASE 1 WHEN 1 THEN NULL; ELSE NULL; END CASE; END;")]
    // Calls and transaction statements.
    [InlineData("BEGIN DBMS_OUTPUT.PUT_LINE('x'); END;")]
    [InlineData("BEGIN SAVEPOINT s1; ROLLBACK TO s1; END;")]
    [InlineData("BEGIN LOCK TABLE t IN EXCLUSIVE MODE; END;")]
    [InlineData("BEGIN RAISE_APPLICATION_ERROR(-20001, 'boom'); END;")]
    // DML forms inside blocks.
    [InlineData("BEGIN MERGE INTO t USING (SELECT 1 AS id, 'x' AS name FROM DUAL) s ON (t.id = s.id) WHEN MATCHED THEN UPDATE SET t.name = s.name WHEN NOT MATCHED THEN INSERT VALUES (s.id, s.name); END;")]
    // CREATE units.
    [InlineData("CREATE OR REPLACE PROCEDURE p AS v NUMBER; FUNCTION f(x NUMBER) RETURN NUMBER IS BEGIN RETURN x; END; BEGIN v := f(1); END;")]
    [InlineData("CREATE OR REPLACE TRIGGER trg BEFORE UPDATE OF name ON t REFERENCING OLD AS o NEW AS n FOR EACH ROW WHEN (n.id > 0) BEGIN NULL; END;")]
    [InlineData("CREATE OR REPLACE PACKAGE pkg AS TYPE t_rec IS RECORD (a NUMBER); CURSOR c RETURN t_rec; gc CONSTANT NUMBER := 1; FUNCTION f RETURN NUMBER; END pkg;")]
    [InlineData("CREATE OR REPLACE PACKAGE BODY pkg AS TYPE t_ignored IS RECORD (a NUMBER); FUNCTION f RETURN NUMBER IS BEGIN RETURN gc; END; END pkg;")]
    [InlineData("CREATE OR REPLACE PACKAGE pkg2 AS TYPE t_rec IS RECORD (a NUMBER); CURSOR c(p_id NUMBER) RETURN t_rec; END pkg2;")]
    public void MatrixPositives_ParseClean(string sql)
    {
        var (_, errors) = ParseOracle(sql);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN FOO BAR BAZ; END;")]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN SELECT FROM WHERE; END;")]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN IF THEN NULL; END IF; END;")]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN WHILE TRUE LOOP EXIT WHEN; END LOOP; END;")]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN DBMS_OUTPUT.PUT_LINE(; END;")]
    [InlineData("CREATE OR REPLACE PROCEDURE p_strict AS BEGIN GOTO; END;")]
    public void StrictCreateUnitGarbage_IsRejected(string sql)
    {
        var (_, errors) = ParseOracle(sql);
        Assert.Contains(errors, e => e.Code == "PAR001");
    }

    [Fact]
    public void AnonymousBlockGarbage_StaysLenient()
    {
        // Reference behavior: standalone anonymous blocks stay token soup;
        // invalid forms are caught by execution, not the parser.
        var (statements, errors) = ParseOracle("BEGIN FOO BAR BAZ; END;");
        Assert.Empty(errors);
        Assert.IsType<OracleAnonymousBlockStatement>(Assert.Single(statements));
    }

    [Fact]
    public void Analysis_ExposesParametersRecordsAndCursors()
    {
        const string sql = """
            CREATE OR REPLACE PROCEDURE p(a IN NUMBER, b OUT VARCHAR2, c IN OUT NUMBER) AS
              TYPE t_rec IS RECORD (x NUMBER, y VARCHAR2(10));
              CURSOR cur(p_id NUMBER) IS SELECT id FROM t WHERE id = p_id;
              v t_rec;
            BEGIN
              v.x := a;
            END;
            """;
        var (statements, errors) = ParseOracle(sql);
        Assert.Empty(errors);
        var unit = Assert.IsType<OracleProgramUnitStatement>(Assert.Single(statements));
        Assert.NotNull(unit.Analysis);
        var scope = Assert.Single(unit.Analysis.Scopes);

        Assert.Equal(3, scope.Parameters.Count);
        Assert.Equal(ProcedureParameterMode.In, scope.Parameters[0].Mode);
        Assert.Equal(ProcedureParameterMode.Out, scope.Parameters[1].Mode);
        Assert.Equal(ProcedureParameterMode.InOut, scope.Parameters[2].Mode);

        var variable = Assert.Single(scope.Variables);
        Assert.Equal("v", variable.Name, ignoreCase: true);
        Assert.Equal(OracleTypeKind.Record, variable.TypeKind);
        Assert.Equal(["x", "y"], variable.RecordFields.Select(f => f.Name.ToLowerInvariant()).ToArray());

        var cursor = Assert.Single(scope.Cursors);
        Assert.Equal("cur", cursor.Name, ignoreCase: true);
    }

    [Fact]
    public void Analysis_ResolvesSubtypeChains()
    {
        const string sql = """
            CREATE OR REPLACE PROCEDURE p AS
              TYPE t_inner IS RECORD (x NUMBER);
              TYPE t_outer IS RECORD (inner1 t_inner, n NUMBER);
              SUBTYPE my_outer IS t_outer;
              v my_outer;
            BEGIN
              v.inner1.x := 1;
            END;
            """;
        var (_, errors) = ParseOracle(sql);
        Assert.Empty(errors);
        var (statements, _) = ParseOracle(sql);
        var unit = Assert.IsType<OracleProgramUnitStatement>(Assert.Single(statements));
        var variable = Assert.Single(Assert.Single(unit.Analysis!.Scopes).Variables);
        Assert.Equal(OracleTypeKind.Record, variable.TypeKind);
        Assert.Equal(["inner1", "n"], variable.RecordFields.Select(f => f.Name.ToLowerInvariant()).ToArray());
    }

    [Fact]
    public void Analysis_RecordsEmbeddedSelectStandaloneFlag()
    {
        var (withInto, _) = ParseOracle("DECLARE v NUMBER; BEGIN SELECT 1 INTO v FROM DUAL; END;");
        var intoScope = Assert.Single(Assert.IsType<OracleAnonymousBlockStatement>(Assert.Single(withInto)).Analysis!.Scopes);
        Assert.False(Assert.Single(intoScope.EmbeddedSql).IsStandaloneSelect);

        var (standalone, _) = ParseOracle("DECLARE v NUMBER; BEGIN SELECT 1 FROM DUAL; END;");
        var standaloneScope = Assert.Single(Assert.IsType<OracleAnonymousBlockStatement>(Assert.Single(standalone)).Analysis!.Scopes);
        Assert.True(Assert.Single(standaloneScope.EmbeddedSql).IsStandaloneSelect);
    }
}
