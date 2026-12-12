# JustyBase.Postgres

UI-agnostic PostgreSQL metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack. Shared by the Avalonia host (PostgresPlugin) and
the web-technology desktop host, so catalog SQL, DDL rendering and monitor queries
exist in exactly one place.

## Components

- `Catalog/PostgresCatalogSql` - reusable `pg_catalog` / `information_schema`
  statements: databases, schemas, objects (tables/views/routines/sequences/indexes/
  triggers/partitions/enum types/extensions), columns, foreign keys, constraints,
  triggers, indexes, partitions, procedures/functions, views, monitor queries.
  `ObjectsSql`/`ColumnsSql` keep the column order the Avalonia `DatabaseService`
  base reads by ordinal (with extra loader columns appended).
- `Schema/PostgresSchemaLoader` - reads the catalog over any ADO.NET `DbConnection`
  (Npgsql, ODBC, test doubles) and produces host-neutral `PostgresSchemaSnapshot`
  values; also loads full table DDL parts (columns + constraints + indexes +
  triggers + partition clause/children) and view/routine definitions.
- `Schema/PostgresSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/PostgresSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider` so completion and semantic validation can resolve
  `schema.table`-style names.
- `Ddl/PostgresDdlGenerator` - `CREATE TABLE` generation from DDL parts or a
  snapshot (quoted identifiers, COLLATE/DEFAULT/NOT NULL, constraints,
  index/trigger statements, `PARTITION BY`, maintenance pack).
- `Diagnostics/PostgresErrorLocator` - maps PostgreSQL error messages
  (`relation "x" does not exist`, `column "x" does not exist`, ...) to the token
  to highlight.
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBasePostgres()`.

## Usage

```csharp
using JustyBase.Postgres.Ddl;
using JustyBase.Postgres.Schema;
using Npgsql;

await using var connection = new NpgsqlConnection("Host=...;Database=app;...");
await connection.OpenAsync();

var snapshot = await PostgresSchemaLoader.LoadCatalogAsync(connection, "app");
var parts = await PostgresSchemaLoader.LoadTableDdlPartsAsync(connection, "public", "orders");
var ddl = PostgresDdlGenerator.CreateTable(parts);
```
