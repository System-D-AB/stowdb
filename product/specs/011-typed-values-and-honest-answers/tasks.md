# 011 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec, answers its open questions, and chooses the tasks. **Every fix starts as a test
> that fails against today's server** (R10.1), and the failure is recorded beside its task. The solution builds and
> every test passes after each task.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here (009 ended at 1 117 tests, 87 warnings).
  *Done 2026-10-25: 1 117 tests, 87 warnings.*
- [x] **A1** `tests/Stow.Server.IntegrationTests/Honesty/`: one test per defect T1–T5, D1–D3, A1–A5, against
  `StowLocal`, each shown failing and recorded here (R10.1).
  *Done: `Honesty/HonestyTests.cs`, 17 tests. **Failing first: 16 of 17 failed**, each on the defect itself (a number
  stored in a `string` field, a timestamp without an offset stored, a Guid spelling not found, `UserName` answered
  instead of refused, six bad declarations created with `201`, `_count` without `relation`, `index_id` in
  `_explain`, `_shape` without `sampleSize`, `conflict` for an existing id and for a duplicate value, `hasMore` on
  an exact page). **T4 passed: it was not a defect.** Ids in queries are already parsed as ids before the
  translator, so a hyphenated id is found and `"x"` is refused. The test stays as a guard.*

## B — Paths (R1)

- [x] **B1** Ordinal path comparison in the translator, the projection, `_queryable` and the declaration rules
  (R1.1, R1.3–R1.5; T5). Test: with an index on `userName`, `where UserName eq …` is refused; an index may declare
  `userName` and `UserName`, and each answers only its own documents.
- [x] **B2** The case-only remedy (R1.2). Test: the refusal's `remedy` names `userName`.
  *Done: ordinal comparison in `QueryTranslator` (filter, aggregate, sort, compound selection; `id` is exact),
  `IndexDeclarationRules` (duplicate paths, the `id` path). The case-only hint is the one remaining case-insensitive
  comparison, used only for the message. `ProjectFields` and the `_queryable` dictionary were left as they are:
  with ordinal index paths, neither can name a path that is not declared. They are not reachable by a case-variant
  query, because the translator refuses it first.*

## C — Values (R2)

- [x] **C1** `TypedJson` in `Stow.Layout`; the extractor, the translator and the reference evaluator call it (R2.1–R2.4,
  R2.7; T1, T2). Tests: `5` written to a `string` field is refused; `where code eq 5` on a `string` field is refused;
  `"2026-10-24T10:00:00"` is refused on write and in a query; `…T10:00:00Z` and `…T12:00:00+02:00` are one value.
  *Done differently: the design's single `TypedJson` called by all three is not allowed. `Stow.Architecture.Tests`
  requires that the reference evaluator references only `Stow.Algebra` ("the definition must not share code with
  what it judges"). So `Stow.Layout/Encoding/ValueText` serves the extractor and the translator, and the reference
  evaluator keeps its own copy of the rule. Both read ISO-8601 by exact formats with `Z` or `zzz`.*
- [x] **C2** The `guid` declared type (R2.5; T3). Tests: a Guid written in 32 hex, hyphenated and upper case is found
  by any of the three; a unique `guid` index refuses the second spelling; sort follows the Guid's bytes; `distinct`
  returns 32 hex.
  *Done: `IndexFieldTypes.Guid`, mapped to the layout's existing `FieldType.Guid`; the planner already took
  `AlgebraValue.Guid`. The reference evaluator gained `FieldKind.Guid`, ordered by 32-hex text, which is the
  big-endian byte order.*
- [x] **C3** Ids in queries parsed as ids (R2.6; T4). Test: `where id eq` and `ids` find a document by its hyphenated
  spelling; `where id eq "x"` is refused.
  *Nothing to change (A1: T4 was not a defect); the test guards it.*
- [x] **C4** Layout version 5 (design § 3). Test: a store written at version 4 is refused by name.
  *Done: `LayoutVersion = 5`; `A_catalogue_written_at_layout_4_is_refused_by_name`.*
- [x] **C5** Algebra conformance cases for R1 and R2; plan and reference agree (R10.2). Any existing case that relied
  on coercion is listed here with its change.
  *Done: `AlgebraConformanceTests` gained `Name` (a path differing from `name` only in case), `ref` (a `guid` written
  as 32 hex, upper-case hyphenated and braced) and `born` written as one instant in two spellings. Seven cases were
  added: `Name` eq and exists, `ref` eq, gte and in, `born` eq, and sort by `ref`. Each is answered by a real plan
  and agrees with the reference. No existing case relied on coercion.*

## D — Declarations (R3)

- [x] **D1** `IndexDeclarationParser`: kinds, types, keys, objects only (R3.1–R3.4; D1–D3). Tests: `"kind":"Spatial"`,
  `"type":"numeric"`, `"declaredType":"string"`, `"uniq":true` and a bare-string field are each refused, naming the
  key or value and the accepted ones.
  *Done, with three rulings the design did not spell out:*
  - *`null` on an optional key means absent, as before;*
  - *`kind` is matched in any case and `direction` keeps `ascending`/`descending`, because the response-casing
    asymmetry is out of scope; `type` is exact lower case, because responses write it that way;*
  - *a top-level `isArray` and a per-field `direction`, both second spellings, are refused as unknown keys.*

  *Two older tests reversed: `C4b_TypeSynonyms_Accepted` is now `C4b_TypeSynonyms_Refused_ByName` (037 R4.2 is
  reversed by R3.2). The declaration-space table now refuses `STRING` and `decimal`, and accepts `guid`; its
  committed refusal baseline gains the two refusals.*
- [x] **D2** Callers send the strict declaration: the client's `IndexField`, the Explorer's index form, the sample,
  the load harness, the tests (R9.3). Each change is noted here.
  *Done:*
  - *the client's `IndexField` sends `type` and `isArray` (`IndexFieldType` holds the five names; `DeclaredType`
    left the request);*
  - *the Explorer's two index forms offer the five types, and no longer send a `boxName` key, which the strict
    parser refused;*
  - *the sample uses canonical names. **Its dates stay `string`**: it writes them with `ToString("O")` on dates of
    unspecified kind, with no offset, so `timestamp` would refuse its own writes. The design's suggestion to make
    them `timestamp` is not taken;*
  - *the load harness's `--v2` types (`Int64`, `String`) became the canonical names;*
  - *the tests: `"kind": "Secondary"` (silently `equality` before) became `equality`, capitalised and aliased
    types became canonical, `declaredType` became `type`, the top-level `path` form became `fields`, and the
    corpus fixture sends field objects without `direction`.*

