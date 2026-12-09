# 014 — Design

> Requirements: [`requirements.md`](requirements.md). All changes are in `src/Stow.Client`, with its users (the
> Explorer, tests, the load harness). No server or wire change.

## 1. The shape

```
StowClient  (one per server + credential + settings)          IServiceCollection
 ├─ Transport : StowHttpTransport   (009: retries, keys, timeout)    AddStowDatabase("shop", cs) ─┐
 ├─ Admin     : server administration                                AddStowDatabase("bi",   cs) ─┼─► ConnectionRegistry
 └─ GetDatabase(name) ─► IStowDatabase  (cached per name)                                         │     one StowClient per
                          ├─ Name                                                                 │     equal settings
                          ├─ Box<T>() / Box<T>(name) ─► IDocumentBox<T>                          ▼
                          ├─ ListBoxes / CreateBox / DropBox                             keyed IStowDatabase
                          └─ ExportAsync
```

## 2. Public API

```csharp
public sealed class StowClient : IDisposable, IAsyncDisposable
{
    public StowClient(StowClientOptions options, HttpClient? httpClient = null);
    public static StowClient FromConnectionString(string connectionString, HttpClient? httpClient = null);   // Database key ignored
    public IStowAdminClient Admin { get; }
    public IStowDatabase GetDatabase(string name);
}

public interface IStowDatabase
{
    string Name { get; }
    IDocumentBox<T> Box<T>();
    IDocumentBox<T> Box<T>(string boxName);
    Task<StowResult<IReadOnlyList<BoxInfo>>> ListBoxesAsync(CancellationToken ct = default);
    Task<StowResult<string>> CreateBoxAsync(string boxName, CancellationToken ct = default);
    Task<StowResult<string>> DropBoxAsync(string boxName, CancellationToken ct = default);
    Task<StowResult<byte[]>> ExportAsync(CancellationToken ct = default);
}
```

- `IStowClient` is deleted. An interface over one sealed implementation, which every caller can mock at the
  `IStowDatabase` / `IDocumentBox<T>` level, earns nothing. `IStowDatabase` stays an interface, because applications
  inject and fake it.
- `StowDatabase` (internal) holds the transport and the name, and caches `DocumentBox<T>` per (type, stow_box) as
  `StowClient` does today. `StowClient` caches `StowDatabase` per name in a `ConcurrentDictionary` (open question 2).
- `IStowAdminClient` loses the per-database stow_box, index, `_queryable` and `_shape` methods (R2.4).
  `IDocumentBox<T>` gains `GetQueryableAsync` and `GetShapeAsync`, reading as `Admin` reads them today (009, 011).

## 3. Connection strings (R4)

```csharp
public sealed record StowConnectionString(Uri Server, string? Database, string? Token, TimeSpan Timeout, int Retries)
{
    public static StowConnectionString Parse(string text);
    public StowClientOptions ToOptions();
    public override string ToString();   // Token=*** when a token is present
}
```

The parser splits on `;`, skips empty segments (a trailing `;` is common), and splits each segment at its first `=`.
Keys are trimmed and matched ordinal-ignore-case against the five names. Values are trimmed. A value that holds a
`;` is not supported, and no key needs one; a token never contains one. Every refusal is an `ArgumentException` whose
message names the key and never echoes the token's value.

## 4. Registration and sharing (R5)

```csharp
public static class StowServiceCollectionExtensions
{
    public static StowDatabaseBuilder AddStowDatabase(this IServiceCollection s, string name, string connectionString, Action<StowDatabaseOptions>? configure = null);
    public static StowDatabaseBuilder AddStowDatabase(this IServiceCollection s, string connectionString, Action<StowDatabaseOptions>? configure = null);
    public static IServiceCollection AddStowClient(this IServiceCollection s, string connectionString, Action<StowDatabaseOptions>? configure = null);
}
```

- `StowDatabaseBuilder` is returned so 013 can hang `.Declare(…)` on a registration.
- **`ConnectionRegistry`** (internal, a singleton) maps a `ConnectionKey` to a lazily created `StowClient`. The key is
  `(Server, Token, Timeout, Retries, Conventions identity, HttpClient name)`. Conventions are compared by reference:
  an application that passes the same `StowConventions` object to two registrations shares the connection, and one
  that builds two shares nothing. It is the safe reading, because a convention can be a closure.
- Each registered `IStowDatabase` resolves `registry.Client(key).GetDatabase(name)`. The registry is disposed with the
  container and disposes its clients (R5.7).
- The `HttpClient` comes from `IHttpClientFactory` under a name per connection key. The transport does not own a
  client it is given (009), so the factory keeps its pooling.
- A second unkeyed `AddStowDatabase` throws `InvalidOperationException` at registration (R5.2).

## 5. Removing `[Database]` (R3)

`DatabaseAttribute`, `ModelMetadata.DeclaredDatabaseName` and `StowClient`'s database rule are deleted, along with
009's `ForDatabase_wins_over_the_types_Database_attribute` test. 009's tasks gain an amendment line: "R8.1 superseded
by 014 R3". The analyzers do not read `[Database]` (checked: no reference). A type that used `[Database]`, of which
the repository has two, both in tests, stops compiling. That is the intended way an application learns of the
change.

## 6. The Explorer (R6.1)

`StowApiClient.GetClient(url, token, database)` caches a client per (url, token, **database**), so it opens a
connection per database. It becomes `Connection(url, token)`, caching `StowClient` per (url, token), and
`Database(url, token, name)`, which returns `Connection(…).GetDatabase(name)`. Call sites that pass `database:` use
`Database(…)`. Server-level calls use `Connection(…).Admin`.

## 7. Documents

`engineering/client.md` gains *Connections and databases*: the two objects, connection strings, DI registration,
sharing, and an example of two databases on one server and one on another. It replaces the text on `ForDatabase`
(009) and `[Database]`. `README.md`'s client snippet changes to `AddStowDatabase`.

## 8. What this design deliberately does not do

- It does not keep `ForDatabase`, `CurrentDatabase`, `IStowClient` or the client-level shortcuts as obsolete aliases
  (V71).
- It does not let a type choose its database.
- It does not pool connections across processes or add a connection limit of its own. `HttpClient` and its factory
  already pool.

## 9. Risks

- **A wide API break.** Every test and sample that wrote `client.Box<T>()` changes to `client.GetDatabase(…).Box<T>()`
  or an injected `IStowDatabase`. The change is mechanical, and the solution builds after each task.
- **Sharing by settings.** Two registrations meant to be isolated (separate pools) but configured identically
  share one. R5.3 lets an application name a distinct `HttpClient` to separate them; that is the documented way.
