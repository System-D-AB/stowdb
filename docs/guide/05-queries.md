# 5. Queries

By the end of this page you can write every query StowDB answers: equality, sets, ranges, prefixes, presence, arrays,
combinations, and sorting.

A query names fields that have an index (page 4). In C# it is a `Where` with an ordinary C# expression; over HTTP it
is a `where` object in a `POST` to the box's `_query`. With no sort, documents come back in id order, which for ids
StowDB assigned is the order they were written.

## Equal to a value

<!-- example: queries/equality -->
```csharp
var office = await products.Query()
    .Where(p => p.Category == "office")
    .ToListAsync(ct);
```
```ts
const office = await products.post<Page<Product>>("_query", { where: { category: "office" } });
```
<!-- /example -->

## Several fields at once

Fields named side by side must all match.

<!-- example: queries/several-fields -->
```csharp
var alansPaid = await orders.Query()
    .Where(o => o.Status == "paid" && o.CustomerId == alan)
    .ToListAsync(ct);
```
```ts
const alansPaid = await orders.post<Page<Order>>("_query", {
  where: { status: "paid", customerId: alan },
});
```
<!-- /example -->

## One of several values

<!-- example: queries/in -->
```csharp
string[] notPaid = ["open", "shipped"];
var unpaid = await orders.Query()
    .Where(o => notPaid.Contains(o.Status))
    .ToListAsync(ct);
```
```ts
const notPaid = await orders.post<Page<Order>>("_query", {
  where: { status: { in: ["open", "shipped"] } },
});
```
<!-- /example -->

## A range

A range takes one bound or two: `gt`, `gte`, `lt`, `lte`. The field's index is a `range` index.

<!-- example: queries/range-on-a-number -->
```csharp
var affordable = await products.Query()
    .Where(p => p.Price >= 10m && p.Price < 50m)
    .ToListAsync(ct);
```
```ts
const affordable = await products.post<Page<Product>>("_query", {
  where: { price: { gte: 10, lt: 50 } },
});
```
<!-- /example -->

A timestamp compares as an instant, written in ISO 8601:

<!-- example: queries/range-on-a-timestamp -->
```csharp
var since = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
var recent = await customers.Query()
    .Where(c => c.JoinedAt >= since)
    .ToListAsync(ct);
```
```ts
const recent = await customers.post<Page<Customer>>("_query", {
  where: { joinedAt: { gte: "2026-03-01T00:00:00Z" } },
});
```
<!-- /example -->

## Beginning with

<!-- example: queries/prefix -->
```csharp
var startingWithA = await customers.Query()
    .Where(c => c.Email.StartsWith("a"))
    .ToListAsync(ct);
```
```ts
const startingWithA = await customers.post<Page<Customer>>("_query", {
  where: { email: { prefix: "a" } },
});
```
<!-- /example -->

## Present, or missing

A field is present when the document holds it, even with the value `null`, and missing when it does not.

<!-- example: queries/exists -->
```ts
const withPhone = await customers.post<Page<Customer>>("_query", {
  where: { phone: { exists: true } },
});
```
<!-- /example -->

<!-- example: queries/missing -->
```ts
// A field that is absent from the document. (A field present with the value null exists.)
const noPhone = await customers.post<Page<Customer>>("_query", {
  where: { phone: { exists: false } },
});
```
<!-- /example -->

> **In C#,** the .NET client has no expression for presence yet; these two are in TypeScript only.

## In an array

<!-- example: queries/contains -->
```csharp
var eco = await products.Query()
    .Where(p => p.Tags.Contains("eco"))
    .ToListAsync(ct);
```
```ts
const eco = await products.post<Page<Product>>("_query", { where: { tags: { contains: "eco" } } });
```
<!-- /example -->

