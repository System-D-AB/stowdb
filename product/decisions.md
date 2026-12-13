# Decisions

The decisions that bind StowDB. Each entry states the decision as it stands today, with every later amendment already
folded in.

- **Numbers are kept from the history they came from**, so that a citation elsewhere still resolves. `D` and `C`
  numbers come from the first design, `V1`–`V25` from the second, `V26` onward from the third and from StowDB on
  SystemD.Crystal. Gaps are expected: a decision that was superseded, retired or concerned only a retired engine is
  not restated here.
- **A decision is changed by a dated addendum under its entry**, saying what changed and why. It is never silently
  edited.
- **A gap between the code and a decision is either a defect or a new decision**, never a silent difference.
- **"Proposal" and "decision" are different words.** A proposal binds nobody until it is recorded here as a decision.

The wire is defined in [`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md) and what a query means in
[`../engineering/algebra.md`](../engineering/algebra.md). This file says why; it does not restate them.

# Product and positioning

## V16 — StowDB is a server. There is no embedded mode

- StowDB ships as a server process. Applications connect over HTTP/JSON; tests launch a real server in a fixture.
- The server owns its data directory, so the storage's single-writer-process rule is an implementation detail that no
  user meets.
- The API is shaped for fewer, larger requests: multi-document reads and batch writes are the primary path, because
  the HTTP stack, not the carrier, dominates the cost of a request.
- The storage layer does not reference ASP.NET Core and stays testable without a host.
- Positioning: **a document database server for .NET-first teams: one writer, many readers, automatic failover.**

## V18 — The admin console is a pure client of the public API

- The console exists so that a new user can create a stow_box, insert and query from a browser, with no code.
- It has no credential, no privileged endpoint and no path that bypasses authorisation: whatever a `reader` cannot do
  through the API, they cannot do in the console.
- It binds loopback by default, can be disabled entirely, and serves a strict Content Security Policy.
- A bearer token is never stored where script can read it. An unauthenticated session sees nothing, not an empty
  shell, because `_queryable` discloses the schema.
- A page the API cannot answer is a gap in the protocol, fixed there, never worked around in the console.

## V22 — The admin console is server-rendered, in its own process

- The console is the administration surface: users, grants, databases, indexes, query inspection, metrics,
  replication, backups. It is a separate project and a separate process from the server.
- Razor Pages with htmx, vendored as one pinned file with an integrity hash. No Blazor circuit, no per-user UI state
  held on the server. Live data arrives by server-sent events.
- No library that needs `unsafe-eval` under the CSP. htmx's `hx-on:`, and `hx-vals`/`hx-headers` with the `js:`
  prefix, are forbidden and checked.
- The user's token is forwarded on every call and held only in an encrypted `HttpOnly`, `SameSite=Strict` cookie or a
  server-side session. Every mutating request carries an anti-forgery token.
- The console references `Stow.Abstractions` only, never the server or storage projects, and a test asserts it.
- No page is built before the endpoint it needs exists.

### Addendum (2026-10-24) — the console is an application on the .NET client

- The console references **`Stow.Client` only**, replacing "`Stow.Abstractions` only" above. It is the first real
  application on StowDB and uses the typed .NET client as any application does, so that it also tests that client.
  `Stow.Architecture.Tests` asserts the reference (spec 008).

### Addendum (2026-10-28) — the console's hypermedia mechanism is Vaxel

- "Razor Pages with htmx, vendored as one pinned file" above is replaced: the console is built on **Vaxel**
  (`Vaxel.AspNetCore`, pinned, from nuget.org), a hypermedia framework for .NET built by the same company. Its
  rules are this decision's: the server renders everything, attribute values are data, every fragment target is
  also a page, no per-user UI state on the server. Spec 007-0 evaluated htmx, Vaxel and JavaScript frameworks
  against the console's needs and recorded why.
- What stands unchanged: server-rendered Razor in its own process; no Blazor circuit; strict CSP, now
  `script-src 'self'; style-src 'self'` with no `'unsafe-inline'` at all; live data by server-sent events; the
  token only in the encrypted `HttpOnly` session; anti-forgery on every mutating request; `Stow.Client` only.
- The console uses Vaxel's public API through its tag helpers, so the mechanism stays replaceable behind the
  views. A shortcoming found while building the console is fixed in Vaxel, not worked around silently here; until a
  release carries the fix, the workaround and the finding are recorded in the spec's `tasks.md` under *Found in
  Vaxel*.

## V71 — This is StowDB 2

**Decision (2026-10-24).**

- **StowDB 1 was internal.** It was built, run and measured, but never released. Everything it taught is the reason
  this version is shaped as it is.
- **StowDB 2 carries forward only what version 1 proved.** The decisions in this record are those that held up in
  practice; what did not is not here.
- **The largest lesson: storage is its own product.** StowDB 1 kept its storage engine inside the database. StowDB 2
  splits it out as **SystemD.Crystal**, a storage kernel with its own repository, specs and decisions (V61, V62).
  StowDB keeps the meaning (documents, indexes, the algebra, the API); Crystal keeps the bytes.
- **The protocol is the latest, refined by version 1's experience.** [`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md)
  is the wire as version 1 left it after use, with what proved wrong removed and the names settled: protocol **v2**
  at `/v2/dbs/{db}/boxes/{box}/…` (V70, V72).
- **The first public release is StowDB 2.0** (V34).

## V72 — The wire is `/v2/dbs/{db}/boxes/{box}/…`

**Decision (2026-10-24).**

- The protocol is **v2**: it succeeds version 1's wire (V71), so its path segment is `/v2/`.
- A database's path segment is **`dbs`**: `/v2/dbs`, `/v2/dbs/{db}`, `/v2/dbs/{db}/boxes/{box}/documents/{id}`. The
  listing alias is `/v2/_dbs`. Server-wide resources stay at `/v2/_{name}` (`/v2/_capabilities`, `/v2/_users`, …).
- JSON fields and messages keep the full word (`"database"`); only the path is short.
- One wire, one version: nothing is served at `/v1/`.

## V34 — The first public release is StowDB 2.0

- The product's public versions start at **2.0**. Version 1 was internal and never released (V71); there is no 1.x to
  upgrade from and no compatibility with it.
- The wire's path version is the protocol's, set independently of the product's. StowDB 2 serves protocol **v2**
  (V72).

