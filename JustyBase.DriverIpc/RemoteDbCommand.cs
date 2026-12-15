using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace JustyBase.DriverIpc;

/// <summary>
/// A <see cref="DbCommand"/> executed inside the driver sidecar. Readers are
/// pull-based: rows flow in batches as the host reads them, and
/// <see cref="Cancel"/> sends a fire-and-forget cancel frame to the sidecar.
/// </summary>
public sealed class RemoteDbCommand : DbCommand
{
    private readonly RemoteDbParameterCollection _parameters = new();
    private RemoteDbConnection? _connection;
    private RemoteDbTransaction? _transaction;
    private long _currentExecId;
    private string _commandText = "";

    internal RemoteDbCommand(RemoteDbConnection connection) => _connection = connection;

    /// <inheritdoc/>
#pragma warning disable CS8765 // Base setter accepts null ([AllowNull]); coalesced to empty below.
    public override string CommandText
    {
        get => _commandText;
        set => _commandText = value ?? "";
    }
#pragma warning restore CS8765

    /// <inheritdoc/>
    public override bool DesignTimeVisible { get; set; }

    /// <summary>
    /// Requests named parameter binding in the sidecar (e.g. Oracle
    /// <c>BindByName</c>). Applied by the sidecar's command hook; ignored by
    /// providers that bind by name/tabular position anyway.
    /// </summary>
    public bool BindByName { get; set; }

    /// <summary>
    /// Initial LONG fetch size hint forwarded to the sidecar command hook
    /// (e.g. Oracle <c>InitialLONGFetchSize</c>); 0 = provider default.
    /// </summary>
    public int InitialLongFetchSize { get; set; }

    /// <inheritdoc/>
    public override int CommandTimeout { get; set; } = 30;

    /// <inheritdoc/>
    public override CommandType CommandType { get; set; } = CommandType.Text;

    /// <inheritdoc/>
    public override UpdateRowSource UpdatedRowSource { get; set; } = UpdateRowSource.Both;

    /// <inheritdoc/>
    protected override DbConnection? DbConnection
    {
        get => _connection;
        set => _connection = value as RemoteDbConnection
            ?? throw new InvalidOperationException("RemoteDbCommand requires a RemoteDbConnection.");
    }

