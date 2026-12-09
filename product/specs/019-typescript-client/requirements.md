# 019 — The TypeScript client

> **Status:** drafted 2026-12-09. **Planned for a release after 2.0-rc1** (the maintainer's decision, 2026-12-09:
> rc2 or rc3). **Decides from:** V3 (the wire is public), V4 (other languages), V5 (stateless; the client holds no
> session), V6 (idempotency keys), V37 (paging by position; the revision is the ETag), V53, V73 (the lesson of the
> .NET client), V74 (ids), V79 (one parser, the server's), V80 (a short page is not the end). **Proposes:** an
> addendum to V4 (§ *Decision proposed*). **Depends on:** 018 (the guide and the examples this client switches onto).

## Introduction

018 shows Node developers how to call StowDB's HTTP API by hand. Calling it by hand is easy, and calling it
correctly is not. Each of these is a trap a team meets on its own, usually in production:

- **Numbers.** StowDB keeps numbers exactly, but JavaScript's `JSON.parse` turns every number into a double: a
  money amount with more than 15 significant digits, or an integer above 2^53, comes back changed, without an error.
- **Paging.** A page may be short while more documents follow (V80). A loop that stops at a short page drops data.
- **Retries.** A write retried after a timeout, without an idempotency key, can be applied twice.
- **Overwrites.** An update sent without `If-Match` replaces a change someone else made after it was read.
- **Errors.** Every refusal carries a code and a `remedy` that names the fix. A generic wrapper throws a status code
  away with them.

V4 said other languages would use clients generated from the OpenAPI description. A generated client avoids none of
these traps: it reflects the endpoints, not their rules. This spec builds instead **a small, hand-written TypeScript
client** whose types catch a wrong field or a wrong value at compile time, and which avoids each trap by default.

**V73 is the reason it must be small and built test-first.** The hand-written .NET client lost and overwrote data
until three specs brought it to correctness. This client is built the other way round: its correctness suite runs
against a real server from its first task, and it does nothing the wire does not do. It translates no expressions and
parses no queries.

## Requirements

### R1 — The package

- **R1.1** An npm package, written in TypeScript, published as ES modules with its type declarations. Its name is
  settled by open question 1 (proposed `@stowdb/client`).
- **R1.2** **No runtime dependency.** It uses the platform's `fetch`, `crypto.randomUUID`, `AbortSignal` and
  `JSON`.
- **R1.3** Node.js 22 and later. Its exact numbers need `JSON.rawJSON` and the source text in `JSON.parse`'s reviver,
  both in Node 22. Browsers and other runtimes are open question 2.
- **R1.4** It lives in this repository, `clients/typescript/`, and is built and tested by the repository's test run.

### R2 — Connecting

- **R2.1** `new StowClient({ url, token, timeoutMs? })`; `client.database(name)`; `db.box<T>(name)`.
- **R2.2** It holds no session (V5): a client is the address, the token and the options. Every call takes an
  optional `AbortSignal`.
- **R2.3** Admin calls (databases, users, grants, capabilities, whoami) are on `client.admin`.

### R3 — Documents

- **R3.1** `insert`, `get`, `save` (create or replace, by id), `update` (replace an existing one), `patch`, `delete`,
  and the batch forms `insertMany`, `saveMany`, `getMany`, `deleteMany`, returning one result per id (spec 009's rule).
- **R3.2** Ids are strings, 32 lowercase hex characters (V74). A document with no `id` is given one by the server,
  and the receipt returns it.
- **R3.3** **A revision travels with a document.** `get` returns the document and its revision. `update`, `save` and
  `delete` send it as `If-Match` when the caller passes it. `update` requires it: an update without one is written
  `update(doc, { force: true })`, so an overwrite is always visible in the code. A stale revision is a `conflict`
  error, never a silent overwrite.
- **R3.4** **Every write carries an `Idempotency-Key`,** generated per call unless the caller gives one. The client
  **never retries a write on its own**. A write whose outcome is unknown (the connection failed after sending) raises
  `StowOutcomeUnknownError`, which carries the key, so the caller can retry with that same key (V6).

### R4 — Queries, typed

- **R4.1** `box.query(filter?)` builds a query, and `.sort()`, `.take()`, `.select()` and `.after()` refine it. The
  filter is **the wire's own `where`**, typed: `{ status: "paid", total: { gte: 100 } }`, `{ any: [ … ] }`,
  `{ all: [ … ] }`. The client sends it as it is.
- **R4.2** **The compiler checks it.** A field path is a string-literal type derived from `T`, nested paths
  (`"home.city"`) and array paths (`"tags[]"`, `"items[].sku"`) included. An operator is offered only for the
  field's type: `prefix` on strings, `contains` on arrays, ranges on numbers, strings and timestamps. A value has the
  field's type. A misspelled field or a wrong value does not compile.
- **R4.3** **No query language in the client.** It does not parse or produce the text form of `where` (V79: one
  parser, the server's), and it does not translate functions into filters. A query it cannot type is written as a
  plain `where` object and sent, unchecked, through `box.query.raw(where)`.
- **R4.4** **Results are iterated to the true end.** `for await (const doc of query)` follows `next` until it is
  absent, never stopping at a short page (V80). `query.pages()` yields whole pages with their continuation;
  `query.first(n)` and `query.toArray({ max })` stop where the caller says and never load an unbounded result.
- **R4.5** `query.count()` returns `{ count, exact }` (spec 011); `query.explain()` returns the plan; `groupBy`,
  `distinct`, `min` and `max` return typed answers.

### R5 — Indexes

- **R5.1** `box.indexes.create(definition)`, `list()`, `drop(name)`, and `box.queryable()`. A definition names fields
  by the same typed paths as R4.2.
- **R5.2** `db.declare({ boxes: { orders: { indexes: [ … ] } } })` creates what is missing and reports what it found,
  as the .NET client's `DeclareAsync` does (spec 013), from a plain object, since TypeScript has no types at run time.

### R6 — Numbers are exact, or refused

- **R6.1** **A number the server sends is never silently changed.** A number in a document that a JavaScript `number`
  cannot hold exactly is refused with `StowPrecisionError`, naming the field path and the number. The caller chooses
  instead, per client or per box: numbers as strings, as `bigint` for integers, or a function of their own
  (open question 3).
- **R6.2** A number the caller writes as a `bigint`, or as a `StowDecimal` string, is sent as the exact JSON numeral.
- **R6.3** Timestamps are ISO 8601 strings on the wire. `Date` values are accepted on writes, and reads return strings
  unless the caller maps them (open question 4).

### R7 — Errors

- **R7.1** A refusal raises `StowError` with the server's `code`, `message`, `remedy`, `field`, and the text form's
  `position` and `token` when present. The status code is kept, but the code is what a caller tests.
- **R7.2** `StowError.code` is a string-literal union of the protocol's codes (`"index_required" | "conflict" | …`),
  so a `switch` over it is checked.
- **R7.3** A transport failure (no answer, a timeout) is `StowConnectionError`, never a `StowError` with an invented
  code (spec 009's lesson).

### R8 — Proven

- **R8.1** **A correctness suite against a real server,** run by the repository's test run as 018's examples are: each
  method's happy path and each refusal it can meet, with the answer read back over HTTP.
- **R8.2** **The traps, each a test that fails without the client's guard:**
  - a number with 20 significant digits round-trips exactly, or is refused, never changed;
  - iterating a result cut short by the byte bound returns every document;
  - an update with a stale revision raises `conflict`;
  - a write cut off after sending raises `StowOutcomeUnknownError` and is not resent;
  - a retry with the same key is applied once.
- **R8.3** **Type tests:** a file of statements that must compile and a file of statements that must not (a
  misspelled path, `prefix` on a number, a string where a number is declared), checked by the compiler in the test run.
- **R8.4** **Mutation checks** (playbook § 5) for each guard of R8.2.
- **R8.5** 018's TypeScript examples are rewritten on the client, and still pass; `examples/node/scene.ts` and
  `types.ts` shrink to what the client does not provide.

### R9 — Documents

- **R9.1** `engineering/client-typescript.md`: what the client does, what it deliberately does not, and how each trap
  is avoided.
- **R9.2** The package's `README.md`, for npm: install, connect, one example of each kind, linking to the guide.
- **R9.3** `docs/guide/` (018): the TypeScript examples on the client.

## Out of scope

- Browsers and edge runtimes (open question 2), React hooks, an ORM.
- Translating JavaScript functions into filters, as LINQ does in C#. TypeScript has no expression trees; imitating them
  with proxies is the kind of cleverness that made the .NET client wrong.
- Clusters: the client's walk across nodes (V65) is the .NET client's today and is not in this client's first release.
- Backup and restore calls: the operator's tool, `stowdb`, does those.
- Publishing to npm. That is outward and irreversible, and needs the maintainer's go-ahead per release (playbook § 7).

## Open questions

1. **The package's name.** *Proposed: `@stowdb/client`*, which needs an `@stowdb` scope on npm, created by the
   maintainer. The name is outward and cannot be taken back.
2. **Runtimes.** *Proposed: Node 22 and later for the first release.* Bun and Deno have `fetch` and the same `JSON`
   features and could be added by test only. Browsers raise CORS and token storage, a decision of their own.
3. **The default for numbers a double cannot hold.** *Proposed: refuse with `StowPrecisionError`* (StowDB refuses by
   name, never silently), with `numbers: "string"` and `numbers: "bigint"` as the caller's choices.
4. **Timestamps on read.** *Proposed: strings, as on the wire.* Turning a string into a `Date` needs to know which
   strings are timestamps; the index declarations know, the document does not.
5. **The version.** *Proposed: the client's version follows the server's major (`2.x`), and states the protocol it
   speaks (`v2`)*, so `@stowdb/client@2` talks to StowDB 2.

## Decision proposed

**Addendum to V4 — Node gets a hand-written TypeScript client, not a generated one.**

- A client for a language is hand-written when a generated one would leave the protocol's rules to every
  application: exact numbers, paging to the true end, idempotent writes, revisions, errors with their remedies.
- It stays thin: the wire's own `where`, typed; no query language and no expression translation in the client.
- It is held to V73's standard: a correctness suite against a real server, from its first task, in the repository's
  test run.
- Other languages still call the wire, or get a client the same way: each by a spec of its own.
