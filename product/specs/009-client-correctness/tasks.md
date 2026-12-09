# 009 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec, answers its open questions, and chooses the tasks. **Every fix starts as a test
> that fails against today's client** (R10.1), and the failure is recorded beside its task. The solution builds and
> every test passes after each task.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-10-25: 1 085 tests passing, 86 warnings (after 010).*
- [x] **A1** `tests/Stow.Client.Tests/Correctness/` with `ClientCorrectnessFixture` (design § 1): one `StowLocal`
  per class, a `correctness` database, its stow_boxes and indexes, and a `StowClient` and a raw `HttpClient`. Done
  when one test inserts and reads back through the client.
  *Done differently: 010's `ConventionsFixture` (one `StowLocal`, a raw `HttpClient`) serves, so no second fixture
  was built; `StubServer` (an `HttpMessageHandler`) answers the transport tests that need a 503, a bodiless refusal or
  a broken connection. **Failing first:** the 18 tests of `Correctness/` ran against the old client, and 17 failed. The
  one that passed, a write answered 503 is sent once, passed only because a client given its own `HttpClient` had no
  retry at all.*

## B — Errors (first, because every later test reads them)

- [x] **B1** Error parsing reads the whole body. `ServerSent` is added, and the invented default codes are deleted
  (R1.1, R1.2; #1). Test: an unindexed query surfaces `index_required` with the server's `remedy` and `field`, and a
  bodiless 4xx has an empty `Code` and `ServerSent = false`.
- [x] **B2** `StowServerException` for 5xx; inner exceptions kept on connection and timeout failures (R1.3; #18).
  *Done: `StowServerException`, `StowOutcomeUnknownException`; `StowErrorDetails.ServerSent`.*

## C — Writes

- [x] **C1** `StowRequestKind` on every `SendAsync` call site. The retry handler retries reads only. A broken write
  raises `StowOutcomeUnknownException` (R2.1–R2.3; #8). Test: a write answered 503 is sent once, and a read answered
  503 is retried.
- [x] **C2** The pipeline moves into the transport; `Timeout` applies per request (R2.4, R2.5; #9). Test: through
  `AddStowClient`, a spy sees an `Idempotency-Key` on every write, a retried read and a single write.
  *Done: `TransientRetryDelegatingHandler` and `IdempotencyDelegatingHandler` deleted (V68); the transport retries reads,
  keys every write, and applies `Timeout` per request on every construction path.*
- [x] **C3** `null` is written (R3.1, R3.2; #6). Envelopes get their own attributes; anonymous bodies become
  records. Test: `"status":null` stored; `exists` true. Mutation: restoring `WhenWritingNull` fails it.
- [x] **C4** `InsertManyAsync` per open question 1 (R3.3; #3). Test: an existing id is reported as existing, and its
  stored document is unchanged.
  *Done per answer (a): `_batch` takes `insert` (storage: `MustNotExist`); `STOW-PROTOCOL.md` § 5.12 and the access
  rows updated; conformance `F5_EachWriteReportsItsOutcomeOrItsErrorCode`. An existing id fails with `conflict`.*

## D — Queries and patches

- [x] **D1** `JsonPathResolver<T>`; the visitor, `OrderBy`, `Select`, aggregates and `PatchBuilder` use it (R4.1,
  R5.2; #10, #24). Tests: `o.Address.City` → `address.city`, answered; `[JsonPropertyName("cust_id")]` →
  `cust_id`; a `[JsonIgnore]` member is refused.
- [x] **D2** Range bounds merge only on disjoint keys (R4.2; #4). Test: `x > 5 && x > 1` and `x > 1 && x > 5` both
  return the documents with `x > 5`.
  *Done: two bounds merge only when one is lower and one upper; otherwise they stay under `all`.*
- [x] **D3** One filter value and `BuildBody` for every endpoint; `all`/`any` inside `where` (R4.3; #11). Tests: a
  two-field `&&` and a two-field `||` answer through `ToListAsync`, `CountAsync`, `ExplainAsync` and an aggregate,
  each with the same documents or count.
  *Done: `QueryRequest` lost its top-level `all`/`any`. Also R4.4: `CountAsync` and the aggregates refuse a `ByIds`
  query (`NotSupportedException`), because `_count` and `_aggregate` take only `where`; `ExplainAsync` now sends `ids`.*
- [x] **D4** Nested patch paths refused before sending (R5.1; #5). Test: `Set(o => o.Address.City, …)` throws
  `ArgumentException`, and nothing is written.
- [x] **D5** The query-equivalence test (R10.2): a table of expressions, each checked against the same filter run
  in C# over the stored documents.
  *Done: `QueryEquivalenceTests`, 13 expressions (equality, ranges, repeated bounds, `&&`, `||`, prefix), each list
  and count compared with the same expression run in C#. **It found a defect at once:** `StartsWith` was sent as
  `{"operator":"prefix","prefix":…}`, which the server refuses; it is now `"value"`, as the protocol defines, and the
  unit test that asserted the wrong shape was corrected.*

## E — Results

- [x] **E1** Single writes report the server's `outcome` and revision (R6.1; #15). Test: `SaveAsync` over an
  existing document reports `Updated`.
  *Done: the receipt is read from `{"id","revision","outcome"}`. A single DELETE replies with an empty revision and no
  ETag; the client accepts that for `deleted` only.*
- [x] **E2** Batch results by id, with `success`, `errorCode` and `errorMessage`; whole-batch refusals carry the
  server's error (R6.2, R1.4; #2, #20). Test: two saves with one unique value give one success and one failure,
  with `unique_value_required` or the server's code; deleting a missing id reports what the server said.
  *Done, with a server change: a failed batch item carried `errorCode: "error"` and the raw exception text. Storage
  now carries the exception and the endpoint maps it as `StowErrorMiddleware` does, so an item reports the code the
  same failure has on a single request; a delete of a missing document is `not_found`. Server defect 3 (batch saves
  always `inserted`) is fixed too, though it was scoped out: the client now trusts `outcome`, so leaving it would have
  made `SaveManyAsync` report updates as inserts. `sequence` left the batch reply (V37).*
- [x] **E3** `GetManyAsync` reports the server's `errorCode` (R6.3; #21).
- [x] **E4** `WireEnum.Parse`; no silent enum defaults; the numeric role mapping removed (R6.4; #19).
- [x] **E5** `CreatePrincipalAsync` returns the server's token, or raises (R6.5; #22).

## F — Calls, clients, names

- [x] **F1** `IDocumentBox.ListIndexesAsync` reads the definition shape; the shared index reader (R7.1; #13).
  *Done: `StowAdminClient.ReadIndexes`/`ReadIndex` shared. `CreateIndexAsync` returns `IndexInfo`; `IndexDescriptor`
  removed.*
- [x] **F2** `QueryableInfo` reads the protocol's capability shape (R7.2; #14). Test: the unique index is unique, and
  each field's `supportedOperators` equals the raw `_queryable`'s.
- [x] **F3** `GetShapeAsync` without invented defaults (R7.3).
- [x] **F4** Remove `GetStatsAsync` (both), `BoxStats`, `StatsInfo`, `CreatePhysicalBackupAsync` (R7.4; #12, #17).
- [x] **F5** `ForDatabase` wins over `[Database]`; `StowClientOptions.Database` becomes nullable (R8.1; #7).
  *Done: `Database` null means not chosen; `[Database]` decides only then, else `default`.*
- [x] **F6** Transport ownership; disposing a `ForDatabase` client leaves the parent working (R8.2; #16).
- [x] **F7** Revision naming throughout; `SaveResult` and `EngineSequence` removed (R9.1; #25).
- [x] **F8** String ids sent verbatim (R9.2; #27). Test: on a `String` stow_box, an id that looks like a GUID
  round-trips exactly as written.

## G — Finish

- [x] **G1** Mutation checks of R10.3, each shown failing once; recorded here.
  *Done, each restored afterwards:*
  - *writes retried like reads → `A_write_refused_with_503_is_sent_once` fails;*
  - *a bodiless refusal given the code `error` → `A_refusal_without_a_body_invents_no_code` fails;*
  - *same-side bounds merged → `Repeated_bounds_on_one_field_keep_both` fails.*
- [x] **G2** The sample, the Explorer and the load harness build against the changed API (R10.5). Each change is
  noted here.
  *Done: the Explorer passes a kind on every transport call and `expectedRevision`-style revisions; its queryable and
  shape DTOs now hold what the server sends (no catalog sequence, sortable fields, cardinalities, covering flag or
  required prefix, none of which the protocol has). The sample and the load harness needed nothing.*
- [x] **G3** `engineering/client.md` and `README.md` (R10.4); `STOW-PROTOCOL.md` if open question 1 is (a).
  *Done: `client.md` gains *Errors, retries and writes* (exception table, retry rule, write results, queries,
  databases), and its quick start now uses APIs that exist; README installs `StowDB.Client`; protocol § 5.12.*
- [x] **G4** Whole-solution build and test; counts compared with A0. A load run with `--verify` exercises the
  changed client paths. Recorded here.
  *Done 2026-10-25: clean build, 0 errors, 87 warnings (A0: 86); **1 117 tests passing** (A0: 1 085; +18
  correctness, +13 equivalence, +1 conformance). **Load:** Release `Stow.Server.Local`, fresh directory, the
  generator on the same host, `--ramp 10:180 --verify`: **3 896 096 operations in 180 s, 21 645 ops/s, p50 0,3 ms,
  p99 2,6 ms, 0 errors, 0 wrong answers** (2 532 555 answers checked in flight, 124 848 read-backs, 860 938 documents
  scanned, 1 725 844 index ids compared). The harness speaks raw HTTP, so it exercises the server's changes, not the
  client's; the client's paths are covered by the tests above.*

## Server defects found, not fixed here

Found during the audit (2026-10-24). The client reports each faithfully once this spec lands. Each needs its own
fix:

1. **`_count` sends `{count}` only:** no `eq`/`gte` relation (V25), so no client can report a count's honesty.
2. **`_shape` is not an observed shape** (V10). It lists only the indexed fields, with a constant `cardinality: 2`
   and `nullable: true`, and no sample size.
3. ~~**Batch saves always report `outcome: "inserted"`,** even for an update.~~ *Fixed here (E2).*
4. **Unknown values are accepted as defaults** (also in 008's list). An index `kind` the server does not know
   becomes `Equality`; `idType: "Binary"` creates a `Guid` stow_box with `201`.
5. **`_explain` invents values:** `estimated_matches` is the constant 2, `kind` is always `RangeScan`, `direction`
   always `Forward`, and `index_id` falls back to 1. The client reads only `index`, `strategy` and `covered`.
6. **An insert over an existing id says "The document changed since the revision you supplied."** `MustNotExist`
   raises `ConcurrencyException`, mapped as a stale revision. The code (`conflict`) is right; the message and remedy
   are not. Same on a single `POST` and a batch `insert`.
7. **The server matches query field names case-insensitively** (recorded by 010).

## Amended by other specs

- **2026-10-25, spec 010** (serialization conventions and ids) delivered these items; their tasks here are done by 010
  and are not to be redone:
  - #6, `null` written (R3.1; task C3): 010's fixed rule;
  - #10 and #24, field names from the serializer, nested paths (R4.1, R5.2; task D1): 010's `StowTypeMap`;
  - #5, a nested patch refused before sending (R5.1; task D4): 010's `PatchBuilder`;
  - #27, string ids sent verbatim, then made a UUIDv7 rule (R9.2; task F8): ids are UUIDv7 only since 010 (V74).

  Still open here: everything else, including #25's revision names (`expectedSequence`, `EngineSequence`), which 010
  did not touch.
- **2026-10-25, spec 014** (connections and databases) supersedes R8 and tasks F5–F6: `ForDatabase`, `[Database]` and
  `StowClientOptions.Database` are removed. A database is a handle from `StowClient.GetDatabase`, sharing the connection
  and never owning it. The tests `ForDatabase_wins_over_the_types_Database_attribute` and
  `Disposing_a_ForDatabase_client_leaves_the_parent_working` are replaced by 014's `ConnectionAndDatabaseTests`.
