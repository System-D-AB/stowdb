# 009 — Client correctness

> **Status:** approved 2026-10-25, all tasks chosen; open questions answered below. **Series:** the second of the client correctness specs (V73), after
> 010. **Decides from:** V73 (the client first, or dropped), V4 (.NET clients are typed: results versus thrown
> infrastructure failures, retry classification), V6 (idempotency keys), V24 (`null` is a value; serialisers never
> omit nulls), V25 (every count states its honesty), V37 (the revision is the ETag; no sequence on the wire), V45
> (arrays as sets; dotted paths stay refused in `PATCH`), V53 (refusal never changes meaning), V65 and its addendum
> (writes during a failover are refused and reported, never replayed; no client resends a write on its own).
> **Depends on:** 008 (the client owns its types), 010 (names, representations and ids). **Followed by:** the client spec for applications that do not
> know their types (untyped documents, runtime-built queries, the missing admin calls), then 007 (the Explorer).

## Introduction

An audit of `Stow.Client` on 2026-10-24 found 27 defects. A throwaway probe confirmed the serious ones against a
running server, using the client as an application would. The client returns wrong answers, loses data, invents
errors and resends writes, all without telling the caller:

| # | What happens | Shown |
|---|---|---|
| 1 | **Every server error body is discarded.** The transport reads `Length` on a network stream, which throws. A bare `catch` swallows it, and the client invents a code from the status (any 422 becomes `shape_refused`), dropping the message, field and remedy | server `index_required` + remedy → client `shape_refused`, no remedy |
| 2 | **A batch save the server refused is reported as a successful insert.** The item model has no `success` or `errorCode`, and `"failed"` falls back to `Inserted`. Batch deletes are the same | two saves with one unique `code`: both `IsSuccess=True`; one stored |
| 3 | **`InsertManyAsync` overwrites existing documents.** It always sends `save` | `Total` 1 → 99, reported `Inserted` |
| 4 | **`x > 5 && x > 1` becomes `x > 1`.** Merging range bounds overwrites a repeated key | returned `[2,6,7,99]`; expected `[6,7,99]` |
| 5 | **A patch on a nested property writes a new top-level field** | `{"address":{"city":"Oslo"},"city":"Bergen"}` |
| 6 | **`null` is never written** (`WhenWritingNull`, which V24 forbids) | `Status = null` stored as absent |
| 7 | **`ForDatabase("x").Box<T>()` uses the type's `[Database]`, not `x`** | targeted `store_db` |
| 8 | **Writes are resent** on 503 and on a broken connection (V65 addendum) | one POST sent 4 times |
| 9 | **The DI path has no idempotency key, retry policy or timeout** | POST without `Idempotency-Key` |
| 10 | **Nested property paths send only the leaf name** (`o.Address.City` → `city`) | refused; the server answers `address.city` |
| 11 | **A query on two fields fails.** `&&`/`||` is sent as a top-level `"all"`/`"any"`, which the protocol refuses (§ 5.11 takes them only inside `where`). `CountAsync` and `ExplainAsync` also drop them, and `ExplainAsync` drops `ids` | `Status == "paid" && Total > 5`: `400 invalid_parameter` from `ToListAsync` |
| 12 | **`GetStatsAsync` (stow_box and admin) calls `_stats`**, which does not exist | `404` |
| 13 | **`IDocumentBox.ListIndexesAsync` expects a list**; the server sends `{"indexes":[…]}` | throws `StowProtocolException` |
| 14 | **`Admin.GetQueryableAsync` maps a shape the server does not send.** `Unique` is always false, operators are always empty, and the per-field surface is dropped | the unique index shows `Unique = False` |
| 15 | **Single writes ignore the server's `outcome`.** `SaveAsync` guesses `Inserted` for an update | update reported `Inserted` |
| 16 | **Disposing a `ForDatabase` client disposes the parent's connection** | `ObjectDisposedException` |

The rest come from reading the code:

- **17** `CreatePhysicalBackupAsync` calls an endpoint that refuses (`not_supported`).
- **18** A 5xx is thrown as a plain exception with only a message. `engineering/client.md` documents exception types
  that do not exist.
- **19** Unknown id types, index kinds, states and roles silently become defaults.
- **20** `DeleteManyAsync` invents "does not exist" for a failed chunk.
- **21** `GetManyAsync` reports every failed get as `not_found`.
- **22** `CreatePrincipalAsync` makes up a token when none is returned.
- **24** Field names ignore `[JsonPropertyName]` and the naming policy.
- **25** Concurrency is named after a "sequence" the wire no longer has.
- **27** A GUID-looking string id is rewritten into canonical form.

