using System.Data;
using System.Data.Common;
using System.Globalization;

namespace JustyBase.Core.Execution;

/// <summary>Options for <see cref="DbConnectionStatementBackend"/>.</summary>
public sealed class DbConnectionStatementBackendOptions
{
    /// <summary>Rows per streamed <see cref="SqlExecutionEvent.Batch"/> (values &lt;= 0 fall back to 500).</summary>
    public int ChunkSize { get; init; } = 500;

    /// <summary>Creates the command for a connection; defaults to <see cref="DbConnection.CreateCommand"/>.</summary>
    public Func<DbConnection, DbCommand>? CommandFactory { get; init; }

    /// <summary>Runs right after command creation, before <c>CommandText</c> is assigned and execution starts
    /// (e.g. timeout setup, "command started" tracking for host-side Abort).</summary>
    public Action<DbCommand>? ConfigureCommand { get; init; }

    /// <summary>Runs for every command in the statement <c>finally</c>, before disposal
    /// (e.g. clearing a host "active command" slot used by Abort).</summary>
    public Action<DbCommand>? CommandCompleted { get; init; }

    /// <summary>Applied after <see cref="ConfigureCommand"/> when positive.</summary>
    public int? CommandTimeoutSeconds { get; init; }

    /// <summary>Whether the backend disposes the factory-provided connection per statement.
    /// Session-owned connections set this to false.</summary>
    public bool OwnsConnection { get; init; } = true;

    /// <summary>Reconnect hook used once when the first chunk cannot be primed because the
    /// connection is broken (see <see cref="IsBrokenConnection"/>). Must return the new open connection.</summary>
    public Func<Task<DbConnection>>? ReconnectFactory { get; init; }

    /// <summary>Classifies a priming failure (before anything was yielded) as a broken connection.</summary>
    public Func<Exception, bool>? IsBrokenConnection { get; init; }

    /// <summary>Command behavior for <c>ExecuteReader</c> (e.g. <see cref="CommandBehavior.SequentialAccess"/>).</summary>
    public CommandBehavior? CommandBehavior { get; init; }

    /// <summary>Per-value conversion applied to every non-null cell (e.g. wire shaping for JSON hosts).
    /// Null keeps raw <see cref="DbDataReader.GetValue(int)"/> values.</summary>
    public Func<object?, object?>? ConvertValue { get; init; }

    /// <summary>Capture CLR field types into the first batch of each result set.</summary>
    public bool CaptureFieldTypes { get; init; } = true;

    /// <summary>Capture per-column numeric scales (via <see cref="DbDataReader.GetSchemaTable"/>) into the first batch.</summary>
    public bool CaptureNumericScales { get; init; } = true;

    /// <summary>When it returns true for a statement, the statement runs through
    /// <c>ExecuteNonQuery</c> and yields a single affected-rows batch (drivers that reject
    /// DDL/DML through a reader). Checked before the reader path.</summary>
    public Func<string, bool>? UseNonQueryWhen { get; init; }

    /// <summary>Translate any reader-open failure observed while the caller's token is cancelled
    /// into <see cref="OperationCanceledException"/> (hosts that surface cancel as cancellation,
    /// not as a driver error message).</summary>
    public bool TranslateCancellationExceptions { get; init; }

    /// <summary>Continue with subsequent result sets of a multi-result statement
    /// (<see cref="DbDataReader.NextResultAsync(CancellationToken)"/>); each set surfaces
    /// one column-carrying batch run. When false only the first set is streamed.</summary>
    public bool IncludeSubsequentResultSets { get; init; } = true;

    /// <summary>
    /// How many times a priming execute that the driver rejects with its
    /// single-active-operation guard ("already has an active operation … concurrent
    /// commands") is retried on the SAME connection before surfacing. This happens when
    /// a previous statement on a session-owned connection is still unwinding its abort
    /// on the server; reconnecting instead would destroy session state (temp tables).
    /// Zero disables the retry. Default 30.
    /// </summary>
    public int ActiveOperationRetryAttempts { get; init; } = 30;

    /// <summary>Delay between active-operation retries. Default 100 ms.</summary>
    public int ActiveOperationRetryDelayMs { get; init; } = 100;
}