## V67 — StowDB 2.0 ships from this repository

- StowDB 2.0 is released from this repository. The repository version 1 was developed in carries no compatibility
  obligation: no code, layout, name, endpoint or test from it binds this one.
- What was brought here is what is true: specs, decisions and engineering documents are kept accurate because they
  describe the code beside them.

## V68 — One engine, one name; retired code is deleted

- SystemD.Crystal is StowDB's only storage. There is no second engine, no engine switch and no witness engine:
  correctness rests on the algebra's definition and its reference evaluator (V53).
- Code that describes a retired design is deleted, not kept beside its replacement, and tests that describe only a
  retired engine go with it.
- StowDB's own projects are named `Stow.*` (`Stow.Algebra`, `Stow.Algebra.Reference`, `Stow.Planning`,
  `Stow.Execution`, `Stow.Layout`, `Stow.Storage.Kernel`). "Crystal" names only the library and the adapter on it,
  `Stow.Storage.Crystal`.
- The engine interface (`IStowEngine`) is layering and testability, not a portability seam. It acquires no
  abstraction whose only reason would be a second engine.
- Public engineering documents describe only what is built. History lives in this record and in git.

### Addendum (2026-10-24) — no shared contract assembly; the server's contract is `Stow.Engine`

- The project list gains **`Stow.Engine`**: the engine contract between the HTTP host and the storage adapter
  (`IStowEngine` and what crosses it). It references nothing but the framework, and only the server side references
  it.
