# 014 — Connections and databases in the .NET client

> **Status:** implemented 2026-10-25 (approved 2026-10-25, all tasks chosen; open questions answered below; see `tasks.md`
> for what was done differently). **Decides from:** V4 (.NET clients are typed), V5 (the client holds caches, not
> sessions), V65 (clients are given the cluster; failover is theirs), V71 (one way), V73 (the client series).
> **Proposes:** V78 (§ *Decisions*). **Depends on:** 009, 010. **Comes before:** 013 (declarations hang off the
> database object) and 012 (the sample is written on it).

## Introduction

An application may use more than one StowDB database: a shop and its analytics on one server, or a database on
another server under another credential. Today's client mixes two things in one object:

- **`StowClient` is a connection and a "current database" at once.** It owns the HTTP pipeline (base URL, token,
  retries, timeout) and also a database name that `Box<T>()`, `Query<T>()` and the CRUD shortcuts use.
- **A second database is `ForDatabase("x")`**, which returns another `IStowClient` that shares the connection. That is
  a client that is really a database.
- **A type can name its database with `[Database("x")]`.** So the database comes from three places: the client's
  option, `ForDatabase`, and the attribute. Spec 009 had to rule which wins (R8.1).
- **DI registers clients, not databases.** `AddStowClient` gives one `IStowClient`. `AddKeyedStowClient` gives more,
  each with its own connection, even when they reach the same server with the same token.
- **Administrative calls take a database name as a string** (`Admin.CreateBoxAsync(db, box)`,
  `Admin.ListIndexesAsync(db, box)`), beside the same operations on `IDocumentBox`. That is two ways to do one thing.

The maintainer decided on 2026-10-25:

- **split the connection from the database;**
- **register databases by name**, each from its own connection string, sharing one connection where the server and
  credential are the same;
- **remove `[Database]`;**
- **write connection strings as `key=value` pairs.**

## Requirements

### R1 — A connection is a server and a credential

- **R1.1** `StowClient` is the connection: base URL, token, timeout, retries, the HTTP pipeline (009 R2). It holds no
  current database.
- **R1.2** `StowClient` keeps only the calls that concern the server: `Admin` for databases (list, create, drop,
  import), principals, grants, health, capabilities and `whoami`.
- **R1.3** `StowClientOptions.Database` is removed.

### R2 — A database is a cheap handle on a connection

- **R2.1** `IStowDatabase StowClient.GetDatabase(string name)` returns a handle on one database. It shares the
  connection, costs no request to create, and does not own the connection: disposing it is not possible, and it stays
  valid while its `StowClient` lives.
- **R2.2** `IStowDatabase` carries what concerns one database:
  - `Name`;
  - `Box<T>()` and `Box<T>(string name)`;
  - the stow_box calls: list, create, drop;
  - `ExportAsync`.

  The document calls (get, insert, save, patch, delete, batches, `Query()`) stay on `IDocumentBox<T>`, as today.
- **R2.3** The same name always reaches the same database. Two handles from one client for one name are
  interchangeable; the client may cache them.
- **R2.4** The calls removed from `StowClient` are not kept as shortcuts (V71):
  - `Box<T>()`, `Query<T>()`, `GetAsync<T>`, `InsertAsync<T>` and the other document shortcuts;
  - `ForDatabase`, `CurrentDatabase`;
  - the `Admin` overloads that take a database and stow_box name for stow_box, index, `_queryable` and `_shape`
    work.

  Each has one home: `IStowDatabase` or `IDocumentBox<T>`.
- **R2.5** `IDocumentBox<T>` gains `GetQueryableAsync` and `GetShapeAsync`, which leave `Admin` (R2.4).

### R3 — `[Database]` is removed

- **R3.1** `DatabaseAttribute` is deleted. A document type says which stow_box it lives in (`[Box]`), never which
  database: the handle the application calls decides. The same type can live in two databases.
- **R3.2** `ModelMetadata.DeclaredDatabaseName` and the database rule of 009 R8.1 are deleted with it.

### R4 — Connection strings

- **R4.1** A connection string is `key=value` pairs separated by `;`. Keys are matched without regard to case, and
  each key has one name:

  | Key | Meaning | Required |
  |---|---|---|
  | `Server` | the base URL, `http://` or `https://` | yes |
  | `Database` | the database a registration names (R5) | for `AddStowDatabase` |
  | `Token` | the bearer token | no |
  | `Timeout` | per-request timeout in seconds | no (30) |
  | `Retries` | read retries (009 R2) | no (3) |

