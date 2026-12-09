# 012 — Design

> Requirements: [`requirements.md`](requirements.md). New code is under `samples/Stow.Sample.Shop`. The client changes
> are in `src/Stow.Client` (R6). No server or wire change.

## 1. Layout

```
samples/Stow.Sample.Shop/
  Stow.Sample.Shop.csproj     references Stow.Client, Stow.Server.Local
  Program.cs                  options (R2.4), host or connect, then Setup → Seed → Tour; exit code
  Options.cs                  the six options, refusing any other
  Model/                      Customer, Product, Order (+ OrderLine, OrderStatus), Review, Address, CustomerTier
  Data/ShopData.cs            the deterministic generator (R3.3)
  Data/SeededIds.cs           UUIDv7s from a seeded clock and random source
  Setup.cs                    database, stow_boxes, indexes (R4)
  Tour/Tour.cs                the steps and their checks (R5)
  Tour/Step.cs                one step: intent, source line, run, check
  README.md
```

One project. It is small enough to read top to bottom: the point is that a reader opens `Tour.cs` and sees StowDB
used the way their own application would use it.

## 2. The model (R3)

```csharp
[Box("orders")]
public sealed class Order
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public OrderStatus Status { get; set; }
    public DateTime PlacedAt { get; set; }          // UTC; written with Z (spec 010)
    public DateTime? DeliveredAt { get; set; }      // null until delivered: present as null (V24)
    public Address ShipTo { get; set; } = new();
    public List<OrderLine> Lines { get; set; } = [];
    public decimal Total { get; set; }
}
```

The others follow the same shape. No `[JsonPropertyName]`, no `[StowField]`: the client's convention names every
field. The model is plain C# a reader already knows.

## 3. Determinism (R3.3)

`ShopData` uses `new Random(seed)` for every choice, and a fixed epoch (2026-01-01T00:00:00Z) advanced by seeded
steps for every instant. Ids come from `SeededIds`: a UUIDv7 built from the seeded clock's milliseconds and ten
seeded random bytes, with the version and variant bits set as `Guid.CreateVersion7` sets them. The same seed and size
give the same ids, so the tour can name a customer by id and know what it holds. The ids are still valid UUIDv7s,
which the server requires (V74).

## 4. Setup (R4)

Through the client only:

```csharp
await client.Admin.CreateDatabaseAsync(database);
await client.Admin.CreateBoxAsync(database, "orders");
await orders.CreateIndexAsync(new IndexDefinition
{
    Name = "by_status_newest",
    Direction = "desc",
    Fields = [new IndexField("status"), new IndexField("placedAt", IndexFieldType.Timestamp)],
});
```

Repeatable: before declaring, setup lists the stow_box's indexes (`ListIndexesAsync`) and declares only the missing
names. A name that exists with another definition is reported, not replaced. `--recreate` drops the database first.

## 5. Seeding

`InsertManyAsync` per stow_box, in the order customers, products, orders, reviews, so references point at documents
that exist. The client chunks the batches (`MaxBatchChunkSize`). Each result is read: a failed document is printed with
its code, and any failure fails step 1.

## 6. The tour (R5)

```csharp
internal sealed record Step(int Number, string Intent, string Code, Func<Task<string>> Run);
```

`Code` is the C# the step runs, held as a string beside the lambda, and kept equal to it by review. A generator
would be more machinery than the sample is worth. `Run` returns the line to print, and throws `TourException` naming
what it expected and what it got.

The expectations come from the data, not from constants. `ShopData` keeps what it generated, and a step compares the
server's answer with the same question asked of that list in C#, such as the products in a category under a price, or
a status's orders newest first. This is the same discipline as the client's query-equivalence test, shown to a
reader.

Steps 11–14 expect a refusal. They read the `StowResult`'s `Error.Code`, or catch `StowDomainException` from
`ValueOrThrow()`, and print the server's message and remedy as sent. That is how an application handles a refusal
(spec 009).

Exit codes: 0 when every step passed; 1, with the step named, when one did not; 2 for a bad option.

## 7. The client changes (R6)

- `IndexDefinition.Direction` (`string`, `"asc"` by default, `[JsonPropertyName("direction")]`).
- `IStowAdminClient.CreateIndexAsync(string database, string box, IndexDefinition definition, CancellationToken)`
  returns `StowResult<IndexInfo>`, read with `StowAdminClient.ReadIndex`, as `IDocumentBox.CreateIndexAsync` does.
  The `IEnumerable<string>` overload is deleted.
- A test in `Stow.Client.Tests` declares `(status, placedAt) desc` through each call, inserts, and pages
  `OrderByDescending(o => o.PlacedAt)` filtered on status.

## 8. Dependants (R1.2, R7)

- `Stow.slnx`: the old project out, the new one in.
- `Stow.Client.Tests.csproj`: the unused reference removed.
- `Stow.Server.IntegrationTests`: `SampleDatabaseWalkthroughTests` deleted; `ShopTourTests` references the sample and
  runs `Tour.RunAsync` against `StowLocal` at size small, requiring exit code 0.
- `DevAutoConnect`: looks for `samples/Stow.Sample.Shop/Stow.Sample.Shop.csproj` and runs it with no arguments.
- `RepositoryGuardTests`: a test that no file under `samples/` uses `HttpClient`, `StowHttpTransport`, `.Transport`
  or `JsonDocument` (R2.2).

## 9. What this design deliberately does not do

- It does not use or invent a client call that does not exist (such as applying `[Indexed]`). Where the client lacks
  something the sample needs, the gap is fixed in the client (R6) or left out of the sample.
- It does not hide refusals behind try/catch that swallows them; each refused step prints the server's words.
- It does not double as a load tool.

## 10. Risks

- **The tour depends on the client being right.** That is intended: a wrong answer from the client fails the tour,
  and the walkthrough test fails with it.
- **`Code` strings can drift from their lambdas.** Mitigated by keeping each pair on adjacent lines, and by review.
