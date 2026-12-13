# Shared Core Status

This document tracks which `JustyBase.Core` / `JustyBase.ImportExport` surfaces are **production** vs **scaffold**.

| Area | Status | Notes |
| --- | --- | --- |
| Risk (`SqlRiskAnalysisService`, `SqlRiskGate`) | **Production** | Consumed by Avalonia RUN/lint and Legacy Application wrapper |
| Import SQL + USING builder | **Production** | Always emits `REMOTESOURCE 'dotnet'` (client-side DATAOBJECT/pipe) |
| Named-pipe import executor | **Production** | Avalonia `NetezzaImportHelper` + Legacy `ImportExportTasks` (`LinesPipeServer` / `FileStreamPipeServer` / `DBReaderStreamPipeServer`) adapt to `NetezzaPipeImportExecutor` |
| Script dialect | **Production (partial)** | Avalonia `AvaloniaScriptDialect`. Legacy `SpecialCommandService` keeps host FS I/O. Pure `__Let` / sleep normalize / `__SessionVar__` expression eval (+ `ISessionVarEvaluator` for `SQL_RESULT`) live in `LegacySqlDirectiveProcessor` |
| CSV export (`CsvExportWriter`) | **Production** | Legacy `TabularTextExporter` + Avalonia uncompressed CSV path |
| Parquet + gzip/zip export | **Production** | `ParquetExportWriter` + `CompressedExportStreams` in ImportExport; Avalonia façade uses them. Excel / LZ4 / Brotli / Zstd remain host-backed |
| Excel export | **Host-backed** | Different Xlsx/Xlsb writers per host |
| Execution runner (`SqlExecutionRunner`) | **Production (both hosts)** | Desktop executes through `RunStreamingAsync` (chunked batches carrying column metadata, Tauri-parity preview/progress preserved). Avalonia: `ColumnProfileService` on the runner; interactive editor statements (grid + non-query) execute through the runner with a session interceptor (special commands, safety gate, variable transform) and a session backend (reconnect-once priming, multi-result batches with field types/scales), feeding the existing reader-based grid loading via `BatchStreamReader`; inline/option-driven exports also execute on runner batches (interceptor unwraps `@expCsv`/`@expXlsx`), with byte-identical equivalence tests against the live reader. The statement backend itself is the shared `DbConnectionStatementBackend` (Core): chunking/metadata/multi-result/reconnect/dispose semantics live there once; Avalonia `RunnerStatementBackend` is a thin subclass pinning options (field types/scales, sequential access), the desktop passes options for the session connection, Abort tracking, wire value conversion (`DbValueConvert`), the Db2/Access non-query path and cancellation translation | |
| Data copy (`JustyBase.Core.DataCopy`) | **Production (both hosts)** | One streaming copy engine: portable CREATE TABLE type mapping, by-name (Avalonia) and explicit-UI (desktop) mapping resolution, per-cell conversions (desktop vocabulary, incl. Oracle boolean), parameter-bound inserts, replace via DELETE-in-transaction (Avalonia) or DROP+recreate (desktop), required/best-effort transaction modes. Hosts keep only connection/session resolution and preview/event shaping; Avalonia `DataCopySqlBuilder` remains as a `DatabaseTypeEnum`-shaped facade over the shared builder | |
| Git service (`SystemGitService`) | **Production (Avalonia + desktop)** | One system-git implementation for both hosts: status (with upstream/ahead/behind), staging, commit/amend/undo/reset/revert, branches, remotes fetch/pull/push, stash, raw diffs/patches, blame/history. Desktop keeps only JSON shaping in its IPC adapter |
| Schema cache | **Production (Avalonia + Legacy)** | `NetezzaSchemaLoader` + `NetezzaSchemaCache` in `JustyBase.Netezza` are the shared catalog-loading SoT. Avalonia `NetezzaBase` plugin feeds its host stores from loader snapshots; Legacy `InitializeConnectionSchemaData` builds `NetezzaTableInfo`/column intervals/lookup/owners from loader snapshots, merges DISTSEQNO/ORGSEQNO from `GetLegacyDistributionColumnsSql`, and optionally feeds `NetezzaSchemaCache`. The retired `NetezzaCatalogSql.Legacy.cs` is deleted; Legacy `DownloadSchemaNetezza` keeps only the databases, descriptions and keys stages (`GetLegacyKeysSql`) |
| Schema context menu SQL templates | **Production (partial)** | Core `SchemaContextMenuCatalog` is shared SQL SoT (`Ids.*`, `Format`). Avalonia/Legacy keep richer UI trees and host-only actions |
| PostgreSQL catalog/DDL (`JustyBase.Postgres`) | **Production (Avalonia + desktop)** | Twin-engine pilot: one catalog SQL (ordinal-compatible with PluginBase `DatabaseService`), loader snapshots, DDL parts generator and monitor queries shared by PostgresPlugin and the web-technology desktop. DuckDB/Db2/Oracle catalogs are not migrated yet |
| MySQL catalog/DDL (`JustyBase.MySql`) | **Production (Avalonia + desktop)** | Same template: information_schema catalog (ordinal-compatible), SHOW CREATE TABLE loader, routine/view definitions. Avalonia plugin DDL (previously a stub comment) and databases listing now delegate to the library |
| DuckDB catalog/DDL (`JustyBase.DuckDb`) | **Production (Avalonia + desktop Full)** | Same template over `duckdb_*()` functions (driver-agnostic loader), server-rendered CREATE TABLE/VIEW/SEQUENCE sql |
| Db2 catalog/DDL (`JustyBase.Db2.Metadata`) | **Production (Avalonia + desktop)** | Same template over SYSCAT (ordinal-compatible with PluginBase), DDL parts generator (ORGANIZE/DISTRIBUTE/PK/FK/checks/indexes/triggers/partitions), monitor SQL. Package/assembly id is `JustyBase.Db2.Metadata` to avoid colliding with the `JustyBase.Db2` driver package |
| Oracle catalog/DDL (`JustyBase.Oracle`) | **Production (Avalonia + desktop Full)** | Same template over ALL_* (ordinal-compatible with PluginBase, incl. 12.2+ IDENTITY variant), DBMS_METADATA DDL loader with spec/body dispatch, partition scripts, tablespaces with fallback, monitor SQL. Explain/session/tuning helpers stay in the Avalonia plugin |
| Engine identity/capabilities (`EngineKind`, `EngineCapabilities`) | **Production (both hosts)** | Shared Core model: desktop descriptors consume `EngineCapabilities` directly (JSON shape unchanged); Avalonia `DatabaseCapabilitiesCatalog` converts presets onto it (`ToEngineCapabilities`) and maps `DatabaseTypeEnum` → `EngineKind`. Distinct from the import-rendering `DatabaseKind` in ImportExport |
| Neutral engine snapshot (`EngineSnapshot`) | **Production (desktop; converters in all engine libraries)** | Every per-engine library converts its typed snapshot via `ToEngineSnapshot()`; the desktop schema browser resolves objects/columns through the neutral model. Typed snapshots remain the loader/cache currency |
| History / snippets / session vars persistence | **Scaffold (deferred)** | In-memory Core API only; hosts keep file/DB persistence |
| Grid `CellStatsCalculator` | **Production (Avalonia + Legacy)** | Typed numeric **selection** stats shown in the window bottom bar (80 ms debounce). Avalonia `ResultGridStatsService` and Legacy `CustomDataGridView` both call the shared calculator. Legacy grid **Summaries** remain a separate column-aggregate feature (whole-column SUM/AVG/COUNT row) |
| Result operations (`ResultOperations`) | **Production (desktop)** | Pure filter/sort/aggregate/distinct/profile/group/pivot/chart computations in Core; desktop `ResultStoreOps` only shapes JSON and pages. Avalonia grid grouping still local |
| `DatabaseTypeChooser` | **Two APIs (documented)** | ImportExport `Infer(names, sampleRows)` is batch-only. Avalonia Common.Tools streaming chooser remains SoT for Excel/CSV UI until parity audit |
| Credentials / DualCredentialStore | **Scaffold (deferred)** | Ports only — does **not** migrate JBAG↔JBCG |
| Multi-DB ports | **Scaffold (deferred)** | Interfaces only |

## Definition of done for a shared surface

1. Logic lives in NetezzaSql packages.
2. Both hosts call it on a production path (or one host + documented deprecation).
3. Local duplicate removed or reduced to a UI adapter.
4. Unit tests cover the contract; import also has live tests when NZ_DEV_* is set.
5. Package is included in CI `dotnet pack`.

## Deferred (do not start without a product decision)

- Core `SchemaCache` as a replacement for host schema repositories
- History / snippets / credential file formats
- Unifying Avalonia streaming `DatabaseTypeChooser` with ImportExport `Infer` without parity tests
