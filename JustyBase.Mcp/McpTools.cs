using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Text;
using JustyBase.Core.Database;
using JustyBase.Core.Execution;
using JustyBase.Core.Risk;
using ModelContextProtocol.Server;

namespace JustyBase.Mcp;

/// <summary>
/// Read-only MCP tools over a host's saved connections. Every tool resolves the
/// connection through the host allowlist first; data-changing SQL is rejected
/// before anything reaches the server (shape check), and queries run through the
/// shared execution backend with row/time caps.
/// </summary>
[McpServerToolType]
public sealed class McpTools(IMcpHostContext host, McpServerOptions options)
{
    [McpServerTool(Name = "list_connections", Title = "List connections")]
    [Description("Lists the saved connections exposed through MCP (name, engine, default database).")]
    public string ListConnections()
    {
        var allowed = AllowedConnections();
        if (allowed.Count == 0)
        {
            return "No connections are enabled for MCP access. Enable connections in the host application settings.";
        }

        var sb = new StringBuilder();
        foreach (var connection in allowed)
        {
            sb.AppendLine(string.Join('\t', connection.Name, connection.Kind, connection.DefaultDatabase ?? string.Empty));
        }

        return sb.ToString().TrimEnd();
    }

    [McpServerTool(Name = "list_tables", Title = "List tables")]
    [Description("Lists tables and views of a connection (optionally restricted to one schema/database), with column counts.")]
    public async Task<string> ListTablesAsync(
        [Description("Saved connection name (see list_connections).")] string? connection,
        [Description("Database to browse; defaults to the connection's default database.")] string? database = null,
        [Description("Schema to restrict to; omit for all schemas.")] string? schema = null,
        CancellationToken cancellationToken = default)
    {
        var info = ResolveConnection(connection);
        var snapshot = await host.GetSnapshotAsync(info.Name, database, cancellationToken).ConfigureAwait(false);

        var sb = new StringBuilder();
        foreach (var table in snapshot.Tables)
        {
            if (!string.IsNullOrWhiteSpace(schema)
                && !string.Equals(table.Schema, schema, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string qualified = string.IsNullOrWhiteSpace(table.Schema) ? table.Name : $"{table.Schema}.{table.Name}";
            sb.AppendLine(string.Join('\t', qualified, table.Kind, table.Columns?.Count ?? 0));
        }

        return sb.Length == 0 ? "(no tables)" : sb.ToString().TrimEnd();
    }

    [McpServerTool(Name = "describe_table", Title = "Describe table")]
    [Description("Returns the columns (name, declared type, nullable, primary key, default) of one table or view.")]
    public async Task<string> DescribeTableAsync(
        [Description("Saved connection name (see list_connections).")] string? connection,
        [Description("Table or view name.")] string table,
        [Description("Database to browse; defaults to the connection's default database.")] string? database = null,
        [Description("Schema of the table; omit when the name is unique across schemas.")] string? schema = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var info = ResolveConnection(connection);
        var snapshot = await host.GetSnapshotAsync(info.Name, database, cancellationToken).ConfigureAwait(false);

        var candidates = snapshot.Tables
            .Where(t => string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrWhiteSpace(schema) || string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException($"Table '{table}' was not found on connection '{info.Name}'.");
        }

        if (candidates.Count > 1)
        {
            throw new InvalidOperationException(
                $"Table '{table}' exists in multiple schemas ({string.Join(", ", candidates.Select(c => c.Schema))}); pass the schema parameter.");
        }

        var found = candidates[0];
        if (found.Columns is null)
        {
            return $"{found.Schema}.{found.Name}: columns unknown";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"{found.Schema}.{found.Name} ({found.Kind}):");
        foreach (var column in found.Columns)
        {
            sb.AppendLine(string.Join('\t',
                column.Name,
                column.DataType ?? string.Empty,
                column.Nullable ? "nullable" : "not-null",
                column.IsPrimaryKey ? "pk" : string.Empty,
                column.DefaultValue ?? string.Empty));
        }

        return sb.ToString().TrimEnd();
    }

    [McpServerTool(Name = "search_objects", Title = "Search objects")]
    [Description("Searches tables/views and column names containing the given text (case-insensitive).")]
    public async Task<string> SearchObjectsAsync(
        [Description("Saved connection name (see list_connections).")] string? connection,
        [Description("Text to look for in object and column names.")] string query,
        [Description("Database to search; defaults to the connection's default database.")] string? database = null,
        [Description("Maximum result lines (clamped to 500).")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var info = ResolveConnection(connection);
        var snapshot = await host.GetSnapshotAsync(info.Name, database, cancellationToken).ConfigureAwait(false);
        limit = Math.Clamp(limit, 1, 500);

        var sb = new StringBuilder();
        int lines = 0;
        foreach (var table in snapshot.Tables)
        {
            if (lines >= limit) break;

            string qualified = string.IsNullOrWhiteSpace(table.Schema) ? table.Name : $"{table.Schema}.{table.Name}";
            if (qualified.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine(qualified);
                lines++;
                continue;
            }

            if (table.Columns is not null)
            {
                foreach (var column in table.Columns)
                {
                    if (lines >= limit) break;
                    if (column.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"{qualified}.{column.Name} ({column.DataType ?? string.Empty})");
                        lines++;
                    }
                }
            }
        }

        return sb.Length == 0 ? "(no matches)" : sb.ToString().TrimEnd();
    }

    [McpServerTool(Name = "execute_query", Title = "Execute read-only query")]
    [Description("Runs a single read-only SELECT/WITH query through the shared execution backend and returns up to maxRows rows as tab-separated text. Data-changing and multi-statement SQL is rejected.")]
    public async Task<string> ExecuteQueryAsync(
        [Description("Saved connection name (see list_connections).")] string? connection,
        [Description("The SQL query to run (single statement, read-only).")] string sql,
        [Description("Database to run against; defaults to the connection's default database.")] string? database = null,
        [Description("Maximum rows to return (clamped to the server limit).")] int maxRows = 0,
        CancellationToken cancellationToken = default)
    {
        var info = ResolveConnection(connection);
        int effectiveMaxRows = Math.Clamp(maxRows > 0 ? maxRows : options.DefaultMaxRows, 1, Math.Max(1, options.MaxRowsLimit));
        return await ExecuteReadonlyAsync(info, sql, database, effectiveMaxRows, prefix: string.Empty, cancellationToken).ConfigureAwait(false);
    }

    [McpServerTool(Name = "explain_query", Title = "Explain query")]
    [Description("Runs EXPLAIN for a read-only query and returns the plan rows as text (supported engines: Netezza, PostgreSQL, MySQL, SQLite, DuckDB).")]
    public async Task<string> ExplainQueryAsync(
        [Description("Saved connection name (see list_connections).")] string? connection,
        [Description("The SQL query to explain (single statement, read-only).")] string sql,
        [Description("Database to run against; defaults to the connection's default database.")] string? database = null,
        CancellationToken cancellationToken = default)
    {
        var info = ResolveConnection(connection);
        string prefix = info.Kind switch
        {
            EngineKind.Netezza or EngineKind.PostgreSql or EngineKind.MySql or EngineKind.DuckDb => "EXPLAIN ",
            EngineKind.Sqlite => "EXPLAIN QUERY PLAN ",
            _ => throw new InvalidOperationException($"EXPLAIN is not supported for {EngineKinds.ToKindString(info.Kind)} connections through MCP."),
        };

        return await ExecuteReadonlyAsync(info, sql, database, maxRows: 1000, prefix, cancellationToken).ConfigureAwait(false);
    }

    [McpServerTool(Name = "analyze_sql", Title = "Analyze SQL")]
    [Description("Reports the statement shape (query/non-query) and shared risk findings for SQL text without executing anything.")]
    public string AnalyzeSql(
        [Description("The SQL text to analyze.")] string sql,
        [Description("Optional saved connection name, only used to pick dialect-specific risk rules.")] string? connection = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        string? driverName = null;
        if (!string.IsNullOrWhiteSpace(connection))
        {
            var info = ResolveConnection(connection);
            driverName = info.Kind == EngineKind.Netezza ? "NetezzaSQL" : null;
        }

        var risks = new SqlRiskAnalysisService().Analyze(sql, driverName);
        var sb = new StringBuilder();
        sb.AppendLine($"statement: {(SqlStatementShape.IsQueryStatement(sql) ? "query" : "non-query")}");
        if (risks.Count == 0)
        {
            sb.AppendLine("risks: none");
        }
        else
        {
            foreach (var risk in risks)
            {
                sb.AppendLine($"risk [{risk.Kind}]{(risk.IsBlocking ? " (blocking)" : string.Empty)}: {risk.Message}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private List<McpConnectionInfo> AllowedConnections()
        => host.Connections.Where(c => host.IsConnectionAllowed(c.Name)).ToList();

    private McpConnectionInfo ResolveConnection(string? connection)
    {
        var allowed = AllowedConnections();
        string available = allowed.Count == 0
            ? "(none enabled)"
            : string.Join(", ", allowed.Select(c => c.Name));

        if (string.IsNullOrWhiteSpace(connection))
        {
            if (allowed.Count == 1)
            {
                return allowed[0];
            }

            throw new InvalidOperationException(
                allowed.Count == 0
                    ? "No connections are enabled for MCP access. Enable connections in the host application settings."
                    : $"Parameter 'connection' is required. Available connections: {available}.");
        }

        var match = allowed.FirstOrDefault(c => string.Equals(c.Name, connection, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new InvalidOperationException(
            $"Unknown or disabled connection '{connection}'. Available connections: {available}.");
    }

    private async Task<string> ExecuteReadonlyAsync(
        McpConnectionInfo info,
        string sql,
        string? database,
        int maxRows,
        string prefix,
        CancellationToken cancellationToken)
    {
        string guarded = GuardReadonlySql(sql);
        string effectiveSql = prefix + guarded;

        await using var connection = await host.OpenConnectionAsync(info.Name, database, cancellationToken).ConfigureAwait(false);
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        // Session-less per-call execution: the host factory creates a fresh connection
        // per tool call and the backend must not dispose the session-owned instance
        // mid-stream; the tool disposes it after the run.
        var backend = new DbConnectionStatementBackend(
            () => connection,
            new DbConnectionStatementBackendOptions
            {
                OwnsConnection = false,
                ChunkSize = 500,
                CommandTimeoutSeconds = options.QueryTimeoutSeconds,
                CaptureFieldTypes = false,
                CaptureNumericScales = false,
                TranslateCancellationExceptions = true,
            });
        var runner = new SqlExecutionRunner(backend);

        var sb = new StringBuilder();
        bool headerWritten = false;
        int taken = 0;
        bool truncated = false;

        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest([effectiveSql]), cancellationToken).ConfigureAwait(false))
        {
            switch (ev)
            {
                case SqlExecutionEvent.Batch batch:
                    if (batch.RecordsAffected >= 0 && batch.Rows.Count == 0 && batch.ColumnNames is null && !headerWritten)
                    {
                        return $"Statement affected {batch.RecordsAffected} row(s).";
                    }

                    if (batch.ColumnNames is { } names && !headerWritten)
                    {
                        sb.AppendLine(string.Join('\t', names));
                        headerWritten = true;
                    }

                    foreach (var row in batch.Rows)
                    {
                        if (taken >= maxRows)
                        {
                            truncated = true;
                            break;
                        }

                        sb.AppendLine(string.Join('\t', row.Select(FormatCell)));
                        taken++;
                    }

                    break;
                case SqlExecutionEvent.Failed failed:
                    throw new InvalidOperationException(failed.Error.Message, failed.Error);
            }

            if (truncated)
            {
                break;
            }
        }

        if (!headerWritten)
        {
            return "(no result set)";
        }

        if (truncated)
        {
            sb.AppendLine($"-- truncated at {maxRows} row(s); narrow the query or raise maxRows (limit {options.MaxRowsLimit})");
        }

        return sb.ToString().TrimEnd();
    }

    private static string GuardReadonlySql(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        var trimmed = sql.Trim();
        if (trimmed.EndsWith(';'))
        {
            trimmed = trimmed[..^1].TrimEnd();
        }

        if (trimmed.Contains(';'))
        {
            throw new InvalidOperationException("Only a single statement is allowed through MCP execute_query.");
        }

        if (!SqlStatementShape.IsQueryStatement(trimmed))
        {
            throw new InvalidOperationException(
                "MCP execute_query is read-only: only SELECT/WITH-style queries are allowed. Use the host application for data-changing statements.");
        }

        return trimmed;
    }

    private static string FormatCell(object? value) => value switch
    {
        null => "NULL",
        string s => s.Replace('\r', ' ').Replace('\n', ' '),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}