- **There is no assembly shared by the client and the server.** `Stow.Abstractions`, which held both the server's
  engine contract and the client's public types, is removed. The client declares its own types in `Stow.Client`,
  and the wire ([`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md)) is the only contract between
  the two. The few types that cross it on both sides are each side's own copy, held to the protocol by a conformance
  test.
- Why: a shared assembly is a second, hidden contract beside the wire. It put the server's internals into every
  application's dependency graph, and made each change to them a change to the client (spec 008).

# Wire and API

## V3 — The wire is public and versioned; StowDB is usable from any language

- HTTP/JSON, published as a protocol file and as OpenAPI. Clients in other languages are generated from it.
- The server derives every index entry from the document (D40), so a write from any language is safe.
- Breaking the published surface costs real users: the `/v2/` prefix and a compatibility rule hold from the first
  release.

## V4 — .NET clients are typed; other languages get generated clients

- The .NET client is an HTTP client like any other, plus three things a generated client lacks: the typed query
  builder, the Roslyn analyzer that validates queries at build time, and result semantics (typed routing, results
  versus thrown infrastructure failures, retry classification).
- Generated clients are fully functional for documents, queries, indexes and administration, without compile-time
  validation. The tiering is stated, not hidden.

## V73 — The .NET client is brought to correctness first, or dropped

**Decision (2026-10-24).**

- **The .NET client is StowDB's highest priority, ahead of every other spec.** An audit on 2026-10-24, with every
  serious case reproduced against a running server, found that the client does all of the following, silently:
  - returns wrong answers;
  - loses and overwrites data;
  - writes fields the caller did not name;
  - invents errors in place of the server's;
  - resends writes;
  - names fields differently in documents and in queries.

  A correct server and engine are worth nothing to an application whose client is wrong. Every answer reaches it
  through the client, so the client's defects are StowDB's defects (V53).
- **The client is fixed through an ordered series of specs**, each one test-first against a real server, and each
  closed only when its tests pass in the normal test run:
  1. **010 — serialization conventions and ids:** one rule for names, representations and the id, shared by
     documents and queries.
  2. **009 — client correctness:**
     - errors as the server sent them;
     - writes never resent;
     - batch results by id;
     - queries that mean what the expression says;
     - the broken calls fixed or removed.
  3. **The client for applications that do not know their types:**
     - untyped documents;
     - queries built at runtime;
     - the missing admin calls;
     - no public raw transport.
  4. **007 — the Explorer,** rebuilt as an application on that client.

  The server defects the audit found go to specs of their own, after 010 (`_count` without its relation, `_shape`
  not observed, batch outcomes, unknown values accepted as defaults, unchecked representations). The order is the
  maintainer's to change; nothing in the series starts before the spec ahead of it is closed or the maintainer says
  so.
- **The gate:** if the series cannot bring the client to correctness, **the .NET client is dropped**, and StowDB
  ships with its HTTP API only, which V3 already makes usable from any language. Correctness here means every
  defect found has a test that failed first and now passes, and the client's correctness suites run with every
  build. Dropping it removes `Stow.Client` and `Stow.Analyzers`, amends V4, and moves the Explorer onto plain HTTP.
- **Everything else waits:** distribution (002), high availability (003), reads that scale out (004), backup and
  restore (005, 006).

## V75 — The .NET client owns serialization; names and enums are conventions

**Decision (2026-10-25).**

- **The client builds and owns its `System.Text.Json` configuration.** An application cannot replace it with its own
  `JsonSerializerOptions`; it changes behaviour through **conventions** (naming: camelCase by default or as declared;
  enums: the declared name by default or the number), converters for its own value types, and a source-generated
  context for AOT.
- **A field's name is resolved once:** `[StowField]`, else `[JsonPropertyName]`, else the naming convention. Documents,
  query predicates, sorts, projections, aggregates and patches all read the same resolved names, nested members as
  paths. Values are never transformed: an enum name, a string, a dictionary key is written as given.
- **Fixed rules**, which no convention changes, because other languages and the server's indexes depend on them:
  the id (V74); `null` written (V24); a `Guid` as 32 hex characters; a `DateTime` in UTC with `Z`, kind
  `Unspecified` refused; `DateOnly` and `TimeOnly` as strings; NaN refused. The protocol states the same forms for
  every language (*Document representation*).
- Why: before this, documents were named by the serializer and queries by a separate `ToCamelCase`, so an
  application's own options, `[JsonPropertyName]` or string enums made queries miss stored fields with no error
  (spec 010).

## V78 — A connection is a server and a credential; a database is a handle on it

**Decision (2026-10-25, spec 014).**

- **The .NET client's `StowClient` is a connection** (base URL, token, timeout, retries, the HTTP pipeline) and holds
  no database. Its `Admin` keeps the server's own calls.
- **`GetDatabase(name)` gives a cheap handle,** as many as an application needs, sharing the connection; the same name
  gives the same handle. A database's stow_boxes are on the handle; documents, queries and a stow_box's indexes are on
  `IDocumentBox<T>`. Each call has one home.
- **A document type names its stow_box, never its database.** `[Database]` is removed: the handle the application
  calls decides, so one type can live in several databases.
- **Dependency injection registers databases by name,** from `key=value` connection strings (`Server`, `Database`,
  `Token`, `Timeout`, `Retries`). Registrations whose connection settings are equal share one connection.
- Why: one object was both a connection and a "current database", so a second database meant a second client, and
  the database came from three places (an option, `ForDatabase` and the attribute) that spec 009 had to rank.

## V79 — `where` has a text spelling; the server parses it

**Decision (2026-11-17, spec 015).**

- **`where` in `_query`, `_count`, `_explain` and `_aggregate` accepts a text string as well as a JSON object:** e.g.
  `status eq paid and (tier eq gold or total gte 1000)`.
- **One grammar, one parser:** it is a closed spelling of the same `Filter` AST using the grammar's own operator
  names, strict JSON literal typing (with bare-word strings except keywords and JSON numbers), single-connective
  groups with parentheses required when mixing `and`/`or`, and same-field two-bound range folding in `and`.
- **The server parses it at the HTTP boundary:** no client, SDK or tool implements a second parser. A text `where`
  refusal carries optional `position` (0-based UTF-16 offset) and `token` (truncated to 80 characters) in the error
  envelope; `_explain` echoes canonical JSON in `query`.
- **No filter in any URL:** V23 stands unchanged; the text form is a body value of `where` only.

## V80 — A page is bounded by bytes as well as by count, and documents are sent as stored

**Decision (2026-11-19, spec 017).**

- **A page stops at `take` documents or at `maxPageBytes` of document bytes,** whichever comes first, and always
  holds at least one matching document. `maxPageBytes` is a server setting, 10 MiB by default, published at
  `_capabilities`.
- **A page that stops early carries the position of its last document,** so paging loses and repeats nothing. The
  byte bound never changes which documents a query selects or their order.
- **A continuation is returned only when another document follows.** A page shorter than `take` is not the end of a
  result; an absent continuation is.
- **The server sends each document's stored bytes.** It does not parse a document to send it.
- Why: `take` alone did not bound a reply, since a document may be 16 MiB and a page 1,000 documents; and parsing,
  cloning and re-serializing every stored document was work the reply did not need.
- The `take` ceiling stays at 1,000. Whether fewer, larger pages are worth having is a separate question.

## V81 — The .NET client is one NuGet package, `StowDB.Client`, independent of the server

**Decision (2026-12-13, spec 020).**

- **One package:** `StowDB.Client` carries the client, its XML documentation and StowDB's analyzer
  (`analyzers/dotnet/cs/`). `Stow.Analyzers` is not a package of its own, and no other project is a package.
- **Independent of the server:** the package references no StowDB server, storage or kernel code. Its dependencies are
  a named list of `Microsoft.Extensions.*` abstractions; adding one is a decision. A repository guard and a test that
  installs the packed package into a new project hold both.
- **Versioned with the release:** the package's version is the release's, the same as the server and tools archives
  (V69) and the tag `v{version}`.
- **Published by the maintainer**, never by a script: a version on nuget.org cannot be deleted.

Why: an application installs one thing to get everything V4 promises, and the client's independence is what makes it
a client of the public wire (V3) rather than a piece of the server.

## V5 — The protocol is stateless; the client holds caches, not sessions

- No sessions, no server-side cursors, no connection state. Paging uses opaque continuation tokens (D13).
- The client caches type routing, the catalogue version, connections and its token; all are reconstructible.
- Any request may go to any node that can serve it. A crashed client loses nothing.
- No snapshot is held across requests for a caller (V47).

## V6 — Idempotency keys

- Write requests accept an `Idempotency-Key` header. A retry carrying the same key returns the original outcome
  instead of applying the write again.
- The record is held in memory on one node, keyed by principal, database and key, bounded and evicted, and lost on
  restart. It is not carried across a failover (V65).

## V7 — What a stow_box can answer is published

- Every stow_box publishes, at `_queryable`, the questions it can answer: the queryable fields, the operators valid
  for each, sort directions, uniqueness and the catalogue generation. Under SystemD.Crystal that is the id and the
  leading field of each ready index (V46).
- An index is not an optimisation in StowDB: without it the query is refused. The caller-facing word is the
  capability; "index" is the physical word.
- Consequences: the console renders from the server; dropping an index is a reviewable capability change; a client can
  compare `_queryable` with what it was compiled against and fail fast.

## V23 — Every query a stow_box can answer is an addressable resource

- Each ready index gives its stow_box a named query with its own `GET` address. A building index has none.
- A named query is not a second implementation: it resolves to the same query request and runs the same executor as
  `_query`. A conformance test asserts that the two return identical results.
- `_queryable` publishes the parameter name for each field and operator; clients never construct names from
  convention. A filter mini-language in the query string is refused.
- There is no offset paging: the first page is `take` with no token, the next is `take` with the token.
- Browsing a stow_box is primary-key traversal, never an index walk.

## V25 — Every response states its cost, and every count states its honesty

- `tookMicros` on every response, in microseconds.
- A total carries a relation: `eq` only when counting finished, `gte` when it stopped at a stated, configurable bound.
- `answeredBy` names the index that answered.
- `_explain` returns the chosen plan before running: the index, the key range, whether it is covered, and the
  estimated entries.

# Documents, ids and indexes

## D27 — `Id` and UUIDv7

- The id property is `Id`, never `_id`. A document's id is immutable; changing it is a delete and an insert.
- Ids are `Guid.CreateVersion7()` by default, generated by the server when a document arrives without one.
- `long` and `string` ids are supported, with the id type fixed when the stow_box is created (V12).
- **D27.1 (2026-08-15):** a UUIDv7 id is emitted as 32 lowercase hexadecimal characters with no hyphens (`"N"`). Any
  standard UUID spelling is accepted on input.

### Addendum (2026-10-25) — every id is a UUIDv7 named `id`

- `long` and `string` ids retire: every document id is a UUIDv7 (V74). The id property on the wire is `id`, not
  `Id` (spec 010).

## V74 — The id is a UUIDv7, carried as a string named `id`

**Decision (2026-10-25).**

- **Every document id is a UUIDv7.** On the wire it is a JSON string, always named `id`, accepted in any standard UUID
  spelling and stored and returned as 32 lowercase hexadecimal characters (D27.1).
- **The server generates it** when a document arrives without one, and **refuses** a supplied id that is not a UUID,
  not version 7, or not a string (`invalid_parameter`, naming `Guid.CreateVersion7()`). Another spelling of the
  property (`Id`, `ID`) is refused, so no document carries two id fields.
- **There is no per-stow_box id type.** A stow_box is created by name; `long` and `string` ids, `idType` and the
  string-length rule are gone. Order by id is creation order for every stow_box. A natural key (a SKU, an email) is a
  field with a unique index (V48), not an id.
- **In C#,** the id is the property marked `[StowId]`, else the property named exactly `Id`, a `Guid` or a `string`,
  always written as `id`. Nothing is guessed from other names. **A type may have no id property**: its fields stay
  as they are, and the server makes the id.
- **Storage** keys the id as its 16-byte UUID, big-endian, as before. The catalogue layout version rose to 4, so a
  store written earlier is refused by name (V12: no migrations).
- Why: one id rule on both sides removes the failure where a client took `OrderId` for the id, stored it as
  `orderId`, and the server made a different id (spec 010).

## D33 — Names are aliases

- A stow_box's name maps to an identity that never changes. Renaming is one atomic catalogue change: no document or
  index entry moves. Under SystemD.Crystal a rename is a Crystal box rename (V62).
- Index names are aliases in the same way (V13).

## D34 — Covered projections

- A projection that the index's encoding can reproduce exactly is answered from the index without reading documents.
  A lossy encoding (a folded or cut string) is never presented as the stored value.

## D40 — Indexes are first-class; the catalogue owns maintenance

- The catalogue holds each index definition, including how values are extracted. The server maintains every index
  from the catalogue on every write, whatever the client knows.
- Creating, backfilling and dropping indexes are administrative operations. A new index on a populated stow_box is
  maintained by live writes while it is backfilled, and serves queries only when ready.

## V10 — Indexed fields are typed and enforced; the payload is free and observed

- Every index field carries a declared type, fixed for the life of the index. Writes are type-checked on indexed
  fields only; a mismatch is refused by name, with the remedy.
- The type comes from the CLR property in .NET, from the request when the stow_box is empty, or from existing values
  when it is not, refusing mixed values. It is never deduced from the first document.
- The rest of the document is never interpreted and never enforced. The server publishes a sampled observed shape at
  `_shape`: field paths, types, presence.
- A strict mode that enforces the payload is designable and not built.

## V76 — A declared type is a promise the server keeps

**Decision (2026-10-25, spec 011).**

- **An indexed value is exactly its declared type,** on write, on query and in the algebra alike. There is no
  coercion between types: `5` is never `"5"`. A timestamp is an instant written with `Z` or an offset, and is
  never read in a local zone. A `guid` is one value in every spelling.
- **A field is named by its exact path.** `UserName` and `userName` are two fields.
- **A declaration has one spelling.** Each key, kind and type has one name. An alias, an unknown key or an unknown
  value is refused by name, with the closest valid one, never replaced by a default.
- **An answer holds what the server knows, and nothing it does not.** A count states `eq` or `gte` (V25), and
  `_explain` publishes no constant, no fallback and no physical layout. `_shape` is observed from documents (V10),
  and a list offers `next` only when another page exists.
- **Each refusal says what happened.** `conflict` is only a stale revision, `already_exists` an insert over an
  existing id, and `duplicate_value` a value a unique index already holds.
- Why: specs 009 and 010 made the client report the server faithfully. That exposed the places where what the server
  reported was not true.

## V77 — The model is the definition; declaring adds and reports, never removes

**Decision (2026-10-25, spec 013).**

- **A .NET application defines its stow_boxes and indexes once, on its types:** `[Box]`, `[Indexed]` and `[Index]`, read
  alike by the analyzers at build time and by the client at run time. A field's path and declared type come from the
  member; there is no second place to define an index.
- **One call on a database handle declares what is missing and reports everything else.** It never creates a
  database, never drops anything and never changes an index. An opt-in startup step runs the same call per registered
  database; a definition that differs stops a production start and is logged elsewhere.
- **An index is changed by declaring a new one under a new name and dropping the old** (V13 addendum: there is no
  swap).
- Why: `[Indexed]` described indexes the analyzers checked and nothing declared, so a clean build met
  `index_required` at run time, and hand declarations repeated the model's paths and types as strings.

## V11 — A type mismatch on read is diagnosable, never a lost result

- Only non-indexed fields can fail to load, because indexed fields are type-checked on write.
- A typed query result is partial by construction: the items that loaded, plus a list of failures. Never
  all-or-nothing, never a silent skip.
- A failure names the document id, stow_box, field path, expected type and the actual JSON value.
- The repair path exists: the raw document can always be read without deserialisation, and a `PATCH` repairs one
  field. An opt-in sweep validates a stow_box against a type before deployment.

## V12 — No user-facing migrations

- No schema (V10), so nothing to alter. Changing what can be asked is adding, dropping or swapping indexes (V13),
  online, with no document rewritten. Adding a field needs no backfill.
- **Data never becomes unreachable:** with no index at all, every document can still be enumerated in id order and
  read by id.
- A document's id is immutable, and a stow_box's id type is fixed at creation.
- StowDB's own storage formats carry versions, and a version the server does not know is refused by name.
- Bulk data changes are primitives (a query, then patches, resumable by continuation token), not a migration
  framework.

### Addendum (2026-10-25) — no per-stow_box id type

- Every id is a UUIDv7 (V74), so there is no id type to fix at creation. The catalogue layout version rose to 4, and a
  store written by an earlier build is refused by name rather than migrated.

## V13 — Index names are aliases, and the atomic swap is what that buys

- An index name maps to an index id. Renaming is a catalogue change.
- Changing an index (type, fold or fields) is done by building a replacement beside it and repointing the name in one
  catalogue change when the replacement is ready. There is no window in which the query cannot be answered.
- A swap allocates a new index id. Index ids are never reused.
- One name, one index. Several names on one index, and one name over several indexes, are refused.

### Addendum (2026-10-25, spec 013) — the swap is withdrawn

- **There is no swap.** An index's definition is changed by declaring a new index, with a new name, beside the old one,
  and dropping the old one when the new one is ready. While both exist, writes keep both current and queries are
  answered from either; nothing is ever without an index.
- Why: queries choose an index by its field, never by its name (algebra § 1), so keeping a name on a new definition
  bought nothing. The cost of a change is building the new index, which is the same either way. The `_swap` endpoint
  had answered `200` and done nothing; it is deleted, with the client's `SwapIndexAsync` and the unused `Retired` and
  `Swapping` index states.
- A query planned on an index dropped before it read is planned again on the current catalogue and answered, never
  failed.

## V19 — At most one array field per index

- An index may hold at most one array field. A path that crosses two array boundaries (`a[].b[].c`), or a compound
  index over two array fields, is refused when the index is declared, naming the remedy: model the inner array as its
  own stow_box.
- There is no cap on the number of elements in an indexed array; the document size bounds it.
- Indexing nested arrays efficiently is an unsolved problem, not a solved one. This is a refusal, not a solution.

## V24 — `null` is a value; an absent field is not a null

- `{"status": null}` is present with the value `null`; `{}` has no `status`. They are different values and different
  queries.
- Serialisers never omit nulls: `WhenWritingNull` and its equivalents are forbidden on the server and in first-party
  clients, and a test round-trips both cases.
- `null` in a `PATCH` sets the field to `null`. Removing a field is its own operator. StowDB is not JSON Merge Patch.
- A typed client must not turn absent into `null` on a round trip; partial updates are the safe path.
- For declared array fields, see V54.

### Addendum (2026-10-25) — the .NET client writes nulls by a fixed rule

- The .NET client owns its serializer (V75) and writes `null` as `null` by a fixed rule that no option or convention
  changes. A test asserts the stored `"field": null` (spec 010).

## V38 — Case-insensitive equality is an index property

- An index declared with `ignoreCase` folds its string values with the invariant lower-case fold, on write and on
  the query's values. Equality, `in`, `prefix`, ranges, `contains`, uniqueness and sort on that field all fold.
- Callers never pass a case option on a query. Document bodies are stored unchanged.
- `ABC` equals `abc`; `Straße` does not equal `STRASSE`. Culture collation is not provided.
- Indexed strings are cut to 255 UTF-8 bytes in the key.

## V40 — Array presence: a field that is there exists

- `exists` on an array field is true when the document has the field: elements or `[]`.
- A path into elements (`items[].sku`) exists when at least one element has it.
- No operator distinguishes multiplicity: arrays are read as sets.

## V45 — Arrays are written as sets: `addToSet` and `removeFromSet`

- `addToSet` adds each element not already present, creating the array if absent. Adding a present element is a
  no-op.
- `removeFromSet` removes every instance of each element and leaves `[]`, never absence; making a field absent is
  `remove`. Removing an absent element is a no-op.
- Both take a list and both are idempotent. A `PATCH` that changes nothing writes nothing and keeps the revision.
- `removeFromSet` then `addToSet` on the same field replaces an element in one request, removal first.
- `push`, `pull`, `inc` and `pop` are not adopted. Dotted paths stay refused. Object and array elements are refused by
  name until element identity is decided (see Open questions).

## V48 — A unique index requires a value

- A document in a stow_box with a unique index must hold a real value for every field of that index. `null`, a
  missing field, or an array with no value for the field is refused at write time, naming the index and the field.
  Duplicate values are refused.
- Uniqueness is enforced only where it is declared. There is no partial ("unique if present") index.
- Freeing a value means changing it or deleting the document.
- Building a unique index over existing documents refuses when any lacks a value, naming how many and the first.

## V54 — A declared array is never `null`, and holds no `null` elements

- For a field declared as an array in an index, a `null` array and a `null` element (including a `null` sub-path value
  inside an element) are refused at write, by name. An element missing the sub-path is skipped.
- A declared array is therefore Absent, Empty (`[]`) or a set of real values. The Null state exists only for scalars.
- `PATCH set` to `null` on a declared array is refused; `remove` is allowed. Declaring an array index over documents
  that hold a `null` array or element refuses the build and names them.
- Undeclared fields are free (V10).

# Queries and the algebra

## V1 — The query surface is closed

- StowDB queries only on declared indexed fields (the first design's **C1**). A predicate on an unindexed field is
  refused with a named error, what is indexed, and the remedy. It is never degraded into a scan.
- The rule buys predictable latency, the build-time analyzer, and answers that cannot silently change shape.
- If scans are ever admitted, the only acceptable shape is an explicit per-query opt-in with bounds, `_explain`
  disclosure and metrics.

## V14 — No cross-stow_box indexes and no joins

- StowDB does not join stow_boxes. A cross-stow_box index would make one field change rewrite an unbounded number
  of entries belonging to other documents, outside per-document atomicity (D10).
- The answer is denormalisation: the field you query lives on the document you query.
- An asynchronous cross-stow_box index stays designable, on two conditions: its staleness is reported, never hidden,
  and its cascade is bounded or shown before it is declared.

## V30 — The surface stays closed for 2.0 and is extended one shape at a time

- The closed surface is a product choice. New query shapes enter deliberately, each with a definition (V42, V53).
- No raw query passthrough and no free-form filter language reaching storage: the moment one does, `_queryable`
  becomes a lie.

## V42 — The query surface is a restricted relational algebra, and that algebra is the contract

- Every surface operator has an algebraic meaning independent of how it is executed.
- The algebra is single-stow_box and negation-free. `not` is parsed only to refuse it; there are no joins across
  stow_boxes and no set operations across them. Aggregation exists only as defined (V43).
- No operator enters the surface without a definition. Adding negation, or aggregation beyond what is defined, is a
  decision, not a feature.
- The protocol file is the wire; the algebra is the meaning behind it. Neither restates the other.

## V43 — Aggregates are computed at query time

- StowDB maintains no counters, summary tables, materialised views or other incrementally updated aggregate state.
  Maintained aggregates drift silently, and silent wrongness is the defect class StowDB exists to avoid.
- Aggregates are read from index entries under one snapshot: `groupBy` with counts, `distinct`, `min` and `max`,
  over one index.
- An aggregate that would read too many entries or produce too many groups is refused by name (`broad_aggregate`),
  never answered approximately.

## V46 — A field that leads no index is not queryable on its own

- A predicate on a field that is only a non-leading member of a compound index is refused, naming the index that
  would answer it. It is answered together with equality on the fields before it.
- `_queryable` publishes this narrower surface.

## V47 — Snapshots are used under the hood, never held for a caller

- Each query reads one snapshot, so a count and the page it describes agree.
- No snapshot is held across requests. Paging is live keyset paging on the id (V37): a user paging through results
  sees writes made between pages.
- Filtering a live scan by a write position, without holding the snapshot, is refused as a technique: it silently drops
  documents updated during the scan.
- A consistent whole-stow_box export uses a backup or a change position, never a snapshot held on the live store.

## V53 — Correctness is defined by the algebra

- What a StowDB query means is defined by the algebra, over the stow_box layout: one relation per stow_box keyed
  by id with an opaque body; one relation per declared index, a set of tuples over its fields and the id; one join
  predicate (id equality within a stow_box); and a defined meaning for every operator, including absent, `null`,
  `[]`, array sets, the case fold, the 255-byte cut and a total order.
- A reference evaluator implements the definition in code, independently of the extractor, indexes and plans. **Every
  plan equals it**: the same documents, in the same order, page for page. The extractor equals the definition's tuple
  rules.
- **Refusal never changes meaning.** A query is either ill-typed (refused by name, with the index that would give it
  a meaning) or has no plan (refused by name, with the index that would make it plannable).
- Every new operator, aggregation included, is defined before it is planned.
- There is no witness engine (V68). Where any other system disagrees, the definition decides.

# Storage on SystemD.Crystal

## V61 — SystemD.Crystal is a kernel; documents and the algebra are StowDB's

- SystemD.Crystal is a minimal storage kernel: databases; Crystal boxes (isolated, droppable, ordered key spaces with a
  catalogue); atomic multi-key batches; snapshots and bounded scans; durability; key locks; replication; backup and
  restore; format stamps; tuning profiles. It has no document, algebra or queue concepts.
- A Crystal box's layout belongs to the product that uses it.
- StowDB owns the document model, the algebra, the planner, the executor, the reference evaluator, the write model and
  the conformance suites.

## V70 — StowDB stores documents in boxes; internally, a stow_box

**Decision (2026-10-24).** StowDB's container of documents is a **box**, not a collection. Adopted before 2.0, once,
everywhere.

- **One name, not two.** `box` replaces `collection` on the wire (`/v2/dbs/{db}/boxes/{box}/…`), in the
  protocol, error bodies and messages, the client API, the Explorer and the documents. `collection` is never kept as
  a synonym.
- **The metaphor is the semantics.** A box is relabelled with its contents intact (a rename moves nothing), discarded
  whole (a drop removes it and everything in it at once), and swapped by relabelling. You *stow* things in a box.
- **A StowDB box is not a SystemD.Crystal box.** StowDB's box is the product's container of documents, with its
  declared indexes and its published query surface. It is *stored* in one Crystal box (V62), the kernel's ordered key
  space, which knows nothing of documents.
- **Internally it is written `stow_box`.** In every document, spec, decision and code comment, StowDB's box is
  **`stow_box`** (plural `stow_boxes`) and the kernel's is **Crystal box**. A bare "box" is never written there, so no
  contributor, human or agent, mistakes one for the other. The plain word `box` appears only where it *is* the public
  name: wire paths and fields (`/boxes/{box}`, `"box"`), the client API (`IDocumentBox<T>`), code identifiers, and
  text addressed to users (messages, the Explorer, the README).
- **The algebra is unaffected.** A stow_box is a relation in the algebra (V42, V53); only the user-facing noun changed.

## V62 — StowDB on SystemD.Crystal 1.0: one database per database, one Crystal box per stow_box

- StowDB's storage is the `SystemD.Crystal` package, pinned to an exact version. It is never forked, vendored or
  submoduled; a missing capability is a request to Crystal, not a workaround in StowDB. Only the storage projects
  reference it, and no StowDB assembly reaches past Crystal to the engine under it.
- **One StowDB database is one Crystal database**: its own storage instance and write-ahead log, in Crystal's registry, which is
  the single source of truth for which databases exist. A database is a unit that is backed up, restored, moved and
  replicated on its own.
- **One stow_box is one Crystal box**, named as the stow_box. Its documents, index entries and overflow bodies are key
  ranges inside it. Creating, renaming and dropping a stow_box are Crystal box operations. A stow_box's identity is its
  Crystal box id, never reused.
- Every database holds a Crystal box `-meta-`. The server database is `-sys-`.
- Where StowDB's conventions and Crystal's differ, Crystal's apply.

## V63 — Physical backup is Crystal's backup set

- A physical backup is a Crystal backup set in a backup root the operator configures, outside the data directory.
- Every live database is in a set, `-sys-` included, so users, grants and data restore together.
- The whole server is restored offline, into a new data directory. Online, one database is restored as a copy and
  swapped in.
- Logical export and import (`.stow` packages) stay as the second tier.
- Backup and restore are operator tools (`stowdb backup`, `stowdb restore`, V69).

# Writes and durability

## D10 — Atomicity is per document

- One write covers a document and all its derived state: one Crystal batch in its stow_box's Crystal box writes the stored
  value and every index entry that changed, under the document's key lock. Nothing spans two documents.
- **D11:** there is no session, unit of work, identity map or change tracking.

## V29 — Multi-document atomicity is postponed, not refused

- The guarantee is one document (D10).
- The batch endpoint is atomic per document, not across the batch: each document succeeds or fails on its own, and the
  result lists each failure by name. Never all-or-nothing, never a silent skip.
- Multi-document atomic writes come back only with a concrete need and a spec that settles batch failure reporting
  and idempotency scope together.
- Interactive transactions spanning HTTP requests are a separate question; they collide with V5.
- Cross-database transactions are refused.

## V37 — Paging is by id; the revision is the ETag; there is no `asOf`

- No snapshot identity or sequence is on the wire. Paging is keyset on the id; under a field sort the continuation
  token carries the sort key and the id.
- Ids are time-ordered only for UUIDv7. For `long` and `string` ids the order is numeric or lexical, and the wire never
  claims it is chronological.
  **Addendum (2026-10-25):** every id is a UUIDv7 (V74), so id order is creation order for every stow_box.
- Each document carries a revision, the ETag. It changes on every write of that document, and an `If-Match` succeeds
  at most once per revision.
- Any internal document sequence is unique, never an ordering, and is not published. Replication positions are
  Crystal's.

# Security

## V17 — Roles are scoped to a database

- Grants are `(user, database, role)`, never global. Roles: `admin` (the server), `owner` (a database, including
  indexes and drops), `writer` (documents only), `reader` (queries).
- Opaque bearer tokens, revocable instantly. No JWT.
- **No unauthenticated mode exists.** With no credential configured the server binds loopback only; it refuses a
  non-loopback interface until an admin credential exists; no default password is generated or accepted; TLS is
  required off loopback.
- Not provided: stow_box-level grants, document- or field-level security, encryption at rest (volume or OS
  encryption is the posture). The isolation boundary is the database; tenants are separate databases.
- Node-to-node credentials are a separate axis from users (V64).

## V52 — Users are server-wide; grants live in each database

- Users live in `-sys-`: a server-generated id, a name unique server-wide (a unique index, V48), the salted hash, the
  created time and the server-wide role.
- Each database holds its own grants, as user id to role, with the name copied only for display. A deleted user's
  grants match nobody, and a re-created name inherits nothing, in this database or in any backup of it.
- These records are written through the normal write path and created by the server, never by users. Names that
  begin with `_` or `-` cannot be created, listed, queried or dropped through the API (V65).
- They persist: a restart loses no user or grant.

## V56 — Roles are enforced at the HTTP edge and where a database is opened

- Every route declares its access: `none`, `self`, `reader`, `writer`, `owner` or `admin`. One middleware decides
  before any handler runs. A `/v2` route without a declaration is not served.
- Handlers reach a database only through a request-scoped guard that opens it when the caller holds the role. Storage
  never sees a principal.
- A database the caller has no grant on is `404`, identical to a missing one; with a grant but a lower role it is
  `403`. Lists show only granted databases.
- A new user has no grants. User and grant management is `admin` only; grants are revocable; the last server admin
  cannot be removed.

## V57 — Secrets are hashed with PBKDF2-HMAC-SHA512, 210 000 iterations

- New and changed secrets use PBKDF2-HMAC-SHA512 with 210 000 iterations and a salt per credential; the scheme is
  recorded per credential.
- A credential on an older scheme is verified once the old way, then rehashed and saved on that successful use.
- Verified tokens are remembered in memory, so only the first use pays the slow hash. Grants and failures are never
  cached.

# Clusters

## D23 — Replication, never sharding

- StowDB replicates; it does not shard. Dynamic sharding (chunks, balancers, routers) is excluded.
- Static partitioning stays a designed-for future, with its costs stated, and is not built.

## V41 — Replication policy

As amended by V64, V65 and V66:

- **Topology is server-level:** one roster, one epoch, one takeover. All replicated databases fail over together.
- **Participation is per database**, as Crystal's `replicated` flag. A clustered server replicates new databases by
  default; opting out is explicit. `-sys-` always replicates, so users and grants survive a failover.
- **The epoch enforces primacy.** A takeover raises the epoch; nodes and clients obey only higher epochs. A node that
  sees a higher epoch stops taking writes at once. Enforcement lives in the write and apply paths.
- **The clean-partition window is accepted and made recoverable.** A divergent tail is quarantined and reported,
  never merged silently.
- **The loss window is shown at the moment of decision:** an operator's takeover reports each database's applied
  position against the primary's last known one, and requires confirmation.
- **Propagation is piggybacked:** the epoch and current primary ride on every response and heartbeat. Push is an
  optimisation.
- Clients carry the full roster. A write to a node that is not primary returns `not_primary` with the primary's
  address and epoch.
- **`goodbye` is the only way primacy moves back** to a higher-priority node, and it refuses while the successor is
  not caught up.

## V64 — Replication is Crystal's

- StowDB replicates with SystemD.Crystal's replication, over Crystal's own protocol on its own port, authenticated by
  a shared cluster secret, with TLS both ways when configured.
- A quarantine is a Crystal backup set of the node whose tail diverged, taken before it rejoins, with Crystal's
  reconciliation report.
- A change feed, if built, is not tied to replication.

## V65 — Failover is automatic, made by the clients

- Every client carries all the nodes. A client that cannot see the primary tells the nodes in priority order, and the
  next node in line promotes itself only if it cannot see the primary either. No timer ever promotes, and no node
  promotes without a client asking.
- **A takeover is refused while the primary is available**: reachable from the node asked, from a peer, or seen by the
  asking client. The operator's manual command obeys the same refusal.
- A standby is willing only when it is caught up, its own link to the primary has been silent past a threshold, and no
  higher-priority peer is primary, willing, or still following a live primary.
- Two primaries at one epoch: the lower priority yields, quarantines and rejoins.
- A primary with no client and no peer contact past the fence time stops taking writes, and takes them again at the
  same epoch when contact returns, unless another node has been primary since.
- No automatic failback; priority order returns only by `goodbye`.
- A rejoining node quarantines automatically (its store is backed up), then follows the new primary.
- **Names:** a database, stow_box or index name may not begin with `_` (the protocol's) or `-` (StowDB's storage
  names).
- **Durability:** the default is `Buffered`; `Interval` and `Strict` are selectable.

### Addendum (2026-10-23) — writes during a failover are refused and reported, never replayed

- StowDB refuses every write during a failover and reports it. StowDB and its clients never resend a write on their
  own; the application sends it again once a new primary is up.
- A write refused before it ran (`503 not_primary`, or a fenced or syncing node) was not applied. A write whose
  connection broke has an unknown outcome, raised as such; the application checks by id and revision, or sends it
  again.
- There is no exactly-once across a failover. Idempotency keys work on one node only (V6).

## V66 — A cluster is one writer and many readers

- Standbys serve reads when the caller allows it. Reads that scale out are a product feature, not only a side effect
  of failover. Only the primary takes writes.
- Primary-only reads stay the default, as the strict mode (`Stow-Read-From: primary`).
- **Staleness is bounded and visible, never silent.** A read that allows other nodes names the lag it accepts
  (`Stow-Max-Lag`); a node further behind refuses it with `stale_read` and the client reads elsewhere; every answer
  from a node that is not the primary carries its lag (`Stow-Lag`). A read from another node may miss writes the
  primary already acknowledged, up to that lag, and the documentation says so.
- The primary keeps a read map: the readable nodes, their lag and load, and the read policy. Clients spread allowed
  reads evenly over it.
- The primary announces by server-sent events (`GET /v2/_cluster/_events`) when reading from other nodes is allowed.
  It switches the policy itself when every reader is past the bound; an operator can set it. Every response also
  carries the read map's version, so a client without the stream stays correct.
- A node with priority 0 serves reads and is never elected primary.
- Reading your own write on another node waits for a Crystal addition (a commit that returns its replication
  position). Until then, the strict default or a tight lag bound covers it.

### Addendum (2026-10-23) — read-only clients, connected to standbys directly

- Any client may send a read to any standby, which answers at its current state with its lag in `Stow-Lag`. A bound
  applies only when the request names one. `Stow-Read-From: primary` sent to a non-primary is refused with
  `not_primary`.
- A client may be read-only by design: its connection string names standbys or read-only nodes only; a write it
  attempts is refused by the client before sending, and by any non-primary node with `not_primary`.
- A read-only client never takes part in failover and never asks a node to elect. Losing a node moves its reads to
  the next node it was given.
- Read-only is a client mode, separate from a user's role; a grant still limits what any client may do (V17).

# Distribution and tools

## V21 — The local server is the whole server, packaged separately

- The local development server is the same server, launched with a profile, never a second implementation. It is
  named `stowdb-local`, package `StowDB.Local`.
- It generates a random credential at start and binds loopback only, structurally. The token is exposed so `curl`
  works. No code path serves data without a credential.
- Two profiles: ephemeral (a temporary directory, deleted on dispose, for tests) and persistent (a chosen directory,
  for a development workstation). The same data directory is never opened by two processes.
- It is its own package, so using it is a deliberate reference and production deployments do not carry it.
- It is not called "embedded": a request goes through HTTP on loopback, and the name must not promise otherwise.

## V69 — StowDB is distributed as Highway is, with a tools tree beside the server

- A self-contained server executable, **`stowdbs`**; one directory per major version line; a JSON configuration with
  environment overrides and a masked `--validate`; rolling daily file logs; a Windows service and a systemd unit
  installed by scripts that re-point one service per line and refuse a port held by hand; a packaging script that
  writes `stowdb-{version}-{rid}.zip` or `.tar.gz`.
- The StowDB root holds two trees: `server/{line}/` and `tools/{line}/`. The operator's tools executable is
  **`stowdb`**, a verb dispatcher run against a stopped data directory or a running server. Its verbs (backup, restore
  and others) are built as their features land.
- Where StowDB differs from Highway (HTTP/JSON not Highway's own protocol, an admin token not a password, the admin console not a dashboard),
  the difference is written down in the spec, never improvised.
- Cluster parts (the replication port, `--promote`, `--goodbye`, `--drain-and-stop`, the rolling-upgrade runbook)
  arrive with high availability.

**Addendum 2026-11-29 (spec 002).** The tools are **their own archive of the same release**, not a tree beside the
server. One packaging run writes `stowdb-server-{version}-{rid}` and `stowdb-tools-{version}-{rid}`, both at the same
version and attached to the same release; the StowDB root holds `server/{line}/` only, and `stowdb` is unpacked
anywhere and put on the path. A tool finds its server by `--config`, else `STOWDB_CONFIG`, else by its options alone,
never by a relative path from its own location. Why: the online verbs (backup, list, verify, restore as a copy, swap,
drop) run over HTTP with a token, from an operator's workstation or a scheduler host, so the tool had no reason to live
on the server's disk; the offline verbs already refuse another line's data by its format, and `--version` on both
executables prints the storage line, so pairing by directory added nothing; and a fixed tool ships without touching a
running server's install. The rest of the decision stands.

# Process

## D9 — JSON is System.Text.Json

- Serialisation is `System.Text.Json` only, source-generated. No Newtonsoft.
- Nulls are always written (V24).

## V51 — How designs are judged

- **Correctness first.** A closed surface (V1, V30), a limited algebra (V42) and a physical layout correct for what
  the storage provides make every query on that surface answerable correctly.
- **Arguments from other databases are not reasons.** A design is judged against StowDB's own surface and the
  storage's actual features; a difficulty is stated as a concrete layout or algebra reason in StowDB's terms.
- **The storage is not benchmarked or probed to settle design.** Features are built for product capability and kept
  correct by the protocol file, conformance in both directions, the server suites and the reference evaluator.

# Rules still enforced, under review

These came from the storage StowDB used before SystemD.Crystal. The server still enforces or publishes them, so they
bind until a decision replaces each one; they are recorded here so that citations resolve and the gap is never silent.

## V32 — The published surface answers fast, and refuses what it cannot answer fast

- Every query the published surface (V7, V30) accepts is meant to answer in under 50 ms; a shape that cannot is
  refused with its remedy rather than published. `broad_aggregate` is the refusal for an aggregate too broad to
  answer within it.
- **Under review:** the 50 ms figure was measured on the earlier storage and has not been re-established on
  SystemD.Crystal (V51 forbids probing storage to settle design). The refusals stand; the number is not a measured
  promise today.

## V33.1 — One direction per index

- A compound index has one direction for all its fields; a declaration mixing directions is refused by name
  (`shape_refused`). A sort must match the index's declared direction (`wrong_direction`), never sorted in memory.
- **Under review:** SystemD.Crystal's layout encodes direction per field (a descending field is the byte complement of
  its ascending encoding, see [`../engineering/storage.md`](../engineering/storage.md)), so mixed directions and
  backward scans are possible. Lifting the rule changes the wire and needs a decision.

## V33.2 — `slot_pool_exhausted`

- The error code `slot_pool_exhausted` remains in the protocol's table.
- **Under review:** SystemD.Crystal stores each index entry as its own key; there is no pool to exhaust, and the server
  never returns this code. Removing it from the protocol needs a decision.

# Open questions

1. **Object elements in `addToSet` and `removeFromSet`** (V45). Set membership over objects needs a definition of
   element identity. The direction recorded: an `addToSet` whose element key already exists with different fields is
   refused ("remove it first"), with all fields equal it is a no-op; so object arrays need an element key declared
   per array, with the whole object as identity when none is declared. Where that declaration lives is not decided.
   Until then object and array elements are refused by name.
2. **Criteria-based writes.** Whether a query may drive updates and deletes on the server, or writes stay strictly
   per document with client-orchestrated loops (V12).
