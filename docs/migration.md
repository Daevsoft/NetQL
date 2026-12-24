# Migration notes

[← Back to README](../README.md)

Intentional changes from older repository behavior:

| Older behavior or workaround | Current contract / action |
|---|---|
| Fluent read filters/joins/order/paging could be ignored | Reads execute full generated SQL; remove raw-SQL workarounds that existed solely for that defect, retaining application authorization predicates |
| `Select`/`Query` opened connections; preview queued parameters | Construction is offline; preview is pure/repeatable and can precede execution on the same builder |
| Pending GROUP BY/parameters could survive reuse | Operations clear statement state; `Query`/`Select` replace pending clauses/parameters |
| Code expected an automatic transaction per command | Default is no implicit transaction; explicitly call `Transaction` for atomic multi-command work |
| Rollback left owned transaction state behind | Owned completion disposes/clears transaction mode; begin a new transaction explicitly for the next unit |
| Caller transaction could be completed by NetQL | External ownership is enforced; owner commits/rolls back directly and owns the connection lifetime |
| Connection ownership was implicit everywhere | Default still owns; opt into borrowing with `leaveOpen: true`; use normal disposal, not forced close |
| `!!`/`Str.Raw` in a value was treated as SQL | All ordinary string values are literal; move intentional expressions to `AddRawValue` / `SetRawValue` / `WhereRaw` |
| Empty list paths produced inconsistent SQL/boolean operators | Empty IN is false, empty NOT IN is true, preserving AND/OR; review optional-filter logic |
| Invalid numeric limits removed limits or clamped offsets | Nonpositive lengths and negative offsets throw; SQL Server also requires explicit builder ordering |
| Reusing an executed write builder was possible | Writes are single-use; create another `SqlModel` for another write |
| Affected rows required a dynamic callback | Prefer `ExecuteNonQuery` / `ExecuteAsync`; legacy `Execute` still returns transaction/null |
| Core lacked read `Wrap` / some constructors | Both variants now expose grouping and the same constructor choices, including connection-string construction |
| Async required application-side wrappers | Native provider async APIs and cancellation are available; do not use `Task.Run` wrappers |
| Large Oracle `IN` lists failed with ORA-01795 | Lists above 1000 expressions are rendered as parenthesized chunks automatically; generated SQL shape changes only above that threshold |
| Oversized SQL Server bulk inserts failed inside the provider | Batches above 1000 rows or 2098 parameters are rejected with an actionable message before execution; pass a `chunkSize` to `Bulk` or use `BulkCopy` to split them |
| `ReadAs<T>` used reflection per column per row | Mapping factories/setters are compiled once per type and cached; structs fall back to boxed reflection but remain supported |
| Bulk loading meant hand-written `Chunk` loops or provider-specific code | `Bulk(rows, chunkSize)` chunks transactional SQL automatically; `BulkCopy`/`BulkCopyAsync` use the driver's native loader where available |
| A caught failure inside `Transaction()` let later writes autocommit and `Commit()` succeed | Writes and `Commit()` throw until `Rollback()` or a new `Transaction()`; plain `SELECT` reads stay available |
| `WhereRaw("a OR b")` could widen the preceding filters | The whole predicate is parenthesized; remove trailing clauses such as `ORDER BY` from raw predicates |
| Null list on `Update`/`Delete` meant "empty", and `Where(new { })` meant "no filter" | Both throw; decide explicitly what a missing filter means |
| Any string was accepted as an operator | Only the documented operator grammar is accepted; use `WhereRaw` for the rest |
| `Select("COALESCE(a,b), c", …)` / `OrderBy` split inside function arguments | Only top-level commas separate columns |
| Bulk-copy driver errors arrived as `TargetInvocationException`; `BulkCopyAsync` failed on Npgsql | Driver exceptions surface unchanged; `Task` and `ValueTask` driver APIs are both awaited |

Review behavior changes in an isolated database before deployment, especially raw expressions, transaction ownership, filters, and persisted writes. Regression coverage is not proof that every existing application's SQL is portable or error-free.
