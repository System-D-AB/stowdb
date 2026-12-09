# The shop sample

A small shop (customers, products, orders, reviews) written as a .NET application on `Stow.Client`, the way your own
application would use StowDB. It sets the shop up, seeds it, and runs a tour of fifteen steps. Each step prints what
it does, the C# it runs and the answer, and checks the answer against the data it generated.

## Run it

```bash
dotnet run --project samples/Stow.Sample.Shop
```

With no arguments it hosts a local StowDB on port 5500, sets up and seeds a `medium` shop, runs the tour, and keeps
the server running so you can browse the shop in the Explorer (Ctrl+C stops it). The Explorer, started in development,
connects to it by itself.

| Option | Meaning |
|---|---|
| `--server <url> --token <token>` | use a running server instead of hosting one |
| `--database <name>` | the database (default `shop`) |
| `--size small\|medium\|large` | 50/40/200/150, 1 000/500/5 000/4 000 or 20 000/5 000/100 000/80 000 customers/products/orders/reviews |
| `--seed <n>` | the same seed gives the same documents and ids (default 42) |
| `--recreate` | drop the database first |
| `--port <n>` | the hosted server's port (default 5500) |

The exit code is 0 when every step answered as the data says, 1 when one did not (the step is named), and 2 for a bad
option.

## What to read first

- **[`Model/Shop.cs`](Model/Shop.cs)**: the documents. Plain C# classes; `[Box]` names a type's stow_box, `[Indexed]`
  on a property declares a single-field index (also inside an embedded class: `Address.City` becomes `home.city` on
  customers and `shipTo.city` on orders), and `[Index]` on a class declares a compound index. Field names on the wire
  follow the client's convention (camelCase); enums are written by name; instants in UTC.
- **[`Setup.cs`](Setup.cs)**: creates the database with one explicit call, then `shop.DeclareAsync(…)` creates every
  stow_box and index the model declares and reports the rest. Run it twice: the second time everything is `Present`.
- **[`Tour.cs`](Tour.cs)**: the fifteen steps.

## The tour

| # | Step | The idea | Where it is defined |
|---|---|---|---|
| 1 | Seed with `InsertManyAsync` | batches, one result per document; an existing id is never overwritten | `client.md` *Errors, retries and writes*; `STOW-PROTOCOL.md` § 5.12 |
| 2 | Read a customer by id | ids are UUIDv7, written as 32 hex | `client.md` *Documents on the wire* |
| 3 | Find by email in another case | case-insensitive equality is a property of the index | `STOW-PROTOCOL.md` *Case-insensitive indexes* |
| 4 | Category and a price range | equality and range on indexed fields | `algebra.md` § 3 |
| 5 | Tags contain "eco" | an array field, queried with `Contains` | `STOW-PROTOCOL.md` *Index paths* |
| 6 | A status's newest orders, paged | a compound descending index; paging by continuation | `STOW-PROTOCOL.md` § 5.11; V32, V33.1 |
| 7 | Count a customer's orders | a count says whether it is exact | `STOW-PROTOCOL.md` § 5.14 |
| 8 | Explain a query | the plan before running it | `STOW-PROTOCOL.md` § 5.14 |
| 9 | Group by status; min and max price | aggregates answered from indexes | `STOW-PROTOCOL.md` § 5.13 |
| 10 | Insert, then patch | revisions rise with each write | `client.md` *Write results* |
| 11 | A stale update is refused | `expectedRevision`; `conflict` | V37 |
| 12 | A duplicate email is refused | a unique index; `duplicate_value` | `STOW-PROTOCOL.md` § 3 |
| 13 | An existing id is refused | `already_exists`, never an overwrite | `STOW-PROTOCOL.md` § 3 |
| 14 | An unindexed query is refused | the closed query surface: no scans, a remedy instead | `algebra.md` § 1; V1, V30 |
| 15 | Delete and read back | `not_found` | `STOW-PROTOCOL.md` § 3 |

The writing steps (10–15) use documents the tour makes itself, so the seeded data stays as generated and the tour can
run again on the same database.

## Registering the database in an ASP.NET application

What the sample does by hand, an application registers once:

```csharp
builder.Services.AddStowDatabase("shop", builder.Configuration.GetConnectionString("Shop")!)
                .Declare(typeof(Customer).Assembly);   // declares the model when the host starts

public sealed class OrderService([FromKeyedServices("shop")] IStowDatabase shop)
{
    private readonly IDocumentBox<Order> _orders = shop.Box<Order>();
}
```

See `engineering/client.md` *Connections and databases* and *Declaring from the model*.
