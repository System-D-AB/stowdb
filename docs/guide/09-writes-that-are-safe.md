# 9. Writes that are safe

By the end of this page you can write without overwriting someone else's change, retry a write without applying it
twice, and keep numbers exact.

## A stale revision: `conflict`, and what to do

Two people read the same document and both save. The second save names a revision that is no longer current, and is
refused. Read the document again, apply the change to what is there now, and save again.

<!-- example: writes/conflict-and-retry -->
```csharp
// The second save names the revision it read, which is no longer current: it is refused, not applied.
var theirs = second.ValueOrThrow();
theirs.Stock -= 2;
var refused = await products.UpdateAsync(theirs, expectedRevision: second.Revision, ct);
Console.WriteLine(refused.Error?.Code);   // conflict

// Read again, apply the change to what is there now, and save with the new revision.
var current = await products.GetAsync(kettle, ct);
var latest = current.ValueOrThrow();
latest.Stock -= 2;
(await products.UpdateAsync(latest, expectedRevision: current.Revision, ct)).ValueOrThrow();
```
```ts
// The second save names the revision it read, which is no longer current: it is refused, not applied.
const refused = await save({ ...second.product, stock: second.product.stock - 2 }, second.etag);
console.log(`${refused.status} ${(await refused.json() as { code: string }).code}`);   // 409 conflict

// Read again, apply the change to what is there now, and save with the new revision.
const current = await read();
await save({ ...current.product, stock: current.product.stock - 2 }, current.etag);
```
<!-- /example -->

## Retrying a write: the idempotency key

A write whose connection failed may or may not have been applied. Send it again with the same `Idempotency-Key`, and
it is applied once.

<!-- example: writes/idempotency-key -->
```ts
// A write that timed out may or may not have been applied. Send it again with the same key, and the server
// applies it once: the second request is answered from the first, not written again.
const key = crypto.randomUUID();
const cup = { sku: "CUP-9", name: "Cup", category: "kitchen", price: 7, tags: [], stock: 1 };

await products.post("documents", cup, { "Idempotency-Key": key });
await products.post("documents", cup, { "Idempotency-Key": key });   // the retry

const cups = await products.post<Page<Product>>("_query", { where: { sku: "CUP-9" } });
console.log(`${cups.items.length} cup`);
```
<!-- /example -->

The .NET client sends a key with every write by itself, and never resends a write on its own: a write whose outcome
it cannot know raises `StowOutcomeUnknownException`, which carries the key.

## Numbers a JavaScript number cannot hold

StowDB keeps a number exactly as it was written. JavaScript's `JSON.parse` turns every number into a double, so an
amount with more than about 15 significant digits, or an integer above 2^53, comes back changed, with no error.

<!-- example: writes/numbers-a-double-cannot-hold -->
```ts
const text = await (await fetch(entry, { headers })).text();

// JSON.parse turns every number into a double, and this one changes without an error:
const naive = JSON.parse(text) as { amount: number };
console.log(naive.amount);   // 12345678901234568

// Node 22 hands a reviver the number's exact text. Keep the numbers a double cannot hold as strings:
const exact = JSON.parse(text, (key, value, context?: { source?: string }) =>
  typeof value === "number" && context?.source !== undefined && String(value) !== context.source
    ? context.source
    : value) as { amount: number | string };
console.log(exact.amount);   // "12345678901234567.89"
```
<!-- /example -->

Keep money in whole cents, or read numbers as shown. In C#, `decimal` holds them exactly.

Next: [users and tokens](10-users-and-tokens.md).
