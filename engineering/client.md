# Stow.Client and Stow.Analyzers: architecture and usage (.NET first driver)

StowDB provides a first-class, idiomatic .NET client (`Stow.Client`) and a Roslyn compile-time analyzer
(`Stow.Analyzers`). Both ship as **one NuGet package, `StowDB.Client`** (spec 020, V81): the client in `lib/net10.0/`
with its XML documentation, and the analyzer in `analyzers/dotnet/cs/`, so installing the client brings the
build-time checks.

```bash
dotnet add package StowDB.Client --prerelease
```

**The client owns its types.** Everything an application uses (`StowId`, the `[Box]`, `[StowId]`,
`[StowField]`, `[StowIgnore]` and `[Indexed]` attributes, the conventions, write results, index kinds and states) is declared in `Stow.Client`, in the
namespace `Stow.Client`, so one `using Stow.Client;` serves an application. The `StowDB.Client` package depends on no
StowDB package or project, only on `Microsoft.Extensions.DependencyInjection.Abstractions`,
`Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Http` and `Microsoft.Extensions.Options`; a
repository guard and the package test hold that list. It shares no assembly with the server: the wire
([`STOW-PROTOCOL.md`](STOW-PROTOCOL.md)) is the only contract, and the few types that cross it on both sides are held
to it by `ClientTypeAgreementTests` in the HTTP conformance suite (spec 008).

Unlike standard REST wrappers, `Stow.Client` is built to reflect StowDB's core tenets:
1. **Direct AST expression translation (no leaky `IQueryable` magic)**: C# lambda expressions (`o => o.Price >= 50 && o.Status == "open"`) compile into explicit StowDB wire AST query blocks. Unbounded negations (`!o.Active`) or table-scanning filters raise compile-time analyzer diagnostics and a runtime `NotSupportedException`, under StowDB's **closed query surface (C1)**.
2. **Stated hybrid error model (D37 / V4)**: a refusal the caller can act on (`400`, `404`, `409`, `412`, `422`) returns a `StowResult<T>` or `DocumentResult<T>` carrying the server's error exactly as sent; everything else throws (see *Errors, retries and writes* below).
3. **Reads retry, writes never do**: see below.
4. **Fast-path batch operations**: multi-document CRUD goes to `POST /v2/dbs/{db}/boxes/{box}/documents/_batch`, chunked client-side (`MaxBatchChunkSize`, 500 by default).
5. **Compile-time safety (`Stow.Analyzers`)**:
   - `STOW001`: filter expressions on unindexed properties produce build warnings, with a code fix adding `[Indexed]`.
   - `STOW002`: unbounded boolean negations produce build errors.
   - `STOW003`: ordering (`OrderBy`) on fields without a range index produces build warnings.
   - `STOW004`: a document id that cannot be mapped (wrong type, two ids, `[StowField]` on the id) or a `{TypeName}Id` property that is not the id.
   - `STOW006`: `[StowField]` and `[JsonPropertyName]` naming one property differently.

## Errors, retries and writes (spec 009)

**The error is the server's.** A refusal carries the server's `code`, `message`, `field` and `remedy` unchanged, and
`StowErrorDetails.ServerSent` is true. A reply with no StowDB error body has an empty `Code` and `ServerSent` false: the
client never invents a code.

| Exception | When |
|---|---|
| `StowUnauthenticatedException` | `401`: no credential, or a wrong one |
| `StowForbiddenException` | `403`: the credential's role is too low |
| `StowServerException` | `5xx`, with the server's error when it sent one |
| `StowOutcomeUnknownException` | a **write** was sent and no answer came (the connection broke or the timeout passed): it may or may not have been applied |
| `StowConnectionException` | the server could not be reached; for a write, nothing was sent |
| `StowNotAppliedException` | in a cluster, a **write** refused before it ran: the node was not the primary, could not be reached, or no primary was found by the deadline. Safe to send again (spec 003) |
| `StowTimeoutException` | a **read** had no answer within `Timeout`, after its retries |
| `StowProtocolException` | the server sent something the client cannot read: a missing field, or a value this client does not know (a newer server); the value is named |
| `StowDomainException` | `ValueOrThrow()` on a refused result |
| `StowMappingException`, `StowSerializationException` | a type or value that cannot be written (spec 010), before anything is sent |

