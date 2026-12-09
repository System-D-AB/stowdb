# 3. Documents

By the end of this page you can insert, read, replace, update, patch and delete documents, one at a time and in
batches.

A document is a JSON object. Its `id` identifies it in its box: if you do not give one, StowDB assigns a UUIDv7,
written as 32 hexadecimal characters. Every write gives the document a new **revision**, starting at 1.

## Insert and read

<!-- example: documents/insert-and-read -->
```csharp
var receipt = (await products.InsertAsync(
    new Product { Sku = "CUP-1", Name = "Cup", Category = "kitchen", Price = 7.5m, Tags = ["ceramic"] }, ct)).ValueOrThrow();

var read = await products.GetAsync(receipt.Id, ct);
var cup = read.ValueOrThrow();
Console.WriteLine($"{receipt.Id}: {cup.Name}, revision {read.Revision}");
```
```ts
const receipt = await products.post<Receipt>("documents",
  { sku: "CUP-1", name: "Cup", category: "kitchen", price: 7.5, tags: ["ceramic"], stock: 0 });

const cup = await products.get<Product>(`documents/${receipt.id}`);
console.log(`${receipt.id}: ${cup.name}, revision ${receipt.revision}`);
```
<!-- /example -->

Insert never overwrites. If the id you give already exists, the insert is refused with `already_exists` (page 8).

## Save with your own id

Save creates the document if its id is new and replaces it if not. In HTTP terms it is a `PUT` to the document's
address.

<!-- example: documents/save-with-your-own-id -->
```csharp
var id = Guid.CreateVersion7();
var bowl = new Product { Id = id, Sku = "BWL-1", Name = "Bowl", Category = "kitchen", Price = 14m };

(await products.SaveAsync(bowl, ct: ct)).ValueOrThrow();      // created
bowl.Price = 12m;
(await products.SaveAsync(bowl, ct: ct)).ValueOrThrow();      // replaced

var saved = (await products.GetAsync(StowId.From(id), ct)).ValueOrThrow();
```
```ts
const id = "01920000000070008000000000000901";
const bowl = { sku: "BWL-1", name: "Bowl", category: "kitchen", price: 14, tags: [], stock: 0 };

await products.put(`documents/${id}`, bowl);                    // created
await products.put(`documents/${id}`, { ...bowl, price: 12 });  // replaced

const saved = await products.get<Product>(`documents/${id}`);
```
<!-- /example -->

## Update, on the condition that nobody changed it

Read the document with its revision, change it, and save it on the condition that the revision is still the one you
read. If someone saved in between, your save is refused with `conflict` and nothing is overwritten. Page 9 shows what
to do then.

<!-- example: documents/update-with-revision -->
```csharp
var read = await products.GetAsync(lamp, ct);
var product = read.ValueOrThrow();
product.Stock -= 1;

// Saved only if nobody changed the lamp since it was read: the revision is the condition.
var updated = (await products.UpdateAsync(product, expectedRevision: read.Revision, ct)).ValueOrThrow();
Console.WriteLine($"revision {read.Revision} -> {updated.Revision}");
```
```ts
const read = await fetch(lamp, { headers });
const etag = read.headers.get("ETag")!;          // the revision, as the server sent it
const product = await read.json() as Product;

// Saved only if nobody changed the lamp since it was read: If-Match is the condition.
const updated = await fetch(lamp, {
  method: "PUT",
  headers: { ...headers, "If-Match": etag },
  body: JSON.stringify({ ...product, stock: product.stock - 1 }),
});
console.log(`${updated.status}: revision ${etag} -> ${updated.headers.get("ETag")}`);
```
<!-- /example -->

In C#, the revision is `result.Revision` and the condition is `expectedRevision`. Over HTTP, the revision is the
`ETag` header and the condition is `If-Match`.

## Patch

A patch changes the fields it names and leaves the rest. `set` gives fields values (`null` is a value), `remove`
removes fields, and `addToSet` and `removeFromSet` change an array by membership.

<!-- example: documents/patch -->
```csharp
(await products.PatchAsync(mug, p => p
    .Set(x => x.Price, 11m)
    .AddToSet(x => x.Tags, "sale"), ct: ct)).ValueOrThrow();

var patched = (await products.GetAsync(mug, ct)).ValueOrThrow();
```
```ts
await products.patch(`documents/${mug}`, {
  set: { price: 11 },
  addToSet: { tags: ["sale"] },
});

const patched = await products.get<Product>(`documents/${mug}`);
```
<!-- /example -->

## Delete

<!-- example: documents/delete -->
```csharp
(await products.DeleteAsync(stapler, ct: ct)).ValueOrThrow();

var gone = await products.GetAsync(stapler, ct);
Console.WriteLine(gone.Error?.Code);   // not_found
```
```ts
await products.delete(`documents/${stapler}`);

try {
  await products.get(`documents/${stapler}`);
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(e.error.code);   // not_found
  code = e.error.code;
}
```
<!-- /example -->

## Many at once

A batch sends many writes in one request, and answers **one result per document**. A batch is not a transaction:
some documents may be written while others are refused, and the results say which.

<!-- example: documents/batch -->
```csharp
var results = await products.InsertManyAsync(
[
    new Product { Sku = "SPN-1", Name = "Spoon", Category = "kitchen", Price = 2m },
    new Product { Sku = "FRK-1", Name = "Fork", Category = "kitchen", Price = 2m },
    new Product { Sku = "MUG-1", Name = "Another mug", Category = "kitchen", Price = 9m },
], ct);

foreach (var result in results)
{
    Console.WriteLine(result.IsSuccess ? $"{result.Id}: created" : $"{result.Id}: {result.Error!.Code}");
}
```
```ts
const { insert } = await products.post<{ insert: BatchResult[] }>("documents/_batch", {
  insert: [
    { sku: "SPN-1", name: "Spoon", category: "kitchen", price: 2, tags: [], stock: 0 },
    { sku: "FRK-1", name: "Fork", category: "kitchen", price: 2, tags: [], stock: 0 },
    { sku: "MUG-1", name: "Another mug", category: "kitchen", price: 9, tags: [], stock: 0 },
  ],
});

for (const result of insert) {
  console.log(result.success ? `${result.id}: created` : `${result.id}: ${result.errorCode}`);
}
```
<!-- /example -->

The third product is refused because `sku` has a unique index and `MUG-1` is taken. The first two are written all
the same. The rules are in [STOW-PROTOCOL.md § 5.12](../../engineering/STOW-PROTOCOL.md#512-_batch-semantics).

Next: [indexes](04-indexes.md).
