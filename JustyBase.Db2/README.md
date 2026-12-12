# JustyBase.Db2

UI-agnostic Db2 LUW metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack. Shared by the Avalonia host (DB2Plugin) and the
web-technology desktop host, so catalog SQL, DDL rendering and monitor queries
exist in exactly one place. The library is driver-agnostic (any ADO.NET
`DbConnection`, e.g. the IBM-compatible managed driver or test doubles) — it does
not reference a driver itself.

## Components

- `Catalog/Db2CatalogSql` - reusable `SYSCAT` statements: schemas, objects
  (tables/views/routines/sequences/indexes/triggers/partitions), columns,
  procedures, views, synonyms (aliases/nicknames), tablespaces, constraints,
  checks, indexes, triggers, partitions, alias targets, relations and the
  session-monitor query. `ObjectsSql`/`ColumnsSql` keep the ordinal layout the
  Avalonia `DatabaseService` base reads (with extra loader columns appended).
- `Schema/Db2SchemaLoader` - reads the catalog over any ADO.NET `DbConnection`
  and produces host-neutral `Db2SchemaSnapshot` values; also loads full table
  DDL parts (columns, PK/FK/checks, indexes, triggers, distribution and range
  partitions), view/routine definitions, index/trigger/partition details and
  alias targets.
- `Schema/Db2SchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/Db2SchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider`.
- `Ddl/Db2DdlGenerator` - faithful `CREATE TABLE` rendering (ORGANIZE BY,
  DISTRIBUTE BY, COMPRESS, range partitions, PK/FK/check ALTERs, comments,
  indexes, triggers) plus index/trigger/partition/comment helpers and Db2-style
  quoting (unquoted when the name is a plain uppercase identifier).
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseDb2()`.

## Usage

```csharp
using JustyBase.Db2.Ddl;
using JustyBase.Db2.Schema;

var snapshot = await Db2SchemaLoader.LoadCatalogAsync(connection, "TESTDB");
var parts = await Db2SchemaLoader.LoadTableDdlPartsAsync(connection, "APP", "ORDERS", "TESTDB");
var ddl = Db2DdlGenerator.CreateTable(parts);
```