**Retries.** Reads (`GET`, and the POSTs that read: `_query`, `_count`, `_explain`, `_aggregate`, a get-only
`_batch`) are retried on `408`, `429`, `502`, `503`, `504` and on a broken connection, up to `MaxRetries` times with
exponential backoff and full jitter. **Writes are sent once** (V65): each carries an `Idempotency-Key`, and a write
whose outcome is unknown raises `StowOutcomeUnknownException`; check the document by id and revision before sending it
again. This holds whatever `HttpClient` the client was given, and every request has the configured `Timeout`.

**Write results.** A receipt's `Outcome` is the server's (`Inserted`, `Updated`, `Deleted`) and its `Revision` is the
ETag (V37); concurrency parameters are `expectedRevision`. Batch results are matched to documents by id, and a failed
item is never a success. `InsertManyAsync` uses `_batch`'s `insert`: a document whose id exists fails with `already_exists` and
is not overwritten. `SaveManyAsync` writes whether or not the id exists.

**Queries.** A composed filter is one `where` value (`all`/`any` inside it), sent the same way by `ToListAsync`,
`CountAsync`, `ExplainAsync` and the aggregates. Bounds on one field are merged into one range only when one is lower
and one upper; otherwise they are combined under `all`. `CountAsync` and the aggregates refuse a `ByIds` query
(`NotSupportedException`): their endpoints take only `where`.

**Counts, plans, shapes and indexes (spec 011).** `CountAsync` returns `StowCount(Count, IsExact)`: `IsExact` is
false when the server stopped at its count bound, and `Count` is then a lower bound (it prints as `≥ 10000`).
`ExplainAsync` returns the index, strategy, coverage, plan and `KeyRange` the server sent. `Admin.GetShapeAsync`
returns what the newest documents hold: per path, `Present`, the JSON `Types` seen, and the declared type of an
indexed path. An `IndexDefinition` declares each field with one of `IndexFieldType`'s five names (`string`,
`number`, `boolean`, `timestamp`, `guid`) and `IsArray`; the server refuses any other spelling. A refused unique
value is `duplicate_value`; an insert over an existing id is `already_exists`; `conflict` is only a stale
`expectedRevision`.

## Connections and databases (spec 014)

**A connection is a server and a credential; a database is a handle on it.** `StowClient` is the connection: base URL,
token, timeout, retries, the HTTP pipeline. It holds no database. `client.GetDatabase("shop")` returns an
`IStowDatabase`: cheap, sharing the connection, the same object every time for the same name. It holds the
database's stow_boxes (`Box<T>()`, list, create, drop) and `ExportAsync`. Documents, queries and a stow_box's indexes,
`_queryable` and `_shape` are on `IDocumentBox<T>`. `client.Admin` keeps what concerns the server: databases,
import, principals, grants, health, capabilities. A document type names its stow_box (`[Box]`), never its database,
so one type can live in two databases. Disposing the client ends every handle it gave.

**Connection strings** are `key=value` pairs: `Server` (required), `Database`, `Token`, `Timeout` (whole seconds,
default 30), `Retries` (default 3) and, for a cluster, `HealthTimeout` (whole seconds, default 3). Keys ignore case. An unknown, repeated or malformed key is refused naming the
key, and the token never appears in a message or in `ToString()`. `StowConnectionString.Parse` reads one.

**Dependency injection registers databases.**

```csharp
builder.Services.AddStowDatabase("shop", "Server=http://db1:5500;Database=shop;Token=…");
builder.Services.AddStowDatabase("analytics", "Server=http://db1:5500;Database=analytics;Token=…");
builder.Services.AddStowDatabase("archive", "Server=http://db2:5500;Database=archive",
    o => o.Token = secrets["archive-token"]);

public class OrderService([FromKeyedServices("shop")] IStowDatabase shop) { … }
```

