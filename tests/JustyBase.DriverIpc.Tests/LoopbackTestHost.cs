using System.Data.Common;
using System.Net;
using System.Net.Sockets;

namespace JustyBase.DriverIpc.Tests;

/// <summary>
/// Runs a real <see cref="DriverHostRunner"/> on a loopback TCP port and
/// hands out a <see cref="SidecarClient"/> in attach mode — the same wire
/// path a managed sidecar process uses, without spawning one per test.
/// </summary>
internal sealed class LoopbackTestHost : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly SidecarClient _client;

    private LoopbackTestHost(TcpListener listener, Task acceptLoop, SidecarClient client)
    {
        _listener = listener;
        _acceptLoop = acceptLoop;
        _client = client;
    }

    public SidecarClient Client => _client;

    public static async Task<LoopbackTestHost> StartAsync(Func<DbConnection> factory)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var cts = new CancellationTokenSource();
        var acceptLoop = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var tcp = await listener.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                    _ = Task.Run(async () =>
                    {
                        var runner = new DriverHostRunner(factory, "test", "0.0.0");
                        var stream = tcp.GetStream();
                        try { await runner.RunAsync(stream, stream, cts.Token).ConfigureAwait(false); }
                        finally { tcp.Dispose(); }
                    }, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
        });

        var launch = new DriverLaunchInfo(null, TcpEndpoint: $"tcp:127.0.0.1:{port}");
        var client = SidecarClient.GetOrCreate(launch);
        await client.EnsureConnectedAsync().ConfigureAwait(false);
        return new LoopbackTestHost(listener, acceptLoop, client);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        _cts.Dispose();
        try { await _acceptLoop.ConfigureAwait(false); } catch { }
    }
}