For a field inside a list of objects, see [page 4](04-indexes.md#a-field-inside-a-list-of-objects).

## Either, or both

`any` matches when one of its parts does; `all` when every part does. They nest.

<!-- example: queries/any -->
```csharp
var bigOrPaid = await orders.Query()
    .Where(o => o.Total >= 100m || o.Status == "paid")
    .ToListAsync(ct);
```
```ts
const bigOrPaid = await orders.post<Page<Order>>("_query", {
  where: { any: [{ total: { gte: 100 } }, { status: "paid" }] },
});
```
<!-- /example -->

<!-- example: queries/all-and-any -->
```csharp
var openAndBigOrAda = await orders.Query()
    .Where(o => o.Status == "open" && (o.Total >= 100m || o.CustomerId == ada))
    .ToListAsync(ct);
```
```ts
const openAndBigOrAda = await orders.post<Page<Order>>("_query", {
  where: {
    all: [
      { status: "open" },
      { any: [{ total: { gte: 100 } }, { customerId: ada }] },
    ],
  },
});
```
<!-- /example -->

## A filter written as text

Over HTTP, `where` may also be a line of text, which the server reads as the same filter. A value with spaces is
quoted; `and` and `or` mixed at one level need parentheses.

<!-- example: queries/text-where -->
```ts
// The same filter written as text; the server parses it. Mixing and with or needs parentheses.
const paidAndBig = await orders.post<Page<Order>>("_query", {
  where: "status eq paid and total gte 40",
});
```
<!-- /example -->

The grammar is in [STOW-PROTOCOL.md, *The text form of `where`*](../../engineering/STOW-PROTOCOL.md#the-text-form-of-where-v79).

## Inside an object

<!-- example: queries/nested-path -->
```csharp
// On Address: [Indexed] public string City. Embedded in Customer as Home, the index is on home.city.
var londoners = await customers.Query()
    .Where(c => c.Home.City == "London")
    .ToListAsync(ct);
```
```ts
const londoners = await customers.post<Page<Customer>>("_query", { where: { "home.city": "London" } });
```
<!-- /example -->

## A Guid

<!-- example: queries/guid -->
```csharp
var ada = Guid.Parse("01920000000070008000000000000201");
var adasOrders = await orders.Query()
    .Where(o => o.CustomerId == ada)
    .ToListAsync(ct);
```
```ts
// A Guid field: any spelling of the id finds it, 32 hex or with dashes.
const adasOrders = await orders.post<Page<Order>>("_query", {
  where: { customerId: "01920000-0000-7000-8000-000000000201" },
});
```
<!-- /example -->

## Sorting

A sort names one field, whose index is a `range` index declared in the sort's direction.

<!-- example: queries/sort-by-a-field -->
```csharp
var cheapest = await products.Query()
    .OrderBy(p => p.Price)
    .Take(3)
    .ToListAsync(ct);
```
```ts
const cheapest = await products.post<Page<Product>>("_query", { sort: { price: "asc" }, take: 3 });
```
<!-- /example -->

Sorting by `id` needs no index. Since ids are UUIDv7, ordered by the millisecond they were made, `id` descending is
newest first:

<!-- example: queries/newest-first -->
```csharp
// Ids are UUIDv7, ordered by the time they were made: sorting by id descending is newest first, with no index.
var latest = await orders.Query()
    .OrderByDescending(o => o.Id)
    .Take(3)
    .ToListAsync(ct);
```
```ts
// Ids are UUIDv7, ordered by the time they were made: sorting by id descending is newest first, with no index.
const latest = await orders.post<Page<Order>>("_query", { sort: { id: "desc" }, take: 3 });
```
<!-- /example -->

A filter on one field with a sort on another needs one index over both: see
[page 4](04-indexes.md#two-fields-filter-then-sort).

Every form is defined in [STOW-PROTOCOL.md § 5.11](../../engineering/STOW-PROTOCOL.md#511-query-grammar), and what
each one means in [algebra.md](../../engineering/algebra.md).

Next: [paging and projection](06-paging-and-projection.md).
