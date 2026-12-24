# API and sessions

[← Back to README](../README.md)

- [Common imports](#common-imports)
- [Choosing an API](#choosing-an-api)
- [Constructors](#constructors)
- [Ownership and lifetime](#ownership-and-lifetime)
- [Offline construction and sequential reuse](#offline-construction-and-sequential-reuse)
- [Concurrency contract](#concurrency-contract)
- [Source map](#source-map)

## Common imports

Common imports for the fragments below:

```csharp
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Daevsoft;
using Daevsoft.Lib;
using Order = Daevsoft.Lib.QueryCommon.Order;
```

For Core, replace `using Daevsoft;` with `using Daevsoft.Core;`. `Provider`, `Str`, `DbUtils`, and `ReaderUtil` stay in `Daevsoft.Lib`. `Order` is nested in `QueryCommon`; use the alias above or `.Asc(...)` / `.Desc(...)` if your application has an `Order` entity.

Except for the complete quick-start and Web API programs, code blocks are fragments or methods to place in your application. They assume the common imports, an appropriately configured `db`, an existing schema, and any DTOs shown or named. NetQL does not provision those tables.

## Choosing an API

| Goal | Synchronous API | Asynchronous API / result |
|---|---|---|
| Build a selection | `Select(table)` or `Select(columns, table)` | Offline construction; columns come **before** table |
| Map every row | `ReadAsList<T>()` → `List<T>` | `ReadAsListAsync<T>(token)` → `Task<List<T>>` |
| Map the first row | `ReadAs<T>()` → `T` | `ReadAsAsync<T>(token)` → `Task<T>` |
| Read first column of first row | `ReadSingle<T>()` → `T` | `ReadSingleAsync<T>(token)` → `Task<T>` |
| Read a flat column | `ReadAsArray<T>()` → `IEnumerable<T>` | No matching async array helper; use `ReadAsync` |
| Process rows incrementally | `Read(callback)` → `int` | `ReadAsync(callback, token)` → `Task<int>` |
| Test whether any row exists | `IsExist()` → `bool` | `IsExistAsync(token)` → `Task<bool>` |
| Execute a nonquery and get affected rows | `ExecuteNonQuery()` → `int` | `ExecuteAsync(token)` → `Task<int>` |
| Retain legacy callback execution | `Execute(Action<dynamic>)` → active transaction or `null` | Prefer `ExecuteAsync` and inspect its count |
| Complete an owned transaction | `Commit()` / `Rollback()` | `CommitAsync(token)` / `RollbackAsync(token)` → `Task` |
| Release the session | `Dispose()` | `DisposeAsync()` → `ValueTask`; use `await using` |
| Preview a read or write | `GenerateQuery()` → SQL text | Pure preview; no async version needed |

No rows means an empty list/array, zero callback visits, `false` for existence, or `default(T)` for first-row/scalar reads (`null` for a class or nullable value). First-row methods do not assert uniqueness. `ReadAsArray<T>()` materializes its results; its `IEnumerable<T>` return type is **not** a streaming contract.

`Insert`, `Update`, and `Delete` return a `SqlModel` with `Execute`, `ExecuteNonQuery`, `ExecuteAsync`, and `GenerateQuery`. Counts are provider-reported affected rows, not generated IDs; DDL, triggers, and matched-versus-changed-row conventions can affect them.

## Constructors

Both entry points expose the same constructor choices:

| Constructor | Use |
|---|---|
| `NetQL(IDbConnection)` | Infer provider from the connection's runtime type name |
| `NetQL(IDbConnection, Provider)` | Select the SQL dialect explicitly; recommended for wrappers/alternative drivers |
| `NetQL(IDbConnection, Provider, bool leaveOpen)` | Explicitly choose connection ownership |
| `NetQL(string connectionString, Provider)` | Instantiate an installed driver through reflection |
| `NetQL(IDbConnection, char quotSql, char bindSymbol = '@')` | Legacy custom quoting; provider inference still matters for paging |

```csharp
// NetQL owns this connection, including its eventual disposal.
using var owned = new NetQL(new SqliteConnection(connectionString), Provider.SQLite);

// The caller owns closing/disposal of this connection.
using var connection = new SqliteConnection(connectionString);
using var borrowed = new NetQL(connection, Provider.SQLite, leaveOpen: true);
```

The second form may open the connection on first execution, but leaves it open afterwards for the owner. Prefer passing a connection when configuring driver-specific settings or avoiding reflection.

Auto-detection recognizes `SqlConnection`, `MySqlConnection`, `NpgsqlConnection`, `OracleConnection`, and `SqliteConnection`. It is name-based, not a general provider-discovery mechanism. For proxies or `System.Data.SQLite.SQLiteConnection`, use `Provider` explicitly.

## Ownership and lifetime

| Mode | Between commands | On disposal |
|---|---|---|
| Default owned connection, no transaction | Open on execution; close after each command | Dispose connection |
| Owned connection with `IsKeepAlive(true)` | Keep open | Still dispose connection |
| Owned transaction | Keep connection/transaction for sequential commands | Roll back unfinished owned transaction; dispose owned connection |
| `leaveOpen: true` | Do not automatically close connection | Leave connection to caller; still finish any NetQL-owned transaction |
| Attached caller transaction | Borrow transaction **and** connection | Do not commit, roll back, or dispose caller transaction/connection |
| Query clone | Borrow parent connection for construction only | Does not close/dispose parent connection |

`IsKeepAlive(bool)` returns `void`, so call it separately. It controls connection lifetime, **not** transaction atomicity. Driver connection pooling is a separate facility; keeping every session open indefinitely is not a pooling strategy.

`Close()` clears pending statement state, rolls back an unfinished **owned** transaction, and closes an owned connection unless keep-alive is enabled. It is not a commit operation. The legacy `Close(true)` explicitly forces connection closure, even for a borrowed connection; **do not use it on `leaveOpen` or external-transaction sessions**. Normal `using` / `await using` is preferable to forced closure.

Attaching an external transaction transfers connection-lifetime responsibility to its caller. After the caller completes that transaction, dispose the wrapper and create a fresh one rather than executing with a completed attachment.

## Offline construction and sequential reuse

- `Query()` and `Select()` do not open the connection or begin a transaction. `Query()` replaces the previous base SQL, clauses, and pending parameters; `Select()` starts a new query through the same path.
- `GenerateQuery()` on either a read or write builder is repeatable, performs no database I/O, and does not mutate the parameter collection. Custom-bind delegates should themselves be pure.
- Execution uses the **fully generated SQL**, including filters, joins, groups, ordering, paging, and subqueries. Reads and writes enlist in the active transaction.
- After an operation completes or fails, readers/commands are disposed and statement state is cleared, including grouping and parameters. Connection/transaction ownership, keep-alive, and command timeout are session settings, not per-query clauses.
- Start the next sequential operation with `Query`, `Select`, or a new write builder. Two variables pointing to one `DbUtils` are not two independent queries. Do not interleave unfinished reads and writes.
- A `SqlModel` write is **single-use**. Create a new builder for each execution, including a deliberate retry after failure. Repeated SQL previews do not consume it.
- `Clone()` creates an empty, borrowed **query-only** builder for nested composition, not an executable session or a snapshot of the parent query. Build/return it from `Wrap` or subquery callbacks; never execute it independently.

```csharp
var query = db.Select("hotels").Where("city", "London");
string firstPreview = query.GenerateQuery();
string secondPreview = query.GenerateQuery(); // same SQL; no new parameters
var london = query.ReadAsList<Hotel>();      // executes that composed query

// Fresh statement, no inherited city filter or grouping.
var paris = db.Select("hotels").Where("city", "Paris").ReadAsList<Hotel>();

// Query replaces pending parameters too: always add them after Query.
long count = db.Query("SELECT COUNT(*) FROM hotels WHERE city = @city")
    .AddParameter("city", "London", DbType.String)
    .ReadSingle<long>();
```

## Concurrency contract

**One instance per sequential unit of work. Not a singleton. Not thread-safe for parallel query construction.** An operation gate rejects overlapping execution and session mutation while a read/async operation is running; it does not turn mutable builders into a concurrent collection or queue.

Await each operation before starting the next, disposing, or completing its transaction. Do not mutate a write builder while it executes. Do not use `Task.WhenAll` with one session, run a nested command on it from a reader callback, or use clones to evade this rule. Independent concurrent work needs separate sessions/connections. A scoped DI registration still requires sequential use within that scope.

## Source map

Implementation references: [main entry point](../netQL/NetQL.cs), [Core entry point](../NetQL.Core/NetQL.cs), [sessions/query builder](../netQL/Lib/DbUtils.cs), [async execution](../netQL/Lib/DbUtils.Async.cs), [write builder](../netQL/Lib/SqlModel.cs), [native bulk copy](../netQL/Lib/BulkCopy.cs), [bulk-copy session API](../netQL/Lib/DbUtils.BulkCopy.cs), [quoting/types](../netQL/Lib/QueryCommon.cs), and [reader mapping](../netQL/Lib/ReaderUtil.cs).
