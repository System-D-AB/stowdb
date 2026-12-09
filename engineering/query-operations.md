# Query operations: translation, planning, keyset paging and the 50 ms surface

*Mechanics of query execution in StowDB. Correctness is defined by [`algebra.md`](algebra.md); the storage layout is
[`storage.md`](storage.md); the wire is [`STOW-PROTOCOL.md`](STOW-PROTOCOL.md).*
*Related decisions: V7, V24, V30, V32, V33, V33.1, V37, V40, V45, V53, V54; C1.*

**Implementation:** `src/Stow.Storage.Crystal/QueryTranslator.cs` (wire query → algebra), `src/Stow.Planning`
(`AlgebraPlanner`: algebra → plan), `src/Stow.Execution` (`QueryExecutor`: plan → documents, over one SystemD.Crystal
snapshot).

---

## 1 · Architecture and closed surface (V30)

A wire query is typed against the stow_box's declared fields, planned over its ready indexes, and walked over one
snapshot. A plan may refuse; it never answers differently from the algebra's reference evaluator (V53).

```
                      +---------------------+
                      |    QueryRequest     |
                      +----------+----------+
                                 |
                    [ Shape in published set? ]
                     /                      \
                  Yes                        No -> Refusal (400 / 422)
                  /
       +----------------------------+
       | Translate (QueryTranslator)|
       | Fields declared and typed? |
       | Sort surface satisfied?    |
       +--------------+-------------+
                      |                \
                      |                 No -> Refusal naming the index remedy
       +--------------v-------------+
       | Plan (AlgebraPlanner)      |
       | Index ranges, ∩ / ∪ by id  |
       +--------------+-------------+
                      |                \
                      |                 No plan -> index_required, the planner's reason as remedy
+---------------------v---------+
| Execute (QueryExecutor)       |
| One SystemD.Crystal snapshot  |
+---------------+---------------+
                |
+---------------v---------------+
| Keyset paging (after id)      |
| Result stream to `take`       |
+-------------------------------+
```

1. **Closed query surface (V30.2):** there is no passthrough of any query language. Queries are accepted only in the
   published shapes (`eq`, `in`, `gt`/`gte`/`lt`/`lte`, `prefix`, `exists`, `contains`, `all`/`any`, `sort`, `take`,
   keyset paging), on fields of the stow_box's ready indexes, or on `id` (`eq`, `in`).
2. **Refusal before execution (V32.2, C1):** a query that cannot be answered within 50 ms through an existing index is
   refused before anything is read, never answered by a scan. Every refusal names the index, and the direction, that
   would answer it. Counting a whole stow_box without a filter is refused for the same reason.
3. **Typing:** a query value is typed by the declared field, exactly as stored values are: numbers become decimals,
   timestamps are parsed and compared in UTC, and a value of the wrong type is refused with a remedy.
4. **Case-insensitive fields:** when `_queryable` publishes `ignoreCase: true` on a field, `eq` / `in` / `prefix` /
   range / `contains` fold the query value with `ToLowerInvariant` and then cut it to 255 UTF-8 bytes, as the stored
   value was. The document body is unchanged.

---

## 2 · Index selection and the sort surface (V32, V33.1)

- **Planning.** `AlgebraPlanner` chooses index ranges and how to combine them: a range scan per predicate,
  intersection and union merged by id, the smaller side driving by SystemD.Crystal's size estimates, and a compound
  index matched as equality prefix then range. Each rule is written beside its equivalence to the algebra.
- **Sort without a filter** needs a single-field index on the sort field, declared in the requested direction. The
  walk follows the index in order and stops at `take`.
- **Sort with a filter** needs the filter to be one `eq` and a **covering compound index** whose first field is the
  filtered field and whose second is the sort field, in the requested direction. The walk is the equality prefix, then
  the sort order, and stops at `take` ($O(\text{take})$). Without one the query is refused as `index_required`, naming
  the compound to declare, e.g. `(status asc, total desc)`.
- **Direction (V33.1):** an index has one direction for all its fields: a compound declared with mixed directions is
  refused (`422 shape_refused`). An ascending index never serves a descending sort, or the reverse: the query is
  refused immediately as `wrong_direction` (`422`), never sorted in memory.