    /// <inheritdoc/>
    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = value as RemoteDbTransaction;
    }

    /// <inheritdoc/>
    protected override DbParameterCollection DbParameterCollection => _parameters;

    /// <inheritdoc/>
    protected override DbParameter CreateDbParameter() => new RemoteDbParameter();

    /// <inheritdoc/>
    public override void Prepare()
    {
        // The sidecar prepares per execution; nothing to do host-side.
    }

    /// <inheritdoc/>
    public override void Cancel()
    {
        if (_connection is not null && _currentExecId != 0)
        {
            _connection.Client.SendNoResponse(new DriverMessage
            {
                Kind = "cancel",
                Session = _connection.SessionId,
                Exec = _currentExecId,
            });
        }
    }

    internal void ClearCurrentExec(long execId)
    {
        if (_currentExecId == execId) _currentExecId = 0;
    }

    private RemoteDbConnection RequireConnection() =>
        _connection ?? throw new InvalidOperationException("RemoteDbCommand is not associated with a connection.");

    private List<DriverParam> EncodeParams()
    {
        var list = new List<DriverParam>(_parameters.Items.Count);
        foreach (var p in _parameters.Items)
        {
            list.Add(new DriverParam
            {
                Name = p.ParameterName,
                Value = DriverValueCodec.Encode(p.Value),
                DbType = p.DbType == DbType.Object ? null : p.DbType.ToString(),
                Size = p.Size > 0 ? p.Size : null,
                Direction = p.Direction == ParameterDirection.Input ? null : p.Direction.ToString(),
            });
        }
        return list;
    }

    private static void ThrowIfError(DriverMessage response)
    {
        if (response.Kind == "error")
            throw new RemoteDbException(response.Code ?? "error", response.Message ?? "Driver host error.");
    }

    /// <summary>Copies output parameter values from an execute response back into the command parameters (in order).</summary>
    private void ApplyOuts(DriverMessage response)
    {
        if (response.Outs is null) return;
        var outputs = _parameters.Items.Where(p => p.Direction != ParameterDirection.Input).ToList();
        var count = Math.Min(outputs.Count, response.Outs.Count);
        for (var i = 0; i < count; i++)
            outputs[i].Value = DriverValueCodec.Decode(response.Outs[i]) ?? DBNull.Value;
    }

    /// <summary>Sends an execute request with one transparent session-reopen retry.</summary>
    private async Task<DriverMessage> SendExecuteAsync(Func<DriverMessage> make, CancellationToken cancellationToken)
    {
        var connection = RequireConnection();
        await connection.EnsureSessionAsync(cancellationToken).ConfigureAwait(false);
        var response = await connection.Client.SendAsync(make(), cancellationToken).ConfigureAwait(false);
        if (response.Kind == "error" && response.Code == "session_closed")
        {
            await connection.ReopenSessionAsync(cancellationToken).ConfigureAwait(false);
            response = await connection.Client.SendAsync(make(), cancellationToken).ConfigureAwait(false);
        }
        return response;
    }

    /// <inheritdoc/>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        ExecuteDbDataReaderAsync(behavior, default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        if (CommandType != CommandType.Text)
            throw new NotSupportedException("RemoteDbCommand supports CommandType.Text only.");
        var connection = RequireConnection();
        var execId = connection.Client.AllocateExecId();
        var response = await SendExecuteAsync(() => new DriverMessage
        {
            Kind = "execute_reader",
            Session = connection.SessionId,
            Tx = _transaction?.TxId ?? connection.CurrentTxId,
            Exec = execId,
            Sql = CommandText,
            Params = EncodeParams(),
            Timeout = CommandTimeout,
            SchemaOnly = behavior.HasFlag(CommandBehavior.SchemaOnly),
            BindByName = BindByName,
            InitialLongFetchSize = InitialLongFetchSize,
        }, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        _currentExecId = execId;
        return new RemoteDbDataReader(connection.Client, connection.SessionId, execId,
            response.Cols ?? [], response.Affected ?? -1, response.Done, id => ClearCurrentExec(id));
    }

    /// <inheritdoc/>
    public override int ExecuteNonQuery() =>
        ExecuteNonQueryAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        if (CommandType != CommandType.Text)
            throw new NotSupportedException("RemoteDbCommand supports CommandType.Text only.");
        var connection = RequireConnection();
        var execId = connection.Client.AllocateExecId();
        _currentExecId = execId;
        try
        {
            var response = await SendExecuteAsync(() => new DriverMessage
            {
                Kind = "execute_nonquery",
                Session = connection.SessionId,
                Tx = _transaction?.TxId ?? connection.CurrentTxId,
                Exec = execId,
                Sql = CommandText,
                Params = EncodeParams(),
                Timeout = CommandTimeout,
                BindByName = BindByName,
                InitialLongFetchSize = InitialLongFetchSize,
            }, cancellationToken).ConfigureAwait(false);
            ThrowIfError(response);
            ApplyOuts(response);
            return response.Affected ?? -1;
        }
        finally
        {
            ClearCurrentExec(execId);
        }
    }

    /// <inheritdoc/>
    public override object? ExecuteScalar() =>
        ExecuteScalarAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        if (CommandType != CommandType.Text)
            throw new NotSupportedException("RemoteDbCommand supports CommandType.Text only.");
        var connection = RequireConnection();
        var execId = connection.Client.AllocateExecId();
        _currentExecId = execId;
        try
        {
            var response = await SendExecuteAsync(() => new DriverMessage
            {
                Kind = "execute_scalar",
                Session = connection.SessionId,
                Tx = _transaction?.TxId ?? connection.CurrentTxId,
                Exec = execId,
                Sql = CommandText,
                Params = EncodeParams(),
                Timeout = CommandTimeout,
                BindByName = BindByName,
                InitialLongFetchSize = InitialLongFetchSize,
            }, cancellationToken).ConfigureAwait(false);
            ThrowIfError(response);
            ApplyOuts(response);
            return DriverValueCodec.Decode(response.Value);
        }
        finally
        {
            ClearCurrentExec(execId);
        }
    }
}

