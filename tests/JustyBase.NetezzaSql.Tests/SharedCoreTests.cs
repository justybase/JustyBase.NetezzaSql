using JustyBase.Core.Risk;
using JustyBase.Core.Scripting;
using JustyBase.Core.Credentials;
using JustyBase.Core.Execution;
using JustyBase.Core.Grid;
using JustyBase.Core.Schema;

namespace JustyBase.NetezzaSql.Tests;

public sealed class SharedCoreTests
{
    [Fact]
    public void RiskAnalyzer_detects_all_Netezza_run_gates_but_ignores_literals_and_comments()
    {
        var risks = new SqlRiskAnalysisService().Analyze("""
            UPDATE T SET C = 'WHERE';
            -- DELETE FROM T WHERE ID = 1
            SELECT * INTO BACKUP FROM T;
            CREATE TEMP TABLE X (ID INT);
            """, "NetezzaSQL");

        Assert.Contains(risks, risk => risk.Kind == SqlRiskKind.UnsafeUpdateDelete && risk.IsBlocking);
        Assert.Contains(risks, risk => risk.Kind == SqlRiskKind.SelectInto && risk.IsBlocking);
        Assert.Contains(risks, risk => risk.Kind == SqlRiskKind.MissingDistribute && risk.IsBlocking);
    }

    [Theory]
    [InlineData("DROP TABLE SALES.ORDERS")]
    [InlineData("DROP VIEW SALES.ORDERS")]
    [InlineData("DROP SESSION 123")]
    public void RiskAnalyzer_detects_all_drop_statements(string sql)
    {
        var risks = new SqlRiskAnalysisService().Analyze(sql);

        Assert.Contains(risks, risk => risk.Kind == SqlRiskKind.UnsafeDrop && risk.IsBlocking);
    }

    [Fact]
    public void RiskAnalyzer_does_not_detect_drop_in_literals_or_comments()
    {
        var risks = new SqlRiskAnalysisService().Analyze("SELECT 'DROP TABLE T'; -- DROP TABLE T");

        Assert.DoesNotContain(risks, risk => risk.Kind == SqlRiskKind.UnsafeDrop);
    }