- **R4.2** An unknown key, a repeated key, a malformed value or a missing required key is refused when the string is
  parsed, with an `ArgumentException` naming the key. The token's value never appears in an exception message or
  in `ToString()`.
- **R4.3** `StowConnectionString.Parse(string)` is public, so an application can read one itself.
- **R4.4** The token can also be supplied apart from the string (R5.3), so a secret need not sit in configuration
  beside the server's address.

### R5 — Dependency injection registers databases

- **R5.1** `services.AddStowDatabase(string name, string connectionString)` registers a keyed `IStowDatabase` under
  `name`. Its connection is resolved once, at first use.
- **R5.2** `services.AddStowDatabase(string connectionString)` registers the unkeyed `IStowDatabase`, for an
  application with one database. At most one unkeyed registration is allowed; a second is refused at registration.
- **R5.3** Each `AddStowDatabase` has an overload taking `Action<StowDatabaseOptions>` for what a string does not
  hold: a token from a secret store, conventions (010), the `HttpClient` factory name.
- **R5.4** **Registrations whose connection settings are equal share one `StowClient`.** Equal means server, token,
  timeout, retries and conventions are all equal. A registration that differs in any of them gets its own. So two
  databases on one server under one token make one connection pool, and a database under another token makes a
  second.
- **R5.5** `services.AddStowClient(string connectionString)` registers a `StowClient` for applications that do only
  server administration. It shares the connection with an `AddStowDatabase` whose settings are equal.
- **R5.6** `AddKeyedStowClient` and today's `AddStowClient(Action<StowClientOptions>)` are removed (V71). R5.3's
  options cover what they configured.
- **R5.7** Every connection the container created is disposed with the container; a `StowClient` the application
  created itself is the application's to dispose.

### R6 — Its users follow

- **R6.1** The Explorer holds one `StowClient` per connected server, and a database handle per database it shows,
  instead of a client per database.
- **R6.2** The tests, the load harness and spec 012's sample use `GetDatabase` and `IStowDatabase`.
- **R6.3** Spec 013 is amended: `DeclareAsync` is a method of `IStowDatabase`, and the startup step is declared per
  database registration (013 R3, R12).
- **R6.4** `engineering/client.md` documents connections, databases, connection strings and DI registration,
  replacing its sections on `ForDatabase` and `[Database]`.

### R7 — Verification

- **R7.1** Tests:
  - two handles on one client reach two databases and share one transport;
  - disposing the client ends both;
  - `[Database]` no longer compiles (the type is gone);
  - the same `[Box]` type is used in two databases from one process.
- **R7.2** Connection-string tests: each key; key case; each refusal of R4.2; the token absent from every message.
- **R7.3** DI tests:
  - two `AddStowDatabase` with equal settings resolve one `StowClient`;
  - a different token resolves two;
  - a second unkeyed registration is refused;
  - the container disposes what it created.

## Decisions

**V78 (proposed) — A connection is a server and a credential; a database is a handle on it.** The .NET client's
`StowClient` is a connection and holds no database. `GetDatabase(name)` gives a cheap handle, as many as the
application needs, sharing the connection. Document types name their stow_box, never their database. Dependency
injection registers databases by name, from `key=value` connection strings, and databases whose connection settings
are equal share one connection.

## Out of scope

- **Several servers behind one connection** (a cluster: one writer, many readers, failover). V65 and spec 003 own
  that; a connection string will gain the cluster's addresses there, not here.
- **Credentials other than a bearer token.**
- **Server-side changes.** None are needed.

## Open questions

**Answered by the maintainer on 2026-10-25, each taking the recommendation:** (1) `ExportAsync` is on the database
handle; (2) `GetDatabase` returns the same handle for the same name; (3) `Timeout` is whole seconds.

1. **`ExportAsync` on the database handle.** Recommended: yes, it is per database and needs only `reader`. Import
   stays on `Admin`, because it may create a database and needs `admin`.
2. **Caching handles** (R2.3). Recommended: `GetDatabase` returns the same object for the same name, so a handle's
   own caches (type metadata, stow_box handles) are kept.
3. **`Timeout` in seconds or as a .NET `TimeSpan` string?** Recommended: seconds, an integer, which every
   configuration system writes the same way.
