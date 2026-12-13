# JustyBase.Mcp

Read-only [MCP](https://modelcontextprotocol.io/) server tools over a JustyBase host
(desktop or Avalonia). External AI agents (Claude Code, Codex, OpenCode, GitHub
Copilot, …) connect to a host executable started with `--mcp` and work with the
user's own saved connections through guarded, read-only tools:

- `list_connections` — saved connections exposed to MCP
- `list_tables`, `describe_table`, `search_objects` — schema browsing over the
  neutral engine snapshot
- `execute_query` — a single SELECT/WITH statement through the shared execution
  backend, with row/time caps
- `explain_query` — EXPLAIN output for engines that support the textual form
- `analyze_sql` — statement shape + shared risk findings, no connection needed

Hosts implement `IMcpHostContext` (connection list, connection factory, snapshot
source, allowlist). The server is stdio-only in this MVP: the agent spawns the
host executable with `--mcp`, or the user copies a ready-made configuration:

```json
{
  "mcpServers": {
    "justybase": {
      "command": "C:\\Path\\To\\JustyBase.exe",
      "args": ["--mcp"]
    }
  }
}
```

Data-changing statements are rejected by design; write tools are a later,
confirmation-gated phase.