(#23, the count's honesty, is the server's: `_count` sends no relation. #26, the public `Transport`, belongs to the
next client spec. See *Out of scope*.)

None was caught: the client's tests cover its happy paths, and the conformance suites test the server over raw HTTP.
This spec fixes every defect above. Each fix starts as a test that fails against today's client.

## Requirements

### R1 — The server's errors reach the caller as sent

- **R1.1** Every error response's body is read in full and deserialised into `StowErrorDetails`, with `code`,
  `message`, `box`, `field`, `remedy` and `queryable` exactly as the server sent them, and the HTTP status.
- **R1.2** When a response has no body, or a body that is not the protocol's error envelope, the client never
  invents a protocol code. `Code` is empty, `ServerSent` is false, and `Message` names the status and that no
  error body came.
- **R1.3** A 5xx is thrown as `StowServerException`, carrying the same `StowErrorDetails`, so `storage_failed`,
  `not_ready` and `write_queue_full` can be told apart. A transport failure is thrown as `StowConnectionException`
  or `StowTimeoutException`, with the cause kept as `InnerException`.
- **R1.4** Every place in the client that builds an error of its own is removed or replaced by the server's (#20,
  #21). A per-item batch failure carries that item's `errorCode` and `errorMessage`.

### R2 — Writes are never resent by the client

- **R2.1** POST, PUT, PATCH and DELETE requests that write are sent once. They are never retried, on any status and
  on no exception (V65 addendum).
- **R2.2** A write refused before it ran (a 503, or a 4xx) is reported as refused, with the server's error. A write
  whose connection broke after sending is raised as **`StowOutcomeUnknownException`**, naming the method, path and
  idempotency key, and saying the application must check by id and revision before sending again.
- **R2.3** Reads may be retried on 408, 429, 502, 503, 504 and on a connection failure, with the configured backoff.
  Reads are GET, and the POSTs that read: `_query`, `_count`, `_explain`, `_aggregate`, and a `_batch` holding only
  `get`.
- **R2.4** Every write carries an `Idempotency-Key`, whether the client created its own `HttpClient` or was given
  one, including through `AddStowClient` and `AddKeyedStowClient`.
- **R2.5** The retry policy and `Timeout` apply on every construction path. An injected `HttpClient` keeps its own
  handlers; the client adds its behaviour without replacing them.

### R3 — Documents are written as the caller wrote them

- **R3.1** The client's document serialisation writes `null` properties as `null` (V24). A document with
  `Status = null` is stored with `"status": null`, and reads back with `exists` true.
- **R3.2** The client's own request envelopes still omit unset optional fields, each by its own attribute, so a
  query without `sort` sends no `sort`.
- **R3.3** `InsertManyAsync` never overwrites. It inserts each document or reports that one already exists, per
  document (open question 1 decides how).

### R4 — Queries mean what the expression says

- **R4.1** A predicate's field is the document's **JSON path**: the name the configured serialiser writes, honouring
  `[JsonPropertyName]` and the naming policy, through every level of a nested member (`o.Address.City` →
  `address.city`). The same resolution serves `Where`, `OrderBy`, `Select`, aggregates and patches.
- **R4.2** Several bounds on one field are combined so the query selects exactly what the expression selects. A
  repeated bound (`x > 5 && x > 1`) is never dropped; the result equals the reference evaluator's (V53).
- **R4.3** A composed filter is sent as the protocol defines it, `all`/`any` inside `where`. `CountAsync`,
  `ExplainAsync` and the aggregates send the same filter as `ToListAsync`, with `ids` wherever the endpoint takes
  it. `Where` called twice combines under `all` everywhere.
- **R4.4** Expressions the protocol cannot express are refused before sending, with a `NotSupportedException` naming
  the expression and the reason. Today's refusals of `!` and of non-member operands stay.

### R5 — Patches cannot write the wrong field

- **R5.1** A patch on a nested member is refused before sending. Dotted paths are refused by the protocol (V45), so
  the exception says to replace the parent property. A patch never writes a top-level field the caller did not name.
- **R5.2** Patch field names follow R4.1's resolution.

### R6 — Results report what the server said

- **R6.1** Single writes report the server's `outcome` (`created` → `Inserted`, `updated` → `Updated`, a delete
  `Deleted`) and the revision from the ETag.
- **R6.2** Batch results are matched to requests **by id**, not by position. Each item reports `success`,
  `outcome`, `revision`, `errorCode` and `errorMessage` as sent. A failed item is never a success.
- **R6.3** `GetManyAsync` reports a found document with its revision, and a failed get with the server's
  `errorCode`. `not_found` appears only when the server said so.
- **R6.4** A value the client does not recognise in an enum it maps (id type, index kind, index state, role,
  outcome) raises `StowProtocolException` naming the field and the value. It is never replaced by a default.
