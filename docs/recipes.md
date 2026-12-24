# Application recipes

[← Back to README](../README.md)

- [Scoped async Web API](#scoped-async-web-api)
- [Background service with a fresh scope per batch](#background-service-with-a-fresh-scope-per-batch)
- [Streaming large results without materializing a list](#streaming-large-results-without-materializing-a-list)
- [Keyset pagination and optional filters](#keyset-pagination-and-optional-filters)
- [Master-detail, soft delete, and upsert boundaries](#master-detail-soft-delete-and-upsert-boundaries)

> Examples assume the [common imports](api-and-sessions.md#common-imports) and an existing `db`.

## Scoped async Web API

For a .NET 8 ASP.NET Core application, add the same project/SQLite references as the [quick start](../README.md#quick-start). Set `ConnectionStrings__Default` through the environment or your secret/configuration store to a **development SQLite file** connection string (for example, `Data Source=/absolute/path/hotels.db`). Provision the quick-start `hotels` schema and data in that file separately. The in-memory console database is not shared with this API; do not use `:memory:` here without a deliberate shared-lifetime design.

Complete minimal `Program.cs`:

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using Daevsoft;
using Daevsoft.Lib;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<NetQL>(services =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    string connectionString = configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Missing Default connection string.");
    var db = new NetQL(new SqliteConnection(connectionString), Provider.SQLite);
    db.CommandTimeout(30);
    return db;
});

var app = builder.Build();
app.MapGet("/hotels/{id:int}", GetHotel);
app.Run();

static async Task<IResult> GetHotel(
    int id, NetQL db, CancellationToken cancellationToken)
{
    if (id <= 0) return Results.BadRequest("id must be positive.");
    var hotel = await db.Select("id, name, room, city", "hotels")
        .Where("id", id)
        .ReadAsAsync<Hotel>(cancellationToken);
    return hotel == null ? Results.NotFound() : Results.Ok(hotel);
}

public class Hotel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Room { get; set; }
    public string? City { get; set; }
}
```

The request's cancellation token is bound to request abortion. The request scope owns/disposes the builder and its connection. Add authentication/authorization and tenant predicates for your application; the small example is not an authorization design. A repository can accept the same scoped `NetQL` and expose `Task<Hotel>` methods without creating/discarding another builder for every clause.

Do not register the builder or its connection as a singleton. Do not run parallel repository calls sharing this scoped instance; separate connections/scopes are required for independent parallel database work. If one service starts a transaction shared by several repositories, that service owns commit/rollback, not each repository method.

## Background service with a fresh scope per batch

A hosted service is long-lived; inject `IServiceScopeFactory`, **not a scoped NetQL instance**. This example assumes `audit_log(id, occurred_at)` with a unique `id`, an application-approved retention policy, and a suitable timestamp representation/index. It deletes at most a bounded selection per iteration, then releases the scope before waiting.

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Daevsoft;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

public sealed class AuditRetentionWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    public AuditRetentionWorker(IServiceScopeFactory scopes) => this.scopes = scopes;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<NetQL>();
                    DateTime cutoff = DateTime.UtcNow.AddDays(-90);
                    var ids = new List<long>();
                    await db.Select("id", "audit_log")
                        .Where("occurred_at", "<", cutoff)
                        .Asc("id").Limit(200)
                        .ReadAsync((reader, token) =>
                        {
                            ids.Add(reader.GetValue<long>(0));
                            return Task.CompletedTask;
                        }, stoppingToken);

                    if (ids.Count != 0)
                    {
                        await db.Delete("audit_log")
                            .WhereIn("id", ids.ToArray())
                            .Where("occurred_at", "<", cutoff) // recheck eligibility
                            .ExecuteAsync(stoppingToken);
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown; the current scope has been disposed.
        }
    }
}
```

Register it alongside the scoped factory with `builder.Services.AddHostedService<AuditRetentionWorker>();`. Check parameter limits before increasing the batch size. This is idempotent retention work, not a general multi-worker job-claim algorithm: it does not provide exactly-once delivery or exclusive processing. Unexpected failures are not blindly retried here; configure host logging/supervision and a deliberate recovery policy. If each iteration contains several writes that must be atomic, put an owned transaction **inside that iteration's scope**.

## Streaming large results without materializing a list

`ReadAsync(Func<ReaderUtil<IDataReader>, CancellationToken, Task>, token)` advances the reader and **awaits each callback before reading the next row**. This enables bounded application memory and backpressure instead of `ReadAsListAsync` for large exports.

.NET 8 JSON Lines export method:

```csharp
public static async Task<int> ExportHotelsAsync(
    NetQL db, System.IO.Stream destination, CancellationToken cancellationToken)
{
    await using var writer = new System.IO.StreamWriter(
        destination, new System.Text.UTF8Encoding(false), 65536, leaveOpen: true);

    int rows = await db.Select("id, name, city", "hotels")
        .Asc("id")
        .ReadAsync(async (reader, token) =>
        {
            var row = new
            {
                id = reader.GetValue<int>("id"),
                name = reader.GetValue<string>("name"),
                city = reader.GetValue<string>("city")
            };
            string json = System.Text.Json.JsonSerializer.Serialize(row);
            await writer.WriteLineAsync(json.AsMemory(), token);
        }, cancellationToken);

    await writer.FlushAsync(cancellationToken);
    return rows;
}
```

The destination belongs to the caller. Do not retain the reader or schedule unawaited work using it; it represents the current row and is disposed on completion/failure. Do not issue another command on `db` inside the callback. Buffer a small page and then execute another command, or use a separate independent session if appropriate.

This avoids materializing the entire **result list**, not all provider buffering. `GetValue<byte[]>()` materializes an individual binary value; specialized large-LOB streaming may need direct provider APIs. Slow output holds the reader/connection longer. Cancellation/callback failure may leave a partially written export, and a database rollback cannot retract bytes already sent; choose an atomic-file or resumable-export strategy when needed.

## Keyset pagination and optional filters

For deep sequential pagination, seek after a stable unique key instead of repeatedly skipping rows:

```csharp
public static Task<List<Hotel>> GetHotelPageAsync(
    NetQL db, int afterId, int pageSize, string? city,
    CancellationToken cancellationToken)
{
    if (afterId < 0) throw new ArgumentOutOfRangeException(nameof(afterId));
    if (pageSize < 1 || pageSize > 100)
        throw new ArgumentOutOfRangeException(nameof(pageSize));

    var query = db.Select("id, name, room, city", "hotels")
        .Where("id", ">", afterId);
    if (!string.IsNullOrWhiteSpace(city)) query.Where("city", city);
    return query.Asc("id").Limit(pageSize)
        .ReadAsListAsync<Hotel>(cancellationToken);
}
```

Return the last row's `Id` as the next cursor; keep filters unchanged across pages. This assumes positive, immutable IDs and a useful index. It does not provide a frozen snapshot under concurrent changes. For compound ordering such as `created_at, id`, seek with `(created_at > lastTime) OR (created_at = lastTime AND id > lastId)`, grouped with `Wrap` / `OrWrap`, and order by the same two keys. Define nullable-sort semantics explicitly.

Optional search filters can be appended before the terminal call:

```csharp
var query = db.Select("hotels");
if (!string.IsNullOrWhiteSpace(city)) query.Where("city", city);
if (minimumRooms.HasValue) query.Where("room", ">=", minimumRooms.Value);
if (!string.IsNullOrWhiteSpace(search))
    query.Where("name", "LIKE", "%" + search + "%");
var hotels = await query.Asc("name").Asc("id").Limit(100)
    .ReadAsListAsync<Hotel>(cancellationToken);
```

Parameterization prevents injection, but `%` and `_` in `search` remain wildcards. Use provider-specific escaping for literal substring semantics. Leading-wildcard searches may not use an ordinary index; inspect the execution plan instead of assuming the builder optimizes it.

## Master-detail, soft delete, and upsert boundaries

For master-detail reads, fetch the header, then its items sequentially. NetQL does not lazy-load them:

```csharp
var header = await db.Select("orders").Where("id", orderId)
    .ReadAsAsync<OrderHeader>(cancellationToken);
if (header != null)
{
    var items = await db.Select(
            new[] { "i.*", "p.name product_name" }, "order_items i")
        .Join("products p", "i.product_id", "p.id")
        .Where("i.order_id", orderId)
        .Asc("i.line_number").Asc("i.id")
        .ReadAsListAsync<OrderItem>(cancellationToken);
    // Build your response DTO from header and items.
}
```

Use appropriate isolation if the two reads must represent one consistent view. Avoid N+1 queries when listing many headers: fetch the related items in bounded sets or a suitable join.

Soft deletion is an explicit schema/application convention:

```csharp
int changed = await db.Update("hotels")
    .SetValue("deleted_at", DateTime.UtcNow)
    .Where("id", hotelId).AndNull("deleted_at")
    .ExecuteAsync(cancellationToken);

// Restore explicitly; add authorization and concurrency predicates as needed.
int restored = await db.Update("hotels")
    .SetValue("deleted_at", null, DbType.DateTime)
    .Where("id", hotelId)
    .ExecuteAsync(cancellationToken);
```

All relevant reads must explicitly include `.AndNull("deleted_at")`; there are no global query filters. Use the transactional guard pattern when a count mismatch must undo a change.

A check with `IsExist` followed by insert/update is **not an atomic upsert**. Concurrent writers can both observe absence. Enforce a database unique constraint and use provider-native upsert SQL or a deliberately designed conflict-handling strategy. Default-isolation transactions alone do not eliminate this race. NetQL does not translate upserts or return generated IDs through `Execute`.