- **Sort by `id`** is always available.

---

## 3 · Keyset paging on the immutable id (V37)

Stateless pagination resumes from a position in the result's order:

1. **The continuation token** is returned only when another matching document follows the page: the plan is asked
   for one row more than `take`, and that row's body is never read. Under id order the token is the last returned
   document's id; under a field sort it is `v1.{sort key}.{id}`, the whole order key. `asOf` and `hasDrift` are
   removed from the wire (V37).
2. **Every id is a UUIDv7** (spec 010), ordered by its big-endian bytes, which is creation order.
3. **No duplicate or skipped rows under id order:** ids are unique and immutable, so concurrent writes cannot move a
   document across the resume position. Each page is read from its own snapshot.

### A page is bounded by bytes as well as by count (V80)

`_query` and the document list build a page the same way, in the engine (`CrystalDatabase`):

- The page stops at `take` documents, or before the document that would take the bytes of its `document` values past
  the server's `Query:MaxPageBytes` (10 MiB by default, published as `maxPageBytes`). The bytes counted are the ones
  written: the projected body under `select`, the stored body otherwise.
- **A page is never empty while a document matches.** The first document is returned whatever its size, so a document
  larger than the bound is sent alone.
- **A page cut by bytes carries the position of its last document,** like any other page. The document that was held
  back is the first of the next page; it is read twice, once to learn its size and once to send it.
- The byte bound never changes which documents a query selects or their order: a page is a non-empty prefix of the
  algebra's answer (`algebra.md` § 3).
- The engine takes the bound as a required argument; no caller reads an unbounded page by leaving it out.

### Documents are written as stored

`PageWriter` writes the reply straight to the response with a `Utf8JsonWriter`. Each document's stored bytes are
written as they are (`WriteRawValue`): no document is parsed, cloned or re-serialized to be sent, and the document
list no longer turns a body into a `string`. The response is flushed every 64 KiB, so a page is not held as one
serialized copy.

- **Nothing is written before the page is complete.** A refused query is thrown by the engine before `PageWriter` is
  called, so it still answers with its status and error body.
- **The stored bytes are not validated again.** A body reaches storage only through the write path, which refuses
  what is not JSON, and a projected body is written by a JSON writer.

Measured on 5,000 documents of 1 KiB read 1,000 at a time (spec 017, Release build, server in the measuring process,
buffered durability, 22 logical processors): the bytes allocated per traversal fell from 75.3 MB to 59.8 MB through
`_query` and from 53.5 MB to 35.7 MB through the document list, both figures including the measuring client's own
reading of the replies. Time per traversal did not change beyond the run-to-run variation of the host.

---

## 4 · Arrays and three-state `exists` (V24, V40, V45, V54)

- **Multikey array membership (`contains`):** an array field writes one index entry per distinct element value, so
  `contains v` is the range of the index at `v`. Arrays are sets: order and multiplicity are invisible, and two
  predicates on an array are each evaluated over the document's set of values, not over one element.
- **`null` arrays and `null` elements are refused at write** (V54): a declared array is `[]` or holds values.
- **Three-state `exists`:** present means a value **or an explicit `null`** for a scalar, `[]` or values for an array;
  only Absent is not present.
  - `exists: true` matches every present document.
  - `exists: false` matches only documents where the field is absent.
  
  Every document has at least one entry in every index of its stow_box (a marker entry when it has no value), so
  both are read as ranges of the index: the Absent marker sorts before Null or Empty, which sort before every value.

---

## 5 · `_queryable` capability document (V7)

`_queryable` publishes the live capabilities of each stow_box, derived from its catalogue:
- `fields`: `id` (`eq`, `in`) and the **leading field of each ready index**, with its type, whether it is an array,
  the operators it supports, its `ignoreCase` and collation, and the aggregates it serves.
- `indexes`: name, kind, direction, uniqueness, fields, and the aggregate prefixes each serves.
- `contains` is published distinctly from scalar equality.
- Indexes still `Building` are excluded until they are `Ready`.

`_explain` returns the plan a query would run (the index, the strategy, whether it is covered, and the planner's
plan text), and is refused exactly as the query would be.
