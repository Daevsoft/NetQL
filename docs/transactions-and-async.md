# Transactions and async

[← Back to README](../README.md)

- [Owned transactions](#owned-transactions)
- [Caller-owned transactions](#caller-owned-transactions)
- [Async, cancellation, and timeouts](#async-cancellation-and-timeouts)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

## Owned transactions

There is **no implicit transaction** by default. `Transaction()` or `Transaction(System.Data.IsolationLevel)` configures an owned transaction; connection opening and transaction begin are deferred until the first execution. Building or previewing a query does not begin it. Both reads and writes use it.

```csharp
public static async Task RenameHotelWithAuditAsync(
    NetQL db, int id, string expectedName, string newName,
    CancellationToken cancellationToken)
{
    if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
    if (string.IsNullOrWhiteSpace(newName))
        throw new ArgumentException("A name is required.", nameof(newName));

    db.Transaction(); // or Transaction(System.Data.IsolationLevel.Serializable)
    try
    {
        int changed = await db.Update("hotels")
            .SetValue("name", newName)
            .Where("id", id)
            .Where("name", expectedName)
            .ExecuteAsync(cancellationToken);
        if (changed != 1)
            throw new DBConcurrencyException("Hotel was missing or changed.");

        await db.Insert("audit_log")
            .AddValue("action", "HOTEL_RENAMED")
            .AddValue("record_id", id)
            .AddValue("occurred_at", DateTime.UtcNow, DbType.DateTime)
            .ExecuteAsync(cancellationToken);

        await db.CommitAsync(cancellationToken);
    }
    catch (Exception error)
    {
        // The failing command may already have rolled back the owned transaction.
        // Application-level guard failures still need rollback. Cleanup must not
        // inherit an already-canceled request token or hide the original error.
        try { await db.RollbackAsync(CancellationToken.None); }
        catch (Exception cleanup) { error.Data["RollbackError"] = cleanup; }
        throw;
    }
}
```

This assumes `audit_log(action, record_id, occurred_at)` with any other required columns defaulted by the schema. The rename and audit insert commit together; no audit row means no committed rename if execution fails before successful commit. The helper expects no already-configured transaction.

| Action | Owned transaction behavior |
|---|---|
| `Transaction()` | Enable deferred begin, using provider-default isolation |
| `Transaction(isolationLevel)` | Enable deferred begin with requested isolation; provider must support it |
| Successful command | Keep transaction active for the next sequential command |
| Command/reader/callback/bulk-copy failure or cancellation | Attempt rollback of the owned transaction; preserve the original operation error. Until `Rollback()` or a new `Transaction()`, `Commit()` and every statement that is not a plain `SELECT` throw `InvalidOperationException` |
| `Commit()` / `CommitAsync()` | Complete/dispose owned transaction and reset transaction mode |
| `Rollback()` / `RollbackAsync()` | Roll back/dispose owned transaction and reset transaction mode |
| Completion with no active transaction | Clear the pending mode; no database transaction to complete |
| Disposal / `Close()` with unfinished owned transaction | Roll back rather than commit |

Rollback after an operation already rolled back is safe, and it is how you acknowledge the failure: catching an error and simply continuing would otherwise autocommit the second half of a unit of work whose first half is gone. Completion closes an owned connection unless keep-alive is enabled. `Commit(false)` is a legacy conditional no-op in transaction mode; use the default `Commit()` for an actual completion. Changing transaction mode while a transaction is active is rejected. Nested transactions/savepoints are not a fluent feature.

Atomicity only covers commands enlisted in that database transaction. Email, HTTP calls, file writes, and another independent connection are not automatically included. A network failure or cancellation during commit can leave the outcome **unknown** to the application; reconcile by a durable business/idempotency key rather than assuming nothing committed.

## Caller-owned transactions

Attach a transaction from the **same already-open connection**. NetQL borrows it and the connection. The owner must complete it directly; NetQL `Commit` / `Rollback` (including async completion) refuse to complete an external transaction. Failure handling never automatically rolls it back.

```csharp
using var connection = new SqliteConnection(connectionString);
connection.Open();
using var transaction = connection.BeginTransaction();
using var db = new NetQL(connection, Provider.SQLite, leaveOpen: true);
db.Transaction(transaction);

try
{
    db.Update("hotels").SetValue("name", "Renamed")
        .Where("id", hotelId).ExecuteNonQuery();

    // Other commands using this same connection must also enlist in transaction.
    transaction.Commit(); // owner, not db.Commit()
}
catch
{
    transaction.Rollback(); // owner decides; NetQL does not do this for you
    throw;
}
```

The owner must also handle rollback/commit cleanup failures and ambiguous commit outcomes. On an execution failure, an external transaction may be unusable depending on the database; the owner decides rollback/recovery. Never let two components independently own transaction completion. Use `DbConnection` / `DbTransaction` implementations for async work.

## Async, cancellation, and timeouts

NetQL calls the provider's `DbConnection`, `DbCommand`, `DbDataReader`, and `DbTransaction` async APIs. It does **not** wrap synchronous queries in `Task.Run`. Async execution requires a `DbConnection` whose commands are `DbCommand`; a provider exposing only `IDbConnection`/`IDbCommand` is suitable only for synchronous execution. Attached async transactions must be `DbTransaction` instances.

Actual asynchronous I/O, cancellation responsiveness, and transaction support are driver-dependent. In particular, SQLite ADO.NET providers can implement async operations synchronously. Do not claim latency/scalability improvements without measuring the deployed driver/workload.

```csharp
db.CommandTimeout(30); // command timeout in seconds, retained for this session
using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
deadline.CancelAfter(TimeSpan.FromSeconds(10));

var hotels = await db.Select("hotels")
    .Where("city", "London")
    .Asc("id").Limit(100)
    .ReadAsListAsync<Hotel>(deadline.Token);
```

Negative timeout values throw; zero uses the provider's zero-timeout convention (commonly unlimited). If unset, the driver's default applies. Command timeout is not a connection-open timeout or a deadline for application callback work; configure the driver connection timeout and pass cancellation through callbacks too.

Important operational rules:

- Pass request/shutdown tokens through every terminal async call, not only the first query. Await cleanup before reusing/disposing the session.
- Do not use `.Result`, `.Wait()`, `async void` reader callbacks, or `Task.Run` as an async substitute.
- Prefer `ReadAsync` for an async callback: `Read(Action<...>)` cannot await an async lambda.
- Pre-cancellation avoids command execution. Cancellation during execution is cooperative and does not guarantee that an autocommit write did not persist.
- Errors/cancellation roll back **owned** transactions, not caller-owned ones. Already-committed chunks or external side effects remain.
- NetQL does not automatically retry. A single-use write builder is not a retry mechanism; recreating it does not make a duplicate write safe. Use unique business keys/idempotency records and deliberate retry/reconciliation policies.
- Do not log secrets or swallow database failures as “not found.” Return application-appropriate errors and collect sanitized diagnostics.

Legacy `Execute(callback)` calls the callback with the driver's affected-row count and returns the active transaction or `null`, **not the count**. If the callback throws after an autocommit write, the write may already be durable despite the method throwing. Prefer `ExecuteNonQuery` / `ExecuteAsync`; place post-write validations inside an explicit transaction when rollback is required.
