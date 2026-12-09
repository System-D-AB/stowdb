# 8. When StowDB says no

By the end of this page you can recognise each refusal an application meets, and fix it.

A refusal is never a silent wrong answer. It has a stable `code` to test, a `message`, and often a `remedy` that
names the fix. In C#, a call that returns a `StowResult` carries it in `result.Error`; a query throws a
`StowDomainException` with it in `e.Error`. Over HTTP, it is the body of the error reply. Every code is listed in
[STOW-PROTOCOL.md § 3](../../engineering/STOW-PROTOCOL.md#3--errors).

## A query on a field with no index: `index_required`

The remedy names the index to declare.

<!-- example: refusals/index-required -->
```csharp
try
{
    await products.Query().Where(p => p.Name == "Mug").ToListAsync(ct);
}
catch (StowDomainException e) when (e.Error.Code == "index_required")
{
    Console.WriteLine(e.Error.Remedy);   // names the index to declare
    code = e.Error.Code;
}
```
```ts
try {
  await products.post("_query", { where: { name: "Mug" } });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## A sort against the index's direction: `wrong_direction`

<!-- example: refusals/wrong-direction -->
```csharp
// ix_price is ascending; a descending sort needs an index declared descending.
try
{
    await products.Query().OrderByDescending(p => p.Price).ToListAsync(ct);
}
catch (StowDomainException e) when (e.Error.Code == "wrong_direction")
{
    Console.WriteLine(e.Error.Remedy);
    code = e.Error.Code;
}
```
```ts
try {
  // ix_price is ascending; a descending sort needs an index declared descending.
  await products.post("_query", { sort: { price: "desc" } });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## A query StowDB will not run: `shape_refused`

There is no "not equal" and no negation: each would read every other document. Ask for what you want instead, or use
`exists false` for a missing field.

<!-- example: refusals/shape-refused -->
```ts
try {
  // There is no "not equal": a negation would read every other document.
  await products.post("_query", { where: { category: { ne: "office" } } });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

In C#, the analyzer refuses `!` in a query at build time.

## A request that cannot be read: `invalid_parameter`

For a text `where`, the refusal says where the problem is (`position`) and what it found there (`token`).

<!-- example: refusals/invalid-parameter -->
```ts
try {
  // Mixing and with or needs parentheses; the refusal says where, by position.
  await products.post("_query", { where: "category eq office or category eq home and price gte 10" });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## An id that exists: `already_exists`

<!-- example: refusals/already-exists -->
```csharp
// Insert never overwrites: a document whose id exists is refused. Save would replace it.
var mug = new Product { Id = Guid.Parse("01920000000070008000000000000101"), Sku = "MUG-2", Name = "Mug" };
var result = await products.InsertAsync(mug, ct);
Console.WriteLine(result.Error?.Code);
```
```ts
try {
  // Insert never overwrites: a document whose id exists is refused. A PUT would replace it.
  await products.post("documents", { id: "01920000000070008000000000000101", sku: "MUG-2", name: "Mug" });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## One id written twice in a batch: `duplicate_operation`

<!-- example: refusals/duplicate-operation -->
```csharp
// One batch may not write one id twice: the order of the two writes would be undefined.
var id = Guid.CreateVersion7();
var results = await products.SaveManyAsync(
[
    new Product { Id = id, Sku = "X-1", Name = "First" },
    new Product { Id = id, Sku = "X-1", Name = "Second" },
], ct);
Console.WriteLine(string.Join(", ", results.Select(r => r.Error?.Code)));
```
```ts
try {
  // One batch may not write one id twice: the order of the two writes would be undefined.
  const id = "01920000000070008000000000000999";
  await products.post("documents/_batch", {
    save: [{ id, sku: "X-1", name: "First" }, { id, sku: "X-1", name: "Second" }],
  });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## Something that does not exist: `not_found`

<!-- example: refusals/not-found -->
```csharp
var missing = await shop.Box<Product>("discontinued").GetAsync(StowId.New(), ct);
Console.WriteLine($"{missing.Error!.Code}: {missing.Error.Message}");
```
```ts
try {
  await discontinued.get("documents/01920000000070008000000000000101");
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## A batch too large: `payload_too_large`

<!-- example: refusals/payload-too-large -->
```ts
try {
  // A batch holds at most 1,000 operations; send more in several batches.
  const many = Array.from({ length: 1001 }, (_, n) => ({ sku: `BULK-${n}`, name: "Bulk" }));
  await products.post("documents/_batch", { insert: many });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

The .NET client splits a large batch into allowed sizes by itself.

## A unique field with no value: `unique_value_required`

<!-- example: refusals/unique-value-required -->
```ts
try {
  // sku has a unique index, and a unique field must have a value: absent or null is refused.
  await products.post("documents", { name: "No sku" });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

## A token the server does not know: `unauthenticated`

<!-- example: refusals/unauthenticated -->
```csharp
await using var stranger = StowClient.FromConnectionString($"Server={server};Token=stow_nobody_wrongsecret");
string? code = null;
try
{
    await stranger.Admin.GetWhoAmIAsync(ct);
}
catch (StowUnauthenticatedException e)
{
    Console.WriteLine(e.Message);
    code = e.Error.Code;
}
```
```ts
const response = await fetch(`${url}/v2/_whoami`, { headers: { Authorization: "Bearer stow_nobody_wrongsecret" } });
const error = await response.json() as { code: string; message: string };
console.log(`${response.status} ${error.code}: ${error.message}`);
```
<!-- /example -->

A token without the role a request needs is `forbidden`: see [page 10](10-users-and-tokens.md). A stale revision is
`conflict`: see [page 9](09-writes-that-are-safe.md). A second value for a unique field is `duplicate_value`: see
[page 4](04-indexes.md#unique).

Next: [writes that are safe](09-writes-that-are-safe.md).
