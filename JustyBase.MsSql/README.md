# JustyBase.MsSql

UI-agnostic SQL Server metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack.

## Components

- `Catalog/MsSqlCatalogSql` - reusable `sys.*` catalog statements (databases,
  schemas, objects, columns, foreign keys, view/routine definitions).
- `Schema/MsSqlSchemaLoader` - reads `sys.databases`, `sys.objects`,
  `sys.columns` and `sys.indexes` over any ADO.NET `DbConnection`
  (Microsoft.Data.SqlClient, ODBC, test doubles) and produces host-neutral
  `MsSqlSchemaSnapshot` values.
- `Schema/MsSqlSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter.
- `Schema/MsSqlSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider` so completion and semantic validation can resolve
  `schema.table`-style names.
- `Ddl/MsSqlDdlGenerator` - `CREATE TABLE` generation from a snapshot
  (bracket-quoted identifiers, `IDENTITY(seed, increment)`, table-level
  `PRIMARY KEY`, `NOT NULL` and `DEFAULT` clauses).
- `Diagnostics/MsSqlErrorLocator` - maps SQL Server error messages
  (`Invalid object name 'x'`, `Invalid column name 'x'`) to the token to highlight.
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseMsSql()`.

## Usage

```csharp
using JustyBase.MsSql.Schema;
using Microsoft.Data.SqlClient;

await using var connection = new SqlConnection("Server=host,1433;Database=master;...");
await connection.OpenAsync();

var snapshot = await MsSqlSchemaLoader.LoadCatalogAsync(connection, "master");
var ddl = MsSqlDdlGenerator.CreateTable(snapshot.Tables[0]);
```
