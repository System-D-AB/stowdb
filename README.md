<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/logo/stowdb-lockup-white.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/logo/stowdb-lockup-ink.svg">
    <img src="assets/logo/stowdb-lockup-ink.svg" alt="StowDB" width="320">
  </picture>
</p>

<p align="center"><strong>The correct, concise document database for .NET.</strong></p>

## What it is

StowDB is a **document database**. It stores JSON documents, and your application talks to it over HTTP: through a
typed .NET client, or from any language that speaks JSON.

A few ideas are all you need:

- **A document** is a JSON object: an order, a customer, a product. In C# it is an ordinary class.
- **A box** holds documents. You give it a name, such as `orders`, and keep one kind of document in it. A box is to
  StowDB what a table is to a relational database, or a collection to other document databases. A box will take any
  JSON object, but it is designed for documents of one shape.
- **An id** identifies each document in its box. If you do not give one, StowDB assigns a UUIDv7: unique, and ordered
  by the millisecond it was made, so a query with no sort returns the oldest documents first.
- **An index** makes a field queryable. You declare it on the fields you will search or sort by, and StowDB answers
  queries only through indexes. A query on a field with no index is refused, with the index that would answer it.
- **A database** groups boxes, and users are given access to a database.

## How it works

**Install the client.** One package holds the client and its build-time checks:

```bash
dotnet add package StowDB.Client --prerelease
```

**Write ordinary C#.** A class is a document. Put `[Indexed]` on the fields you will query.

```csharp
using Stow.Client;

[Box("orders")]
public sealed class Order
{
    public Guid Id { get; set; }

    [Indexed] public string Status { get; set; } = "open";
    [Indexed(Kind = IndexKind.Range)] public decimal Total { get; set; }

    public string Customer { get; set; } = "";
}
```

**Connect, and declare the model once.** StowDB creates the box and its indexes from the attributes.

```csharp
await using var stow = StowClient.FromConnectionString("Server=http://127.0.0.1:5500;Token=stow_admin_admin");

await stow.Admin.CreateDatabaseAsync("shop");
var shop = stow.GetDatabase("shop");
await shop.DeclareAsync([typeof(Order)]);
```

**Store and query.** Queries are C# expressions, checked by the compiler. With StowDB's analyzer, a query on a field
with no index is a warning at build time.

```csharp
var orders = shop.Box<Order>();

await orders.InsertAsync(new Order { Customer = "Ada", Status = "open", Total = 149.50m });
await orders.InsertAsync(new Order { Customer = "Alan", Status = "paid", Total = 80m });

var bigOpenOrders = await orders.Query()
    .Where(o => o.Status == "open" && o.Total >= 100m)
    .Take(20)
    .ToListAsync();
```

**A query StowDB cannot answer fast is refused, not run slowly.** Filtering on a field with no index is an error
that names the index to declare, never a scan that works today and times out next year.

```csharp
var result = await orders.Query().Where(o => o.Customer == "Ada").ToPageAsync();
// StowDomainException: StowDB operation failed [index_required]:
//   Query on unindexed field 'customer' is refused (V30). Declare an index on 'customer' to query.
```

The same holds for sorting: sorting the open orders by total needs one index over both fields, and the refusal says
so.

## The same, without .NET

The client is a convenience over a public HTTP/JSON API. Any language can use it directly.

**curl:**

```bash
TOKEN=stow_admin_admin
API=http://127.0.0.1:5500/v2

curl -X POST $API/dbs -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"shop"}'

curl -X POST $API/dbs/shop/boxes -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"orders"}'

curl -X POST $API/dbs/shop/boxes/orders/indexes -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"ix_status","fields":[{"path":"status","type":"string"}]}'

curl -X POST $API/dbs/shop/boxes/orders/documents -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"customer":"Ada","status":"open","total":149.50}'

curl -X POST $API/dbs/shop/boxes/orders/_query -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"where":{"status":"open"},"take":20}'
```

**JavaScript** (Node.js 18 or later, no packages; save it as `orders.mjs` and run `node orders.mjs`):

```js
const api = "http://127.0.0.1:5500/v2/dbs/shop/boxes/orders";
const headers = { "Authorization": "Bearer stow_admin_admin", "Content-Type": "application/json" };

await fetch(`${api}/documents`, {
  method: "POST", headers,
  body: JSON.stringify({ customer: "Grace", status: "open", total: 210 }),
});

const response = await fetch(`${api}/_query`, {
  method: "POST", headers,
  body: JSON.stringify({ where: { status: "open" }, take: 20 }),
});
const page = await response.json();
console.log(page.items.map(item => item.document.customer));
```

A query answers a page of documents. When more follow, the reply carries `next`: send it back as `after` for the next
page. Only a missing `next` means the end, so do not stop at a page shorter than `take`.

## Why StowDB

- **Plain documents.** Ordinary C# types and `System.Text.Json`; no base classes or mapping files.
- **Predictable queries.** You query what you declared an index for. Each box publishes what it can answer, and a
  query it cannot answer is refused with the index that would answer it.
- **Correct writes.** A document and its index entries change together, or not at all. Revisions stop silent
  overwrites, and a write retried with the same idempotency key is applied once.
- **One public contract.** The .NET client and direct HTTP callers use the same stateless, versioned API.
- **Operable.** Health and readiness probes, query explanation, metrics, online backup and restore, and a visual
  Explorer.

## Try it

Clone the repository and run the development server (it needs the .NET 10 SDK):

```bash
git clone https://github.com/System-D-AB/stowdb.git
cd stowdb
dotnet run --project src/Stow.Server.Local -- --dir ./.stowdb
```

It listens on `http://127.0.0.1:5500` and answers to the development token `stow_admin_admin`. It is for development
only: it listens on loopback, and that token is well known.

Then run the examples above, or the shop sample, a small application with a tour of fifteen checked steps:

```bash
dotnet run --project samples/Stow.Sample.Shop
```

## Run it in production

StowDB ships as two archives per platform, downloaded from the repository's
[releases](https://github.com/System-D-AB/stowdb/releases). The **server archive** holds `stowdbs`, its configuration and scripts
that run it in a console, as a Windows service or as a systemd unit. On its first start it writes an admin token to
`config/admin.token`. The **tools archive** holds `stowdb`, for backup and restore.

The operator's guide, which ships in the server archive, is
[`engineering/distribution/server-README.md`](engineering/distribution/server-README.md). To build the archives from
this repository: `scripts\package.bat -Version 2.0.0 -Rid win-x64` (or `linux-x64`).

## Learn more

- **[The guide](docs/guide/README.md)**: every task, one a page, in C# and TypeScript, each example run against a real
  server in the test suite.
- [The HTTP API](engineering/STOW-PROTOCOL.md): every endpoint, query form and error code.
- [The .NET client](engineering/client.md).
- [What StowDB is](product/intro.md), [the decisions behind it](product/decisions.md), and
  [how work is done here](product/playbook.md).
- [Contributing](CONTRIBUTING.md).
- The source: [github.com/System-D-AB/stowdb](https://github.com/System-D-AB/stowdb).

StowDB is built on [SystemD.Crystal](https://www.nuget.org/packages/SystemD.Crystal), a storage kernel: Crystal keeps
the bytes safe, StowDB gives them meaning. It is licensed under the [Apache License 2.0](LICENSE).
