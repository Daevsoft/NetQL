# Testing

[← Back to README](../README.md)

## Safe regression suite

[`NetQL.RegressionTests/NetQL.RegressionTests.csproj`](../NetQL.RegressionTests/NetQL.RegressionTests.csproj) targets .NET 8 and selects **one** library variant. It links only selected database-independent regression files from `TestDemo`, includes its own regression tests, and does **not** load the business `appsettings` files.

From the repository root:

```bash
dotnet test NetQL.RegressionTests/NetQL.RegressionTests.csproj
dotnet test NetQL.RegressionTests/NetQL.RegressionTests.csproj -p:NetQLVariant=Core
```

The suite covers session/statement cleanup, generated/executed SQL, literal/raw values, nulls, list predicates, write validation, compiled POCO mapping (including structs and init-only properties), chunked bulk writes (atomic, per-chunk, and caller-transaction modes), bulk copy orchestration (adapter seam, fallback, rollback, provider batch caps), ownership, async/cancellation, and provider formatting. Actual database execution is tested with **SQLite**; native bulk-copy adapters for the other providers are exercised only through fakes and SQL-generation assertions, **not verified live integration** by this suite. The PostgreSQL adapter (sync and async) was additionally checked by hand against PostgreSQL 17 with Npgsql 10.0.1. Run deployment-specific integration tests against your actual server/driver versions.

For library-only builds without database execution:

```bash
dotnet build netQL/NetQL.csproj
dotnet build NetQL.Core/NetQL.Core.csproj
```

Inspect warnings as well as errors; legacy-target and nullable warnings are not a supported-runtime upgrade. Keep shared changes synchronized and validate both variants separately.

## Legacy business-database tests: do not run casually

**`TestDemo` is not the safe regression entry point.** Its integration tests mutate seeded business tables and are not universally isolated or rolled back. Do not run an unqualified solution-wide `dotnet test`, the entire `TestDemo` project, or an arbitrary selected integration test against a production/shared business database.

For deliberately running a reviewed legacy integration test:

1. Inspect the test, mutations, expected schema, seed data, and cleanup first. Provision a disposable database with fixtures; an empty database is insufficient.
2. `TestDemo/Infrastructure/TestConfiguration.cs` loads required `appsettings.json`, optional `appsettings.Testing.json`, then environment variables. `ConnectionStrings__Default` overrides the connection string, but does not remove the requirement for the baseline JSON file.
3. Keep settings/credentials local or in the test secret store. Confirm the resolved destination before any execution; use a restricted test account.
4. Select only the intended tests and restore/reseed fixtures afterwards. Do not assume parallel tests sharing those fixtures are safe.

The isolated regression project avoids this configuration and business-data dependency entirely.
