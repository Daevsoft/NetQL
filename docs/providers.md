# Providers and portability

[← Back to README](../README.md)

These are implemented SQL-generation choices, **not live integration certification**:

| Provider | Identifier quotes | Generated bind prefix | Paging | Multi-row `Bulk` insert | Native `BulkCopy` |
|---|---|---|---|---|---|
| `Provider.SqlServer` | `[name]` | `@` | `OFFSET … FETCH NEXT …` | Multi-row `VALUES` | `Microsoft.Data.SqlClient` / `System.Data.SqlClient` `SqlBulkCopy` |
| `Provider.MySql` | backticks | `@` | `LIMIT … OFFSET …` | Multi-row `VALUES` | `MySqlConnector.MySqlBulkCopy`; `MySql.Data` falls back to chunked SQL |
| `Provider.PostgreSQL` | `"name"` | `:` | `LIMIT … OFFSET …` | Multi-row `VALUES` | `COPY … FROM STDIN (FORMAT BINARY)` |
| `Provider.Oracle` | `"name"` | `:` | `OFFSET … FETCH NEXT …` | `INSERT ALL … SELECT 1 FROM DUAL` | `OracleBulkCopy` (no transaction enlistment, no async) |
| `Provider.SQLite` | `"name"` | `@` | `LIMIT … OFFSET …` | Multi-row `VALUES` | Falls back to chunked SQL |

- SQL Server paging requires **SQL Server 2012+** and an explicit builder `.OrderBy(...)`, `.Asc(...)`, or `.Desc(...)`. NetQL rejects `.Limit(...)` without one. An `ORDER BY` hidden in the base raw SQL does not satisfy this builder check: either use builder ordering/paging or write the **entire** paging statement yourself.
- Oracle row limiting requires **Oracle 12c+**. Oracle permits no ordering, but use deterministic ordering with a unique tie-breaker on every provider.
- Oracle commands enable `BindByName` when the driver exposes that property. Table-alias SQL omits Oracle's unsupported table `AS` form.
- `RIGHT JOIN` availability depends on server/version, notably older SQLite releases. NetQL does not emulate unsupported joins.
- Raw expressions/functions are not translated. `NOW()`, `DATE_TRUNC`, casts, JSON operators, date arithmetic, and timezone rules are database-specific.
- Booleans, `Guid`, dates, decimals, parameter sizes, collations, `LIKE`, affected-row counts, and transaction isolation must be tested against the selected driver/server.
- Bulk statements and `IN` lists consume parameters. SQL Server batches are rejected before execution when they exceed 1000 rows or 2098 parameters; `Bulk(rows, chunkSize)` splits them automatically instead, but other servers, statement length, and driver limits still require caller batching or `BulkCopy`.
- Oracle `IN`/`NOT IN` lists longer than 1000 expressions are rendered as parenthesized `OR`/`AND` chunk groups automatically (ORA-01795). Other providers keep one list; their parameter ceilings still apply.

The connection-string constructor searches these driver types, in order where alternatives are listed:

| Provider | Reflection candidates |
|---|---|
| SQL Server | `Microsoft.Data.SqlClient.SqlConnection`, then `System.Data.SqlClient.SqlConnection` |
| MySQL | `MySqlConnector.MySqlConnection`, then `MySql.Data.MySqlClient.MySqlConnection` |
| PostgreSQL | `Npgsql.NpgsqlConnection` |
| Oracle | `Oracle.ManagedDataAccess.Client.OracleConnection` |
| SQLite | `Microsoft.Data.Sqlite.SqliteConnection`, then `System.Data.SQLite.SQLiteConnection` |

The corresponding assembly must be installed/loadable by the host. Changing `Provider` neither changes the connected database nor translates arbitrary SQL. Custom quoting is not a substitute for selecting a known dialect; paging with an unknown provider is rejected.

## PostgreSQL notes

These were checked against PostgreSQL 17 with Npgsql 10.0.1:

- **Generated IDs:** use `RETURNING` in your own SQL and read it back, for example `db.Query("INSERT INTO hotels(name) VALUES (@name) RETURNING id").AddParameter("name", name).ReadSingle<long>()`.
- **`timestamptz` columns** take a `DateTime` with `Kind=Utc`; the inferred `DbType.DateTime` is correct.
- **`timestamp` columns** take `DbType.DateTime2` with an unspecified or local `Kind`. A `DateTime` that is not UTC fails with the inferred type, so pass `DbType.DateTime2` explicitly.
- **`uuid`, `date` and `time` columns** map to `Guid`, `DateOnly` (or `DateTime`) and `TimeOnly` (or `TimeSpan`). They do not map to `string`; cast in SQL (`id::text`) if you need text.
- **`jsonb` columns** need a cast in your own SQL: `VALUES (@data::jsonb)`. Both `Bulk` and `BulkCopy` send the string as `text`, which PostgreSQL rejects.
- **PostgreSQL enum columns** accept strings through `BulkCopy`. `AddValue` and `Bulk` send `text` and are rejected; use a cast such as `@mood::mood`.