/// <summary>
/// Shared <see cref="ISqlExecutionBackend"/> over an ADO.NET connection factory: runs one
/// statement per call and yields fixed-size row chunks (the first chunk of each result set
/// carries column metadata: names, type names, and optionally CLR field types and numeric
/// scales). This is the single implementation behind both hosts — the Avalonia editor
/// session backend and the desktop session backend differ only in the options they pass
/// (ownership, tracking hooks, value conversion, reconnect policy).
/// <para>
/// By default the backend owns (and disposes) the factory-provided connection per statement;
/// pass <see cref="DbConnectionStatementBackendOptions.OwnsConnection"/> = false for
/// session-owned connections that must survive across statements, reading the current
/// connection from a mutable holder so connection switches take effect. When a reconnect
/// factory and a broken-connection classifier are provided, a failure before the first chunk
/// is yielded triggers one reconnect and a single statement retry; failures mid-stream
/// surface as-is (rows already yielded cannot be replayed).
/// </para>
/// <para>
/// Priming executes rejected by a driver's single-active-operation guard (a previous
/// statement on the same session connection still unwinding its cancel) are retried
/// briefly on the same connection — see
/// <see cref="DbConnectionStatementBackendOptions.ActiveOperationRetryAttempts"/>.
/// </para>
/// <para>
/// Disposal never masks the statement outcome: after a cancel or a broken connection, some
/// drivers (e.g. Netezza) drain remaining rows on reader dispose and throw transport errors
/// from the dead socket, so every dispose in the <c>finally</c> is best-effort.
/// </para>
/// </summary>
public class DbConnectionStatementBackend(
    Func<DbConnection> connectionFactory,
    DbConnectionStatementBackendOptions? options = null) : ISqlExecutionBackend
{
    private readonly DbConnectionStatementBackendOptions _options = options ?? new();

    public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
        int statementIndex,
        string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        int size = _options.ChunkSize > 0 ? _options.ChunkSize : 500;

        var connection = connectionFactory();
        var commands = new List<DbCommand>();
        DbDataReader? reader = null;
        int activeOperationRetries = 0;
        try
        {
            if (_options.UseNonQueryWhen?.Invoke(sql) == true)
            {
                var command = CreateCommand(connection, sql);
                commands.Add(command);
                int affected;
                while (true)
                {
                    try
                    {
                        affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    catch (InvalidOperationException ex) when (activeOperationRetries < _options.ActiveOperationRetryAttempts
                                                               && IsActiveOperationError(ex))
                    {
                        // Previous statement still unwinding on this connection: wait and retry same-connection.
                        activeOperationRetries++;
                        await Task.Delay(Math.Max(0, _options.ActiveOperationRetryDelayMs), cancellationToken).ConfigureAwait(false);
                    }
                }

                yield return new SqlExecutionEvent.Batch(statementIndex, sql, [], Math.Max(affected, 0));
                yield break;
            }

            List<string>? names = null;
            List<string>? types = null;
            List<Type>? fieldTypes = null;
            List<short>? scales = null;
            var chunk = new List<IReadOnlyList<object?>>();
            var exhausted = false;
            var zeroFieldAffected = 0;
            var reconnectsUsed = 0;
            var yieldedAny = false;

            DbCommand? primingCommand = null;

            while (true)
            {
                // Prime the current result set (retryable only before anything was
                // yielded): open the reader per set and read the first chunk. A
                // broken-connection failure here reconnects once and retries from scratch.
                while (true)
                {
                    try
                    {
                        if (reader is null)
                        {
                            primingCommand ??= CreateCommand(connection, sql);
                            if (!commands.Contains(primingCommand))
                            {
                                commands.Add(primingCommand);
                            }

                            var command = primingCommand;
                            try
                            {
                                reader = _options.CommandBehavior is { } behavior
                                    ? await command.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false)
                                    : await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex) when (_options.TranslateCancellationExceptions
                                                        && cancellationToken.IsCancellationRequested)
                            {
                                throw new OperationCanceledException(ex.Message, ex, cancellationToken);
                            }
                        }

                        if (reader.FieldCount == 0)
                        {
                            zeroFieldAffected = Math.Max(reader.RecordsAffected, 0);
                            break;
                        }

                        names = new List<string>(reader.FieldCount);
                        types = new List<string>(reader.FieldCount);
                        fieldTypes = _options.CaptureFieldTypes ? new List<Type>(reader.FieldCount) : null;
                        for (var i = 0; i < reader.FieldCount; i++)
                        {
                            names.Add(reader.GetName(i));
                            types.Add(SafeTypeName(reader, i));
                            fieldTypes?.Add(SafeGetFieldType(reader, i));
                        }
                        scales = _options.CaptureNumericScales ? CaptureNumericScales(reader) : null;

                        int ordinalCount = reader.FieldCount;
                        while (chunk.Count < size)
                        {
                            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            {
                                exhausted = true;
                                break;
                            }
                            cancellationToken.ThrowIfCancellationRequested();
                            chunk.Add(ReadRow(reader, ordinalCount));
                        }
                        break;
                    }
                    catch (InvalidOperationException ex) when (!yieldedAny
                        && activeOperationRetries < _options.ActiveOperationRetryAttempts
                        && IsActiveOperationError(ex))
                    {
                        // The previous statement on this session-owned connection is
                        // still unwinding its abort on the server (reader drain until
                        // ReadyForQuery), so the driver's single-operation guard
                        // rejects this execute. Wait briefly and retry on the SAME
                        // connection — reconnecting would destroy session state
                        // (temp tables). The priming command is reused: a guard
                        // rejection happens before any lease/state is taken.
                        activeOperationRetries++;
                        await Task.Delay(Math.Max(0, _options.ActiveOperationRetryDelayMs), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!yieldedAny
                        && reconnectsUsed == 0
                        && _options.ReconnectFactory is not null
                        && _options.IsBrokenConnection is not null
                        && ex is not OperationCanceledException
                        && _options.IsBrokenConnection(ex))
                    {
                        reconnectsUsed++;
                        try { reader?.Dispose(); } catch (Exception) { /* disposal must not mask the retry */ }
                        reader = null;
                        primingCommand = null;
                        names = null;
                        types = null;
                        fieldTypes = null;
                        scales = null;
                        chunk.Clear();
                        if (_options.OwnsConnection)
                        {
                            try { connection.Dispose(); } catch (Exception) { /* see finally note */ }
                        }
                        connection = await _options.ReconnectFactory().ConfigureAwait(false);
                    }
                }

                if (names is null)
                {
                    yield return new SqlExecutionEvent.Batch(statementIndex, sql, [], zeroFieldAffected);
                    yieldedAny = true;
                }
                else
                {
                    // Stream the primed chunk, then the remaining rows of this set.
                    if (chunk.Count > 0 || names is not null)
                    {
                        yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                        yieldedAny = true;
                        names = null;
                        types = null;
                        fieldTypes = null;
                        scales = null;
                        chunk = new List<IReadOnlyList<object?>>();
                    }

                    int ordinals = reader!.FieldCount;
                    while (!exhausted && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        chunk.Add(ReadRow(reader, ordinals));
                        if (chunk.Count >= size)
                        {
                            yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                            chunk = new List<IReadOnlyList<object?>>();
                        }
                    }

                    if (chunk.Count > 0)
                    {
                        yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                    }
                }

                if (!_options.IncludeSubsequentResultSets)
                    yield break;

                if (!await reader!.NextResultAsync(cancellationToken).ConfigureAwait(false))
                    yield break;

                names = null;
                types = null;
                fieldTypes = null;
                scales = null;
                chunk = new List<IReadOnlyList<object?>>();
                exhausted = false;
                zeroFieldAffected = 0;
            }
        }
        finally
        {
            // Dispose must never mask the statement outcome: after a cancel or a
            // broken connection, some drivers drain remaining rows on reader
            // dispose and throw transport errors from the dead socket.
            try
            {
                reader?.Dispose();
            }
            catch (Exception)
            {
                // Swallowed: disposal failure after cancel/failure is expected noise.
            }

            foreach (var command in commands)
            {
                try
                {
                    _options.CommandCompleted?.Invoke(command);
                }
                catch (Exception)
                {
                    // Swallowed: host tracking hooks must not mask the outcome either.
                }

                try
                {
                    command.Dispose();
                }
                catch (Exception)
                {
                    // Swallowed, see above.
                }
            }

            if (_options.OwnsConnection)
            {
                try
                {
                    connection.Dispose();
                }
                catch (Exception)
                {
                    // Swallowed, see above.
                }
            }
        }
    }

    /// <summary>
    /// True for the single-active-operation guard of drivers that serialize commands
    /// per connection (Netezza: "The connection already has an active operation (…).
    /// NzConnection does not support concurrent commands on one connection; …").
    /// Both phrases are required so unrelated InvalidOperationExceptions never retry.
    /// </summary>
    internal static bool IsActiveOperationError(Exception ex)
        => ex.Message.Contains("active operation", StringComparison.OrdinalIgnoreCase)
           && ex.Message.Contains("concurrent commands", StringComparison.OrdinalIgnoreCase);

    private DbCommand CreateCommand(DbConnection connection, string sql)
    {
        var command = _options.CommandFactory?.Invoke(connection) ?? connection.CreateCommand();
        _options.ConfigureCommand?.Invoke(command);
        if (_options.CommandTimeoutSeconds is > 0)
        {
            command.CommandTimeout = _options.CommandTimeoutSeconds.Value;
        }
        command.CommandText = sql;
        return command;
    }

    private object?[] ReadRow(DbDataReader reader, int ordinalCount)
    {
        var row = new object?[ordinalCount];
        var convert = _options.ConvertValue;
        for (var i = 0; i < ordinalCount; i++)
        {
            if (reader.IsDBNull(i))
            {
                row[i] = null;
            }
            else
            {
                object? value = reader.GetValue(i);
                row[i] = convert is null ? value : convert(value);
            }
        }
        return row;
    }

    private static string SafeTypeName(DbDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetDataTypeName(ordinal);
        }
        catch (Exception)
        {
            try
            {
                return reader.GetFieldType(ordinal)?.Name ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    private static Type SafeGetFieldType(DbDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetFieldType(ordinal) ?? typeof(object);
        }
        catch (Exception)
        {
            return typeof(object);
        }
    }

    private static List<short>? CaptureNumericScales(DbDataReader reader)
    {
        try
        {
            var schemaTable = reader.GetSchemaTable();
            if (schemaTable is null || !schemaTable.Columns.Contains("NumericScale"))
                return null;

            var scales = new List<short>(reader.FieldCount);
            foreach (DataRow row in schemaTable.Rows)
            {
                var value = row["NumericScale"];
                short scale = value is null || value == DBNull.Value
                    ? (short)0
                    : Convert.ToInt16(value, CultureInfo.InvariantCulture);
                scales.Add(scale);
            }
            return scales.Count == reader.FieldCount ? scales : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