## E — Answers (R4–R8)

- [x] **E1** `_count` with `relation` and the bound (R4; A1). Tests: a count under the bound is `eq`; with the bound
  set to 10 and 25 matches, `{"count":10,"relation":"gte"}`; `countBound` in `_capabilities`.
  *Done: `CountResult(Count, Exact)`; the bound is `QueryOptions.CountBound` (10 000). `_capabilities` publishes
  `countBound` and `shapeSample` **under `query`**, beside the other query limits. Test
  `A1_a_count_that_reaches_its_bound_says_gte_and_stops`: bound 10 over 25 matches.*
- [x] **E2** `_explain` holds only the plan, with `keyRange` (R5; A2). Test: no `index_id`, `kind`, `direction` or
  `estimated_matches`; a range query's `keyRange` holds its bounds.
  *Done: `keyRange` from the translated predicates on the chosen index's leading field (the σ node holds encoded keys, not values).*
- [x] **E3** Observed `_shape` (R6; A3). Tests: an unindexed field appears with its `present` count and types; a field
  that is sometimes `null` shows both types; nested and array paths; `sampleSize` is the number read; an empty
  stow_box answers `sampleSize: 0`.
  *Done: `GetShapeAsync`, a reverse scan of the newest 1 000 documents; at most 1 000 paths, then `truncated`. The old
  test that pinned `cardinality: 2` now asserts the observed counts.*
- [x] **E4** `already_exists` (R7; A4). Tests: a `POST` over an existing id and a `_batch` `insert` item both answer
  `already_exists` with the id named; an `If-Match` mismatch still answers `conflict`.
  *Done, with R7.3 (`duplicate_value`, chosen by the maintainer). Layout and engine gained
  `DocumentExistsException`. `UniqueConstraintViolationException` carries the index and its fields, and the adapter
  publishes the public index name. The kernel tests that pinned `ConcurrencyException` and the old message were
  updated.*
- [x] **E5** The document list with `next` (R8; A5). Test: with exactly `take` documents, no `next`; with one more,
  `next` continues to it.
  *Done; `take` outside 1–1000 is refused, as on `_query`.*
- [x] **E6** The client, the Explorer and the docs read the new answers: `CountResultAsync`, `KeyRange`, `ShapeInfo`,
  `already_exists` (R9.3).
  *Done differently: `CountAsync` itself returns `StowCount(Count, IsExact)` rather than a second
  `CountResultAsync` beside a `long` one, because a bare `long` would let a `gte` count pass as exact. An unknown
  `relation` raises `StowProtocolException`. `ShapeInfo` reads R6's shape; `QueryExplainResult.KeyRange` is the JSON
  sent. The Explorer's DTOs follow; its shape view is 007's.*

## F — Finish

- [x] **F1** Mutation checks of R10.3, each shown failing once; recorded here.
  *Done, each restored afterwards:*
  - *the `string` coercion → `T1` fails;*
  - *the local-time reading → `T2` fails;*
  - *the case-insensitive path match → `T5` fails;*
  - *the `Equality` fallback → `D…kind` fails.*
- [x] **F2** `algebra.md`, `STOW-PROTOCOL.md`, `storage.md`, `client.md`; V76 in `decisions.md` once approved (R9.1,
  R9.2).
  *Done:*
  - *protocol: § 1's table of declared types and the exact-path rule; the endpoint rows; `_capabilities`; the error
    table with `already_exists` and `duplicate_value` (`conflict` is "only that"); § 5.12; and a new § 5.14
    covering the declaration body, `_count`, `_explain`, `_shape` and the document list;*
  - *`algebra.md` § 2: paths and the five types;*
  - *`storage.md`: layout 5;*
  - *`client.md`: counts, plans, shapes, index types and the codes;*
  - *V76 in `decisions.md`.*
- [x] **F3** Whole-solution build and test; counts compared with A0. A load run with `--verify`, 0 wrong answers
  (R10.4). Recorded here.
  *Done 2026-10-25: clean build, 0 errors, 88 warnings (A0: 87). **1 143 tests passing** (A0: 1 117; +18 honesty,
  +7 algebra cases, +1 layout). **Load:** Release `Stow.Server.Local`, fresh directory, `--ramp 10:180 --verify`:
  **3 908 540 operations in 180 s, 21 714 ops/s, p50 0,4 ms, p99 2,5 ms, 0 errors, 0 wrong answers** (2 540 849
  answers checked in flight, 125 252 read-backs, 863 582 documents scanned, 1 731 113 index ids compared).*

## Found, not fixed here

1. **The sample writes dates without an offset** (`ToString("O")` on dates of unspecified kind). They name no instant,
   so it indexes them as `string`. Writing them as instants is a sample change of its own.
2. **`ProjectFields` and `_queryable` still compare paths case-insensitively** internally. Neither is reachable by
   a case-variant path today (B2). Making them ordinal is a cleanup with no behaviour change.
