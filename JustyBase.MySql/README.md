# JustyBase.MySql

UI-agnostic MySQL metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack. Shared by the Avalonia host (MySqlPlugin) and
the web-technology desktop host, so catalog SQL and DDL rendering exist in
exactly one place.

## Components

- `Catalog/MySqlCatalogSql` - reusable `information_schema` statements: databases/
  schemas (MySQL schemas are databases), objects (tables/views/routines/indexes/
  triggers), columns, foreign keys, procedures, view definitions and
  `SHOW CREATE TABLE`. `ObjectsSql`/`ColumnsSql` keep the column order the Avalonia
  `DatabaseService` base reads by ordinal (with extra loader columns appended).
- `Schema/MySqlSchemaLoader` - reads the catalog over any ADO.NET `DbConnection`
  (MySqlConnector, MySql.Data, ODBC, test doubles) and produces host-neutral
  `MySqlSchemaSnapshot` values; also loads `SHOW CREATE TABLE` output and
  view/routine definitions.
- `Schema/MySqlSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/MySqlSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider` so completion and semantic validation can resolve
  `schema.table`-style names.
- `Ddl/MySqlDdlGenerator` - backtick quoting and view DDL assembly (table DDL is
  rendered by the server via `SHOW CREATE TABLE`, see the loader).
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseMySql()`.

## Usage

```csharp
using JustyBase.MySql.Schema;
using MySqlConnector;

await using var connection = new MySqlConnection("Server=...;Database=app;...");
await connection.OpenAsync();

var snapshot = await MySqlSchemaLoader.LoadCatalogAsync(connection, "app");
var createTable = await MySqlSchemaLoader.LoadCreateTableSqlAsync(connection, "app", "orders");
```
