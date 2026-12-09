# HTTP surface conformance

**Suite:** `tests/Stow.Http.Conformance`  
**Target:** the StowDB HTTP/JSON surface, on SystemD.Crystal  

---

## 1. Summary

`Stow.Http.Conformance` verifies the HTTP/JSON endpoints of a running StowDB. By default it starts one `StowLocal`
instance in a temp directory; set `STOW_CONFORMANCE_TARGET` (base URL) and `STOW_CONFORMANCE_TOKEN` (bearer token) to
run it against a server that is already up. That server must be fresh: the suite names its own databases and
stow_boxes.

The suite works over:
- **A shared canonical corpus:** 4 stow_boxes (`orders`, `products`, `customers`, `ledger`), every document id a UUIDv7
  (`Guid`, `String`, `Long`), multi-type and compound indexes, Unicode and collation variations, timestamp offsets and
  DST boundaries, and three-state null semantics.
- **An independent in-memory oracle:** a query evaluator over the corpus's JSON documents that shares no code with the
  server, ordering by the algebra's sort ranks ([`algebra.md`](algebra.md)): missing and `null` are one rank before
  every value, and ties break by id ascending in both directions.
- **A Cartesian matrix generator:** cross-products of field types, operators and sort directions checked against the
  oracle, with refusals of unadvertised shapes locked to a committed baseline.
- **Dedicated conformance suites:** multi-page keyset paging, take limits, the document CRUD and PATCH lifecycle,
  admin DDL, batches, optimistic concurrency, aggregates, and machine-actionable error remedies.
- **Scratch stow_box fixtures:** isolated stow_boxes for DDL, admin operations, concurrent conditional writes,
  index coherence after mutations, and error envelopes.

---

## 2. Suite layout

```
tests/Stow.Http.Conformance/
├── Corpus/
│   ├── Corpus.cs                       # 4 canonical stow_boxes & seed payloads
│   ├── CorpusDocument.cs               # one seed document
│   └── CorpusCoverageTests.cs          # Verifies corpus breadth & shapes
├── Oracle/
│   ├── Predicate.cs                    # Independent AST & JSON evaluator
│   ├── QueryOracle.cs                  # In-memory document matcher & sorter
│   └── OracleSelfTests.cs              # Validates oracle against reference answers
├── Matrix/
│   ├── QueryableMatrix.cs              # Cartesian cross-product query definitions
│   ├── QueryMatrixClassifier.cs        # Maps expected status, index & row count
│   ├── MatrixCoverageReport.cs         # Conformance audit logging
│   ├── MatrixCoverageTests.cs          # Coverage, classifier, baseline & determinism assertions
│   └── unadvertised-refusals-baseline*.json  # The committed refusal baseline
├── Fixture/
│   ├── StowHttpFixture.cs              # StowLocal in a temp directory, or an external target
│   └── CollectionFixtures.cs           # Shared corpus & isolated scratch fixtures
└── Suites/
    ├── AuthAbsenceGuardTests.cs        # No credential handling outside the fixture
    ├── QueryMatrixTests.cs             # Matrix conformance vs Oracle (Group B)
    ├── AggregateMatrixTests.cs         # Every servable aggregate vs its own oracle (Group B)
    ├── SortAndPagingTests.cs           # Sort syntax, ceiling, keyset paging (Group C)
    ├── SurfaceAgreementTests.cs        # _count, _explain, _queryable, /documents (Group C)
    ├── DocumentLifecycleTests.cs       # CRUD, UUIDv7 IDs, ETags, Index Coherence (Group D)
    ├── AdminLifecycleTests.cs          # DBs, stow_boxes, DDL, indexes, stats (Group E)
    ├── BatchTests.cs                   # Batches, size ceiling, mixed operations (Group F)
    ├── ReadYourWritesTests.cs          # Immediate read-your-writes, concurrency (Group F)
    ├── ThreeStateNullTests.cs          # Absent vs Null vs Value, Multikey arrays (Group F)
    ├── ErrorContractTests.cs           # Error envelopes, 4xx/5xx status codes (Group G)
    └── RemedyTests.cs                  # Executable remedy string verification (Group G)
```

---

## 3. Conformance matrix and verified behaviours

| Test group | Suite | Verifies |
|---|---|---|
| **A. Foundation** | `CorpusCoverageTests`, `AuthAbsenceGuardTests`, `OracleSelfTests` | The seed corpus, that no test body handles credentials (sanitizing `continuationToken`), and the oracle's own correctness |
| **B. Oracle and matrix** | `MatrixCoverageTests`, `QueryMatrixTests`, `AggregateMatrixTests` | Matrix queries agree with the oracle on row sets and sorts; refusals of unadvertised shapes match the committed baseline; determinism across consecutive runs. Every aggregate the corpus's indexes can serve matches an oracle written from [`algebra.md` § 7](algebra.md), and `_queryable` publishes the same serving rule |
| **C. Queries and surface** | `SortAndPagingTests`, `SurfaceAgreementTests` | Wire sort spellings, oracle-asserted sort order, wrong-direction refusals (422), take limits and the take ceiling, multi-page keyset paging, base64 `continuationToken` payload inspection, `_count` / `_explain` / `_queryable` / `/documents` agreement |
| **D. Document CRUD** | `DocumentLifecycleTests` | UUIDv7 32-hex generation, byte-for-byte fidelity, `If-Match`, `If-None-Match: *`, idempotency keys, index coherence after POST/PUT/PATCH/DELETE |
| **E. Admin and DDL** | `AdminLifecycleTests` | Database, stow_box and index CRUD; index listings expose no storage internals; stats; unindexed query refusal after an index drop |
| **F. Storage behaviour** | `BatchTests`, `ReadYourWritesTests`, `ThreeStateNullTests` | Batches and their size ceiling; documents written by a batch are found by every typed index exactly as single writes are; immediate read-your-writes; optimistic concurrency (409/412); three-state nulls |
| **G. Error contracts** | `ErrorContractTests`, `RemedyTests` | The uniform `{ code, message, remedy }` error envelope; executable, machine-parsed remedies for `index_required`, `wrong_direction`, scalar `contains`, `exists`, array operators and id lookup; reserved `-` names |

---

## 4. Key conformance invariants verified

1. **Closed query surface (V30):** queries on unindexed fields are refused with HTTP `422 Unprocessable Entity`
   (`code: "index_required"`), with an actionable `remedy` naming the required index.
2. **Sort direction (V33.1):** a sort opposite to the declared index direction is refused with HTTP `422`
   (`code: "wrong_direction"`).
3. **UUIDv7 id generation (D27.1):** generated document ids are 32-character unhyphenated lowercase hexadecimal strings
   from `Guid.CreateVersion7()`.
4. **Three-state null semantics (V24):** `"operator": "exists", "value": true` matches a field present with a value
   or with `null`; `"value": false` matches only an absent field.
5. **Array multikey indexing:** `"operator": "contains"` matches individual elements inside JSON arrays.
6. **Optimistic concurrency (ETags):** a `PUT` with a stale `If-Match` fails with HTTP `409 Conflict` /
   `412 Precondition Failed`.
