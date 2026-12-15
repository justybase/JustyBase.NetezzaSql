using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;

namespace JustyBase.DriverIpc;

/// <summary>
/// How to reach a driver sidecar: spawn an executable (managed mode, stdio
/// transport, optional extra args/environment) or connect to an already
/// running host (attach mode, <c>tcp:host:port</c> endpoint).
/// </summary>
public sealed record DriverLaunchInfo(
    string? ExePath,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null,
    string? TcpEndpoint = null)
{
    /// <summary>Stable identity for the shared-client registry.</summary>
    public string CacheKey =>
        TcpEndpoint is not null
            ? $"tcp:{TcpEndpoint}"
            : $"exe:{ExePath}|{string.Join(" ", Args ?? [])}|{EnvKey()}";

    private string EnvKey() =>
        Env is null || Env.Count == 0
            ? ""
            : string.Join(";", Env.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
}

/// <summary>
/// One shared connection to a driver sidecar process (or TCP endpoint).
/// Multiplexes any number of sessions (ADO.NET connections) and executions
/// over the framed protocol; every request is matched to its response by id.
/// The client spawns lazily on first use and respawns/reconnects after the
/// sidecar dies (<see cref="Generation"/> increases so open sessions can
/// transparently reopen on the fresh process).
/// </summary>
public sealed class SidecarClient : IDisposable
{
    private static readonly ConcurrentDictionary<string, SidecarClient> Registry = new();

    private static readonly Action<string>? s_envLog = CreateEnvLog();

    private static Action<string>? CreateEnvLog()
    {
        var path = Environment.GetEnvironmentVariable("JUSTYBASE_DRIVER_HOST_LOG");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var gate = new object();
        return line =>
        {
            try
            {
                lock (gate)
                    File.AppendAllText(path, line + Environment.NewLine);
            }
            catch
            {
                // Diagnostic logging must never break the host.
            }
        };
    }

    /// <summary>Returns the shared client for a launch descriptor (created on first use).</summary>
    public static SidecarClient GetOrCreate(DriverLaunchInfo launch, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        return Registry.GetOrAdd(launch.CacheKey, _ => new SidecarClient(launch, log ?? s_envLog));
    }

    /// <summary>Removes and disposes the shared client for a launch descriptor, if any.</summary>
    public static void Release(DriverLaunchInfo launch)
    {
        if (Registry.TryRemove(launch.CacheKey, out var client))
            client.Dispose();
    }

    private readonly DriverLaunchInfo _launch;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<DriverMessage>> _pending = new();
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    private Process? _process;
    private TcpClient? _tcp;
    private Stream? _readStream;
    private Stream? _writeStream;
    private Task? _readerTask;
    private long _nextId;
    private long _nextSessionId;
    private long _nextExecId;
    private int _generation;
    private volatile bool _disposed;

    private SidecarClient(DriverLaunchInfo launch, Action<string>? log)
    {
        _launch = launch;
        _log = log;
    }

    /// <summary>The launch descriptor this client was created for.</summary>
    public DriverLaunchInfo Launch => _launch;

    /// <summary>Driver name reported by the sidecar ping (null until connected).</summary>
    public string? DriverName { get; private set; }

    /// <summary>Driver host version reported by the sidecar ping (null until connected).</summary>
    public string? DriverVersion { get; private set; }

    /// <summary>Connection generation; increments on every (re)spawn/reconnect.</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>True while a transport is connected.</summary>
    public bool IsAlive => _readStream is not null;

    /// <summary>Allocates a fresh session id (unique within this client).</summary>
    public long AllocateSessionId() => Interlocked.Increment(ref _nextSessionId);

    /// <summary>Allocates a fresh execution id (unique within this client).</summary>
    public long AllocateExecId() => Interlocked.Increment(ref _nextExecId);

    /// <summary>
    /// Sends one request and awaits its response. The request id is assigned
    /// here. Throws <see cref="IOException"/> when the sidecar is unreachable
    /// and <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> fires.
    /// </summary>
    public async Task<DriverMessage> SendAsync(DriverMessage request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        var id = Interlocked.Increment(ref _nextId);
        request.Id = id;
        var tcs = new TaskCompletionSource<DriverMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await WriteFrameAsync(request, cancellationToken).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    /// <summary>Fire-and-forget frame (id forced to 0, no response expected). Never throws.</summary>
    public void SendNoResponse(DriverMessage message)
    {
        if (_disposed || _writeStream is null) return;
        message.Id = 0;
        try
        {
            _writeGate.Wait();
            try { DriverFraming.Write(_writeStream, message); }
            finally { _writeGate.Release(); }
        }
        catch
        {
            // Best effort: a dead sidecar is detected by the reader loop.
        }
    }

    private async Task WriteFrameAsync(DriverMessage message, CancellationToken cancellationToken)
    {
        var stream = _writeStream ?? throw new IOException("Driver host is not connected.");
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DriverFraming.WriteAsync(stream, message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Ensures the transport is up (spawns/reconnects) and the ping handshake succeeded.</summary>
    public async Task EnsureConnectedAsync(CancellationToken cancellationToken = default)
    {
        if (_readStream is not null && !_disposed) return;
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_readStream is not null) return;
            ConnectTransport();
            _readerTask = Task.Run(() => ReadLoopAsync(_readStream!));
            // Handshake: proves the process really speaks the protocol.
            var pong = await SendPingAsync(cancellationToken).ConfigureAwait(false);
            DriverName = pong.Driver;
            DriverVersion = pong.Version;
            Interlocked.Increment(ref _generation);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<DriverMessage> SendPingAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<DriverMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await WriteFrameAsync(new DriverMessage { Kind = "ping", Id = id }, timeout.Token).ConfigureAwait(false);
            var pong = await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            return pong.Kind == "pong"
                ? pong
                : throw new IOException($"Driver host answered ping with unexpected kind '{pong.Kind}'.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TeardownTransport();
            throw new IOException($"Driver host at '{DescribeLaunch()}' did not answer ping: {ex.Message}", ex);
        }
        catch (OperationCanceledException)
        {
            TeardownTransport();
            throw new IOException($"Driver host at '{DescribeLaunch()}' did not answer ping within 15 s.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private string DescribeLaunch() =>
        _launch.TcpEndpoint is not null ? _launch.TcpEndpoint : _launch.ExePath ?? "(no launch info)";

    private void ConnectTransport()
    {
        if (_launch.TcpEndpoint is not null)
        {
            var endpoint = _launch.TcpEndpoint;
            if (endpoint.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
                endpoint = endpoint[4..];
            var colon = endpoint.LastIndexOf(':');
            if (colon <= 0) throw new InvalidOperationException($"Invalid driver host endpoint '{_launch.TcpEndpoint}' (expected tcp:host:port).");
            var host = endpoint[..colon];
            var port = int.Parse(endpoint[(colon + 1)..]);
            _tcp = new TcpClient();
            _tcp.Connect(host, port);
            _readStream = _tcp.GetStream();
            _writeStream = _readStream;
            return;
        }

        var exe = _launch.ExePath ?? throw new InvalidOperationException(
            "No driver host configured. Install the database extension or set a managed command in Settings → RPC services.");
        if (!File.Exists(exe))
            throw new InvalidOperationException($"Driver host executable not found: {exe}. Install the database extension (Settings → RPC services).");

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (_launch.Args is not null)
            foreach (var arg in _launch.Args)
                psi.ArgumentList.Add(arg);
        if (_launch.Env is not null)
            foreach (var kv in _launch.Env)
                psi.Environment[kv.Key] = kv.Value;

        _process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start driver host '{exe}'.");
        _readStream = _process.StandardOutput.BaseStream;
        _writeStream = _process.StandardInput.BaseStream;
        var stderr = _process.StandardError;
        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await stderr.ReadLineAsync(_shutdown.Token).ConfigureAwait(false)) is not null)
                    _log?.Invoke($"[driver-host] {line}");
            }
            catch
            {
                // Stderr pump ends with the process.
            }
        });
    }

    private async Task ReadLoopAsync(Stream stream)
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var message = await DriverFraming.ReadAsync(stream, _shutdown.Token).ConfigureAwait(false);
                if (message is null) break;
                if (message.Id != 0 && _pending.TryRemove(message.Id, out var tcs))
                    tcs.TrySetResult(message);
            }
        }
        catch (Exception ex)
        {
            // Stream ended or faulted: fall through to teardown.
            _log?.Invoke($"[driver-host] read loop ended for '{DescribeLaunch()}': {ex.Message}");
        }
        finally
        {
            // Only the current generation's loop may tear down the transport:
            // a stale loop finishing after a respawn must neither kill the new
            // process nor fault the new generation's pending requests.
            if (ReferenceEquals(_readStream, stream))
            {
                _log?.Invoke($"[driver-host] transport closed for '{DescribeLaunch()}'");
                TeardownTransport(faultPending: true);
            }
        }
    }

    private void TeardownTransport(bool faultPending = false)
    {
        var read = Interlocked.Exchange(ref _readStream, null);
        var write = Interlocked.Exchange(ref _writeStream, null);
        try { write?.Dispose(); } catch { }
        if (!ReferenceEquals(read, write))
        {
            try { read?.Dispose(); } catch { }
        }
        try
        {
            if (_process is not null && !_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already exited.
        }
        _process = null;
        try { _tcp?.Dispose(); } catch { }
        _tcp = null;
        if (faultPending)
        {
            foreach (var kv in _pending)
                kv.Value.TrySetException(new IOException("Driver host connection was lost."));
            _pending.Clear();
        }
    }

    /// <summary>Disposes the client: faults pending requests, kills the sidecar process, unregisters.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Registry.TryRemove(_launch.CacheKey, out _);
        try { _shutdown.Cancel(); } catch { }
        TeardownTransport(faultPending: true);
        _writeGate.Dispose();
        _connectGate.Dispose();
        _shutdown.Dispose();
    }
}
