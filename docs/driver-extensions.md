# Out-of-process driver hosts (AOT-compatible extensions)

## Problem

Both hosts publish with **NativeAOT** (Windows) / ReadyToRun. A NativeAOT
process cannot load managed assemblies at runtime, so the classic .NET
plugin model (`AssemblyLoadContext` + reflection over a dropped-in DLL) does
not exist for us: every driver linked into the host ships in every installer,
and heavy/native drivers (DuckDB carries a ~35 MB native engine, Oracle's
managed stack is similarly large) inflate the download for users who never
open them.

Goal: **one Slim installer per host + drivers installed on demand**, DBeaver
style — the app lists all databases, heavy dependencies arrive separately,
and adding a driver never requires regenerating the application installer.

## Research summary (alternatives considered)

| Approach | AOT? | Verdict |
|---|---|---|
| `AssemblyLoadContext` + managed plugin DLLs | **No** — NativeAOT cannot load new managed code | Rejected |
| Native library plugins (`NativeLibrary.Load`, C ABI exports) | Yes | Rejected for ADO.NET drivers: every managed driver would need a hand-written C ABI bridge; marshaling cost dwarfs the benefit. (DuckDB's own C API could be P/Invoked, but that is re-implementing a driver, not hosting one.) |
| Compile-time plugin flags (status quo: `EnableMySqlPlugin`, …) | Yes | Works, but every combination is a new installer build; this is what we are replacing. |
| **Out-of-process sidecar per driver, IPC protocol** | **Yes** | **Chosen.** Each heavy driver ships as its own NativeAOT executable speaking a small framed protocol; the host implements ADO.NET over IPC. Precedent in our own codebase: the MCP server (stdio JSON-RPC), and the desktop frontend's pre-existing "RPC services" (managed/attach driver-host) UI from the Rust/Tauri original. |

## Architecture

```
┌──────────────────────────── host (NativeAOT GUI) ────────────────────────────┐
│  DbConnectionStatementBackend ──► RemoteDbConnection ──► SidecarClient        │
│  schema loaders (shared libs) ──► RemoteDbConnection        │ framed JSON     │
│  data copy / import / export ──► RemoteDbConnection         ▼                 │
│                                              stdio (managed) / TCP (attach)   │
└──────────────────────────────────────────────────────────────┼────────────────┘
                                                               ▼
                                   justybase-driver-host-<engine> (.exe, NativeAOT)
                                   DriverHostRunner + real provider (MySqlConnector,
                                   DuckDB.NET, …) — session/exec state per connection
```

Key insight: everything above `DbConnection` (statement backend, catalog
loaders, DDL generators, data copy) is already driver-agnostic. The sidecar
only has to host a real `DbConnection`; the host's `RemoteDbConnection`
family (`JustyBase.DriverIpc`) re-implements ADO.NET over the wire, so
loaders and the runner work unchanged.

- **Protocol**: `[4-byte LE length][UTF-8 JSON]` frames. Requests carry a
  correlation id; responses match by id. Streaming uses a **pull model**:
  `execute_reader` starts a producer that fills a bounded channel;
  `read_batch` pulls up to 500 rows. Result boundaries travel as `meta`
  frames; `cancel` is fire-and-forget and processed concurrently because
  every request is handled on its own task.
- **Values**: tagged union (`null/bool/i64/u64/f64/dec/str/bytes/dt/dto/
  date/time/ts/guid`), invariant text payloads, `f64` as round-trip text so
  NaN/Infinity survive JSON. Column metadata (name, CLR type full name,
  provider type name, nullability, scale when reported) rides along.
- **Sessions** are host-allocated ids inside **one shared sidecar process
  per engine** (spawned lazily, respawned after a crash; open sessions
  reopen transparently via a generation counter). Transactions and
  `ChangeDatabase` map 1:1. Parameters are input-only in v1.
- **Transports**: stdio for managed mode (host spawns the sidecar, stderr is
  pumped into the host log), TCP listen (`--listen tcp:host:port`) for
  attach mode — the same framing over `NetworkStream`, matching the desktop
  frontend's pre-existing managed/attach RPC-service model.

## Extensions (delivery)

Sidecars are packaged by `eng/package-driver-extensions.ps1` into flat zips
(`JustyBase-MysqlExtension-<version>-<rid>.zip`, ~4 MB for MySQL, ~15 MB for
DuckDB at 0.9.0) containing the exe, native payloads and an `extension.json`
manifest. `DatabaseExtensionService` installs to
`<appData>/extensions/<engine>/`, verifies SHA-256 when the catalog pins one,
and extracts via a temp directory. The catalog
(`DatabaseExtensionCatalog`, in `JustyBase.DriverIpc`) points at GitHub
release assets (`extensions-v0.9.0`); unpublished packages fail soft with a
clear message. Resolution order (desktop): saved RPC-service draft →
`JUSTYBASE_DRIVER_HOST_<ENGINE>` env → installed extension.

## Host integration

- **Desktop (NeoAstra)**: `ExternalDriverService` backs the existing
  Settings → RPC services UI (`list_external_drivers`,
  `save_external_driver_service`, plus `install/remove_external_driver`).
  MySQL (both flavors) and DuckDB (Full; Slim descriptors unchanged for now)
  are created as `RemoteDbConnection`s in `SessionService`; the MySqlConnector
  and DuckDB.NET packages are gone from Core. Parquet reads go through the
  DuckDB sidecar as well.
- **Avalonia**: `MySqlPlugin`, `DuckDBPlugin` and `ExcelPlugin` (workbook
  materialization) create `RemoteDbConnection`s resolved through
  `DriverSidecarLocator` (wired to the installed-extension folder at startup).
  Settings → Database extensions lists the catalog with Install/Remove.
  `MySql.Data` and `DuckDB.NET.Data.Full` references are gone from the plugins,
  so Full installers lose `duckdb.dll` entirely.
- **Guard tests**: driver-host-backed tests soft-skip when no sidecar is
  configured (`JUSTYBASE_DRIVER_HOST_<ENGINE>` env or an installed extension),
  mirroring the existing live-test pattern; with the env set they exercise
  the real protocol end-to-end (desktop suite incl. a live MySQL server).

## Adding a new driver (checklist)

1. Create `JustyBase.<Engine>.DriverHost` (Exe, `PublishAot=true`) whose
   `Program.Main` is `DriverHostProgram.RunAsync(() => new <Provider>Connection(), "<engine>", args)`.
   Add `IL2104;IL3053` NoWarn only if the provider emits trim warnings on the
   paths exercised (see DuckDB sidecar).
2. Add a catalog entry in `DatabaseExtensionCatalog` (id = engine kind,
   description, sidecar base name `justybase-driver-host-<engine>`).
3. Host wiring is usually one factory swap: replace `new <Provider>Connection(cs)`
   with `RemoteDbConnection.Connect("<engine>", cs)` (Avalonia locator) or the
   desktop `ExternalDriverService.GetClient("<engine>")` path. Connection
   strings are built by hand in the host (no provider types).
4. Add the driver to `eng/package-driver-extensions.ps1`, run it, publish the
   zip + `.sha256` sidecar to the `extensions-v<version>` GitHub release, and
   pin `PackageSha256` in the catalog.
5. Gate live tests on sidecar availability (env or installed extension).

## Roadmap

- **Oracle sidecar** — done (`justybase-driver-host-oracle`, package in the
  `v0.9.0` release assets, SHA-256 pinned in the catalog). Host wiring
  (desktop + Avalonia plugins over IPC) is complete and ODP.NET is no longer
  linked into either host. Known limitation: ODP.NET's
  `OracleCommand.InitialLONGFetchSize` setter throws `NullReferenceException`
  under NativeAOT trimming, so the sidecar deliberately does not apply that
  hint and LONG-typed columns (notably `ALL_TAB_COLUMNS.DATA_DEFAULT`) arrive
  empty over IPC; `DBMS_METADATA`-based DDL is unaffected because it reads the
  full object definition. `GetChars` streaming was also verified to return
  empty for these columns under trimming. CLOB/BLOB/RAW values are
  materialized by the sidecar and arrive as strings/byte arrays (protocol also
  carries `BindByName`/`InitialLongFetchSize` command hints and output
  parameters, with `Direction`/`Outs` copied back).
- **Collapse Full/Slim into one variant** per host once Oracle host wiring
  lands: differences today are compile-time flavor flags (desktop DuckDB/Oracle
  descriptors and guards, Avalonia plugin flags, FIM flavor); with drivers
  externalized the flavors converge and the install panel becomes the single
  source of optional engines. Netezza and Db2 stay built-in by design.
- `execute_many` batch RPC for row-by-row copy/import over IPC (v1 sends one
  RPC per row — fine locally, ~0.1 ms/round trip).
- `CommandType.StoredProcedure` in the protocol (output parameters are already
  supported).
- Publish extension packages from CI (the AOT job already publishes all three
  sidecars - MySQL, DuckDB, Oracle - per RID and EOF-smokes them as a compile
  check).

## Security notes

Sidecar executables are code: packages are SHA-256-pinned in the catalog once
published, installed under the user's app-data dir, and spawned only from
explicit resolution (draft command, env override, or installed extension
path). The protocol itself carries connection strings (with passwords) to a
same-user child process over stdio/TcpLoopback — same trust boundary as the
host process holding the credentials. Attach mode should stay on loopback.
