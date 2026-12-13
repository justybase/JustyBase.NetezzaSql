using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace JustyBase.Mcp;

/// <summary>
/// Boots the stdio MCP server for a host: registers the host context and tools,
/// directs ALL host logging to stderr (stdout is the JSON-RPC channel), and runs
/// until stdin closes or the supplied cancellation token is cancelled.
/// </summary>
public static class McpServerRunner
{
    public static async Task RunStdioAsync(
        IMcpHostContext hostContext,
        McpServerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hostContext);
        options ??= new McpServerOptions();

        var builder = Host.CreateApplicationBuilder(Array.Empty<string>());

        // Stdio transport owns stdout exclusively for JSON-RPC; host logs go to stderr.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Information);

        builder.Services.AddSingleton(hostContext);
        builder.Services.AddSingleton(options);
        builder.Services.AddMcpServer()
            .WithStdioServerTransport()
            .WithTools<McpTools>();

        using var host = builder.Build();
        await host.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
