using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace JustyBase.DriverIpc;

/// <summary>
/// Shared entry point for driver sidecar executables. A per-driver
/// <c>Program.Main</c> is three lines:
/// <code>
/// return await DriverHostProgram.RunAsync(() =&gt; new MySqlConnection(), "mysql", args);
/// </code>
/// Default transport is stdio (managed mode: the host spawns the process).
/// <c>--listen tcp:host:port</c> switches to attach mode (the host connects
/// to an already-running sidecar, e.g. started manually or by a supervisor).
/// </summary>
public static class DriverHostProgram
{
    /// <summary>Runs the sidecar for <paramref name="driverName"/> until EOF/shutdown.</summary>
    public static async Task<int> RunAsync(
        Func<DbConnection> createConnection, string driverName, string[] args, CancellationToken cancellationToken = default,
        Action<DbCommand, DriverMessage>? configureCommand = null)
    {
        ArgumentNullException.ThrowIfNull(createConnection);
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0";

        string? listen = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--listen" && i + 1 < args.Length) listen = args[++i];
            else if (args[i].StartsWith("--listen=", StringComparison.Ordinal)) listen = args[i]["--listen=".Length..];
        }

        if (listen is not null)
        {
            var colon = listen.LastIndexOf(':');
            if (colon <= 0) throw new ArgumentException($"Invalid --listen endpoint '{listen}' (expected host:port).");
            var host = listen[..colon];
            var port = int.Parse(listen[(colon + 1)..]);
            var listener = new TcpListener(host.Equals("0.0.0.0", StringComparison.Ordinal) ? IPAddress.Any : IPAddress.Parse(host), port);
            listener.Start();
            Console.Error.WriteLine($"[driver-host:{driverName}] listening on {listen}");
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                    _ = Task.Run(async () =>
                    {
                        var runner = new DriverHostRunner(createConnection, driverName, version, Console.Error, configureCommand);
                        var stream = client.GetStream();
                        try { await runner.RunAsync(stream, stream, cancellationToken).ConfigureAwait(false); }
                        finally { client.Dispose(); }
                    }, cancellationToken);
                }
            }
            finally
            {
                listener.Stop();
            }
            return 0;
        }

        var stdioRunner = new DriverHostRunner(createConnection, driverName, version, Console.Error, configureCommand);
        await stdioRunner.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cancellationToken).ConfigureAwait(false);
        return 0;
    }
}