Registrations whose settings are equal (server, token, timeout, retries, the same `Conventions` object, the same
`HttpClientName`) share one connection: `shop` and `analytics` above make one pool, `archive` a second. An application
with one database writes `AddStowDatabase(connectionString)` and injects `IStowDatabase` unkeyed; a second unkeyed
registration is refused. `AddStowClient(connectionString)` registers a `StowClient` for server administration, shared
with an equal database registration. The container disposes the connections it made.

---

## Clusters (spec 003)

**A cluster is one connection.** Its `Server` lists every node, by priority:
`Server=http://db1:5500,http://db2:5500,http://db3:5500;Token=…`. Requests go to the primary the client knows, each
carrying the highest epoch it has seen (`Stow-Epoch`). A roster of one never walks and behaves as above.

- **A `not_primary` that names the primary** is followed at once: a read is answered there; a write raises
  `StowNotAppliedException` naming it, and the next call goes there.
- **A lost primary** (refused, no connection within `HealthTimeout`, a timeout, or `not_primary` naming no one) makes
  the client **walk**: `_elect` to each node in priority order until one is or becomes primary, or names one; one walk
  at a time, backing off until the request's deadline ([`STOW-PROTOCOL.md`](STOW-PROTOCOL.md) § 7).
- **A write is never sent again.** Refused before it ran, or never sent: `StowNotAppliedException`. Sent and cut off:
  `StowOutcomeUnknownException`, with `Node`, `Primary` and `Epoch`. Either way the walk has run, so the
  application's next call reaches the new primary. **A read** is tried once more on it.
- **`HealthTimeout` must not exceed the cluster's W**, which the client reads from `_capabilities` on its first
  request; a larger one is refused, saying why.
- **`StowClient.PrimaryChanged`** is raised when the primary changes, naming the old and new nodes and the epoch.

