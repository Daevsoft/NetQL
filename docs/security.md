# Security and parameterized raw SQL

[← Back to README](../README.md)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

## Values are data; SQL structure is trusted code

Ordinary string **values**, including strings beginning with `!!`, are always literal bound data in `Where`, membership lists, `AddValue`, `SetValue`, and object/bulk writes. Null values are handled as database nulls. Do not manually escape apostrophes or embed quotes around values.

| Input position | Rule |
|---|---|
| Ordinary values / `AddParameter` | Bind data; never concatenate it into SQL |
| Table/column/alias names | Select from an application allowlist |
| Operators and sort direction | Select constants or validated enums. `Where`/`OrWhere` reject operators outside the supported grammar, but still never pass request strings |
| `Query`, `WhereRaw`, raw join conditions | Developer-owned SQL only; bind any variable values |
| `AddRawValue` / `SetRawValue` | Explicit trusted SQL expressions, not user data |
| `Str.Raw` in identifier/expression positions | Bypasses quoting; never use request text |
| Custom-bind callback | Developer-owned transformation around a generated placeholder |

Identifier quoting is not a security boundary or a full SQL parser. Function-like identifier strings can also pass through as expressions. Parameters cannot represent table names, keywords, or sort directions. Choose tenant/security filters from authenticated application context and keep them outside optional OR groups.

```csharp
string sortColumn = requestedSort switch
{
    "name" => "name",
    "city" => "city",
    _ => "id"
};
var hotels = db.Select("hotels")
    .Where("city", suppliedCity)
    .OrderBy(sortColumn, descending ? Order.DESC : Order.ASC)
    .Asc("id")
    .Limit(100)
    .ReadAsList<Hotel>();
```

`Str.Raw("COUNT(*)")` is useful in a **selection expression**. It returns a marker-prefixed string, not a typed SQL-value object. Passing it to `.AddValue("created_at", Str.Raw("NOW()"))` now stores literal `!!NOW()`; it does **not** call a function. Use `.AddRawValue("created_at", "CURRENT_TIMESTAMP")` or `.SetRawValue(...)` for explicit raw values, after checking the dialect.

## Complete parameterized SQL

This SQLite/SQL Server-style example uses `@` placeholders; use the selected driver's accepted syntax (the builder generates `:` for PostgreSQL/Oracle).

```csharp
int changed = db.Query("UPDATE hotels SET name = @name WHERE id = @id")
    .AddParameter("name", suppliedName, DbType.String)
    .AddParameter("id", hotelId, DbType.Int32)
    .ExecuteNonQuery();

var hotel = db.Query("SELECT id, name, room, city FROM hotels WHERE id = @id")
    .AddParameter("id", hotelId, DbType.Int32)
    .ReadAs<Hotel>();
```

`AddParameter` defaults to `DbType.String`; specify types for numbers, dates, binary values, and typed nulls. C# `null` becomes `DBNull.Value`. Parameter names may be supplied without the prefix; duplicate names are rejected. Generated bind suffixes are internal: do not guess them, hard-code them, or assert exact counter values in application code.

A raw expression with **bound inputs**, rather than interpolated inputs:

```csharp
int changed = db.Update("media_files")
    .SetRawValue("file_dir", "REPLACE(file_dir, @src, @dst)")
    .Where("id", fileId)
    .AddParameter("src", sourceDirectory, DbType.String)
    .AddParameter("dst", targetDirectory, DbType.String)
    .ExecuteNonQuery();
```

Verify `REPLACE` and parameter syntax for your database. Whole raw predicates work on both read and write builders:

```csharp
var hotel = db.Select("hotels")
    .WhereRaw("room >= @minimum AND city = @city")
    .AddParameter("minimum", 100, DbType.Int32)
    .AddParameter("city", "London", DbType.String)
    .ReadAs<Hotel>();
```

For stored procedures, where supported by the driver:

```csharp
var hotels = db.Query("dbo.GetHotelsByCity", CommandType.StoredProcedure)
    .AddParameter("city", "London", DbType.String)
    .ReadAsList<Hotel>();
```

This is not SQLite SQL. Stored procedure conventions, output parameters, generated identities, and multiple result sets may require direct ADO.NET instead of these convenience APIs.

Keep credentials outside source control, use least-privilege accounts, and redact SQL/parameter logs. Parameterization does not provide authorization or escape SQL `LIKE` wildcard semantics (`%` and `_`).
