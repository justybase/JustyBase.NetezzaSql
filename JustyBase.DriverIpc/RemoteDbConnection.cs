using System.Data;
using System.Data.Common;

namespace JustyBase.DriverIpc;

/// <summary>Error reported by a driver sidecar (or the IPC transport itself).</summary>
public sealed class RemoteDbException : DbException
{
    /// <summary>Creates the exception with a sidecar error message.</summary>
    public RemoteDbException(string message) : base(message) { }

    /// <summary>Creates the exception wrapping a transport failure.</summary>
    public RemoteDbException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Creates the exception with a protocol error code.</summary>
    public RemoteDbException(string code, string message) : base(message) => Code = code;

    /// <summary>Protocol error code (session_closed, cancelled, busy, open_failed, error), when known.</summary>
    public string? Code { get; }
}

/// <summary>
/// A <see cref="DbConnection"/> whose session lives in a driver sidecar
/// process. Implements the full ADO.NET surface the shared execution
/// backend and schema loaders need (commands, streaming readers,
/// parameters, transactions, cancel), so hosts treat it exactly like a
/// provider connection. The sidecar is spawned/reconnected transparently;
/// after a sidecar restart the session is reopened on next use.
/// </summary>
public sealed class RemoteDbConnection : DbConnection
{
    private readonly SidecarClient _client;
    private long _txId;
    private RemoteDbTransaction? _currentTx;
    private int _openedGeneration = -1;
    private string _databaseName = "";
    private ConnectionState _state = ConnectionState.Closed;

    /// <summary>Creates a remote connection against an existing (shared) sidecar client.</summary>
    public RemoteDbConnection(SidecarClient client, string connectionString)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _connectionString = connectionString;
        SessionId = client.AllocateSessionId();
    }

    // DbConnection state that lives only here (base keeps no managed fields besides events).
    private string _connectionString;

    /// <summary>Creates a connection to the sidecar resolved for <paramref name="engineId"/>.</summary>
    public static RemoteDbConnection Connect(string engineId, string connectionString)
    {
        var launch = DriverSidecarLocator.ResolveLaunch(engineId)
            ?? throw new InvalidOperationException(
                $"No driver host is installed for '{engineId}'. Install the database extension " +
                "(Settings → RPC services / Database extensions) or configure a managed driver-host command.");
        return new RemoteDbConnection(SidecarClient.GetOrCreate(launch), connectionString);
    }

    /// <summary>Sidecar client backing this connection.</summary>
    public SidecarClient Client => _client;

    /// <summary>Protocol session id of this connection inside the sidecar.</summary>
    public long SessionId { get; }

    internal long CurrentTxId => _txId;

    /// <summary>Current transaction, if any.</summary>
    internal RemoteDbTransaction? CurrentTransaction => _currentTx;

#pragma warning disable CS8765 // Base setter accepts null ([AllowNull]); coalesced to empty below.
    public override string ConnectionString
    {
        get => _connectionString;
        set
        {
            if (State == ConnectionState.Open)
                throw new InvalidOperationException("ConnectionString cannot be changed while the connection is open.");
            _connectionString = value ?? "";
        }
    }
