namespace JustyBase.Core.Execution;

/// <summary>
/// Adapter from a delegate to <see cref="ISqlStatementInterceptor"/> so hosts can
/// implement per-statement hooks (safety gates, special commands, transforms) as
/// local functions capturing session state.
/// </summary>
public sealed class DelegateStatementInterceptor(
    Func<SqlStatementContext, CancellationToken, Task<SqlStatementDecision>> handler) : ISqlStatementInterceptor
{
    public async ValueTask<SqlStatementDecision> InterceptAsync(
        SqlStatementContext context, CancellationToken cancellationToken = default) =>
        await handler(context, cancellationToken).ConfigureAwait(false);
}
