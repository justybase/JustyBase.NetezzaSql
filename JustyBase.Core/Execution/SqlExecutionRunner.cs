namespace JustyBase.Core.Execution;

public sealed record SqlExecutionRequest(
    IReadOnlyList<string> Statements,
    string? ConnectionName = null,
    string? DatabaseName = null,
    bool ContinueOnError = false);

public abstract record SqlExecutionEvent(int StatementIndex, string Sql)
{
    public sealed record Started(int Index, string Text) : SqlExecutionEvent(Index, Text);
    /// <param name="Index">Statement index within the request.</param>
    /// <param name="Text">Statement SQL text.</param>
    /// <param name="Rows">Wire rows of this chunk (empty for non-query statements).</param>
    /// <param name="RecordsAffected">Affected row count for non-query statements; -1 for query chunks.</param>
    /// <param name="ColumnNames">Result column names; present on the first batch of a query statement.</param>
    /// <param name="ColumnTypes">Result column type names, aligned with <paramref name="ColumnNames"/>.</param>
    /// <param name="FieldTypes">CLR field types per column (first batch of a query); host-local metadata, ignored by wire shaping.</param>
    /// <param name="NumericScales">Per-column numeric scales when the driver reports them; null when unknown.</param>
    public sealed record Batch(int Index, string Text, IReadOnlyList<IReadOnlyList<object?>> Rows, int RecordsAffected = -1, IReadOnlyList<string>? ColumnNames = null, IReadOnlyList<string>? ColumnTypes = null, IReadOnlyList<Type>? FieldTypes = null, IReadOnlyList<short>? NumericScales = null)
        : SqlExecutionEvent(Index, Text);
    public sealed record Completed(int Index, string Text, int RecordsAffected = -1) : SqlExecutionEvent(Index, Text);
    public sealed record Failed(int Index, string Text, Exception Error) : SqlExecutionEvent(Index, Text);
}

public interface ISqlExecutionBackend
{
    IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
        int statementIndex,
        string sql,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Per-statement context handed to <see cref="ISqlStatementInterceptor"/>s before execution.
/// </summary>
/// <param name="StatementIndex">Index of the statement within the request.</param>
/// <param name="Sql">Current statement text (after any earlier interceptor transforms).</param>
/// <param name="ConnectionName">Optional logical connection name from the request.</param>
/// <param name="DatabaseName">Optional database name from the request.</param>
public sealed record SqlStatementContext(
    int StatementIndex,
    string Sql,
    string? ConnectionName = null,
    string? DatabaseName = null);

/// <summary>Decision returned by an <see cref="ISqlStatementInterceptor"/>.</summary>
public abstract record SqlStatementDecision
{
    /// <summary>Execute the statement, optionally with transformed SQL.</summary>
    /// <param name="TransformedSql">Replacement SQL text, or null to keep the current text.</param>
    public sealed record Execute(string? TransformedSql = null) : SqlStatementDecision;

    /// <summary>Skip execution of this statement (still completes).</summary>
    /// <param name="Reason">Optional human-readable reason (logging/diagnostics).</param>
    public sealed record Skip(string? Reason = null) : SqlStatementDecision;

