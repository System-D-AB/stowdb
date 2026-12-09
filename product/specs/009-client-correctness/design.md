# 009 — Design

> Requirements: [`requirements.md`](requirements.md). Every change is in `src/Stow.Client` and its tests, except
> where open question 1 is answered (a), which adds one array to `_batch`. The wire otherwise stays as
> `engineering/STOW-PROTOCOL.md` defines it.

## 1. Approach

**Test first, from the probe.** The audit's probe (16 scenarios, run against `StowLocal`) becomes
`tests/Stow.Client.Tests/Correctness/`, one test class per area below. Each test is written against today's client
and shown failing before its fix. `ClientCorrectnessFixture` starts one `StowLocal` per class, creates a
`correctness` database and the stow_boxes and indexes the tests need, and exposes both a `StowClient` and a raw
`HttpClient`. The raw client is used only to observe what was stored, never to act for the client.

The work is ordered by harm (tasks.md): errors first, because every later test needs to read the server's error,
then writes, then queries, results and names.

## 2. Transport (R1, R2, R9)

### Error parsing (R1.1–R1.3)

```csharp
var text = await response.Content.ReadAsStringAsync(ct);          // whole body; no Length on a network stream
StowErrorDetails details = TryParseEnvelope(text, out var parsed)   // has a non-empty "code"
    ? parsed with { StatusCode = status, ServerSent = true }
    : new StowErrorDetails(code: "", message: $"HTTP {status} {reason} with no StowDB error body.", statusCode: status)
      { ServerSent = false };
```

- **`StowErrorDetails` gains `ServerSent`** (`[JsonIgnore]`). The table of default codes is deleted. `JsonException`
  is the only exception caught while parsing, and only to decide `ServerSent = false`.
- **5xx:** `throw new StowServerException(details)`. This is a new `StowClientException` subclass with an `Error`
  property, like `StowDomainException`. 401 and 403 keep their typed exceptions.
- **Transport failures:**
  - `StowConnectionException` and `StowTimeoutException` keep their inner exception. The timeout passes the caught
    `OperationCanceledException` instead of `null!`.
  - For a write whose connection broke after sending, `StowOutcomeUnknownException` (R2.2) replaces
    `StowConnectionException`.

### Read or write (R2.1, R2.3)

The transport classifies each request before sending, and the classification travels on the request so the
handlers can read it:

```csharp
request.Options.Set(StowRequestKind.Key, kind);   // Read | Write
```

| Request | Kind |
|---|---|
| `GET` | Read |
| `POST …/_query`, `…/_count`, `…/_explain`, `…/_aggregate` | Read |
| `POST …/documents/_batch` with only `get` | Read (decided by the caller, which knows the body) |
| every other `POST`, `PUT`, `PATCH`, `DELETE` | Write |

`SendAsync` gains a `StowRequestKind kind` parameter, required, so no call site is classified by accident. Every
call site in `DocumentBox`, `StowQuery` and `StowAdminClient` names its kind.

- **`TransientRetryDelegatingHandler`** retries only `Read`. For a `Write` it returns the first response, and lets
  the first exception through.
- **The transport** turns an `HttpRequestException` or `IOException` on a `Write` into `StowOutcomeUnknownException`
  (method, path, idempotency key). On a `Read` it turns them into `StowConnectionException`, after the handler's
  retries.
- **A write refused with a status** (503, 409, 422, …) is a response, not an exception, so it is reported as refused
  through R1. It was not applied.

### One pipeline on every construction path (R2.4, R2.5)

- **The handlers become the client's, not the `HttpClient`'s.** `StowHttpTransport` applies idempotency and retry
  itself around `HttpClient.SendAsync`, through a private method that loops for reads and stamps the key for
  writes. It no longer depends on how the `HttpClient` was built. The two `DelegatingHandler` classes stay public,
  for applications that want them in their own pipeline, but the client no longer needs them.
- **`Timeout`** is applied as a per-request `CancellationTokenSource.CancelAfter(options.Timeout)`, linked to the
  caller's token. A timeout and a caller cancellation are then told apart on every path, and an injected client's
  own `Timeout` still applies on top.
- **`AddStowClient` / `AddKeyedStowClient`** keep using `IHttpClientFactory`. With the pipeline in the transport,
  the factory's client gets the same behaviour. Test: a spy handler on the factory's named client sees an
  `Idempotency-Key` on every write, and sees a read retried and a write not.

### Revision names (R9.1)

- `SendAsync(…, long? ifMatchRevision, …)`.
- `StowResult<T>.Revision` stays; `EngineSequence` is removed.
- `WriteReceipt(Id, Revision, Outcome)`, and `ETag` stays.
- `SaveResult` is removed: its only use was `DeleteManyAsync`, which now builds `WriteReceipt`s. The non-generic
  `DocumentResult` carries a `WriteReceipt?` and a `StowErrorDetails?`, like `DocumentResult<T>`.
