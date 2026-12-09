# 2. Databases and boxes

By the end of this page you can create a database, create the boxes in it, list them and drop them.

A **database** groups boxes, and users are given access to a database. A **box** holds documents of one kind:
`orders`, `customers`. A box takes any JSON object, but it is designed for documents of one shape.

## Create a database and its boxes

<!-- example: boxes/create-and-list -->
```csharp
(await stow.Admin.CreateDatabaseAsync(name, ct)).ValueOrThrow();
var inventory = stow.GetDatabase(name);

(await inventory.CreateBoxAsync("suppliers", ct)).ValueOrThrow();
(await inventory.CreateBoxAsync("deliveries", ct)).ValueOrThrow();

var boxes = (await inventory.ListBoxesAsync(ct)).ValueOrThrow();
```
```ts
await call("POST", "dbs", { name });
await call("POST", `dbs/${name}/boxes`, { name: "suppliers" });
await call("POST", `dbs/${name}/boxes`, { name: "deliveries" });

const { boxes } = await call<{ boxes: { name: string }[] }>("GET", `dbs/${name}/boxes`);
```
<!-- /example -->

In C#, you rarely create boxes by hand: declaring your model creates them, with their indexes (page 4).

## Drop a box

<!-- example: boxes/drop -->
```csharp
(await shop.DropBoxAsync("orders", ct)).ValueOrThrow();
var boxes = (await shop.ListBoxesAsync(ct)).ValueOrThrow();
```
```ts
await call("DELETE", `dbs/${database}/boxes/orders`);
const { boxes } = await call<{ boxes: { name: string }[] }>("GET", `dbs/${database}/boxes`);
```
<!-- /example -->

Dropping a box deletes its documents and its indexes. Dropping a database deletes its boxes.

## Names

A name may not begin with `_` or `-`: the protocol uses `_` for its own paths (`_query`, `_count`) and StowDB uses
`-` for its own databases. Such a name is refused, never adjusted:

<!-- example: boxes/names-that-are-refused -->
```csharp
var result = await shop.CreateBoxAsync("_drafts", ct);
if (result.IsFailure)
{
    Console.WriteLine($"{result.Error!.Code}: {result.Error.Message}");
}
```
```ts
try {
  await call("POST", `dbs/${database}/boxes`, { name: "_drafts" });
} catch (e) {
  if (!(e instanceof Refused)) throw e;
  console.log(`${e.error.code}: ${e.error.message}`);
  code = e.error.code;
}
```
<!-- /example -->

The rules are in [STOW-PROTOCOL.md § 1, *Reserved names*](../../engineering/STOW-PROTOCOL.md#reserved-names).

Next: [documents](03-documents.md).