    /// <summary>Abort the whole run with a <see cref="SqlStatementAbortedException"/> failure.</summary>
    /// <param name="Reason">Human-readable abort reason.</param>
    public sealed record Abort(string Reason) : SqlStatementDecision;
}

/// <summary>
/// Host hook evaluated by <see cref="SqlExecutionRunner"/> before each statement
/// (safety gates, session-variable substitution, connection switching decisions).
/// Interceptors run in registration order; each sees the SQL produced by the
/// previous one. A throwing interceptor fails only its statement (subject to
/// <see cref="SqlExecutionRequest.ContinueOnError"/>); cancellation propagates.
/// </summary>
public interface ISqlStatementInterceptor
{
    ValueTask<SqlStatementDecision> InterceptAsync(
        SqlStatementContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>Raised as <see cref="SqlExecutionEvent.Failed.Error"/> when an interceptor aborts a run.</summary>
public sealed class SqlStatementAbortedException(string message) : Exception(message)
{
}

/// <summary>
/// Shared batching/error/cancellation lifecycle. Hosts only translate events
/// into their grid and log presenters. Both hosts execute through this runner
/// (desktop via <see cref="RunStreamingAsync"/>; Avalonia interactive statements
/// through the same streaming pipeline with a session interceptor/backend).
/// See docs/shared-core-status.md.
/// </summary>
public sealed class SqlExecutionRunner(
    ISqlExecutionBackend backend,
    IReadOnlyList<ISqlStatementInterceptor>? interceptors = null)
{
    public async IAsyncEnumerable<SqlExecutionEvent> RunAsync(
        SqlExecutionRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(backend);

        for (int index = 0; index < request.Statements.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sql = request.Statements[index];
            if (string.IsNullOrWhiteSpace(sql))
                continue;

            yield return new SqlExecutionEvent.Started(index, sql);
            var interception = await ApplyInterceptorsAsync(request, index, sql, cancellationToken).ConfigureAwait(false);
            if (interception.AbortError is not null || interception.Error is not null)
            {
                yield return new SqlExecutionEvent.Failed(index, sql, interception.AbortError ?? interception.Error!);
                if (interception.AbortError is not null || !request.ContinueOnError)
                    yield break;
                continue;
            }
            if (interception.Skip)
            {
                yield return new SqlExecutionEvent.Completed(index, sql);
                continue;
            }

            List<SqlExecutionEvent>? backendEvents = null;
            Exception? error = null;
            try
            {
                backendEvents = [];
                await foreach (var item in backend.ExecuteAsync(index, interception.Sql, cancellationToken).WithCancellation(cancellationToken))
                    backendEvents.Add(item);
            }
            catch (Exception caught) when (caught is not OperationCanceledException)
            {
                error = caught;
            }

            if (error is not null)
            {
                yield return new SqlExecutionEvent.Failed(index, sql, error);
                if (!request.ContinueOnError)
                    yield break;
                continue;
            }

            foreach (var item in backendEvents!)
                yield return item;
            yield return new SqlExecutionEvent.Completed(index, sql);
        }
    }

    /// <summary>
    /// Streaming variant of <see cref="RunAsync"/>: backend events are yielded to
    /// the consumer as they are produced (no per-statement buffering), so hosts can
    /// apply backpressure (preview/ack pacing) between batches. Lifecycle and
    /// error semantics match <see cref="RunAsync"/>; cancellation faults the
    /// enumeration instead of producing a <see cref="SqlExecutionEvent.Failed"/>.
    /// </summary>
    public async IAsyncEnumerable<SqlExecutionEvent> RunStreamingAsync(
        SqlExecutionRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(backend);

        for (int index = 0; index < request.Statements.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sql = request.Statements[index];
            if (string.IsNullOrWhiteSpace(sql))
                continue;

            yield return new SqlExecutionEvent.Started(index, sql);
            var interception = await ApplyInterceptorsAsync(request, index, sql, cancellationToken).ConfigureAwait(false);
            if (interception.AbortError is not null || interception.Error is not null)
            {
                yield return new SqlExecutionEvent.Failed(index, sql, interception.AbortError ?? interception.Error!);
                if (interception.AbortError is not null || !request.ContinueOnError)
                    yield break;
                continue;
            }
            if (interception.Skip)
            {
                yield return new SqlExecutionEvent.Completed(index, sql);
                continue;
            }

            Exception? error = null;
            var enumerator = backend.ExecuteAsync(index, interception.Sql, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    SqlExecutionEvent current;
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                        if (!moved)
                            break;
                        current = enumerator.Current;
                    }
                    catch (Exception caught) when (caught is not OperationCanceledException)
                    {
                        error = caught;
                        break;
                    }

                    yield return current;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            if (error is not null)
            {
                yield return new SqlExecutionEvent.Failed(index, sql, error);
                if (!request.ContinueOnError)
                    yield break;
                continue;
            }

            yield return new SqlExecutionEvent.Completed(index, sql);
        }
    }

    private sealed record InterceptionResult(
        string Sql,
        bool Skip,
        SqlStatementAbortedException? AbortError,
        Exception? Error);

    private async Task<InterceptionResult> ApplyInterceptorsAsync(
        SqlExecutionRequest request, int index, string sql, CancellationToken cancellationToken)
    {
        var chain = interceptors;
        if (chain is null or { Count: 0 })
            return new InterceptionResult(sql, Skip: false, AbortError: null, Error: null);

        var current = sql;
        foreach (var interceptor in chain)
        {
            SqlStatementDecision decision;
            try
            {
                decision = await interceptor.InterceptAsync(
                    new SqlStatementContext(index, current, request.ConnectionName, request.DatabaseName),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new InterceptionResult(current, Skip: false, AbortError: null, Error: ex);
            }

            switch (decision)
            {
                case SqlStatementDecision.Execute execute:
                    if (execute.TransformedSql is not null)
                        current = execute.TransformedSql;
                    break;
                case SqlStatementDecision.Skip:
                    return new InterceptionResult(current, Skip: true, AbortError: null, Error: null);
                case SqlStatementDecision.Abort abort:
                    return new InterceptionResult(current, Skip: false,
                        AbortError: new SqlStatementAbortedException(abort.Reason), Error: null);
            }
        }

        return new InterceptionResult(current, Skip: false, AbortError: null, Error: null);
    }
}
