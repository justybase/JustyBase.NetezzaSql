using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace JustyBase.Core.Networking;

/// <summary>Primitive SSH jump-host endpoint (key/agent authentication only; no SSH password).</summary>
/// <param name="Host">Jump host name or IP.</param>
/// <param name="Port">SSH port (default 22).</param>
/// <param name="UserName">SSH user name on the jump host.</param>
/// <param name="IdentityFile">Path to the identity (private key) file; empty uses the agent/default keys.</param>
public sealed record SshTunnelEndpoint(
    string? Host,
    int Port = 22,
    string? UserName = null,
    string? IdentityFile = null);

/// <summary>Builds the OpenSSH command line for a local port-forward tunnel.</summary>
public static class SshTunnelArguments
{
    public static IReadOnlyList<string> Build(
        SshTunnelEndpoint endpoint, int localPort, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        var arguments = new List<string>
        {
            "-N",
            "-L",
            $"{localPort}:{targetHost}:{targetPort}",
            "-o",
            "ExitOnForwardFailure=yes",
            "-o",
            "BatchMode=yes",
            "-o",
            "ConnectTimeout=15",
        };

        if (endpoint.Port > 0 && endpoint.Port != 22)
        {
            arguments.Add("-p");
            arguments.Add(endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(endpoint.IdentityFile))
        {
            arguments.Add("-i");
            arguments.Add(endpoint.IdentityFile.Trim());
        }

        string host = (endpoint.Host ?? string.Empty).Trim();
        string destination = string.IsNullOrWhiteSpace(endpoint.UserName)
            ? host
            : $"{endpoint.UserName.Trim()}@{host}";
        arguments.Add(destination);
        return arguments;
    }

    /// <summary>Locates the OpenSSH client: PATH first, then the Windows inbox OpenSSH location.</summary>
    public static string? FindSshExecutable()
    {
        string fileName = OperatingSystem.IsWindows() ? "ssh.exe" : "ssh";
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (string directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(directory.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string inbox = Path.Combine(systemRoot, "System32", "OpenSSH", fileName);
            if (File.Exists(inbox))
            {
                return inbox;
            }
        }

        const string unixDefault = "/usr/bin/ssh";
        return !OperatingSystem.IsWindows() && File.Exists(unixDefault) ? unixDefault : null;
    }
}

/// <summary>
/// One live <c>ssh -N -L</c> forwarding process. Starts the process, waits until the
/// local port accepts connections, and captures stderr for diagnostics.
/// </summary>
public sealed class SshTunnel : IDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);

    private readonly Process _process;
    private readonly StringBuilder _stderr = new();
    private readonly object _stderrGate = new();
    private bool _disposed;

    private SshTunnel(Process process, int localPort)
    {
        _process = process;
        LocalPort = localPort;
    }

    public int LocalPort { get; }

    public bool IsAlive => !_disposed && !_process.HasExited;

    public static SshTunnel Start(SshTunnelEndpoint endpoint, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string host = (endpoint.Host ?? string.Empty).Trim();
        if (host.Length == 0)
        {
            throw new InvalidOperationException("SSH tunnel host is empty.");
        }

        if (string.IsNullOrWhiteSpace(targetHost) || targetPort <= 0)
        {
            throw new InvalidOperationException("SSH tunnel target host/port is empty.");
        }

        string executable = SshTunnelArguments.FindSshExecutable()
            ?? throw new InvalidOperationException(
                "OpenSSH client (ssh) was not found. Install OpenSSH or add ssh to PATH.");

        int localPort = GetFreePort();
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in SshTunnelArguments.Build(endpoint, localPort, targetHost, targetPort))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var tunnel = new SshTunnel(process, localPort);
        process.ErrorDataReceived += (_, e) => tunnel.AppendStderr(e.Data);
        process.OutputDataReceived += (_, e) => tunnel.AppendStderr(e.Data);
        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        try
        {
            tunnel.WaitForListener();
        }
        catch
        {
            tunnel.Dispose();
            throw;
        }

        return tunnel;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or AggregateException
            or NotSupportedException)
        {
            // Already exited between the check and Kill, or the OS refused the kill
            // (access denied). Cleanup stays best-effort: never throw from Dispose.
        }
        finally
        {
            _process.Dispose();
        }
    }

    private void WaitForListener()
    {
        DateTime deadline = DateTime.UtcNow + StartupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException(
                    $"SSH tunnel exited early (code {_process.ExitCode}). {TailStderr()}".Trim());
            }

            try
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, LocalPort);
                return;
            }
            catch (SocketException)
            {
                Thread.Sleep(100);
            }
        }

        throw new InvalidOperationException(
            $"SSH tunnel did not start listening within {StartupTimeout.TotalSeconds:0} s. {TailStderr()}".Trim());
    }

    private void AppendStderr(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_stderrGate)
        {
            _stderr.AppendLine(line);
            if (_stderr.Length > 8192)
            {
                _stderr.Remove(0, _stderr.Length - 8192);
            }
        }
    }

    private string TailStderr()
    {
        lock (_stderrGate)
        {
            return _stderr.ToString().Trim();
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
