# 011 — Typed values and honest answers

> **Status:** implemented 2026-10-25 (approved 2026-10-25, all tasks chosen; open questions answered below; see `tasks.md` for what was done differently). **Decides from:** V10 (indexed fields are typed and enforced; the payload is
> observed), V24 (`null` is a value), V25 (every count states its honesty), V32 (the published surface answers fast),
> V53 (correctness is the algebra's), V71 (no legacy, no synonyms), V74 (the id is a UUIDv7 named `id`). **Proposes:**
> V76 (§ *Decisions*). **Depends on:** 009 and 010, which found these defects and left them to the server. **Changes:**
> `engineering/algebra.md` § 2, `engineering/STOW-PROTOCOL.md`.

## Introduction

Specs 009 and 010 made the .NET client say exactly what the server says. That exposed the places where **what the
server says is not true**. Each one below was reproduced against `StowLocal` while 009 and 010 were built, or read
in the code that answers it.

**A value is not always what its declared type says.** V10 promises that indexed fields are typed and enforced. The
write path and the query path both coerce instead:

| # | Defect | Where | Consequence |
|---|---|---|---|
| T1 | A `string` field stores a number's or a boolean's raw text | `DocumentExtractor.Value`, `QueryTranslator.Value` | `5` and `"5"` are one value; `true` and `"true"` are one value. A unique index on a `string` field refuses `"5"` after `5` |
| T2 | A `timestamp` without an offset is read in the server's time zone | `DateTime.TryParse(…, RoundtripKind)` then `ToUniversalTime()`, in the extractor, the translator and the reference evaluator | `"2026-10-24T10:00:00"` is a different instant on two servers in two zones. The protocol already says such a time *names no instant* (§ 1) and the server stores it anyway. Any text `TryParse` accepts (`"10/24/2026"`) is a timestamp |
| T3 | `guid` is accepted as a declared type and quietly becomes `string` | `IndexFieldTypes.TryNormalize` | The same Guid written with and without hyphens, or in upper case, is two values. Sorting is by text, not by the Guid's bytes as the algebra defines (§ 2) |
| T4 | An `id` in a query is compared as text | `QueryTranslator.IdValue` | `where id eq "0192…-…"` (hyphenated) finds nothing, although the server accepts that spelling everywhere else and stores the 32-hex form (D27.1) |
| T5 | Query field paths are matched case-insensitively; documents are indexed by exact path | `QueryTranslator.Field`, index selection, sort selection, `ProjectFields`, the `_queryable` field table, the index declaration's duplicate check | A query for `UserName` is answered from the index on `userName`. Two fields that differ only in case are confused, and the plan disagrees with the algebra, which names a field by its path |

**A declaration is not refused when it is wrong.** V71 allows no synonyms, and V12 requires that an unknown value is
refused by name:

| # | Defect | Consequence |
|---|---|---|
| D1 | An unknown index `kind` becomes `Equality` (`Enum.TryParse(…) ? k : IndexKind.Equality`) | `"kind":"Spatial"` creates an equality index with `201` |
| D2 | Eleven aliases for four types (`numeric`, `int`, `int64`, `decimal`, `datetime`, `bool`, `array`…) and two names for one key (`type` and `declaredType`) | One declaration has many spellings; a misspelt one that happens to be an alias is never caught |
| D3 | Unknown keys in an index declaration are ignored | `"uniq": true` creates a non-unique index with `201` |

**An answer is not always what the server knows.** V25 requires every count to state its honesty, and V10 requires
`_shape` to be observed. Today:

| # | Defect | Consequence |
|---|---|---|
| A1 | `_count` returns `{"count": n}` with no relation, and counts without a bound | A caller cannot tell an exact count from a partial one, and a broad count runs as long as the match is large (V32) |
| A2 | `_explain` invents fields: `estimated_matches` is the constant `2`, `kind` is always `"RangeScan"`, `direction` always `"Forward"`, and `index_id` (physical layout) falls back to `1` | An operator reads made-up numbers as the plan. `index_id` is physical layout, which the protocol says never reaches the wire |
| A3 | `_shape` is not observed: it lists only the indexed fields, each with `cardinality: 2` and `nullable: true` | The one view of the free payload (V10) shows nothing of it, and what it shows is constant |
| A4 | An insert over an existing id answers `409 conflict` with "The document changed since the revision you supplied." | `conflict` means an `If-Match` mismatch (§ 3). The message and remedy describe a different failure; a caller retrying with a revision gets nowhere |
| A5 | `GET …/documents` answers `hasMore = count >= take` and no continuation | `hasMore` is true when exactly `take` documents remain and none follow; the caller has no token to continue with |

This spec makes every typed value mean its type on write, on query, and in the reference evaluator alike. Every
declaration is one spelling or a refusal, and every answer holds only what the server knows.

## Requirements

### R1 — A field is named by its exact path

- **R1.1** A query's `where` field, its `sort` field, its `select` paths and an aggregate's field match a declared
  index path **exactly**, by ordinal comparison. `UserName` does not name `userName`.
- **R1.2** A query naming a path that is declared only in another case is refused `422 index_required`. The `remedy`
  names the declared path ("an index exists on `userName`; field names are exact").
- **R1.3** An index may declare `userName` and `UserName`: they are two fields. The duplicate-path check within one
  index compares exactly.
- **R1.4** `select` projects the properties whose names equal the requested paths exactly.
- **R1.5** `_queryable` lists one entry per exact path.

### R2 — A typed value is exactly its type

These rules hold alike for a value written to an indexed field, a query value compared with one, and the reference
evaluator (V53). A value that breaks them is refused by name: `400 invalid_parameter` with `field` naming the path,
as type mismatches are today.

- **R2.1 `string`.** Only a JSON string. A number, a boolean, an object or an array is refused. `5` is never
  `"5"`.
- **R2.2 `number`.** Only a JSON number, as today. A string holding digits is refused.
- **R2.3 `boolean`.** Only `true` or `false`, as today.
- **R2.4 `timestamp`.** Only a JSON string in ISO-8601 form with a date, a time and a `Z` or a numeric offset
  (`2026-10-24T10:00:00Z`, `2026-10-24T12:00:00+02:00`; fractional seconds allowed). A time with no offset, a
  date alone, or any other format is refused. The value is the instant; two spellings of one instant are one value.
- **R2.5 `guid`.** A new declared type. Only a JSON string in a standard UUID spelling (32 hex, hyphenated, braced;
  any letter case). The value is the 16-byte Guid: every spelling of one Guid is one value, and values order by
  their big-endian bytes (algebra § 2). Responses that return an indexed Guid (aggregate keys, `distinct`) write it
  as 32 lowercase hex, as `id` is written (D27.1).
- **R2.6 `id` in a query.** A query value for `id` (in `where`, in `ids`) is a UUIDv7 in any standard spelling and is
  compared as the id it names. Any other value is refused, as the id is refused on write (V74).
- **R2.7** An `ignoreCase` field folds and cuts as today; the fold applies after R2.1 accepts the value.

### R3 — A declaration is one spelling, or a refusal

- **R3.1** An index declaration's `kind` is one of the kinds the protocol lists. Any other value is refused
  `400 invalid_parameter`, `field: "kind"`, naming the accepted kinds. A missing `kind` is `equality`.
- **R3.2** A field's type is declared under one key, `type`, as one of `string`, `number`, `boolean`, `timestamp`,
  `guid`. Aliases (`numeric`, `int`, `int32`, `int64`, `decimal`, `double`, `float`, `datetime`, `datetimeoffset`,
  `bool`, `array`) and the request key `declaredType` are removed. An array is declared with `isArray: true`. Any
  other type is refused, naming the accepted types. Responses keep `declaredType`, as § *Index shapes* defines.
- **R3.3** An index declaration with a key the protocol does not define, at the top or in a field, is refused
  `400 invalid_parameter`, naming the key and the closest valid one, as the query parser already does.
- **R3.4** The shorthands that are a second spelling of one declaration (a field given as a bare string; a top-level
  `path` and `type` in place of `fields`) are removed (open question 2).

### R4 — Counts state their honesty

- **R4.1** `_count` answers `{"count": n, "relation": "eq"}` when counting finished, and `{"count": B,
  "relation": "gte"}` when it stopped at the bound *B* (V25).
- **R4.2** *B* is a server setting, `Stow:Query:CountBound`, published in `_capabilities` as `countBound`
  (open question 1 for its default).
- **R4.3** A count that reaches the bound stops reading: it costs at most *B* index entries past the plan's start.

### R5 — `_explain` holds only the plan

- **R5.1** `_explain` answers the index that answers the query (or `id`), the plan's strategy, whether it is covered,
  and the plan text, which it does today.
- **R5.2** `_explain` holds no field whose value is a constant or a fallback. `estimated_matches`, `kind`,
  `direction` and `index_id` are removed. `index_id` is physical layout and never returns.
- **R5.3** The key range of the leading scan is included when the plan has one (V25), as the bounds the planner
  holds, in the protocol's value forms.
- **R5.4** An estimate of entries is not published until the server can estimate (out of scope); it is never
  invented.

### R6 — `_shape` is observed

- **R6.1** `_shape` reads a sample of the stow_box's documents: the newest *S* in id order (UUIDv7 ids are
  creation order). It reports `sampleSize`, the number of documents it read.
