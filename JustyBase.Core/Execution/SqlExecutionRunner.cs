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
    public sealed record Batch(int Index, string Text, IReadOnlyList<IReadOnlyList<object?>> Rows, int RecordsAffected = -1, IReadOnlyList<string>? ColumnNames = null, IReadOnlyList<string>? ColumnTypes = null)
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
/// Shared batching/error/cancellation lifecycle. Hosts only translate events
/// into their grid and log presenters.
/// Status: production in the desktop host via <see cref="RunStreamingAsync"/>;
/// Avalonia still uses its local execution stack.
/// See docs/shared-core-status.md.
/// </summary>
public sealed class SqlExecutionRunner(ISqlExecutionBackend backend)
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
            List<SqlExecutionEvent>? backendEvents = null;
            Exception? error = null;
            try
            {
                backendEvents = [];
                await foreach (var item in backend.ExecuteAsync(index, sql, cancellationToken).WithCancellation(cancellationToken))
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
            Exception? error = null;
            var enumerator = backend.ExecuteAsync(index, sql, cancellationToken)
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
}
