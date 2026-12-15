using System.Data;
using System.Data.Common;
using System.Threading.Channels;

namespace JustyBase.DriverIpc;

/// <summary>
/// Sidecar-side protocol loop: hosts one real ADO.NET provider behind the
/// framed IPC protocol. Every request is handled on its own task so a long
/// execution (or a batch pull blocked on the producer) never starves cancel
/// frames. Executions stream rows through a bounded channel; the host pulls
/// batches, which gives natural backpressure.
/// </summary>
public sealed class DriverHostRunner(
    Func<DbConnection> createConnection,
    string driverName,
    string driverVersion,
    TextWriter? log = null,
    Action<DbCommand, DriverMessage>? configureCommand = null)
{
    private const int ProducerBatchRows = 500;

    private sealed class SessionState
    {
        public required DbConnection Connection { get; init; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public DbTransaction? Transaction { get; set; }
        public long TransactionId { get; set; }
    }

    private sealed class ExecState(long id, long sessionId)
    {
        public long Id { get; } = id;
        public long SessionId { get; } = sessionId;
        public DbCommand? Command { get; set; }
        public Channel<DriverMessage> Messages { get; } = Channel.CreateBounded<DriverMessage>(new BoundedChannelOptions(4)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        public CancellationTokenSource Cts { get; } = new();
        public volatile bool Cancelled;
        public volatile bool ProducerDone;
        public int Affected = -1;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, SessionState> _sessions = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ExecState> _execs = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private long _nextTxId;

    /// <summary>Runs the loop until the input stream ends or <paramref name="cancellationToken"/> fires.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await DriverFraming.ReadAsync(input, cancellationToken).ConfigureAwait(false);
                if (message is null) break;
                _ = HandleAsync(message, output, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested.
        }
        catch (Exception ex)
        {
            Log($"transport ended: {ex.Message}");
        }
        finally
        {
            foreach (var session in _sessions.Values)
            {
                try { session.Transaction?.Dispose(); } catch { }
                try { await session.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            _sessions.Clear();
        }
    }

    private void Log(string text) => log?.WriteLine($"[driver-host:{driverName}] {text}");

    private async Task WriteAsync(Stream output, DriverMessage message, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try { await DriverFraming.WriteAsync(output, message, ct).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    private Task RespondAsync(Stream output, DriverMessage request, string kind, CancellationToken ct) =>
        WriteAsync(output, new DriverMessage
        {
            Kind = kind,
            Id = request.Id,
            Session = request.Session,
            Exec = request.Exec,
            Tx = request.Tx,
        }, ct);

    private Task RespondErrorAsync(Stream output, DriverMessage request, string code, string message, CancellationToken ct) =>
        WriteAsync(output, new DriverMessage
        {
            Kind = "error",
            Id = request.Id,
            Session = request.Session,
            Exec = request.Exec,
            Code = code,
            Message = message,
        }, ct);

    private async Task HandleAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        try
        {
            switch (request.Kind)
            {
                case "ping":
                    await WriteAsync(output, new DriverMessage
                    {
                        Kind = "pong",
                        Id = request.Id,
                        Driver = driverName,
                        Version = driverVersion,
                    }, ct).ConfigureAwait(false);
                    break;
                case "open": await HandleOpenAsync(request, output, ct).ConfigureAwait(false); break;
                case "close": await HandleCloseAsync(request, output, ct).ConfigureAwait(false); break;
                case "begin_tx": await HandleBeginTxAsync(request, output, ct).ConfigureAwait(false); break;
                case "commit": await HandleEndTxAsync(request, output, commit: true, ct).ConfigureAwait(false); break;
                case "rollback": await HandleEndTxAsync(request, output, commit: false, ct).ConfigureAwait(false); break;
                case "change_database": await HandleChangeDatabaseAsync(request, output, ct).ConfigureAwait(false); break;
                case "execute_reader": await HandleExecuteReaderAsync(request, output, ct).ConfigureAwait(false); break;
                case "read_batch": await HandleReadBatchAsync(request, output, ct).ConfigureAwait(false); break;
                case "execute_nonquery": await HandleExecuteNonQueryAsync(request, output, ct).ConfigureAwait(false); break;
                case "execute_scalar": await HandleExecuteScalarAsync(request, output, ct).ConfigureAwait(false); break;
                case "cancel": HandleCancel(request); break;
                case "close_exec": HandleCloseExec(request); break;
                default:
                    if (request.Id != 0)
                        await RespondErrorAsync(output, request, "error", $"Unknown message kind '{request.Kind}'.", ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log($"handler {request.Kind} failed: {ex}");
            if (request.Id != 0)
            {
                try { await RespondErrorAsync(output, request, "error", ex.Message, ct).ConfigureAwait(false); }
                catch { }
            }
        }
    }

    private SessionState? GetSession(long id) => _sessions.TryGetValue(id, out var s) ? s : null;

    private async Task HandleOpenAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (_sessions.TryRemove(request.Session, out var previous))
        {
            try { await previous.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        var connection = createConnection();
        try
        {
            connection.ConnectionString = request.ConnectionString ?? "";
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); } catch { }
            await RespondErrorAsync(output, request, "open_failed", ex.Message, ct).ConfigureAwait(false);
            return;
        }

        _sessions[request.Session] = new SessionState { Connection = connection };
        var response = new DriverMessage
        {
            Kind = "ok",
            Id = request.Id,
            Session = request.Session,
            Database = SafeDatabaseName(connection),
            ServerVersion = SafeServerVersion(connection),
        };
        await WriteAsync(output, response, ct).ConfigureAwait(false);
    }

    private static string? SafeDatabaseName(DbConnection connection)
    {
        try { return connection.Database; } catch { return null; }
    }

    private static string? SafeServerVersion(DbConnection connection)
    {
        try { return connection.ServerVersion; } catch { return null; }
    }

    private async Task HandleCloseAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (_sessions.TryRemove(request.Session, out var session))
        {
            CancelExecsOf(request.Session);
            try { session.Transaction?.Dispose(); } catch { }
            try { await session.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        if (request.Id != 0) await RespondAsync(output, request, "ok", ct).ConfigureAwait(false);
    }

    private void CancelExecsOf(long sessionId)
    {
        foreach (var exec in _execs.Values)
        {
            if (exec.SessionId != sessionId) continue;
            exec.Cancelled = true;
            try { exec.Cts.Cancel(); } catch { }
            try { exec.Command?.Cancel(); } catch { }
        }
    }

    private async Task HandleBeginTxAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (GetSession(request.Session) is not { } session)
        {
            await RespondErrorAsync(output, request, "session_closed", "Unknown session.", ct).ConfigureAwait(false);
            return;
        }
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.Transaction is not null)
            {
                await RespondErrorAsync(output, request, "error", "A transaction is already active on this session.", ct).ConfigureAwait(false);
                return;
            }
            var isolation = Enum.TryParse<IsolationLevel>(request.Isolation, ignoreCase: true, out var parsed)
                ? parsed
                : IsolationLevel.ReadCommitted;
            session.Transaction = await session.Connection.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);
            session.TransactionId = Interlocked.Increment(ref _nextTxId);
            await WriteAsync(output, new DriverMessage
            {
                Kind = "ok",
                Id = request.Id,
                Session = request.Session,
                Tx = session.TransactionId,
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private async Task HandleEndTxAsync(DriverMessage request, Stream output, bool commit, CancellationToken ct)
    {
        if (GetSession(request.Session) is not { } session)
        {
            await RespondErrorAsync(output, request, "session_closed", "Unknown session.", ct).ConfigureAwait(false);
            return;
        }
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tx = session.Transaction;
            session.Transaction = null;
            session.TransactionId = 0;
            if (tx is not null)
            {
                if (commit) await tx.CommitAsync(ct).ConfigureAwait(false);
                else await tx.RollbackAsync(ct).ConfigureAwait(false);
                tx.Dispose();
            }
            await RespondAsync(output, request, "ok", ct).ConfigureAwait(false);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private async Task HandleChangeDatabaseAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (GetSession(request.Session) is not { } session)
        {
            await RespondErrorAsync(output, request, "session_closed", "Unknown session.", ct).ConfigureAwait(false);
            return;
        }
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await session.Connection.ChangeDatabaseAsync(request.Database ?? "", ct).ConfigureAwait(false);
            await RespondAsync(output, request, "ok", ct).ConfigureAwait(false);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private DbCommand BuildCommand(SessionState session, DriverMessage request)
    {
        var command = session.Connection.CreateCommand();
        if (request.Tx != 0 && session.Transaction is not null && session.TransactionId == request.Tx)
            command.Transaction = session.Transaction;
        command.CommandText = request.Sql ?? "";
        if (request.Timeout > 0) command.CommandTimeout = request.Timeout;
        if (request.Params is not null)
        {
            foreach (var p in request.Params)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = p.Name;
                if (p.DbType is not null && Enum.TryParse<DbType>(p.DbType, ignoreCase: true, out var dbType))
                    parameter.DbType = dbType;
                if (p.Size is { } size) parameter.Size = size;
                if (p.Direction is not null && Enum.TryParse<ParameterDirection>(p.Direction, ignoreCase: true, out var direction))
                    parameter.Direction = direction;
                parameter.Value = DriverValueCodec.Decode(p.Value) ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
        }
        configureCommand?.Invoke(command, request);
        return command;
    }

    private static List<DriverColumn> CaptureColumns(DbDataReader reader)
    {
        var cols = new List<DriverColumn>(reader.FieldCount);
        IReadOnlyList<DbColumn>? schema = null;
        try { schema = reader.GetColumnSchema(); } catch { }
        DataTable? schemaTable = null;
        try { schemaTable = reader.GetSchemaTable(); } catch { }
        for (var i = 0; i < reader.FieldCount; i++)
        {
            string dbTypeName;
            try { dbTypeName = reader.GetDataTypeName(i); } catch { dbTypeName = ""; }
            short? scale = null;
            if (schemaTable is not null && schemaTable.Columns.Contains("NumericPrecisionScale"))
            {
                try
                {
                    var v = schemaTable.Rows[i]["NumericPrecisionScale"];
                    if (v is not DBNull) scale = Convert.ToInt16(v);
                }
                catch { }
            }
            cols.Add(new DriverColumn
            {
                Name = reader.GetName(i),
                Type = reader.GetFieldType(i)?.FullName ?? "",
                DbTypeName = dbTypeName,
                Nullable = schema is not null && i < schema.Count ? schema[i].AllowDBNull : null,
                Scale = scale,
            });
        }
        return cols;
    }

    private static List<DriverValue> EncodeRow(DbDataReader reader, IReadOnlyList<DriverColumn>? cols = null)
    {
        var row = new List<DriverValue>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            if (reader.IsDBNull(i))
            {
                row.Add(DriverValue.Null);
                continue;
            }

            // Provider LOB types arrive as live handles from GetValue; materialize
            // them here (sidecar owns the driver types) by field-type name, so the
            // shared runner stays provider-agnostic.
            object? value;
            if (cols is not null && i < cols.Count &&
                string.Equals(cols[i].DbTypeName, "Long", StringComparison.OrdinalIgnoreCase))
            {
                // Oracle LONG: GetValue returns empty unless InitialLONGFetchSize is
                // set (which itself faults under AOT trimming). Streaming GetChars
                // fetches the value chunk by chunk without that property.
                value = ReadLongAsString(reader, i);
            }
            else
            {
                value = reader.GetFieldType(i)?.FullName switch
                {
                    "Oracle.ManagedDataAccess.Types.OracleClob" or "Oracle.ManagedDataAccess.Types.OracleString"
                        => reader.GetString(i),
                    "Oracle.ManagedDataAccess.Types.OracleBlob" => ReadAllBytes(reader, i),
                    _ => reader.GetValue(i),
                };
            }
            row.Add(DriverValueCodec.Encode(value));
        }
        return row;
    }

    private static string ReadLongAsString(DbDataReader reader, int ordinal)
    {
        var buffer = new char[1024];
        var builder = new System.Text.StringBuilder();
        long offset = 0;
        while (true)
        {
            var read = reader.GetChars(ordinal, offset, buffer, 0, buffer.Length);
            if (read == 0) break;
            builder.Append(buffer, 0, (int)read);
            offset += read;
            if (read < buffer.Length) break;
        }
        return builder.ToString();
    }

    private static byte[] ReadAllBytes(DbDataReader reader, int ordinal)
    {
        var length = reader.GetBytes(ordinal, 0, null, 0, 0);
        if (length > int.MaxValue)
            throw new InvalidDataException("LOB value exceeds the 2 GB IPC limit.");
        var buffer = new byte[(int)length];
        var read = reader.GetBytes(ordinal, 0, buffer, 0, buffer.Length);
        return read == buffer.Length ? buffer : buffer[..(int)read];
    }

    private static List<DriverValue>? CollectOuts(DbCommand command)
    {
        List<DriverValue>? outs = null;
        foreach (DbParameter parameter in command.Parameters)
        {
            if (parameter.Direction != ParameterDirection.Input)
                (outs ??= []).Add(DriverValueCodec.Encode(parameter.Value));
        }
        return outs;
    }

    private async Task HandleExecuteReaderAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (GetSession(request.Session) is not { } session)
        {
            await RespondErrorAsync(output, request, "session_closed", "Unknown session.", ct).ConfigureAwait(false);
            return;
        }

        var exec = new ExecState(request.Exec, request.Session);
        _execs[request.Exec] = exec;
        await session.Gate.WaitAsync(exec.Cts.Token).ConfigureAwait(false);

        DbDataReader reader;
        DbCommand command;
        try
        {
            command = BuildCommand(session, request);
            exec.Command = command;
            var behavior = request.SchemaOnly ? CommandBehavior.SchemaOnly : CommandBehavior.Default;
            reader = await command.ExecuteReaderAsync(behavior, exec.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _execs.TryRemove(request.Exec, out _);
            session.Gate.Release();
            await RespondErrorAsync(output, request, "cancelled", "The query was cancelled.", ct).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            Log($"execute_reader failed: {ex}");
            _execs.TryRemove(request.Exec, out _);
            session.Gate.Release();
            await RespondErrorAsync(output, request, "error", ex.Message, ct).ConfigureAwait(false);
            return;
        }

        if (reader.FieldCount == 0)
        {
            // Non-query result: drain immediately so the affected count is known up front.
            try
            {
                while (await reader.ReadAsync(exec.Cts.Token).ConfigureAwait(false)) { }
                exec.Affected = reader.RecordsAffected;
            }
            catch (OperationCanceledException)
            {
                exec.Cancelled = true;
            }
            finally
            {
                try { reader.Dispose(); } catch { }
                try { command.Dispose(); } catch { }
                _execs.TryRemove(request.Exec, out _);
                session.Gate.Release();
            }
            if (exec.Cancelled)
            {
                await RespondErrorAsync(output, request, "cancelled", "The query was cancelled.", ct).ConfigureAwait(false);
                return;
            }
            await WriteAsync(output, new DriverMessage
            {
                Kind = "ok",
                Id = request.Id,
                Session = request.Session,
                Exec = request.Exec,
                Cols = [],
                Affected = exec.Affected,
                Done = true,
            }, ct).ConfigureAwait(false);
            return;
        }

        var cols = CaptureColumns(reader);
        _ = ProduceAsync(exec, session, reader, command, cols);
        await WriteAsync(output, new DriverMessage
        {
            Kind = "ok",
            Id = request.Id,
            Session = request.Session,
            Exec = request.Exec,
            Cols = cols,
        }, ct).ConfigureAwait(false);
    }

    private async Task ProduceAsync(ExecState exec, SessionState session, DbDataReader reader, DbCommand command, List<DriverColumn> cols)
    {
        var writer = exec.Messages.Writer;
        var currentCols = cols;
        try
        {
            while (!exec.Cts.IsCancellationRequested)
            {
                var rows = new List<List<DriverValue>>(ProducerBatchRows);
                while (rows.Count < ProducerBatchRows && await reader.ReadAsync(exec.Cts.Token).ConfigureAwait(false))
                    rows.Add(EncodeRow(reader, currentCols));

                if (rows.Count > 0)
                {
                    await writer.WriteAsync(new DriverMessage { Kind = "batch", Rows = rows }, exec.Cts.Token).ConfigureAwait(false);
                    if (rows.Count == ProducerBatchRows) continue;
                }

                // Result exhausted: move to the next result set (meta frame) or finish.
                if (await reader.NextResultAsync(exec.Cts.Token).ConfigureAwait(false))
                {
                    currentCols = CaptureColumns(reader);
                    await writer.WriteAsync(new DriverMessage { Kind = "meta", Cols = currentCols }, exec.Cts.Token).ConfigureAwait(false);
                    continue;
                }

                exec.Affected = reader.RecordsAffected;
                await writer.WriteAsync(new DriverMessage { Kind = "end", Affected = exec.Affected }, exec.Cts.Token).ConfigureAwait(false);
                break;
            }
        }
        catch (OperationCanceledException)
        {
            exec.Cancelled = true;
            // TryWrite (never block): on a full channel the host drains the
            // buffered batches first, then ProducerDone yields "cancelled".
            writer.TryWrite(new DriverMessage { Kind = "cancelled", Message = "The query was cancelled." });
        }
        catch (Exception ex)
        {
            var cancelled = exec.Cancelled || exec.Cts.IsCancellationRequested;
            writer.TryWrite(cancelled
                ? new DriverMessage { Kind = "cancelled", Message = "The query was cancelled." }
                : new DriverMessage { Kind = "error", Code = "error", Message = ex.Message });
        }
        finally
        {
            // The exec stays registered until the host has drained the final
            // end/error/cancelled frame (or sends close_exec): a fast producer
            // must not make read_batch lose the race against its own channel.
            exec.ProducerDone = true;
            writer.TryComplete();
            try { reader.Dispose(); } catch { }
            try { command.Dispose(); } catch { }
            session.Gate.Release();
        }
    }

    private async Task HandleReadBatchAsync(DriverMessage request, Stream output, CancellationToken ct)
    {
        if (!_execs.TryGetValue(request.Exec, out var exec))
        {
            var code = GetSession(request.Session) is null ? "session_closed" : "error";
            await RespondErrorAsync(output, request, code, "Unknown execution.", ct).ConfigureAwait(false);
            return;
        }

        DriverMessage item;
        if (exec.Messages.Reader.TryRead(out var ready))
        {
            item = ready;
        }
        else if (exec.ProducerDone)
        {
            item = exec.Cancelled
                ? new DriverMessage { Kind = "cancelled", Message = "The query was cancelled." }
                : new DriverMessage { Kind = "end", Affected = exec.Affected };
        }
        else
        {
            try
            {
                item = await exec.Messages.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                item = exec.Cancelled
                    ? new DriverMessage { Kind = "cancelled", Message = "The query was cancelled." }
                    : new DriverMessage { Kind = "end", Affected = exec.Affected };
            }
        }

        item.Id = request.Id;
        item.Session = request.Session;
        item.Exec = request.Exec;
        await WriteAsync(output, item, ct).ConfigureAwait(false);
        if (item.Kind is "end" or "error" or "cancelled")
            _execs.TryRemove(exec.Id, out _);
    }

    private async Task HandleExecuteNonQueryAsync(DriverMessage request, Stream output, CancellationToken ct) =>
        await ExecuteInlineAsync(request, output, scalar: false, ct).ConfigureAwait(false);

    private async Task HandleExecuteScalarAsync(DriverMessage request, Stream output, CancellationToken ct) =>
        await ExecuteInlineAsync(request, output, scalar: true, ct).ConfigureAwait(false);

    private async Task ExecuteInlineAsync(DriverMessage request, Stream output, bool scalar, CancellationToken ct)
    {
        if (GetSession(request.Session) is not { } session)
        {
            await RespondErrorAsync(output, request, "session_closed", "Unknown session.", ct).ConfigureAwait(false);
            return;
        }

        var exec = new ExecState(request.Exec, request.Session);
        _execs[request.Exec] = exec;
        await session.Gate.WaitAsync(exec.Cts.Token).ConfigureAwait(false);
        try
        {
            var command = BuildCommand(session, request);
            exec.Command = command;
            using (command)
            {
                if (scalar)
                {
                    var value = await command.ExecuteScalarAsync(exec.Cts.Token).ConfigureAwait(false);
                    await WriteAsync(output, new DriverMessage
                    {
                        Kind = "scalar",
                        Id = request.Id,
                        Session = request.Session,
                        Exec = request.Exec,
                        Value = DriverValueCodec.Encode(value),
                        Outs = CollectOuts(command),
                    }, ct).ConfigureAwait(false);
                }
                else
                {
                    var affected = await command.ExecuteNonQueryAsync(exec.Cts.Token).ConfigureAwait(false);
                    await WriteAsync(output, new DriverMessage
                    {
                        Kind = "affected",
                        Id = request.Id,
                        Session = request.Session,
                        Exec = request.Exec,
                        Affected = affected,
                        Outs = CollectOuts(command),
                    }, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            await RespondErrorAsync(output, request, "cancelled", "The query was cancelled.", ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RespondErrorAsync(output, request, "error", ex.Message, ct).ConfigureAwait(false);
        }
        finally
        {
            _execs.TryRemove(request.Exec, out _);
            session.Gate.Release();
        }
    }

    private void HandleCancel(DriverMessage request)
    {
        if (_execs.TryGetValue(request.Exec, out var exec))
        {
            exec.Cancelled = true;
            try { exec.Command?.Cancel(); } catch { }
            try { exec.Cts.Cancel(); } catch { }
        }
    }

    private void HandleCloseExec(DriverMessage request)
    {
        if (_execs.TryGetValue(request.Exec, out var exec))
        {
            exec.Cancelled = true;
            try { exec.Command?.Cancel(); } catch { }
            try { exec.Cts.Cancel(); } catch { }
            _execs.TryRemove(request.Exec, out _);
        }
    }
}