- **R6.5** `CreatePrincipalAsync` returns the token the server sent. A response without one raises
  `StowProtocolException`.

### R7 — Calls that exist work; calls that cannot work are gone

- **R7.1** `IDocumentBox.ListIndexesAsync` reads the definition shape (`{"indexes":[…]}`, fields as objects), with
  direction, uniqueness, `ignoreCase` and state.
- **R7.2** `Admin.GetQueryableAsync` reads the protocol's capability shape: `fields[]` (path, type, `isArray`,
  `ignoreCase`, collation, `supportedOperators`, `supportedAggregates`) and `indexes[]` (name, kind, direction,
  `isUnique`, `ignoreCase`, field names, `aggregatePrefixes`). Fields the protocol does not send are not modelled.
- **R7.3** `Admin.GetShapeAsync` returns what the server sends and invents no default type, count or nullability.
- **R7.4** Methods with no endpoint are removed: `IDocumentBox.GetStatsAsync`, `IStowAdminClient.GetStatsAsync`
  and `IStowAdminClient.CreatePhysicalBackupAsync`. Backup returns with spec 005.

### R8 — Clients and databases

- **R8.1** `ForDatabase("x")` is explicit and wins. `Box<T>()` on it uses `x` whatever `[Database]` says.
  `[Database]` chooses the database only on a client whose database was not chosen explicitly.
- **R8.2** A client made by `ForDatabase` shares its parent's transport and does not own it. Disposing it does not
  affect the parent, and disposing the parent ends both.

### R9 — Names match the wire

- **R9.1** Concurrency parameters and results are named for the revision (V37): `expectedRevision`, `Revision`.
  `expectedSequence`, `EngineSequence`, `ifMatchSequence` and the reading of a `Stow-Sequence` header are removed.
- **R9.2** A string id is sent verbatim. The client never rewrites a string into a GUID's canonical form. Canonical
  forms are the server's, for a `Guid` stow_box.

### R10 — Verification

- **R10.1** Every defect of the introduction has a test in `tests/Stow.Client.Tests` against a real `StowLocal`,
  written first and shown failing against today's client. The failure is recorded in `tasks.md`.
- **R10.2** A query-equivalence test runs a set of client expressions (bounds repeated and mixed, `&&`/`||`, nested
  paths, `Contains`, `StartsWith`) through the client. The documents returned must equal the same filter applied
  in C# to the documents stored. This is the client's side of V53.
- **R10.3** Mutation checks (playbook § 5): restore the bare `catch` in error parsing, the write retry, or
  `WhenWritingNull`, and a test fails.
- **R10.4** `engineering/client.md` describes the client as built: exception types, the retry rule, field naming,
  and the removed methods. `README.md` names the package `StowDB.Client`.
- **R10.5** Whole-solution build and test green. The sample and the Explorer build against the changed API.

## Out of scope

- **New capabilities:**
  - untyped documents (`Box<JsonObject>`) and queries built from runtime field names;
  - the missing admin calls (revoke a grant, rename a stow_box, `/stats`);
  - making `StowClient.Transport` internal (#26). The Explorer depends on it until those capabilities exist.

  These are the next client spec.
- **Server defects found by this audit** (listed in `tasks.md`). They need their own fixes:
  - `_count` sends no `eq`/`gte` relation (V25), so the client cannot report one (#23);
  - `_shape` is not an observed shape;
  - batch saves always report `"inserted"`;
  - unknown `kind` and `idType` are accepted as defaults.
- The Explorer (007).

## Open questions

> **Answered 2026-10-25 by the maintainer:**
> 1. **(a)** `_batch` gains an `insert` array, in this spec, with its protocol row and conformance.
> 2. Refuse by name: an unknown enum value raises `StowProtocolException`.
> 3. Yes: the public API breaks; the sample, the Explorer and the tests change with it.

1. **`InsertManyAsync` has no batch insert to send.** `_batch` takes `get`, `save` and `delete` only. Options:
   - **(a)** add an `insert` array to `_batch`, a wire change made in this spec with its protocol row and server
     handler (recommended: one round trip, per-document results, the batch path V16 asks for);
   - **(b)** send one `POST` per document (correct, slow);
   - **(c)** remove `InsertManyAsync` until (a) exists.
2. **Unknown enum values (R6.4).** Raising `StowProtocolException` makes a client older than its server fail loudly
   on a new value. That is the proposal: one wire, refused by name. The alternative is exposing the raw string
   beside the enum.
3. **Breaking public API.** R7.4 and R9.1 remove and rename public members, and R1.3 adds exception types. There
   is no 1.x to keep (V71); the sample, the Explorer and the tests are changed in this spec. Confirm.
