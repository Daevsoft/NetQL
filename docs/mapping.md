# Mapping and reader behavior

[← Back to README](../README.md)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

Read mapping uses public writable instance properties and a public parameterless constructor for POCOs. `[Column("database_name")]` changes the mapping name; matching is case-insensitive. Read-only properties, indexers, and `[NotMapped]` properties are ignored on reads.

The factory and setters for each type are compiled once (expression trees) and cached, so repeated `ReadAs<T>()` / `ReadAsList<T>()` calls do not pay per-row reflection costs. Types that cannot be compiled—abstract/interface types, types without a public parameterless constructor, and structs (which are mapped through a boxed copy)—fall back to `Activator`/`PropertyInfo.SetValue` and still work.

```csharp
public class DocumentRow
{
    [Column("document_id")]
    public Guid Id { get; set; }
    public string? Title { get; set; }
    public byte[]? Payload { get; set; }
    public decimal? Amount { get; set; }
    public DocumentState State { get; set; }
    [NotMapped]
    public string DisplayLabel => Title ?? "Untitled";
}

public enum DocumentState { Draft = 0, Published = 1 }
```

- Native reader conversion supports nullable types, numeric primitives, booleans, strings, dates, `Guid`, `byte[]`, and enums. `Guid` can come from a native value, string, or bytes; enums can come from names or underlying numeric values. `DateTimeOffset`, `TimeSpan`, `DateOnly`, and `TimeOnly` have conversion paths too, including `DateOnly` → `DateTime` and `TimeOnly` → `TimeSpan` for drivers such as Npgsql 10 that return the newer types. This does not mean every provider can store every CLR type identically.
- Conversions use invariant culture rather than parsing according to the machine's current culture. Timezone policy and provider-specific representations still belong to the application.
- Database null maps to `null` for nullable/reference types and `default(T)` for non-nullable value types. Choose nullable properties/scalars when null is meaningful; otherwise missing values can look like zero/false.
- A column absent from the result leaves a mapped property's initialized/default value unchanged. Named reader access to a missing column throws; `IsColumnExist(name)` or `TryGetOrdinal(name, out int ordinal)` can check first.
- Duplicate result names resolve to the first column in named access. Use explicit aliases or ordinal access.
- `reader.GetValue<T>(name)` and `reader.GetValue<T>(ordinal)` use the same conversion path as POCO mapping. A reader wrapper belongs to one result set.
- Unsupported nested objects and provider-specific types require explicit projections/conversion or direct ADO.NET; there is no relationship mapping.

Write mapping distinctions:

| Path | Mapping behavior |
|---|---|
| Explicit `AddValue` / `SetValue` | Use the supplied database column name and value/type |
| `Insert(...).Bulk(obj/rows)`, `Update(...).Bulk(obj)` | Honor `[Column]`, skip `[NotMapped]` and underscore-prefixed property/resolved column names; validate readable, non-indexed properties and unique columns |
| `Insert(table, singleObject)` | Same mapper as `.Bulk(object)`: honors `[Column]`, skips `[NotMapped]` and underscore-prefixed names, validates readable/non-indexed and unique columns |
| `BulkCopy(table, rows)` | Honors `[Column]`, skips `[NotMapped]` and underscore-prefixed names; all rows must share one CLR type; getters compiled once per type |

Bulk rejects malformed/indexed rows rather than trying to map them. Prefer separate read/write DTOs and omit generated/computed columns explicitly. `[Key]` / `[DatabaseGenerated]` do not provide automatic generated-column handling. String APIs such as `.Where("Id", id)` do **not** consult DTO `[Column]` attributes; use database column names.

Automatic parameter inference covers common primitive/nullable types, enums' underlying types, `Guid`, binary arrays, `DateTimeOffset`, `TimeSpan`, `DateOnly`, and `TimeOnly`; enum values are sent as their underlying number; fallback types use `DbType.String`. Override `DbType` when required, and test driver conversions rather than assuming schema validation.
