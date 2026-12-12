# JustyBase.DuckDb

UI-agnostic DuckDB metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack. Shared by the Avalonia host (DuckDBPlugin) and
the web-technology desktop host (Full build), so catalog SQL and DDL rendering
exist in exactly one place. The library is driver-agnostic (any ADO.NET
`DbConnection`, e.g. DuckDB.NET.Data) — it does not reference a driver itself.

## Components

- `Catalog/DuckDbCatalogSql` - reusable `duckdb_*()` statements: current database,
  schemas, objects (tables/views/sequences), columns, views, and server-rendered
  `CREATE TABLE`/`CREATE VIEW`/`CREATE SEQUENCE` statements from the `sql` columns.
  `ObjectsSql`/`ColumnsSql` keep the column order the Avalonia `DatabaseService`
  base reads by ordinal (with extra loader columns appended).
- `Schema/DuckDbSchemaLoader` - reads the catalog over any ADO.NET `DbConnection`
  and produces host-neutral `DuckDbSchemaSnapshot` values; also loads
  server-rendered DDL statements.
- `Schema/DuckDbSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/DuckDbSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider`.
- `Ddl/DuckDbDdlGenerator` - double-quote identifier quoting and statement
  normalization (table/view/sequence DDL is rendered by the server).
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseDuckDb()`.

## Usage

```csharp
using JustyBase.DuckDb.Schema;
using DuckDB.NET.Data;

await using var connection = new DuckDBConnection("Data Source=app.db");
await connection.OpenAsync();

var snapshot = await DuckDbSchemaLoader.LoadCatalogAsync(connection, "app");
var createTable = await DuckDbSchemaLoader.LoadCreateTableSqlAsync(connection, "main", "orders");
```
