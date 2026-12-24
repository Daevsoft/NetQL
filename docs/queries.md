# Reading and composing queries

[← Back to README](../README.md)

- [Selection and terminal reads](#selection-and-terminal-reads)
- [Predicates, nulls, membership, and groups](#predicates-nulls-membership-and-groups)
- [Trusted expressions and custom binds](#trusted-expressions-and-custom-binds)
- [Joins and aliases](#joins-and-aliases)
- [Subqueries](#subqueries)
- [Aggregation, grouping, and ordering](#aggregation-grouping-and-ordering)
- [Paging and clause order](#paging-and-clause-order)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

## Selection and terminal reads

```csharp
List<Hotel> all = db.Select("hotels").ReadAsList<Hotel>();

Hotel first = db.Select("hotels").Where("id", 1).ReadAs<Hotel>();
// first can be null when there is no row.

var projected = db.Select(new[] { "id", "name", "city" }, "hotels")
    .Where("city", "London")
    .ReadAsList<Hotel>();

long count = db.Select(Str.Raw("COUNT(*)"), "hotels")
    .Where("room", ">=", 100)
    .ReadSingle<long>();

IEnumerable<string> names = db.Select("name", "hotels")
    .Asc("id")
    .ReadAsArray<string>(); // materialized, not lazy

int visited = db.Select("id, name", "hotels").Read(reader =>
{
    int id = reader.GetValue<int>("id");
    string name = reader.GetValue<string>("name");
    Console.WriteLine($"{id}: {name}");
});
```

`IsExist()` / `IsExistAsync()` execute the composed selection and stop after the first row; there is no derived-table wrapper. Select a small projection for existence checks. `SELECT COUNT(*)` always produces an aggregate row, so use a scalar count rather than `IsExist()` on that query.

```csharp
bool exists = await db.Select("id", "hotels")
    .Where("city", "London")
    .IsExistAsync(cancellationToken);
```

## Predicates, nulls, membership, and groups

```csharp
var hotels = db.Select("hotels")
    .Where("room", ">=", 50)
    .Where(new { city = "London" })
    .Wrap(g => g.Where("name", "LIKE", "%Garden%")
                .OrWhere("name", "LIKE", "%River%"))
    .ReadAsList<Hotel>();
```

Ordinary `Where` calls combine with AND; `OrWhere` combines with OR. SQL precedence still applies. `Wrap` produces an AND-connected parenthesized group; `OrWrap` produces an OR-connected group. Both are available on **both library variants**, and on read and write builders. Groups can nest. An anonymous-object `Where` adds one AND predicate per property; null properties become `IS NULL`. Use nonempty groups and simple filter objects; an object without properties is rejected instead of silently matching every row.

```csharp
var active = db.Select("hotels")
    .Where("tenant_id", authenticatedTenantId)
    .AndNull("deleted_at")
    .Wrap(g => g.Where("city", "London").OrWhere("city", "Paris"))
    .ReadAsList<Hotel>();
```

The last fragment assumes tenant/soft-delete columns in your application schema. Keeping the OR conditions inside the group prevents them from bypassing the tenant predicate.

Null predicates:

```csharp
var missingCity = db.Select("hotels").AndNull("city").ReadAsList<Hotel>();
var knownCity = db.Select("hotels")
    .WhereRaw("city", "IS NOT", "NULL")
    .ReadAsList<Hotel>();

// Cast null to object to disambiguate overloads from subquery callbacks.
var alsoKnownCity = db.Select("hotels")
    .Where("city", "!=", (object)null)
    .ReadAsList<Hotel>();
```

Normal null equality/inequality comparisons generate `IS NULL` / `IS NOT NULL` rather than binding `= NULL`. `AndNull` / `OrNull` are the clearest explicit helpers. A custom SQL expression is not automatically rewritten into arbitrary null-aware logic; other operators still follow SQL semantics.

Membership uses arrays (convert a list with `.ToArray()`); every element is bound:

```csharp
var chosen = db.Select("hotels")
    .WhereIn("id", new[] { 1, 2, 3 })
    .WhereNotIn("city", new[] { "Paris", "Tokyo" })
    .ReadAsList<Hotel>();
```

`OrWhereIn` and `OrWhereNotIn` are also available. Empty arrays have explicit boolean meaning on reads and writes:

| Predicate | Empty array |
|---|---|
| `WhereIn` | AND false (`1 = 0`) |
| `WhereNotIn` | AND true (`1 = 1`) |
| `OrWhereIn` | OR false |
| `OrWhereNotIn` | OR true |

Oracle renders lists above 1000 expressions as `(... IN (...) OR ... IN (...))` (or the `AND` form for `NOT IN`) so the statement stays within the provider limit; other providers receive a single list. Parameter ceilings still apply to very large sets.

In particular, OR with empty NOT IN can make a group true; do not confuse that with “ignore this optional filter.” Decide at the application boundary whether an omitted filter should be omitted or given set semantics. Pass an empty array rather than a null collection: read and write builders both reject null arrays, because a null `NOT IN` list used to match every row of an UPDATE/DELETE. SQL `NOT IN` containing a null element has three-valued logic; add explicit null conditions when appropriate.

## Trusted expressions and custom binds

```csharp
var matches = db.Select("hotels")
    .Where(Str.Raw("LOWER(name)"), "ALICE", bind => "LOWER(" + bind + ")")
    .ReadAsList<Hotel>();
```

The value is still bound. Only the application-owned `LOWER(...)` expression and placeholder transformation are raw. This is not a portable function registry.

`WhereRaw("predicate")` appends a whole predicate **inside parentheses**, so an `OR` in it cannot escape the surrounding tenant/security filters. It must be a predicate only (no trailing `ORDER BY`), and blank predicates are rejected; `WhereRaw("column", ">=", "CURRENT_TIMESTAMP")` quotes the column but emits the right-hand SQL verbatim. Use `Str.Raw` on the **column** when that side is also an expression. Never manually quote untrusted values into either form. `OrWhereRaw` is the OR-connected counterpart; its single-predicate form exists on read builders only.

Comparison operators passed to `Where`/`OrWhere` are limited to symbolic operators (`=`, `<>`, `>=`, `@>`, `~*`, …, optionally followed by `ANY`/`ALL`/`SOME`) and the word operators `LIKE`, `ILIKE`, `SIMILAR TO`, `REGEXP`, `RLIKE`, `GLOB`, `MATCH`, `IN`, `BETWEEN` (each also with `NOT`), `IS [NOT]`, and `IS [NOT] DISTINCT FROM`. Anything else throws `ArgumentException`; use `WhereRaw` for other trusted SQL.

## Joins and aliases

```csharp
var bookings = db.Select(
        new[] { "b.id", "h.name hotel_name", "c.name city_name" }, "bookings b")
    .Join("hotels h", "b.hotel_id", "h.id")
    .LeftJoin("cities c", "h.city_id", "c.id")
    .Where("b.status", "CONFIRMED")
    .Asc("b.id")
    .ReadAsList<BookingView>();

public class BookingView
{
    public long Id { get; set; }
    [Column("hotel_name")]
    public string HotelName { get; set; } = "";
    [Column("city_name")]
    public string? CityName { get; set; }
}
```

`.RightJoin(table, leftColumn, rightColumn)` is available when the server supports it. A two-argument join uses the second argument as a trusted raw ON condition:

```csharp
var query = db.Select("h.id, h.name", "headers h")
    .Join("details d", "d.header_id = h.id AND d.revision_no = h.revision_no");
```

Qualified identifiers, wildcards, and conventional aliases are quoted by the builder. Alias duplicate result column names explicitly; mapping by name chooses the first duplicate, not a relationship.

## Subqueries

Use callback builders for membership, scalar comparisons, and joins; their parameters propagate to the parent command.

```csharp
var hotels = db.Select("hotels")
    .WhereIn("city_id", sub => sub.Select("id", "cities")
        .Where("country_code", "GB"))
    .ReadAsList<Hotel>();

var belowAverage = db.Select("hotels")
    .Where("room", "<", sub => sub.Select(Str.Raw("AVG(room)"), "hotels")
        .Where("city", "London"))
    .ReadAsList<Hotel>();

var query = db.Select("h.id, h.name", "hotels h")
    .LeftJoin(sub => sub.Select("id", "cities")
            .Where("country_code", "GB").Alias("c"),
        "h.city_id", "c.id");
string sql = query.GenerateQuery();
```

For explicit join aliases, an overload accepts `Join(subquery, alias, leftColumn, rightColumn)`; left/right variants are available too. Raw `Query(...).AddParameter(...)` subqueries also propagate their parameters. Keep explicit names unique across the complete statement. Do not keep or mutate callback builders after composing the parent, and do not execute them.

Write predicates accept the same subquery style:

```csharp
int changed = db.Update("subscriptions")
    .SetValue("reminder_pending", true)
    .WhereIn("user_id", sub => sub.Select("id", "users")
        .Where("status", "ACTIVE"))
    .Where("expires_at", "<=", reminderCutoffUtc)
    .Where("reminder_pending", false)
    .ExecuteNonQuery();
```

Scheduling a reminder flag is not proof that an email was delivered. For reliable external notifications use a transactional outbox and idempotent delivery, not a “mark sent, then send” assumption.

## Aggregation, grouping, and ordering

```csharp
var totals = db.Select(
        new[] { "city", Str.Raw("COUNT(*) AS booking_count"),
                Str.Raw("SUM(total_amount) AS revenue") }, "bookings")
    .Where("status", "CONFIRMED")
    .Where("booking_date", ">=", fromUtc)
    .GroupBy("city")
    .Desc("revenue").Asc("city")
    .Limit(10)
    .ReadAsList<CityRevenue>();

public class CityRevenue
{
    public string? City { get; set; }
    [Column("booking_count")]
    public long BookingCount { get; set; }
    public decimal? Revenue { get; set; }
}
```

`.GroupBy(new List<string> { "city", "country_code" })` supplies several grouping columns. `.OrderBy("name")`, `.OrderBy("name", Order.DESC)`, `.Asc("name")`, and `.Desc("name")` are equivalent ordering forms. Repeated ordering calls append terms to one ORDER BY clause.

For a PostgreSQL-only monthly grouping, for example, use `Str.Raw("DATE_TRUNC('month', created_at)")` in both the selection and `GroupBy`. It is not translated for SQLite or SQL Server. Use complete parameterized SQL for `HAVING`, CTEs, window-query layouts, or unions that have no dedicated fluent API.

## Paging and clause order

```csharp
var page = db.Select("hotels")
    .Where("city", "London")
    .Asc("name").Asc("id")
    .Limit(start: 20, length: 10)
    .ReadAsList<Hotel>();
```

`Limit(10)` takes ten rows. `Limit(20, 10)` skips twenty and takes ten. Lengths `<= 0` and negative offsets throw rather than silently removing the limit. Validate and cap page sizes at the application boundary; compute offsets with `checked((page - 1) * pageSize)`.

Generated SQL is assembled in clause order: selection/FROM → JOIN → WHERE → GROUP BY → ORDER BY → LIMIT/OFFSET or OFFSET/FETCH, regardless of fluent call order. SQL Server requires builder ordering even if `.Limit` was called first. Oracle permits unordered paging, but it is not deterministic.

A unique tie-breaker such as `name, id` prevents arbitrary ordering of equal names. Offset paging still shifts under concurrent inserts/deletes; use [keyset pagination](recipes.md#keyset-pagination-and-optional-filters) for deep sequential traversal. Separate total-count and page queries can observe different snapshots unless an appropriate transaction/isolation strategy is used.
