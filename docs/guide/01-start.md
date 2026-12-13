# 1. Start

By the end of this page you will have a StowDB server running and will have made your first calls to it, from C#
and from TypeScript.

## Run a server

For development, run the development server from the [repository](https://github.com/System-D-AB/stowdb). It needs the .NET 10 SDK:

```bash
git clone https://github.com/System-D-AB/stowdb.git
cd stowdb
dotnet run --project src/Stow.Server.Local -- --dir ./.stowdb
```

It listens on `http://127.0.0.1:5500` and answers to the development token `stow_admin_admin`. It is for development
only: it listens on loopback, and that token is well known. In production you run `stowdbs` from the server archive of a
[release](https://github.com/System-D-AB/stowdb/releases),
which writes its own admin token to `config/admin.token` on its first start; see the
[operator's guide](../../engineering/distribution/server-README.md).

## Connect

**C#.** Install the .NET client, `dotnet add package StowDB.Client --prerelease`, and connect with a connection
string. Every C# example in this guide starts with `using Stow.Client;`.

```text
Server=http://127.0.0.1:5500;Token=stow_admin_admin
```

**TypeScript.** No package is needed: the examples call the HTTP API with `fetch`, sending the token as
`Authorization: Bearer <token>` and JSON as the body. The small `call` and `box` helpers they use are in
[`examples/node/scene.ts`](../../examples/node/scene.ts); read it once, it is about what you would write yourself.

## Ask the server what it is

<!-- example: start/capabilities -->
```csharp
var server = (await stow.Admin.GetCapabilitiesAsync(ct)).ValueOrThrow();
Console.WriteLine($"StowDB {server.Server}, protocol {server.Protocol}");
```
```ts
const server = await call<{ server: string; protocol: string }>("GET", "_capabilities");
console.log(`StowDB ${server.server}, protocol ${server.protocol}`);
```
<!-- /example -->

`_capabilities` needs no token. It names the protocol (`v2`) and the server's limits.

## Ask who you are

<!-- example: start/whoami -->
```csharp
var me = (await stow.Admin.GetWhoAmIAsync(ct)).ValueOrThrow();
Console.WriteLine($"{me.Id}: {string.Join(", ", me.Grants.Select(g => $"{g.Key} as {g.Value}"))}");
```
```ts
const me = await call<{ id: string; grants: Record<string, string> }>("GET", "_whoami");
console.log(`${me.id}: ${Object.entries(me.grants).map(([db, role]) => `${db} as ${role}`).join(", ")}`);
```
<!-- /example -->

The development token is an administrator on every database (`*`). An application should not use it: page 10 shows
how to give an application a user of its own.

## Run the examples yourself

Every example in this guide is a program that runs against a server and checks its own answer. With the development
server running:

```bash
dotnet run --project examples/dotnet/Stow.Examples                      # every C# example
dotnet run --project examples/dotnet/Stow.Examples -- queries/equality  # one
node examples/node/queries/equality.ts     # one TypeScript example (Node 23.6+; on 22.6 to 23.5 add --experimental-strip-types)
```

`STOWDB_URL` and `STOWDB_TOKEN` point them at another server. Each example makes a database of its own, seeds it with
a small shop ([`examples/data/shop.json`](../../examples/data/shop.json)), and drops it at the end.

Next: [databases and boxes](02-databases-and-boxes.md).