/// <summary>
/// Parameter carried to the sidecar. Input, Output and InputOutput are
/// supported; output values are copied back after execute_nonquery/scalar.
/// </summary>
public sealed class RemoteDbParameter : DbParameter
{
    /// <inheritdoc/>
    public override DbType DbType { get; set; } = DbType.Object;

    /// <inheritdoc/>
    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    /// <inheritdoc/>
    public override bool IsNullable { get; set; }

    /// <inheritdoc/>
#pragma warning disable CS8765 // Base setter accepts null ([AllowNull]); coalesced to empty below.
    public override string ParameterName { get; set; } = "";
#pragma warning restore CS8765

    /// <inheritdoc/>
    public override int Size { get; set; }

    /// <inheritdoc/>
#pragma warning disable CS8765 // Base setter accepts null ([AllowNull]); coalesced to empty below.
    public override string SourceColumn { get; set; } = "";
#pragma warning restore CS8765

    /// <inheritdoc/>
    public override bool SourceColumnNullMapping { get; set; }

    /// <inheritdoc/>
    public override DataRowVersion SourceVersion { get; set; } = DataRowVersion.Current;

    /// <inheritdoc/>
    public override object? Value { get; set; }

    /// <inheritdoc/>
    public override void ResetDbType() => DbType = DbType.Object;
}

/// <summary>Ordered parameter collection for <see cref="RemoteDbCommand"/>.</summary>
public sealed class RemoteDbParameterCollection : DbParameterCollection
{
    internal readonly List<RemoteDbParameter> Items = [];

    /// <inheritdoc/>
    public override int Count => Items.Count;

    /// <inheritdoc/>
    public override object SyncRoot => this;

    /// <inheritdoc/>
    public override bool IsFixedSize => false;

    /// <inheritdoc/>
    public override bool IsReadOnly => false;

    /// <inheritdoc/>
    public override bool IsSynchronized => false;

    private static RemoteDbParameter Require(object? value) =>
        value as RemoteDbParameter ?? throw new InvalidOperationException("Only RemoteDbParameter values are supported.");

    /// <inheritdoc/>
    public override int Add(object value)
    {
        Items.Add(Require(value));
        return Items.Count - 1;
    }

    /// <inheritdoc/>
    public override void AddRange(Array values)
    {
        foreach (var v in values) Items.Add(Require(v));
    }

    /// <inheritdoc/>
    public override void Clear() => Items.Clear();

    /// <inheritdoc/>
    public override bool Contains(object value) => value is RemoteDbParameter p && Items.Contains(p);

    /// <inheritdoc/>
    public override bool Contains(string parameterName) => IndexOf(parameterName) >= 0;

    /// <inheritdoc/>
    public override void CopyTo(Array array, int index) => ((ICollection)Items).CopyTo(array, index);

    /// <inheritdoc/>
    public override IEnumerator GetEnumerator() => Items.GetEnumerator();

    /// <inheritdoc/>
    protected override DbParameter GetParameter(int index) => Items[index];

    /// <inheritdoc/>
    protected override DbParameter GetParameter(string parameterName) => Items[IndexOf(parameterName)];

    /// <inheritdoc/>
    public override int IndexOf(object value) => value is RemoteDbParameter p ? Items.IndexOf(p) : -1;

    /// <inheritdoc/>
    public override int IndexOf(string parameterName)
    {
        for (var i = 0; i < Items.Count; i++)
            if (string.Equals(Items[i].ParameterName, parameterName, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <inheritdoc/>
    public override void Insert(int index, object value) => Items.Insert(index, Require(value));

    /// <inheritdoc/>
    public override void Remove(object value)
    {
        if (value is RemoteDbParameter p) Items.Remove(p);
    }

    /// <inheritdoc/>
    public override void RemoveAt(int index) => Items.RemoveAt(index);

    /// <inheritdoc/>
    public override void RemoveAt(string parameterName) => Items.RemoveAt(IndexOf(parameterName));

    /// <inheritdoc/>
    protected override void SetParameter(int index, DbParameter value) => Items[index] = Require(value);

    /// <inheritdoc/>
    protected override void SetParameter(string parameterName, DbParameter value) => Items[IndexOf(parameterName)] = Require(value);
}
