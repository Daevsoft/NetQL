# NetQL

**A lightweight, fluent SQL builder over ADO.NET.** Compose parameterized `SELECT`, `INSERT`, `UPDATE` and `DELETE` statements, map rows to plain classes, and run them synchronously or asynchronously on SQL Server, PostgreSQL, MySQL, Oracle or SQLite.

```csharp
var hotels = await db.Select("id, name, city", "hotels")
    .Where("room", ">=", 100)
    .Wrap(g => g.Where("city", "London").OrWhere("city", "Paris"))
    .Asc("name")
    .Limit(10)
    .ReadAsListAsync<Hotel>(cancellationToken);
```

NetQL is not an ORM: there is no change tracking, lazy loading, migrations or compile-time column checking. You write table and column names as strings, and every value is bound as a parameter.

- [Install](#install)
- [Quick start](#quick-start)
- [Cheat sheet](#cheat-sheet)
- [Six rules to know first](#six-rules-to-know-first)
- [Documentation](#documentation)
- [Contributing](#contributing)

## Install

Add NetQL as a **project reference**; this repository does not document a NuGet package. For example, as a git submodule:

```bash
git submodule add https://github.com/Daevsoft/NetQL.git
dotnet add path/to/YourApp.csproj reference NetQL/netQL/NetQL.csproj
```

Then install the ADO.NET driver for your database in **your application**. NetQL does not bring one:

| Database | Driver package | `Provider` |
|---|---|---|
| SQL Server 2012+ | `Microsoft.Data.SqlClient` | `Provider.SqlServer` |
| PostgreSQL | `Npgsql` | `Provider.PostgreSQL` |
| MySQL | `MySqlConnector` | `Provider.MySql` |
| Oracle 12c+ | `Oracle.ManagedDataAccess.Core` | `Provider.Oracle` |
| SQLite | `Microsoft.Data.Sqlite` | `Provider.SQLite` |

There are two builds of the same source. Reference **one**, never both:

| Project | Namespace | Target framework |
|---|---|---|
| `netQL/NetQL.csproj` (use this by default) | `Daevsoft` | `net5.0` |
| `NetQL.Core/NetQL.Core.csproj` | `Daevsoft.Core` | `netcoreapp3.1` |

Both targets are end-of-life. They can be referenced from newer applications: the test suite and the examples here run on .NET 8.

## Quick start

This runs against an in-memory SQLite database, so you need no server or credentials.

```bash
git clone https://github.com/Daevsoft/NetQL.git
dotnet new console --framework net8.0 --name NetQLDemo
dotnet add NetQLDemo/NetQLDemo.csproj reference NetQL/netQL/NetQL.csproj
dotnet add NetQLDemo/NetQLDemo.csproj package Microsoft.Data.Sqlite --version 8.0.22
```

Replace `NetQLDemo/Program.cs` with:

```csharp
using System;
using Daevsoft;
using Daevsoft.Lib;
using Microsoft.Data.Sqlite;

await using var db = new NetQL(
    new SqliteConnection("Data Source=:memory:"), Provider.SQLite);

// Only needed for :memory: databases, which vanish when the connection closes.
db.IsKeepAlive(true);

await db.Query(@"
    CREATE TABLE hotels (
        id INTEGER PRIMARY KEY,
        name TEXT NOT NULL,
        room INTEGER NOT NULL,
        city TEXT NULL
    )").ExecuteAsync();

int inserted = await db.Insert("hotels").Bulk(new[]
{
    new { id = 1, name = "Developer Hotel", room = 120, city = "London" },
    new { id = 2, name = "Garden Hotel", room = 80, city = "Paris" }
}).ExecuteAsync();
Console.WriteLine($"Inserted {inserted} rows.");

var hotels = await db.Select("id, name, room, city", "hotels")
    .Where("room", ">=", 100)
    .Asc("name")
    .ReadAsListAsync<Hotel>();

foreach (var hotel in hotels)
    Console.WriteLine($"{hotel.Id}: {hotel.Name} ({hotel.City})");

public class Hotel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Room { get; set; }
    public string? City { get; set; }
}
```

```bash
dotnet run --project NetQLDemo/NetQLDemo.csproj
```

```text
Inserted 2 rows.
1: Developer Hotel (London)
```

For a web application, register `NetQL` as **scoped**: see [Scoped async Web API](docs/recipes.md#scoped-async-web-api).

## Cheat sheet

Every terminal method below has an async twin that takes a `CancellationToken` (`ReadAsListAsync`, `CommitAsync`, …). The twin of `ExecuteNonQuery` is `ExecuteAsync`.

**Read**

```csharp
List<Hotel> list = db.Select("hotels").Where("city", "London").ReadAsList<Hotel>();
Hotel? one = db.Select("hotels").Where("id", 1).ReadAs<Hotel>();   // null when there is no row
long count = db.Select(Str.Raw("COUNT(*)"), "hotels").ReadSingle<long>();
bool exists = db.Select("id", "hotels").Where("id", 1).IsExist();

var page = db.Select("hotels")
    .WhereIn("id", new[] { 1, 2, 3 })
    .AndNull("deleted_at")
    .Asc("name").Asc("id")
    .Limit(start: 20, length: 10)
    .ReadAsList<Hotel>();
```

**Write**

```csharp
int inserted = db.Insert("hotels")
    .AddValue("name", "River Hotel")
    .AddValue("room", 40)
    .ExecuteNonQuery();                       // affected rows

int updated = db.Update("hotels")
    .SetValue("name", "River Annex")
    .SetRawValue("version", "version + 1")    // trusted SQL expression
    .Where("id", 1)
    .ExecuteNonQuery();

int deleted = db.Delete("hotels").Where("id", 2).ExecuteNonQuery();
```

**Your own SQL**, for CTEs, `HAVING`, upserts and anything else the builder does not cover:

```csharp
var cities = db.Query("SELECT city AS name FROM hotels GROUP BY city HAVING SUM(room) >= @min")
    .AddParameter("min", 100, DbType.Int32)
    .ReadAsList<Hotel>();
```

**Transaction**

```csharp
db.Transaction();
try
{
    db.Update("hotels").SetValue("room", 90).Where("id", 1).ExecuteNonQuery();
    db.Insert("audit_log").AddValue("action", "ROOMS_CHANGED").ExecuteNonQuery();
    db.Commit();
}
catch
{
    db.Rollback();
    throw;
}
```

**See the SQL** without running it: `db.Select("hotels").Where("id", 1).GenerateQuery()`.

## Six rules to know first

1. **`UPDATE` and `DELETE` without a `Where` affect the whole table.** NetQL does not stop you.
2. **There is no transaction unless you call `Transaction()`.** Each statement commits on its own.
3. **After an error inside a transaction, call `Rollback()`.** Until then, `Commit()` and further writes throw.
4. **Values are safe, SQL text is not.** Values are always bound. Never pass user input as a table or column name, or into `Query`, `WhereRaw`, `Str.Raw` or `AddRawValue`.
5. **One `NetQL` instance serves one sequential unit of work.** Never a singleton, never shared by parallel tasks.
6. **Column names match property names, ignoring case only.** `hotel_name` needs `[Column("hotel_name")]` or an SQL alias. An unmatched property silently keeps its default value.

## Documentation

| I want to… | Read |
|---|---|
| Pick the right method, or understand connection lifetime | [API and sessions](docs/api-and-sessions.md) |
| Filter, join, group, page, use subqueries | [Reading and composing queries](docs/queries.md) |
| Insert, update, delete, load many rows | [Writing data](docs/writing.md) |
| Use transactions, async, cancellation, timeouts | [Transactions and async](docs/transactions-and-async.md) |
| Map columns to classes, enums, dates, GUIDs | [Mapping](docs/mapping.md) |
| Copy a Web API, worker, streaming or paging example | [Recipes](docs/recipes.md) |
| Know what differs on my database | [Providers](docs/providers.md) |
| Write raw SQL safely | [Security and raw SQL](docs/security.md) |
| Fix an error message | [Troubleshooting](docs/troubleshooting.md) |
| Upgrade from an older revision | [Migration notes](docs/migration.md) |

## Contributing

`netQL/Lib` and `NetQL.Core/Lib` must stay **identical**. Change both, then test both variants:

```bash
dotnet test NetQL.RegressionTests/NetQL.RegressionTests.csproj
dotnet test NetQL.RegressionTests/NetQL.RegressionTests.csproj -p:NetQLVariant=Core
```

These tests use SQLite only. **Do not run `TestDemo` or a solution-wide `dotnet test`**: its integration tests modify whichever database is configured. See [Testing](docs/testing.md).

## License

[Apache License 2.0](LICENSE.txt). Author: Muhamad Deva Arofi ([GitHub](https://github.com/daevsoft)).