**Reads that scale out (spec 004).** `ReadFrom=Any` (or `StowClientOptions.ReadFrom`) lets reads go to standbys and
read-only nodes as well as the primary, within `MaxLag` (milliseconds; the cluster's bound, 5 s, when unset). **Such a
read may miss writes the primary has acknowledged, up to the lag the answering node reports.** The client spreads them
over the nodes the primary's read map says are readable for the database, fewest of its own reads in flight first, and
passes a read refused as `stale_read` or failed to the next node, finally the primary. It follows the map by the
`Stow-Read-Map` header. For one stretch of code: `using (client.ReadingFrom(StowReadFrom.Any, TimeSpan.FromSeconds(1)))`,
or `StowReadFrom.Primary` to read from the primary whatever the connection says. A document read's `StowResult` carries
`Node` and `Lag`: who answered, and how far behind it was.

**A read-only client** (`ReadOnly=true`) is given standbys and read-only nodes only, and need not know the primary. It
raises `StowReadOnlyClientException` for a write before sending anything, spreads its reads over its own servers, tries
the next when one refuses or fails, and never walks or elects: it keeps reading through a failover.

## Documents on the wire (spec 010)

**One rule names every field and writes every value, and the client owns it.** The client builds its own
`System.Text.Json` configuration from its conventions. Documents, query predicates, sorts, `Select`, aggregates and
patches all take field names from the same metadata, so a field cannot be one name in a document and another in a query.
An application cannot hand the client its own `JsonSerializerOptions`: that was how names, Guid forms, nulls and dates
used to change in documents but not in queries.

**Names**, resolved in this order:

1. `[StowField("name")]`, StowDB's own: a type shared with an API or a message can keep a separate storage name;
2. else `[JsonPropertyName("name")]`;
3. else the naming convention: camelCase by default (`UserName` → `userName`), or `NamingConventions.AsDeclared`.

A nested member is the path of the names at each level (`o.Address.City` → `address.city`). `[StowIgnore]` and
`[JsonIgnore]` keep a property out of the document; querying it is refused before sending. Patches change top-level
fields only (V45): `Set(o => o.Address.City, …)` is refused, naming `Address`.

**The id** is the property marked `[StowId]`, else the property named exactly `Id`; nothing else is ever the id. It is
a `Guid` or a `string` holding a **UUIDv7**, and it is always stored as `id`, whatever the property is called. An empty
id is filled with `Guid.CreateVersion7()` before sending; one that is not a UUIDv7 is refused before sending
(`StowMappingException`); a string id in another spelling is canonicalised and written back. A type may have **no id
property**: its fields stay as they are (`orderId` stays `orderId`), the server makes the id, and the client returns
it in the receipt, in batch results and in `StowPage<T>.Entries`. Address such a document with `GetAsync(id)`,
`PatchAsync(id, …)`, `DeleteAsync(id)` and `SaveAsync(id, document)`.

**Conventions** (`StowClientOptions.Conventions`) are what an application may change:

| Convention | Default | Alternative |
|---|---|---|
| `Naming` | `NamingConventions.CamelCase` | `NamingConventions.AsDeclared`, or your own `INamingConvention` |
| `Enums` | `EnumConventions.Name`: the member name exactly as declared (`Admin` → `"Admin"`) | `EnumConventions.Number` |

Values are never transformed: strings and dictionary keys are written as given. `StowClientOptions.Converters` adds
converters for the application's own value types; `TypeInfoResolver` takes a source-generated context for AOT. The
client's rules are layered on top of both.

**Fixed rules**, which no convention or option changes:

| C# type | On the wire |
|---|---|
| `null` | `null` (V24) |
| `Guid` | 32 lowercase hex characters. A converter for `Guid` is refused |
| `DateTime` | ISO-8601 in UTC with `Z`; `Local` is converted. **Kind `Unspecified` is refused** (`StowSerializationException`): it names no instant. `DateTime.MinValue` and `MaxValue` are sentinels, written as UTC. A converter for `DateTime` is refused |
| `DateTimeOffset` | ISO-8601 with its offset |
| `DateOnly`, `TimeOnly` | `yyyy-MM-dd`, `HH:mm:ss[.fffffff]` |
| `decimal`, integers | JSON numbers, exact |
| `double`, `float` | JSON numbers; NaN and infinities refused |
| `TimeSpan`, `byte[]` | the `"c"` string, base64 |

Reading is exact: names match as written, never case-insensitively, and an instant stored without an offset is refused
(`StowProtocolException`) rather than read in some zone. A stored field the type does not declare is ignored (V10).

The client's own request envelopes are not documents: they use a fixed wire serializer, so a naming convention never
renames a protocol field.

---

## 1. Quick start

A complete application, with a tour of fifteen checked steps: [`samples/Stow.Sample.Shop`](../samples/Stow.Sample.Shop/README.md)
(`dotnet run --project samples/Stow.Sample.Shop`). Every task on its own, in C# and TypeScript, each example run in the
test suite: [the guide](../docs/guide/README.md). The snippets below illustrate the design; the guide's are the ones
that are checked.

### Registration via dependency injection

```csharp
// Program.cs
builder.Services.AddStowDatabase(
    "Server=http://localhost:5500;Database=store_db;Timeout=15;Retries=3",
    o => o.Token = builder.Configuration["Stow:Token"]);
```

### Document model

```csharp
using Stow.Client;

[Box("orders")]
public class Order
{
    public Guid Id { get; set; } // a UUIDv7, assigned on insert if empty

    [Indexed]
    public string CustomerId { get; set; } = string.Empty;

    [Indexed(Kind = IndexKind.Range)]
    public decimal TotalAmount { get; set; }

    [Indexed]
    public string Status { get; set; } = "open";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

### Point CRUD and CAS concurrency

```csharp
public class OrderService(IStowDatabase shop)
{
    private readonly IDocumentBox<Order> _orders = shop.Box<Order>();

    public async Task<Order> CreateOrderAsync(string customerId, decimal total)
    {
        var order = new Order
        {
            CustomerId = customerId,
            TotalAmount = total
        };

        // UUIDv7 assigned automatically, returns StowResult<WriteReceipt>
        var res = await _orders.InsertAsync(order);
        if (!res.IsSuccess)
        {
            throw new InvalidOperationException($"Failed to insert order: {res.Error?.Message}");
        }

        return order;
    }

    public async Task UpdateStatusAsync(Guid orderId, string newStatus)
    {
        var res = await _orders.GetAsync(StowId.From(orderId));
        var order = res.ValueOrThrow();
        order.Status = newStatus;

        // Saved only if nobody changed it since it was read: the revision is the ETag.
        var updated = await _orders.UpdateAsync(order, expectedRevision: res.Revision);
        if (updated.Error?.Code == "conflict")   // a stale revision; never a duplicate
        {
            throw new InvalidOperationException("Order was modified concurrently.");
        }
    }
}
```

### Strongly typed AST queries

```csharp
var results = await _orders.Query()
    .Where(o => o.Status == "open" && o.TotalAmount >= 100m)
    .OrderBy(o => o.TotalAmount)
    .Take(25)
    .ToListAsync();
```

---

## Declaring from the model (spec 013)

**The C# model is the one definition of a database's stow_boxes and indexes.** `[Box("orders")]` names a type's
stow_box. **A single-field index is `[Indexed]` on its property**, on the box type or on a class embedded in it (on
`Address.City` embedded as `ShipTo`, the index is on `shipTo.city`; a class embedded twice gives an index for each
path). **A compound index is `[Index(name, members…)]` on the class**, with two or more members named with `nameof`, a
dotted path for a nested member and `[]` for an array's elements; an `[Index]` of one member is refused.

```csharp
[Box("orders")]
[Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
public sealed class Order
{
    public Guid Id { get; set; }
    [Indexed] public Guid CustomerId { get; set; }                  // ix_customerId
    [Indexed] public OrderStatus Status { get; set; }               // string: enums are written by name
    [Indexed(Kind = IndexKind.Range)] public DateTime PlacedAt { get; set; }
}

[Box("customers")]
public sealed class Customer
{
    public Guid Id { get; set; }
    [Indexed(Unique = true, IgnoreCase = true)] public string Email { get; set; } = "";
}
```

`[Indexed]` takes `Kind` (`Equality` or `Range`; uniqueness is `Unique`, a compound index is `[Index]`, an array member is
multikey by itself), `Unique`, `IgnoreCase` (strings), `Direction` and `Name`. Without `Name`, an index is `ix_` and its
path, with `.` and `[]` as `_` (`ix_customerId`, `ix_shipTo_city`, `ix_lines_sku`).

A field's path is the member's stored name (spec 010); its declared type follows from the CLR type:

| CLR type | Declared type |
|---|---|
| `string`, `char` | `string` |
| integers, `float`, `double`, `decimal` | `number` |
| `bool` | `boolean` |
| `DateTime`, `DateTimeOffset` | `timestamp` |
| `Guid` | `guid` |
| an enum | `string` by name (the default), `number` under the numeric convention |
| `T?` | as `T` |
| `T[]`, `List<T>`, any `IEnumerable<T>` but `string` | as `T`, `isArray` |

Anything else (an object, a dictionary, an array of arrays) is refused by name, at build time by STOW007 and when
declared by `StowMappingException`. STOW008 reports an `[Index]` member that does not exist, and an index name used twice.

**One call brings a database into agreement.** `await shop.DeclareAsync(types)` or `DeclareAsync(assembly)` (every
`[Box]` type in it) reads the database first, then:

| The model says | The server holds | The call | Reported as |
|---|---|---|---|
| a stow_box or index | nothing of that name | creates it | `Created` |
| a stow_box or index | the same | nothing | `Present` |
| an index | another definition under that name | nothing | `Differs` |
| nothing | an index | nothing | `Extra` |
| anything | — | the server refuses | `Refused`, with the server's error |

It never creates a database (a missing one is `Refused` with `not_found`; create it with `Admin.CreateDatabaseAsync`), never
drops anything and never changes an index. `DeclareOptions.PlanOnly` writes nothing and needs only `reader`;
`WaitUntilReady` waits for created indexes to be `Ready`. `report.ThrowIfNotInAgreement()` raises
`StowDeclarationException` listing every problem. Two processes declaring at once both end in agreement.

**Changing an index** is a new definition under a new name: `[Indexed(Unique = true, Name = "ix_email_unique")]`. The
next declaration creates it beside the old one, which is reported `Extra`; drop the old one (`DropIndexAsync`) when the
new one is ready. Queries and writes are answered throughout. A change of `IgnoreCase` or of a field's type cannot sit
beside the old index (the server refuses two folds or two types on one path): drop the old index first, and queries on
that field are refused until the new one is declared. There is no swap (V13 addendum).

**At startup, if asked.** A database registration can declare when the host starts, before it serves requests:

```csharp
builder.Services.AddStowDatabase("shop", builder.Configuration.GetConnectionString("Shop")!)
                .Declare(typeof(Order).Assembly);
```

It waits for indexes to be ready. A `Refused` (a wrong role, a missing database) or `NotReady` fails the start. A
`Differs` fails it in `Production` and is logged elsewhere (`OnDiffers` overrides). Declaring needs `owner`: in
production, where an application usually runs as `writer`, run it as a deploy step with an owner credential rather than
at application start.

## 2. Bulk and batch operations

Batch operations are chunked and sent to StowDB's batch endpoint. **A batch is not a transaction**: each document is
atomic on its own (D10), and each item reports its own outcome.

```csharp
List<Order> newOrders = GenerateOrders(5000);

// Sent in chunks of MaxBatchChunkSize; one result per document, matched by id
var results = await _orders.InsertManyAsync(newOrders);

Console.WriteLine($"Inserted {results.Count(r => r.IsSuccess)} orders.");
foreach (var failed in results.Where(r => !r.IsSuccess))
{
    Console.WriteLine($"{failed.Id}: {failed.Error!.Code} {failed.Error.Message}");
}
```

---

## 3. Roslyn analyzers and code fixes

| Diagnostic | Title | Severity | Description |
|---|---|---|---|
| `STOW001` | Query on unindexed property | Warning | Warns when a `.Where(x => x.Prop == ...)` filter targets an unindexed field. Includes a code fix adding `[Indexed]`. |
| `STOW002` | Unbounded negation in query | Error | Flags `!x.Prop` as a violation of StowDB's closed query surface (C1). |
| `STOW003` | OrderBy requires a range index | Warning | Warns when `.OrderBy(x => x.Prop)` targets a field not indexed with `IndexKind.Range`. |
| `STOW004` | Document id cannot be mapped | Warning | On a `[Box]` type: an id that is not a `Guid` or `string`, two `[StowId]` properties, `[StowField]` on the id, or a `{TypeName}Id` property on a type with no `Id` or `[StowId]` (it is an ordinary field unless marked). A type with no id is allowed. |
| `STOW005` | Range filter and sort on separate fields | Warning | A range filter on one field with a sort on another needs a compound index. |
| `STOW006` | `[StowField]` and `[JsonPropertyName]` disagree | Warning | The property is stored under the `[StowField]` name and serialised elsewhere under the other. |

---

## 4. Verification and testing

The driver and analyzer are verified by dedicated unit and integration tests:
- `tests/Stow.Client.Tests`: expression-tree translation, POCO metadata caching, UUIDv7 assignment, hybrid error mapping, the read-retry and write-once transport, the server's errors (`Correctness/`, spec 009), and point and batch CRUD against live `StowLocal` servers.
- `tests/Stow.Analyzers.Tests`: Roslyn analyzer diagnostics and code-fix verification.
