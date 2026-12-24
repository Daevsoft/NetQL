# Writing data

[← Back to README](../README.md)

- [Explicit values and object writes](#explicit-values-and-object-writes)
- [Explicit raw values and previews](#explicit-raw-values-and-previews)
- [Delete and affected-row guards](#delete-and-affected-row-guards)
- [Bulk insert and chunking](#bulk-insert-and-chunking)
- [Native bulk copy](#native-bulk-copy)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

## Explicit values and object writes

```csharp
int inserted = db.Insert("hotels")
    .AddValue("id", 10)
    .AddValue("name", "O'Brien's Hotel")
    .AddValue("room", (short)50, DbType.Int16)
    .AddValue("city", null, DbType.String)
    .ExecuteNonQuery();

int updated = db.Update("hotels")
    .SetValue("name", "Garden Hotel")
    .SetValue("room", 75)
    .Where("id", 10)
    .ExecuteNonQuery();

int cleared = db.Update("hotels")
    .SetValue<string>("city", null)
    .Where("id", 10)
    .ExecuteNonQuery();
```

Bare `SetValue("city", null)` cannot infer a generic type; use `SetValue<string>` or `SetValue("city", null, DbType.String)`. SQL null values are bound normally; `SetRawValue("city", "NULL")` is also an explicit SQL expression.

```csharp
int inserted = db.Insert("hotels")
    .Bulk(new { id = 11, name = "River Hotel", room = 120, city = "London" })
    .ExecuteNonQuery();

int updated = db.Update("hotels")
    .Bulk(new { name = "River Hotel Annex", room = 130 })
    .Where("id", 11)
    .ExecuteNonQuery();
```

`Update(...).Bulk(obj)` assigns columns from **one object**; it is not a batch-update API. Use a narrow write DTO or explicit assignments: NetQL does not track changed fields or automatically omit identity/computed keys.

`Insert(table, obj)` is also available and uses the same row mapper as `.Bulk(object)`, so `[Column]`, `[NotMapped]`, and underscore-prefixed properties behave identically. Collections go through the bulk path. See [mapping rules](mapping.md).

## Explicit raw values and previews

```csharp
var write = db.Insert("audit_log")
    .AddValue("action", "HOTEL_CREATED")
    .AddValue("record_id", hotelId)
    .AddRawValue("occurred_at", "CURRENT_TIMESTAMP");

Console.WriteLine(write.GenerateQuery());
Console.WriteLine(write.GenerateQuery()); // still pure; no duplicate parameters
int rows = write.ExecuteNonQuery();       // execute this write builder only once
```

Use `SetRawValue("version", "version + 1")` for a trusted update expression. `CURRENT_TIMESTAMP`, identifier case, timestamps, and arithmetic must match your schema/dialect; no raw expression is universally translated.

## Delete and affected-row guards

```csharp
int deleted = db.Delete("hotels")
    .Where("id", hotelId)
    .Where("city", expectedCity)
    .ExecuteNonQuery();
```

**UPDATE and DELETE do not require a WHERE clause.** An unfiltered write affects the whole table. Require validated keys/tenant filters in application methods, review generated SQL, and check affected counts. A count check **after an autocommit write cannot undo it**. Use an explicit transaction when a failed guard must roll back the write:

```csharp
public static void DeleteHotel(NetQL db, int id, string expectedName)
{
    if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
    db.Transaction();
    try
    {
        int deleted = db.Delete("hotels")
            .Where("id", id)
            .Where("name", expectedName)
            .ExecuteNonQuery();
        if (deleted != 1)
            throw new DBConcurrencyException("Hotel was missing or changed.");
        db.Commit();
    }
    catch (Exception error)
    {
        try { db.Rollback(); }
        catch (Exception cleanup) { error.Data["RollbackError"] = cleanup; }
        throw;
    }
}
```

This helper owns the transaction boundary; do not call it inside another component's active transaction. A real optimistic-concurrency token/version is preferable to comparing a display name. Test your provider's affected-row semantics, particularly unchanged updates.

## Bulk insert and chunking

`Bulk(rows)` snapshots and validates mapped rows, then creates **one SQL statement**:

- Empty input, null/malformed rows, duplicate mapped columns, and mismatched column sets are rejected before writing.
- Rows with the same mapped columns in a different property order are reordered to match the first row.
- Do not combine `.Bulk(...)` with `.AddValue(...)` / `.AddRawValue(...)` on one insert.
- Null and ordinary string values, including `!!` prefixes, stay bound values.
- Multiple `.Bulk(...)` calls can append compatible rows, but the resulting statement still has limits.
- SQL Server statements above 1000 rows or 2098 parameters (2100 minus two reserved by `sp_executesql`) throw before any command runs; use `Bulk(rows, chunkSize)` or `BulkCopy` instead of splitting by hand.
- There is no identity retrieval or universal upsert API.

Pass a chunk size to split the snapshot into several statements executed as **one atomic unit**:

```csharp
public static async Task<int> InsertHotelsAsync(
    NetQL db, IEnumerable<Hotel> source, CancellationToken cancellationToken)
{
    var rows = source.Select(h => new
    {
        id = h.Id, name = h.Name, room = h.Room, city = h.City
    }).ToArray();

    // 500 rows per statement; one owned transaction covers every chunk.
    return await db.Insert("hotels").Bulk(rows, chunkSize: 500)
        .ExecuteAsync(cancellationToken);
}
```

Chunking semantics:

- The returned count is the sum of **affected rows across all chunks**. The `Execute(callback)` overload reports the same total.
- Without a configured transaction, `Bulk(rows, chunkSize)` opens an owned transaction and commits once at the end. Any chunk failure rolls back every chunk.
- If the session already has `Transaction()` active, chunks join it and it stays open; you commit or roll back. Nothing is committed implicitly.
- `Bulk(rows, chunkSize, commitEachChunk: true)` opts out of atomicity: each chunk commits independently, so earlier chunks survive a later failure. This is for resumable checkpoints, not all-or-nothing writes. It is rejected if a transaction is configured.
- Chunk sizes are capped automatically so a statement stays within the provider parameter ceiling: 2098 for SQL Server (and 1000 rows), 999 for SQLite, 65535 elsewhere. With `commitEachChunk: true` a capped chunk therefore commits fewer rows than requested.
- Chunking applies to inserts only; `Update(...).Bulk(...)` is a single-statement path.
- Large transactions increase lock/log pressure; use native bulk copy for high-volume loads.

## Native bulk copy

`BulkCopy` and `BulkCopyAsync` stream POCO rows through the driver's native loader rather than generating SQL:

```csharp
public static async Task<long> UploadPricesAsync(
    NetQL db, IReadOnlyList<PriceRow> rows, CancellationToken cancellationToken)
{
    // 5,000-row batches, no NetQL transaction (provider default commit behavior).
    return await db.BulkCopyAsync("prices", rows, batchSize: 5_000,
        transactional: false, cancellationToken: cancellationToken);
}
```

- `tableName` is quoted with the provider's identifier quoting and is **not** validated against the schema; never pass user input.
- Rows may be a single object or any non-string `IEnumerable`; every row must be the same CLR type. Column names come from `[Column]` (or the property name); `[NotMapped]` and underscore-prefixed names are skipped, as in SQL writes. Getters are compiled once per type.
- `batchSize` is the number of rows materialized into each `DataTable` batch for the table-based loaders (SQL Server, MySQL, Oracle) and is also passed to `SqlBulkCopy.BatchSize`. PostgreSQL streams every row through a single `COPY` without batching. A value of `0` or less means 5000.
- `transactional: true` opens an owned transaction when none is configured, commits on success, and rolls back on failure. With `Transaction()` already active, rows join that transaction and you own the commit. The default `false` leaves commit behavior to the driver, which is already atomic per batch on most servers.
- The return value is the number of rows submitted (the provider loaders generally do not report a separate affected count).

Provider behavior and caveats:

| Provider | Implementation | Notes |
|---|---|---|
| SQL Server | `SqlBulkCopy` from the connection's assembly | Destination/`ColumnMappings` by name; streams a `DataTable` per batch |
| PostgreSQL | `COPY … FROM STDIN (FORMAT BINARY)` | Values are written with typed `NpgsqlBinaryImporter` methods; enum/CLR types map to standard PostgreSQL types |
| MySQL | `MySqlConnector.MySqlBulkCopy` | Requires `AllowLoadLocalInfile=true` in the connection string; `MySql.Data` connections fall back to chunked SQL |
| Oracle | `OracleBulkCopy` | Direct-path load: cannot enlist in any transaction, so `transactional: true` or an active `Transaction()` throws; no true async path |
| SQLite | None | Falls back to the chunked SQL path with the same `transactional` semantics |

Native loaders bypass ordinary constraints/triggers in provider-specific ways (Oracle direct path in particular). Identity columns, defaults, and computed columns must be excluded from the row type. The adapters are reflective: the driver assembly must be loadable and its expected members present. Only the SQLite fallback is exercised by this repository's live tests; verify other providers against your exact driver versions.

To plug in a different loader, implement `IBulkCopyAdapter` and call `db.UseBulkCopyAdapter(adapter)` (restore with `UseDefaultBulkCopyAdapter()`). The adapter receives a `BulkCopyContext` with the table name, resolved `BulkCopyColumn` list, batch size, timeout, connection, and current transaction.