- `IDocumentBox`'s `expectedSequence` parameters become `expectedRevision`. `ExtractSequenceHeaders` reads the
  ETag only.

## 3. Serialisation (R3.1, R3.2)

- **Document serialisation:** `CreateDefaultJsonOptions` drops `DefaultIgnoreCondition = WhenWritingNull`. A
  caller's own `JsonSerializerOptions` are used as given. `engineering/client.md` says that ignoring nulls breaks
  V24, and the client warns once, through `ILogger` when one is configured, if the given options set
  `WhenWritingNull`.
- **Envelopes** (`QueryRequest`, `BatchRequest`, `PatchRequest`, the admin bodies) keep or gain an explicit
  `[JsonIgnore(Condition = WhenWritingNull)]` on each optional property. They are the client's own requests, where
  absent means "not given". Anonymous-object bodies become small records with those attributes, so R3.2 does not
  depend on the global option.
- **Test (R3.1):** insert `Status = null`, read `…/raw`, and assert `"status":null`. A query `exists true` on an
  indexed `status` returns the document, and `exists false` does not.

## 4. Field paths (R4.1, R5.2)

**`JsonPathResolver<T>`** (new, in `Stow.Client.Mapping`) turns a member chain into the JSON path the serialiser
writes, using the transport's `JsonSerializerOptions`:

```csharp
JsonTypeInfo info = options.GetTypeInfo(typeof(T));         // honours [JsonPropertyName], naming policy, resolver
// for each MemberExpression from the parameter outwards:
//   find the JsonPropertyInfo whose AttributeProvider is that member; take its Name; descend into its PropertyType
// join with "."; an array element type is entered with "[]" (o.Items.Select(i => i.Sku) is out of scope; Contains is not)
```

- **The resolver is the one place a C# member becomes a wire name.** `StowExpressionVisitor`, `StowQuery`
  (`OrderBy`, `Select`, the aggregates) and `PatchBuilder` all use it. Their three `ToCamelCase` copies are
  deleted.
- **The visitor becomes generic over `T`** (`StowExpressionVisitor<T>.Translate(predicate, options)`), so it can
  reach the type information. The parameterless static entry point is removed.
- **A member the serialiser does not write** (`[JsonIgnore]`, no getter) is refused (R4.4), naming it.
- **`Select(params string[])` takes JSON paths as written.** The client no longer camel-cases them, because a
  string is already a wire name. A typed `Select(params Expression<Func<T, object>>[])` is added, resolved by the
  resolver.

## 5. Predicates (R4.2–R4.4)

- **Range bounds:** two predicates on one field merge only when their bound keys do not overlap (`gt` with `lt`,
  `gte` with `lte`). A repeated key is not merged: both stay, under `all`, and the server intersects them. This is
  correct by the algebra's `all` (§ 3) and needs no client-side reasoning about which bound is tighter.
- **One filter value, one builder.** `StowQuery` keeps a single `Dictionary<string, object?>? _filter`: a
  predicate, or an `all`/`any` node. It replaces the `Where`/`All`/`Any` triple, so no call path can forget a
  part. `QueryRequest.Where` carries it, and `all`/`any` are written inside `where`. The protocol accepts that form
  (§ 5.11, *Recursive boolean composition*). `CountAsync`, `ExplainAsync`, `ToPageAsync`, `ToListAsync`,
  `ToPagesAsync` and the aggregates all build their body through one method, `BuildBody(kind)`, which includes
  `ids` wherever the endpoint takes it.
- **Refusals stay as they are** (`!`, non-member operands, unsupported methods), plus: a nested member through a
  collection, and a member the serialiser does not write.

## 6. Writes (R3.3, R5.1, R6.1)

- **`InsertAsync`, `SaveAsync`, `PatchAsync` and `DeleteAsync`** read the response body
  (`{"id","revision","outcome"}`), map `outcome` (`created` → `Inserted`, `updated` → `Updated`) and take the
  revision from the ETag, falling back to the body. An unknown outcome raises `StowProtocolException` (R6.4). The
  transport's special case that builds a `WriteReceipt` from headers alone is removed.
- **`PatchBuilder`:** a member chain longer than one is refused with `ArgumentException`: *"Patch paths are
  top-level fields (V45): set 'address' to the whole new value instead of 'address.city'."*
- **`InsertManyAsync`** follows open question 1:
  - **(a)** the server's `_batch` gains `insert: [docs]`, with per-item results (`inserted`, or `failed` with
    `conflict` when the id exists), counted in the 1 000-operation cap, a duplicate id with any other write refused
    as today. The protocol's § 5.12 and the batch row change, and conformance covers it;
  - **(b)** one `POST` per document, sequentially, each reported on its own;
  - **(c)** the method is removed.

## 7. Results (R1.4, R6.2–R6.5)

