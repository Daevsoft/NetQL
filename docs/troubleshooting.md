# Troubleshooting

[← Back to README](../README.md)

Preview with `query.GenerateQuery()` or `write.GenerateQuery()` before execution. Preview returns SQL text, not parameter values or a query plan. `GenerateWhere(ignoreKeyword: true)` returns only conditions, not an executable statement. Use driver instrumentation to inspect **executed** SQL, parameter names/types, timing, and plans; redact values and connection strings.

| Symptom | Check |
|---|---|
| `The transaction was rolled back because an earlier statement failed` | An error inside the transaction was caught and the code carried on. Call `Rollback()`, then retry the whole unit of work or rethrow |
| `Unsupported comparison operator` | Use an operator from the [supported list](queries.md#trusted-expressions-and-custom-binds), or `WhereRaw` for trusted SQL |
| `A filter object needs at least one property` | `Where(new { })` is rejected; decide explicitly what "no filter" means |
| `Object must implement IConvertible` | A `uuid`, `date` or `time` column is mapped to `string`; use `Guid`, `DateOnly` or `TimeOnly`, or cast in SQL |
| `Cannot write DateTime with Kind=…` (Npgsql) | See [PostgreSQL notes](providers.md#postgresql-notes) |
| `Provider`, `Str`, or `Order` unresolved | Import `Daevsoft.Lib`; alias `QueryCommon.Order` |
| Duplicate/ambiguous library types | Reference only one variant |
| Unsupported provider or reflection driver load failure | Pass an explicit provider/connection; install the matching driver assembly in the host |
| Missing SQLite in-memory table on the next command | Default command completion closed the connection; use owned keep-alive for that database's intended lifetime |
| Unexpected result rows | Inspect full executed SQL, OR grouping, tenant predicates, null semantics, and join cardinality |
| Parameters missing after a new query | `Query`/`Select` replace prior parameters; add raw parameters afterwards |
| Duplicate parameter error | Make manually named parameters unique across nested queries; do not guess generated names |
| `!!NOW()` stored as text | Intentional literal-value behavior; use an explicit raw-value API for trusted SQL |
| Null assignment will not compile | Supply `SetValue<string>` or an explicit `DbType` overload |
| Missing/default mapped properties or conversion error | Check selected aliases, `[Column]`, writable properties, actual driver values, and nullable types |
| SQL Server paging rejected | Add explicit builder ordering with a stable key, or write complete native paging SQL |
| Bulk rejected or exceeds provider limits | Check nonempty compatible row shapes, explicit-vs-bulk mixing, generated columns, and chunk size; SQL Server rejects >1000 rows or >2098 parameters with an explicit message |
| Oracle rejects a long `IN` list | NetQL chunks >1000 expressions automatically; if the error persists, check the total bind count and split the query |
| “Operation is already running” / session cannot be modified | Await prior work; no parallel calls, callback re-entry, or concurrent disposal on one session |
| Clone cannot execute | Clones are for composition only; create a separate connection/session |
| Write cannot execute again | Create a new write builder; establish idempotency before retrying |
| Caller-owned transaction completion rejected | Complete the original transaction directly, not through NetQL |
| Transaction completed or connection closed | Check ownership and disposal order; do not reuse a wrapper attached to a completed external transaction |
| Async not supported or unexpectedly synchronous | Use a `DbConnection`/`DbCommand` provider; actual async I/O depends on its implementation |
| Exception after an autocommit write | The write may have persisted before callback/cleanup failed; reconcile rather than blindly retry |

When reporting an issue, include variant, consumer target, driver/server versions, a minimal schema/query, expected and actual behavior, and redacted SQL/parameter **names and types**. Never include credentials, tokens, production dumps, or sensitive values.

## Limitations

NetQL deliberately leaves these responsibilities to the application/provider:

- No change tracking, relationship/lazy loading, migrations, schema validation, or automatic global tenant/soft-delete filters.
- No universal date/string/JSON function layer, upsert syntax, or generated-ID mechanism.
- Bulk paths are bounded by their documented limits: `Bulk(rows, chunkSize)` is still parameterized SQL (chunks are capped to the provider parameter ceiling automatically), and native `BulkCopy` adapters are reflective—driver-specific behavior, triggers, and identity handling remain the application's responsibility.
- No dedicated fluent HAVING/UNION/CTE/table-hint API; use complete parameterized SQL or direct ADO.NET as appropriate.
- No automatic retries, distributed atomicity, savepoint/nested-transaction abstraction, or general parallel-session safety.
- No guarantee that a cancellation means “nothing was written,” that rollback can undo external effects, or that an unsupported driver becomes compatible through a provider enum.
- No claim that every provider/version is live-tested, every query optimized, or every workload bug-free.

## Deployment checklist

1. Plan the EOL-framework migration and pin compatible driver/runtime versions.
2. Test actual provider SQL, type/null mapping, affected counts, transactions, cancellation, and cleanup against disposable fixtures.
3. Enforce allowlisted SQL structure, authorization predicates, constraints, least privilege, and secret-safe logs.
4. Use bounded projections/pages/batches and suitable indexes; measure plans, latency, allocations, lock duration, and connection-pool behavior.
5. Define transaction ownership, commit-outcome reconciliation, and write idempotency before adding retries or background parallelism.
