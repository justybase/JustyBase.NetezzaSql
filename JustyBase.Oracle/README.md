# JustyBase.Oracle

UI-agnostic Oracle metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack. Shared by the Avalonia host (OraclePlugin) and
the web-technology desktop host (Full build), so catalog SQL, `DBMS_METADATA`
DDL rendering and monitor queries exist in exactly one place. The library is
driver-agnostic (any ADO.NET `DbConnection`, e.g. Oracle.ManagedDataAccess or
test doubles) — it does not reference a driver itself.

## Components

- `Catalog/OracleCatalogSql` - reusable `ALL_*` statements: schemas, objects
  (ALL_OBJECTS with comments, partitions/subpartitions), columns (full type
  spelling; optional 12.2+ IDENTITY suffix), procedures (DBMS_METADATA for owned
  units), views, synonyms, foreign keys, tablespaces, object-type dispatch,
  partition lookups and session-monitor queries. `ObjectsSql`/`ColumnsSql` keep
  the column order the Avalonia `DatabaseService` base reads by ordinal (with
  extra loader columns appended).
- `Schema/OracleSchemaLoader` - reads the catalog over any ADO.NET `DbConnection`
  and produces host-neutral `OracleSchemaSnapshot` values; also loads
  server-rendered DDL (`DBMS_METADATA.GET_DDL` with pretty-printing transform
  parameters, plus spec/body dispatch), view definitions, partition scripts
  metadata and tablespaces (with the user-tablespace fallback).
- `Schema/OracleSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/OracleSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider`.
- `Ddl/OracleDdlGenerator` - quoting (uppercase plain identifiers stay bare),
  statement normalization and partition ADD/MODIFY script rendering.
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseOracle()`.

## Usage

```csharp
using JustyBase.Oracle.Schema;
using Oracle.ManagedDataAccess.Client;

await using var connection = new OracleConnection("Data Source=host:1521/service;User Id=app;Password=...");
await connection.OpenAsync();

var snapshot = await OracleSchemaLoader.LoadCatalogAsync(connection, "FREEPDB1");
var ddl = await OracleSchemaLoader.LoadDdlAsync(connection, "APP", "ORDERS", "TABLE");
```