- **R6.2** For each field path observed in the sample (nested objects as dotted paths; array elements as `path[]`),
  `_shape` reports the JSON types seen and their counts (`string`, `number`, `boolean`, `null`, `object`, `array`),
  and `present`, the number of sampled documents holding the path.
- **R6.3** A path that is the path of a declared index field carries `indexed: true` and its declared type.
- **R6.4** Nothing in `_shape` is a constant. An empty stow_box answers `sampleSize: 0` and no fields.
- **R6.5** *S* is a server setting, `Stow:Query:ShapeSample`, published in `_capabilities` as `shapeSample`. Reading
  the sample costs at most *S* document reads.

### R7 — Each refusal says what happened

- **R7.1** An insert (`POST …/documents`, a `_batch` `insert`) whose id exists is refused `409 already_exists`, a new
  code. The message names the id and the stow_box; the remedy is `PUT` to replace it or a new id to insert another.
  `conflict` keeps its single meaning, an `If-Match` mismatch.
- **R7.2** A `_batch` `insert` item reports `already_exists` the same way (009 R6.2: a batch item carries the code the
  single request would).
- **R7.3** A write that would give a unique index a value another document holds is refused `409 duplicate_value`, a
  new code. The message names the index and the field; the document already holding the value is not named (it may
  be one the caller cannot read). `conflict` is then used only for an `If-Match` mismatch.

