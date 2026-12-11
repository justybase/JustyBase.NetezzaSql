using System.Diagnostics;
using JustyBase.NetezzaSqlParser.Lexer;
using JustyBase.NetezzaSqlParser.Parser;
using Xunit.Abstractions;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// Oracle parser performance guard (promotion gate: cold construction and
/// representative parse stay well under the 2000 ms budget borrowed from the
/// VS Code Chevrotain baseline of 831-992 ms). Measured numbers are printed
/// via test output for the record in docs/PLUGIN_CAPABILITIES.md.
/// </summary>
public class OracleParserPerfTests(ITestOutputHelper output)
{
    private const string RepresentativeScript = """
        DECLARE
          TYPE t_rec IS RECORD (a NUMBER, b VARCHAR2(10));
          CURSOR c(p_id NUMBER) IS SELECT id, name FROM employees WHERE id = p_id;
          v t_rec;
          n NUMBER := 0;
        BEGIN
          OPEN c(1);
          FETCH c INTO n;
          IF c%FOUND THEN
            WHILE TRUE LOOP EXIT WHEN n > 10; END LOOP;
          END IF;
          SELECT employee_id, last_name FROM employees WHERE salary > 1000 ORDER BY last_name;
          UPDATE employees SET salary = salary * 1.1 WHERE employee_id = n;
          DBMS_OUTPUT.PUT_LINE('done');
        EXCEPTION
          WHEN OTHERS THEN RAISE;
        END;
        CREATE OR REPLACE PROCEDURE p_big AS
          v NUMBER;
        BEGIN
          FOR i IN 1..100 LOOP
            INSERT INTO t (id, name) VALUES (i, 'x');
          END LOOP;
        END;
        SELECT e.employee_id, d.department_name FROM employees e JOIN departments d ON d.department_id = e.department_id WHERE e.salary > 5000;
        """;

    [Fact]
    public void OracleParser_ConstructionAndParse_StayUnderBudget()
    {
        var tokens = OracleLexer.Tokenize(RepresentativeScript).ToArray();

        var construction = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            _ = new OracleSqlParser(tokens);
        }

        construction.Stop();
        output.WriteLine($"Oracle parser construction x1000: {construction.ElapsedMilliseconds} ms");
        Assert.True(construction.ElapsedMilliseconds < 2000);

        var parse = Stopwatch.StartNew();
        const int iterations = 50;
        for (int i = 0; i < iterations; i++)
        {
            var parser = new OracleSqlParser(tokens);
            while (parser.Position < tokens.Length)
            {
                if (parser.Parse() is null)
                {
                    break;
                }
            }
        }

        parse.Stop();
        output.WriteLine($"Oracle tokenize-result parse x{iterations}: {parse.ElapsedMilliseconds} ms");
        Assert.True(parse.ElapsedMilliseconds < 2000);
    }
}
