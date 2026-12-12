# JustyBase.Access

UI-agnostic Microsoft Access metadata, parser schema, and DDL integration components for
the JustyBase SQL tooling stack.

## Components

- `Schema/AccessSchemaLoader` - reads the ADO.NET `GetSchema` collections
  (`Tables`, `Columns`, `PrimaryKeys`, `Views`) of any Access provider
  (UCanAccess, OleDb/Jet, test doubles) and produces host-neutral
  `AccessSchemaSnapshot` values.
- `Schema/AccessSchemaCache` - per-connection/per-database snapshot cache with
  TTL freshness and a monotonic generation counter. The single synthetic
  `MAIN` schema mirrors the host schema trees.
- `Schema/AccessSchemaProviderAdapter` - loads snapshots into the parser's
  `InMemorySchemaProvider` so completion and semantic validation can resolve
  table names.
- `Ddl/AccessDdlGenerator` - `CREATE TABLE` generation from a snapshot
  (bracket-quoted identifiers, `NOT NULL`, table-level `PRIMARY KEY`).
- `DependencyInjection/ServiceCollectionExtensions` - `AddJustyBaseAccess()`.

## Usage

```csharp
using JustyBase.Access.Schema;
using UCanAccess;

await using var connection = new UCanAccessConnection("Data Source=C:\\data\\app.accdb");
await connection.OpenAsync();

var snapshot = await AccessSchemaLoader.LoadCatalogAsync(connection, @"C:\data\app.accdb");
var ddl = AccessDdlGenerator.CreateTable(snapshot.Tables[0]);
```
