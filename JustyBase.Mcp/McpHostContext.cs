using System.Data.Common;
using JustyBase.Core.Database;

namespace JustyBase.Mcp;

/// <summary>One saved connection a host exposes through MCP.</summary>
/// <param name="Name">Saved connection name as the user knows it (tool parameter).</param>
/// <param name="Kind">Engine kind of the connection.</param>
/// <param name="DefaultDatabase">Database used when a tool call does not name one.</param>
public sealed record McpConnectionInfo(string Name, EngineKind Kind, string? DefaultDatabase = null);

/// <summary>
/// Host-supplied backing for the MCP tools: saved connections, a connection factory
/// and schema snapshots. Hosts implement this over their own profile stores, plugin
/// services and snapshot caches; the MCP library stays engine-agnostic.
/// </summary>
public interface IMcpHostContext
{
    /// <summary>All saved connections known to the host (allowlist filtering happens per tool call).</summary>
    IReadOnlyList<McpConnectionInfo> Connections { get; }

    /// <summary>
    /// Whether the named connection may be used through MCP right now.
    /// Default: every listed connection is allowed; hosts override with their
    /// settings allowlist.
    /// </summary>
    bool IsConnectionAllowed(string connectionName)
        => Connections.Any(c => string.Equals(c.Name, connectionName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Opens a new connection for one tool call. Ownership passes to the caller,
    /// who must dispose it. <paramref name="database"/> overrides the connection's
    /// default database when given.
    /// </summary>
    Task<DbConnection> OpenConnectionAsync(string connectionName, string? database, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the host's current neutral schema snapshot for browsing tools
    /// (host caches/loaders decide freshness).
    /// </summary>
    Task<EngineSnapshot> GetSnapshotAsync(string connectionName, string? database, CancellationToken cancellationToken = default);
}

/// <summary>Safety limits for <see cref="McpServerRunner"/> and the tools.</summary>
public sealed class McpServerOptions
{

    /// <summary>Per-query command timeout applied by the execution backend.</summary>
    public int QueryTimeoutSeconds { get; init; } = 60;

    /// <summary>Default row cap for <c>execute_query</c> when the caller does not pass one.</summary>
    public int DefaultMaxRows { get; init; } = 200;

    /// <summary>Hard row cap; caller-supplied <c>maxRows</c> is clamped to it.</summary>
    public int MaxRowsLimit { get; init; } = 5000;
}