- **`BatchWriteResponseItem`** gains `Success`, `ErrorCode` and `ErrorMessage`. `ExecuteWriteBatchAsync` and
  `DeleteManyAsync` index the response items by id. Each request id is reported from its own item. A request id
  missing from the response raises `StowProtocolException`, never a guess. A failed item becomes
  `DocumentResult.Failure(id, new StowErrorDetails(item.ErrorCode, item.ErrorMessage) { ServerSent = true })`.
- **A whole-batch refusal** (409 `duplicate_operation`, 422 `payload_too_large`) gives every item of the chunk the
  server's error, with `ServerSent = true`. Nothing was applied, and the error says so.
- **`BatchGetResponseItem`** gains `ErrorCode` and `ErrorMessage`. A missing document is `not_found` only because
  the server said so.
- **Enum mapping (R6.4):** one helper, `WireEnum.Parse<TEnum>(string value, string field)`, used by `ListBoxesAsync`,
  `ListIndexesAsync`, `GetQueryableAsync`, the grant roles and the write outcomes. It throws `StowProtocolException`
  *"The server sent '{value}' for {field}, which this client does not know."*. The numeric role mapping in
  `ListPrincipalsAsync` goes: roles are strings on the wire.
- **`CreatePrincipalAsync`:** returns `res.Value.Token`. If it is missing, `StowProtocolException`.

## 8. Calls (R7)

- **`IDocumentBox.ListIndexesAsync`** returns `IReadOnlyList<IndexInfo>`, the same type as the admin call, read
  from `{"indexes":[…]}` through one shared reader. `IndexDescriptor` is removed if nothing else uses it;
  `CreateIndexAsync` returns `StowResult<IndexInfo>`.
- **`Admin.GetQueryableAsync`** returns a new `QueryableInfo(Database, Box, Fields, Indexes)`. Fields are
  `QueryableField(Path, Type, IsArray, IgnoreCase, Collation, SupportedOperators, SupportedAggregates)`. Indexes
  are `QueryableIndex(Name, Kind, Direction, IsUnique, IgnoreCase, Fields, AggregatePrefixes)`. The old records,
  with their never-sent members, are removed.
- **`Admin.GetShapeAsync`** returns the fields as sent: path to type, plus the counts the server sends. No defaults
  are filled in. The server's `_shape` is itself wrong (see tasks.md); the client reports it faithfully.
- **Removed:** `IDocumentBox.GetStatsAsync`, `BoxStats`, `IStowAdminClient.GetStatsAsync`, `StatsInfo`,
  `CreatePhysicalBackupAsync`.

## 9. Clients and databases (R8)

- **`StowClient` records how its database was chosen:** `_databaseExplicit` is true for `ForDatabase` and for
  options whose `Database` was set. `Box<T>()` uses `[Database]` only when it is false.
  - A related problem: `StowClientOptions.Database` defaults to `"default"`, so it cannot tell "not set" from "set to
    default". It becomes `string?`, with `"default"` applied at use.
- **Ownership:** a private constructor flag `ownsTransport`. Only the public constructors own it. `Dispose` and
  `DisposeAsync` dispose the transport only when owned.

## 10. Names (R9.2)

`IdAccessor.ConvertToStowId` keeps a `string` as `StowId.From(string)` and never parses it as a GUID. A `Guid`
property gives a GUID id, a `string` property a string id. The stow_box's declared id type is the server's to
enforce.

## 11. Documents

- **`engineering/client.md`:**
  - the exception table: `StowDomainException`, `StowServerException`, `StowConnectionException`,
    `StowTimeoutException`, `StowOutcomeUnknownException`, `StowUnauthenticatedException`,
    `StowForbiddenException`, `StowProtocolException`;
  - the rule "reads retry, writes never", with V65;
  - field naming through the serialiser;
  - `null` written (V24);
  - the removed methods;
  - the insert-many behaviour.
- **`README.md`:** `dotnet add package StowDB.Client`.
- **`STOW-PROTOCOL.md`:** only if open question 1 is (a): the `insert` array in § 5.12, with its result shape.

## 12. What this design deliberately does not do

- It adds no capability the next client spec owns: no untyped documents, no runtime field queries, no new admin
  calls, and `Transport` stays public.
- It fixes no server defect. Where the server is wrong (`_count` relation, `_shape`, the batch outcome, accepted
  unknown values), the client reports what it receives, and each defect is recorded for its own fix.
- It does not make writes exactly-once. An outcome-unknown write is raised as such. Idempotency keys work on one
  node and are lost on restart (V6).

## 13. Risks

- **API breaks ripple** into the sample, the Explorer, the load harness and the tests (`expectedSequence`,
  `EngineSequence`, `GetStatsAsync`, `QueryableInfo`). They are changed in the same tasks, and the solution builds
  after each task.
- **Making the pipeline the transport's** changes behaviour for applications that relied on their own handlers
  retrying writes. That reliance is exactly what V65 forbids. The change is named in `client.md`.
- **Read/write classification by path** could misfile a future endpoint. `SendAsync` takes the kind explicitly, so a
  new call site must choose one, and a test asserts each public method's kind.