    [Fact]
    public void AvaloniaDialect_normalizes_legacy_directives_and_collects_sleep()
    {
        var result = new AvaloniaScriptDialect().Process(new ScriptPreprocessRequest(
            "___sleep 25\n__SessionVar__ $name = 'Ada';\nSELECT '&name', &name;",
            NormalizeLegacyDirectives: true));

        Assert.Equal(TimeSpan.FromMilliseconds(25), Assert.Single(result.Delays));
        Assert.Equal("'Ada'", result.Variables["name"]);
        Assert.Contains("SELECT 'Ada', 'Ada'", result.ProcessedSql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecutionRunner_batches_and_continues_after_backend_failure()
    {
        var runner = new SqlExecutionRunner(new TestBackend());
        var events = new List<SqlExecutionEvent>();
        await foreach (var item in runner.RunAsync(new SqlExecutionRequest(["SELECT 1", "SELECT failure"], ContinueOnError: true)))
            events.Add(item);

        Assert.Equal(2, events.OfType<SqlExecutionEvent.Started>().Count());
        Assert.Contains(events, item => item is SqlExecutionEvent.Batch);
        Assert.Single(events.OfType<SqlExecutionEvent.Failed>());
        Assert.Single(events.OfType<SqlExecutionEvent.Completed>());
    }

    [Fact]
    public async Task ExecutionRunnerStreaming_interleaves_backend_and_consumer_and_carries_columns()
    {
        var log = new List<string>();
        var runner = new SqlExecutionRunner(new StreamingBackend(log));
        var firstBatch = default(SqlExecutionEvent.Batch);
        await foreach (var item in runner.RunStreamingAsync(new SqlExecutionRequest(["SELECT stream"])))
        {
            if (item is SqlExecutionEvent.Batch batch)
            {
                log.Add("consumer-batch");
                firstBatch ??= batch;
            }
        }

        Assert.Equal(["backend-1", "consumer-batch", "backend-2", "consumer-batch"], log);
        Assert.Equal(["c1", "c2"], firstBatch!.ColumnNames);
        Assert.Equal(["int", "text"], firstBatch.ColumnTypes);
    }

    [Fact]
    public async Task ExecutionRunnerStreaming_midstream_failure_yields_failed_after_batches()
    {
        var runner = new SqlExecutionRunner(new StreamingBackend([]));
        var events = new List<SqlExecutionEvent>();
        await foreach (var item in runner.RunStreamingAsync(
            new SqlExecutionRequest(["SELECT failure", "SELECT ok"], ContinueOnError: true)))
        {
            events.Add(item);
        }

        Assert.Equal(2, events.OfType<SqlExecutionEvent.Started>().Count());
        Assert.Contains(events, item => item is SqlExecutionEvent.Batch);
        Assert.Single(events.OfType<SqlExecutionEvent.Failed>());
        Assert.Single(events.OfType<SqlExecutionEvent.Completed>());
        var failedAt = events.FindIndex(e => e is SqlExecutionEvent.Failed);
        Assert.Contains(events.Take(failedAt), e => e is SqlExecutionEvent.Batch);
    }

    [Fact]
    public async Task ExecutionRunner_interceptors_transform_skip_abort_and_continue()
    {
        var executed = new List<string>();
        var runner = new SqlExecutionRunner(new RecordingBackend(executed), [new TestInterceptor()]);
        var events = new List<SqlExecutionEvent>();
        await foreach (var item in runner.RunStreamingAsync(new SqlExecutionRequest(
            ["SELECT a", "SELECT skipme", "SELECT abortme", "SELECT after"], ContinueOnError: true)))
        {
            events.Add(item);
        }

        // SELECT a executed transformed; skipme never reached the backend; abort stopped the run.
        Assert.Equal(["SELECT a /*transformed*/"], executed);
        Assert.Equal(2, events.OfType<SqlExecutionEvent.Completed>().Count());
        var failed = Assert.Single(events.OfType<SqlExecutionEvent.Failed>());
        Assert.IsType<SqlStatementAbortedException>(failed.Error);
        Assert.Contains("blocked by policy", failed.Error.Message);
    }

    [Fact]
    public async Task ExecutionRunner_throwing_interceptor_fails_statement_and_continues_when_allowed()
    {
        var executed = new List<string>();
        var runner = new SqlExecutionRunner(new RecordingBackend(executed), [new ThrowingInterceptor()]);
        var events = new List<SqlExecutionEvent>();
        await foreach (var item in runner.RunAsync(new SqlExecutionRequest(
            ["SELECT boom", "SELECT ok"], ContinueOnError: true)))
        {
            events.Add(item);
        }

        Assert.Equal(["SELECT ok"], executed);
        Assert.Single(events.OfType<SqlExecutionEvent.Failed>());
        Assert.Single(events.OfType<SqlExecutionEvent.Completed>());
    }

    [Fact]
    public async Task Dual_credentials_migrate_legacy_profile_once()
    {
        var primary = new InMemoryCredentialStore();
        var legacy = new InMemoryCredentialStore();
        await legacy.WriteAsync(new CredentialProfile("dev", "user", "secret"));
        var store = new DualCredentialStore(primary, legacy);

        Assert.True(await store.MigrateAsync("dev"));
        Assert.False(await store.MigrateAsync("dev"));
        Assert.Equal("user", (await store.ReadAsync("dev"))!.UserName);
    }

    [Fact]
    public void Schema_cache_merges_objects_until_ttl_and_cell_stats_are_numeric()
    {
        var cache = new SchemaCache(TimeSpan.FromMinutes(1));
        cache.Merge(new SchemaSnapshot("DB", "PUBLIC", ["A"], DateTimeOffset.UtcNow));
        var merged = cache.Merge(new SchemaSnapshot("DB", "PUBLIC", ["B"], DateTimeOffset.UtcNow));
        Assert.Equal(["A", "B"], merged.Objects);
        Assert.True(cache.TryGet("DB", "PUBLIC", out _));

        CellStats stats = CellStatsCalculator.Calculate([1, 2.5m, null, DBNull.Value]);
        Assert.Equal(4, stats.Count);
        Assert.Equal(2, stats.NumericCount);
        Assert.Equal(2, stats.DistinctCount);
        Assert.Equal(3.5m, stats.Sum);
        Assert.Equal(1m, stats.Minimum);
        Assert.Equal(2.5m, stats.Maximum);
    }

    [Fact]
    public void SchemaContextMenuCatalog_formats_shared_sql_and_marks_host_only()
    {
        Assert.True(SchemaContextMenuCatalog.TryGet(SchemaContextMenuCatalog.Ids.Count, out var count));
        Assert.Equal("SELECT COUNT(*) FROM DB.PUBLIC.T;", SchemaContextMenuCatalog.Format(count, "DB.PUBLIC.T"));
        Assert.Contains("LIMIT 100", SchemaContextMenuCatalog.Format(SchemaContextMenuCatalog.Ids.SelectTop100, "T"));
        Assert.True(SchemaContextMenuCatalog.GetRequired(SchemaContextMenuCatalog.Ids.Import).IsHostOnly);
        Assert.True(SchemaContextMenuCatalog.GetRequired(SchemaContextMenuCatalog.Ids.Groom).IsDestructive);
    }

    [Fact]
    public async Task LegacySqlDirectiveProcessor_processes_let_and_session_expression()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var let = LegacySqlDirectiveProcessor.ProcessLetDirectives("__Let $db=SYSTEM\nSELECT 1", known);
        Assert.Equal("SYSTEM", known["$DB"]);

        SessionVarDefinitionResult? session = await LegacySqlDirectiveProcessor.TryEvaluateSessionOrGlobalDefinitionAsync(
            "__SessionVar__$counter = 1 + 2\nSELECT $counter",
            known,
            new Dictionary<string, string>(),
            sqlEvaluator: null);

        Assert.NotNull(session);
        Assert.Equal("$counter", session!.VariableName);
        Assert.Equal("3", session.EvaluatedValue);
        Assert.DoesNotContain("__SessionVar__", session.SqlWithoutDefinition, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RecordingBackend(List<string> executed) : ISqlExecutionBackend
    {
        public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
            int statementIndex,
            string sql,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            executed.Add(sql);
            yield return new SqlExecutionEvent.Batch(statementIndex, sql, [[1]]);
            await Task.CompletedTask;
        }
    }

    private sealed class TestInterceptor : ISqlStatementInterceptor
    {
        public ValueTask<SqlStatementDecision> InterceptAsync(SqlStatementContext context, CancellationToken cancellationToken = default)
        {
            if (context.Sql.Contains("abortme", StringComparison.Ordinal))
                return ValueTask.FromResult<SqlStatementDecision>(new SqlStatementDecision.Abort("blocked by policy"));
            if (context.Sql.Contains("skipme", StringComparison.Ordinal))
                return ValueTask.FromResult<SqlStatementDecision>(new SqlStatementDecision.Skip("test skip"));
            if (context.Sql == "SELECT a")
                return ValueTask.FromResult<SqlStatementDecision>(new SqlStatementDecision.Execute(context.Sql + " /*transformed*/"));
            return ValueTask.FromResult<SqlStatementDecision>(new SqlStatementDecision.Execute());
        }
    }

    private sealed class ThrowingInterceptor : ISqlStatementInterceptor
    {
        public ValueTask<SqlStatementDecision> InterceptAsync(SqlStatementContext context, CancellationToken cancellationToken = default)
        {
            if (context.Sql.Contains("boom", StringComparison.Ordinal))
                throw new InvalidOperationException("interceptor boom");
            return ValueTask.FromResult<SqlStatementDecision>(new SqlStatementDecision.Execute());
        }
    }

    private sealed class StreamingBackend(List<string> log) : ISqlExecutionBackend
    {
        public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
            int statementIndex,
            string sql,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            log.Add("backend-1");
            yield return new SqlExecutionEvent.Batch(statementIndex, sql, [[1, "one"]],
                ColumnNames: ["c1", "c2"], ColumnTypes: ["int", "text"]);
            await Task.Yield();

            log.Add("backend-2");
            yield return new SqlExecutionEvent.Batch(statementIndex, sql, [[2, "two"]]);

            if (sql.Contains("failure", StringComparison.Ordinal))
                throw new InvalidOperationException("synthetic mid-stream failure");
        }
    }

    private sealed class TestBackend : ISqlExecutionBackend
    {
        public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
            int statementIndex,
            string sql,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (sql.Contains("failure", StringComparison.Ordinal))
                throw new InvalidOperationException("synthetic failure");

            yield return new SqlExecutionEvent.Batch(statementIndex, sql, [[1]]);
            await Task.CompletedTask;
        }
    }
}
