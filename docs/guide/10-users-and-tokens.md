# 10. Users and tokens

By the end of this page your application runs as a user of its own, with only the role it needs.

A user has a token, and a role on each database it may use: `reader` reads, `writer` also writes, `owner` also
creates and drops boxes and indexes. `admin`, on every database, is for operators.

## An application's own user

<!-- example: users/an-application-user -->
```csharp
// An application runs as its own user, with a role on its own database, never with the admin token.
var user = (await admin.CreatePrincipalAsync(userId, "a-long-random-secret", ct)).ValueOrThrow();
(await admin.GrantRoleAsync(userId, shop, "writer", ct)).ValueOrThrow();

await using var app = StowClient.FromConnectionString($"Server={server};Token={user.Token}");
var orders = app.GetDatabase(shop).Box<Order>();
var receipt = (await orders.InsertAsync(new Order { Status = "open", Total = 5m }, ct)).ValueOrThrow();
```
```ts
// An application runs as its own user, with a role on its own database, never with the admin token.
const user = await call<{ token: string }>("POST", "_users", { id, secret: "a-long-random-secret" });
await call("POST", "_grants", { id, database: shop, role: "writer" });

const app = { Authorization: `Bearer ${user.token}`, "Content-Type": "application/json" };
const response = await fetch(`${url}/v2/dbs/${shop}/boxes/orders/documents`, {
  method: "POST", headers: app, body: JSON.stringify({ status: "open", total: 5 }),
});
const receipt = await response.json() as Receipt;
```
<!-- /example -->

The token is shown once, when the user is created. Keep it with the application's other secrets.

## A reader cannot write: `forbidden`

<!-- example: users/reader-cannot-write -->
```csharp
var user = (await admin.CreatePrincipalAsync(userId, "another-long-random-secret", ct)).ValueOrThrow();
(await admin.GrantRoleAsync(userId, shop, "reader", ct)).ValueOrThrow();

await using var reports = StowClient.FromConnectionString($"Server={server};Token={user.Token}");
var orders = reports.GetDatabase(shop).Box<Order>();
var count = await orders.Query().Where(o => o.Status == "open").CountAsync(ct);   // reading is allowed
string? refused = null;
try
{
    await orders.InsertAsync(new Order { Status = "open", Total = 1m }, ct);
}
catch (StowForbiddenException e)
{
    Console.WriteLine($"{count.Count} open orders; writing: {e.Error.Code}");
    refused = e.Error.Code;
}
```
```ts
const user = await call<{ token: string }>("POST", "_users", { id, secret: "another-long-random-secret" });
await call("POST", "_grants", { id, database: shop, role: "reader" });

const reports = { Authorization: `Bearer ${user.token}`, "Content-Type": "application/json" };
const orders = `${url}/v2/dbs/${shop}/boxes/orders`;
const count = await (await fetch(`${orders}/_count`, {           // reading is allowed
  method: "POST", headers: reports, body: JSON.stringify({ where: { status: "open" } }),
})).json() as { count: number };
const write = await fetch(`${orders}/documents`, {
  method: "POST", headers: reports, body: JSON.stringify({ status: "open", total: 1 }),
});
console.log(`${count.count} open orders; writing: ${write.status}`);
```
<!-- /example -->

The roles are in [STOW-PROTOCOL.md § 1, *Authorization*](../../engineering/STOW-PROTOCOL.md#authorization).

That is the guide. For a whole application on the .NET client, see the
[shop sample](../../samples/Stow.Sample.Shop/README.md).