### R8 — The document list pages honestly

- **R8.1** `GET …/documents?take=n` answers up to *n* documents and `next`, the token for the following page,
  present **only** when at least one more document follows. `hasMore` is removed.
- **R8.2** `after` (or `next` passed back) continues strictly after the last document of the previous page.

### R9 — The documents and the clients follow

- **R9.1** `engineering/algebra.md` § 2 states R1 (paths are exact), R2.1, R2.4 and R2.5 (the value of each type);
  the reference evaluator implements them.
- **R9.2** `engineering/STOW-PROTOCOL.md` documents R2 (value forms), R3 (the declaration body, strict), R4 (`_count`),
  R5 (`_explain`), R6 (`_shape`), R7 (`already_exists`) and R8 (the document list).
- **R9.3** The .NET client, the Explorer, the sample, the load harness and every test send the strict declaration
  (R3), read `relation` on counts and the new `_explain` and `_shape` shapes, and map `already_exists`.

### R10 — Verification

- **R10.1** Each defect T1–T5, D1–D3, A1–A5 becomes a test that fails against today's server, recorded beside its
  task before its fix.
- **R10.2** The algebra conformance suite gains cases for R1 and R2 (a case-only path difference; `5` against a
  `string` field; a timestamp in two offsets; a Guid in three spellings), and plan and reference agree on every case.
- **R10.3** Mutation checks: restoring the `string` coercion, the local-time reading, the case-insensitive path match
  and the `Equality` fallback each fail a test.
- **R10.4** The verified load run (`--verify`) passes with 0 wrong answers after the change.

## Decisions

**V76 (proposed) — A declared type is a promise the server keeps.** An indexed value is exactly its declared type,
on write, on query and in the algebra: no coercion between types, no time-zone guessing, and a Guid is a Guid. A
field is named by its exact path. A declaration has one spelling; anything else is refused by name. An answer holds
what the server knows and nothing it does not: no constant, no fallback, no invented estimate.

## Out of scope

- **Estimates in `_explain`** (V25's "estimated entries"). They need statistics the server does not keep.
- **`tookMicros` and `answeredBy` on every response** (the rest of V25). A separate change to every endpoint.
- **The casing asymmetry of index enums** (responses `Equality`, requests `equality`). The protocol keeps it
  deliberately until its own decision (§ *Index shapes*). R3 removes aliases; it does not change case rules.
- **Rationalising the index kinds** (`Unique` as a kind beside `unique: true`; `Compound` and `Multikey`, which
  follow from the fields). R3.1 refuses unknown kinds; which kinds should exist is a separate question. (R7.3's
  code for a unique duplicate is decided here, per open question 4.)
- **A strict mode for the payload** (V10: designable, not built).
- **Values already stored by a build before this spec.** There is no migration (V12, V71). A store written before
  this spec may hold a `string` index entry made from a number. The store format version rises, so such a store is
  refused by name, as V12's addendum does.

## Open questions

**Answered by the maintainer, 2026-10-25:** (1) count bound **10 000**, shape sample **1 000**; (2) the shorthands are
**removed**; (3) **`already_exists`** is added; (4) the unique duplicate **changes now**, to `duplicate_value` (R7.3).

1. **The count bound's default.** Recommended: 100 000. A count to 100 000 over index entries is well inside V32's
   fast surface on this host, and a count past it is reported as `gte` rather than run long. The shape sample
   default, recommended: 1 000 documents.
2. **Remove the declaration shorthands (R3.4)?** Recommended: yes. A field as a bare string and a top-level `path`
   are second spellings of the object form, which V71 does not keep; every caller in this repository is changed in
   this spec.
3. **`already_exists` as a new code (R7.1)?** Recommended: yes. The alternative, keeping `conflict` with a corrected
   message, leaves one code with two meanings. A caller branches on codes, not messages.
4. **The duplicate value of a unique index** also answers `409 conflict` today. Recommended: leave it here and
   decide it with the kinds question, so the codes change once.
