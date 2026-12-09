# 4. Indexes

By the end of this page you can declare the indexes your queries need: on one field, on two, unique, case-insensitive,
and on fields inside arrays.

**An index makes a field queryable.** StowDB answers queries only through indexes, so a query is fast when it is
answered at all. A query on a field with no index is refused with the index that would answer it (page 8).

In C#, you declare an index with an attribute on your model, and `DeclareAsync` creates what is missing. Over HTTP,
you `POST` an index definition to the box's `indexes`.

## One field

<!-- example: indexes/single-field -->
```csharp
// [Indexed(Kind = IndexKind.Range)] on Review.Rating declares the index; this creates the box and the index.
await shop.DeclareAsync([typeof(Review)], new DeclareOptions { WaitUntilReady = true }, ct);

var reviews = shop.Box<Review>();
await reviews.InsertManyAsync(
[
    new Review { Sku = "MUG-1", Rating = 5 },
    new Review { Sku = "MUG-1", Rating = 2 },
    new Review { Sku = "LAMP-1", Rating = 4 },
], ct);

var good = await reviews.Query().Where(r => r.Rating >= 4).ToListAsync(ct);
```
```ts
await call("POST", `dbs/${shop}/boxes`, { name: "reviews" });
await reviews.post("indexes", {
  name: "ix_rating",
  kind: "range",
  fields: [{ path: "rating", type: "number" }],
});

await reviews.post("documents/_batch", {
  insert: [
    { sku: "MUG-1", rating: 5 },
    { sku: "MUG-1", rating: 2 },
    { sku: "LAMP-1", rating: 4 },
  ],
});

const good = await reviews.post<Page<Review>>("_query", { where: { rating: { gte: 4 } } });
```
<!-- /example -->

`kind: range` lets a field answer `gt`, `gte`, `lt`, `lte` and sorting; `equality` (the default) answers `eq`, `in`,
`prefix` and `exists`. The field's `type` (`string`, `number`, `boolean`, `timestamp`, `guid`) is how its values
compare.

## Two fields: filter, then sort

A filter on one field and a sort on another needs one index over both, in the sort's direction.

<!-- example: indexes/compound -->
```csharp
// On Order: [Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
// One index over both fields answers "this status, newest first".
var newestOpen = await orders.Query()
    .Where(o => o.Status == "open")
    .OrderByDescending(o => o.PlacedAt)
    .ToListAsync(ct);
```
```ts
// Declared once, in examples/data/shop.json:
// { "name": "ix_status_newest", "direction": "desc",
//   "fields": [ { "path": "status", "type": "string" }, { "path": "placedAt", "type": "timestamp" } ] }
// One index over both fields answers "this status, newest first".
const newestOpen = await orders.post<Page<Order>>("_query", {
  where: { status: "open" },
  sort: { placedAt: "desc" },
});
```
<!-- /example -->

## Unique

<!-- example: indexes/unique -->
```csharp
await coupons.InsertAsync(new Coupon { Code = "WINTER", Discount = 0.1m }, ct);
var second = await coupons.InsertAsync(new Coupon { Code = "WINTER", Discount = 0.2m }, ct);

Console.WriteLine($"{second.Error!.Code}: {second.Error.Message}");
```
```ts
await coupons.post("indexes", { name: "ix_code", unique: true, fields: [{ path: "code", type: "string" }] });

await coupons.post("documents", { code: "WINTER", discount: 0.1 });
try {
  await coupons.post("documents", { code: "WINTER", discount: 0.2 });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## Case-insensitive

An index declared `ignoreCase` finds a value in any case. Declared unique as well, it treats `Ada@example.com` and
`ada@example.com` as one value.

<!-- example: indexes/ignore-case -->
```csharp
// On Customer: [Indexed(Unique = true, IgnoreCase = true)] public string Email
var found = await customers.Query()
    .Where(c => c.Email == "ADA@Example.COM")
    .ToListAsync(ct);
```
```ts
// Declared with "ignoreCase": true, so a query in any case finds the email.
const found = await customers.post<Page<Customer>>("_query", { where: { email: "ADA@Example.COM" } });
```
<!-- /example -->

## A field inside a list of objects

An order holds a list of lines, each with a `sku`. An index on `lines[].sku` finds an order by any of its lines.

<!-- example: indexes/array-of-objects -->
```ts
// Declared as { "path": "lines[].sku", "type": "string", "isArray": true }: an order is found by any one of its lines.
const withTeapots = await orders.post<Page<Order>>("_query", {
  where: { "lines[].sku": { contains: "TEA-1" } },
});
```
<!-- /example -->

For an array of plain values, such as a product's `tags`, the index is on `tags` itself, and the query is `contains`
(page 5).

## What a box can answer

Every box publishes the fields a query may name and the operators each answers:

<!-- example: indexes/queryable -->
```csharp
var queryable = (await products.GetQueryableAsync(ct)).ValueOrThrow();
foreach (var field in queryable.Fields)
{
    Console.WriteLine($"{field.Path} ({field.Type}): {string.Join(", ", field.SupportedOperators)}");
}
```
```ts
const { fields } = await products.get<Queryable>("_queryable");
for (const field of fields) {
  console.log(`${field.path} (${field.type}): ${field.supportedOperators.join(", ")}`);
}
```
<!-- /example -->

## Declaring from the model, in C#

The model is the definition. Run the declaration at every start, or as a deploy step: what exists is reported
`Present`, what is missing is created, and nothing is ever dropped.

<!-- example: indexes/declare-from-model -->
```csharp
// The model is the definition: run it again and again; what exists is reported Present.
var report = await shop.DeclareAsync([typeof(Product), typeof(Customer), typeof(Order)], ct: ct);
foreach (var item in report.Items)
{
    Console.WriteLine(item);
}

report.ThrowIfNotInAgreement();
```
<!-- /example -->

The rules are in [STOW-PROTOCOL.md, *Index shapes*](../../engineering/STOW-PROTOCOL.md#index-shapes-and-why-physical-layout-is-not-one-of-them)
and [the .NET client's guide](../../engineering/client.md#declaring-from-the-model-spec-013).

Next: [queries](05-queries.md).
