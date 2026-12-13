# JustyBase.DriverIpc

Out-of-process database driver hosting for NativeAOT hosts.

A host application cannot load managed assemblies at runtime when it is
published with NativeAOT, and linking every database driver (some of them
heavy or carrying large native libraries, e.g. DuckDB) into the host makes
the installer grow with engines most users never open. This library solves
both problems the .NET way that stays AOT-compatible: **each heavy driver
runs in its own NativeAOT sidecar executable** (`justybase-driver-host-*`)
and the host talks to it over a small framed JSON protocol on stdio
(managed mode) or TCP (attach mode).

- Host side: `RemoteDbConnection` and friends implement the ADO.NET surface
  (`DbConnection`, `DbCommand`, `DbDataReader`, parameters, transactions)
  over IPC, so the shared execution backend, schema loaders and data-copy
  engines work unchanged.
- Sidecar side: `DriverHostRunner` hosts any `Func<DbConnection>` factory;
  `DriverHostProgram.RunAsync` gives a three-line `Program.Main` per driver
  (stdio by default, `--listen tcp:host:port` for attach mode).
- Extensions: `DatabaseExtensionCatalog` + `DatabaseExtensionService`
  resolve, download (SHA-256 verified), install and remove sidecar packages
  under `<appData>/extensions/<engine>/`. Heavy drivers are delivered on
  demand instead of being baked into the installer (DBeaver-style).

See `docs/driver-extensions.md` in the repository root for the full design,
protocol specification and the roadmap to a single Slim variant.