#pragma warning restore CS8765

    public override string Database => _databaseName;

    /// <summary>
    /// Data source parsed from the connection string (Data Source/Server key),
    /// mirroring what provider connections report without opening the session.
    /// </summary>
    public override string DataSource
    {
        get
        {
            try
            {
                var builder = new DbConnectionStringBuilder { ConnectionString = _connectionString };
                foreach (var key in new[] { "Data Source", "Server", "DataSource" })
                {
                    if (builder.TryGetValue(key, out var value) && value is string s && s.Length > 0)
                        return s;
                }
            }
            catch
            {
                // Malformed connection string: report empty like an unopened provider.
            }
            return "";
        }
    }

    /// <summary>Provider server version captured at open (falls back to the driver-host version).</summary>
    public override string ServerVersion => _serverVersion ?? _client.DriverVersion ?? "";

    private string? _serverVersion;

    public override ConnectionState State => _state;

    /// <summary>Opens the sidecar session (spawning the driver host on first use).</summary>
    public override void Open() => OpenAsync(default).GetAwaiter().GetResult();

    /// <summary>Opens the sidecar session (spawning the driver host on first use).</summary>
    public override async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_state == ConnectionState.Open)
        {
            await EnsureSessionAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        await OpenSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ensures the sidecar session exists: opens when closed and transparently
    /// reopens after a sidecar restart (generation change).
    /// </summary>
    internal async Task EnsureSessionAsync(CancellationToken cancellationToken = default)
    {
        if (_state != ConnectionState.Open || _client.Generation != _openedGeneration)
            await OpenSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reopens the session on the (possibly restarted) sidecar with the same session id.</summary>
    internal async Task ReopenSessionAsync(CancellationToken cancellationToken = default) =>
        await OpenSessionAsync(cancellationToken).ConfigureAwait(false);

    private async Task OpenSessionAsync(CancellationToken cancellationToken)
    {
        DriverMessage response;
        try
        {
            response = await _client.SendAsync(new DriverMessage
            {
                Kind = "open",
                Session = SessionId,
                ConnectionString = _connectionString,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            throw new RemoteDbException(ex.Message, ex);
        }

        if (response.Kind == "error")
        {
            _state = ConnectionState.Closed;
            throw new RemoteDbException(response.Code ?? "open_failed", response.Message ?? "Driver host refused the connection.");
        }

        _databaseName = response.Database ?? _databaseName;
        _serverVersion = response.ServerVersion;
        _openedGeneration = _client.Generation;
        SetState(ConnectionState.Open);
    }

    private void SetState(ConnectionState value)
    {
        if (_state == value) return;
        var previous = _state;
        _state = value;
        OnStateChange(new StateChangeEventArgs(previous, value));
    }

    /// <summary>Closes the sidecar session (the shared sidecar process keeps running).</summary>
    public override void Close()
    {
        if (_state != ConnectionState.Open) return;
        _client.SendNoResponse(new DriverMessage { Kind = "close", Session = SessionId });
        _currentTx = null;
        _txId = 0;
        SetState(ConnectionState.Closed);
    }

    /// <summary>Creates a command bound to this connection.</summary>
    protected override DbCommand CreateDbCommand() => new RemoteDbCommand(this);

    /// <summary>Begins a transaction in the sidecar session.</summary>
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        BeginTxAsync(isolationLevel, default).GetAwaiter().GetResult();

    private async Task<DbTransaction> BeginTxAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        await EnsureSessionAsync(cancellationToken).ConfigureAwait(false);
        var response = await _client.SendAsync(new DriverMessage
        {
            Kind = "begin_tx",
            Session = SessionId,
            Isolation = isolationLevel.ToString(),
        }, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        _txId = response.Tx;
        var tx = new RemoteDbTransaction(this, response.Tx, isolationLevel);
        _currentTx = tx;
        return tx;
    }

    /// <inheritdoc/>
    public override void ChangeDatabase(string databaseName) =>
        ChangeDatabaseAsync(databaseName, default).GetAwaiter().GetResult();

    /// <summary>Changes the database of the sidecar session.</summary>
    public override async Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(databaseName);
        await EnsureSessionAsync(cancellationToken).ConfigureAwait(false);
        var response = await _client.SendAsync(new DriverMessage
        {
            Kind = "change_database",
            Session = SessionId,
            Database = databaseName,
        }, cancellationToken).ConfigureAwait(false);
        ThrowIfError(response);
        _databaseName = databaseName;
    }

    /// <summary>Forgets a finished transaction (called by RemoteDbTransaction).</summary>
    internal void ClearTransaction(RemoteDbTransaction tx)
    {
        if (ReferenceEquals(_currentTx, tx))
        {
            _currentTx = null;
            _txId = 0;
        }
    }

    /// <summary>Throws a RemoteDbException when the response is an error frame.</summary>
    internal static void ThrowIfError(DriverMessage response)
    {
        if (response.Kind == "error")
            throw new RemoteDbException(response.Code ?? "error", response.Message ?? "Driver host error.");
    }

    /// <summary>Closes the sidecar session on dispose.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}

/// <summary>A transaction spanning the sidecar session (commit/rollback are RPCs).</summary>
public sealed class RemoteDbTransaction : DbTransaction
{
    private readonly RemoteDbConnection _connection;
    private readonly long _txId;
    private readonly IsolationLevel _isolation;
    private bool _completed;

    internal RemoteDbTransaction(RemoteDbConnection connection, long txId, IsolationLevel isolation)
    {
        _connection = connection;
        _txId = txId;
        _isolation = isolation;
    }

    /// <summary>Protocol transaction id.</summary>
    public long TxId => _txId;

    /// <inheritdoc/>
    public override IsolationLevel IsolationLevel => _isolation;

    /// <inheritdoc/>
    protected override DbConnection? DbConnection => _connection;

    /// <inheritdoc/>
    public override void Commit() => CommitAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_completed) throw new InvalidOperationException("The transaction has already completed.");
        var response = await _connection.Client.SendAsync(new DriverMessage
        {
            Kind = "commit",
            Session = _connection.SessionId,
            Tx = _txId,
        }, cancellationToken).ConfigureAwait(false);
        RemoteDbConnection.ThrowIfError(response);
        _completed = true;
        _connection.ClearTransaction(this);
    }

    /// <inheritdoc/>
    public override void Rollback() => RollbackAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_completed) throw new InvalidOperationException("The transaction has already completed.");
        var response = await _connection.Client.SendAsync(new DriverMessage
        {
            Kind = "rollback",
            Session = _connection.SessionId,
            Tx = _txId,
        }, cancellationToken).ConfigureAwait(false);
        RemoteDbConnection.ThrowIfError(response);
        _completed = true;
        _connection.ClearTransaction(this);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_completed)
        {
            _completed = true;
            _connection.Client.SendNoResponse(new DriverMessage
            {
                Kind = "rollback",
                Session = _connection.SessionId,
                Tx = _txId,
            });
            _connection.ClearTransaction(this);
        }
        base.Dispose(disposing);
    }
}
