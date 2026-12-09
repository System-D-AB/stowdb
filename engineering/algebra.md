# The query algebra — what a StowDB query means

> **Authority.** This document defines what every StowDB query returns (V53). A plan, an index or a test is
> correct when it agrees with this document and wrong when it does not; a disagreement is a defect in the code.
>
> It describes the algebra over StowDB's ordered-key layout on SystemD.Crystal ([`storage.md`](storage.md)).

## 1. Relations

Per **stow_box** *b*:

```
D_b ⊆ dom(id) × Body × Rev × Seq × Created × Updated      key: id
I_x ⊆ dom(k₁) × … × dom(kₙ) × dom(id)                      one relation per declared index x of b
```

- **`D_b` is the document relation.** Its only attribute the algebra can restrict is `id`. The body is opaque
  (V10): it is fetched and returned, never searched.
- **Each declared index *x* on paths *k₁ … kₙ* is a relation `I_x`**, a set of tuples. On ordered keys the relation
  *is* the key range `[0x02][index_id][enc(k₁)…enc(kₙ)][enc(id)]` ([`storage.md` § 3](storage.md#3-keys)).
  `index_id` determines exactly one stow_box, so every tuple carries a document address `(b, id)`: its stow_box and its id.
- **The index set is the schema of the algebra.** A field in no declared index is in no relation, so the algebra
  cannot name it (C1, V1). Declaring an index adds a relation; it does not make a slow query fast.
- **With no index, `D_b` alone still answers** `ids`, `after`/`take` and sort by id; because ids are UUIDv7 by
  default (D27), a time range is an id range.
- **A unique index** holds at most one tuple per value of `(k₁ … kₙ)`, and every tuple holds a real value for every
  `kᵢ` (V48).

## 2. From a document to its tuples

For a declared field *f* with path *p*, declared type *T*, `ignoreCase` flag and array flag, the **value of *f* in
document *d*** is exactly one of:

| State | Scalar field | Array field `p` | Array path into elements `p[].q` |
|---|---|---|---|
| **Absent** | `p` missing | `p` missing | `p` missing, `[]`, or no element has `q` |
| **Null** | `p` is `null` | **refused at write** (V54) | **refused at write** (V54) |
| **Empty** | — | `p` is `[]` (present, no elements) | — |
| **Values** | one value of type *T* | the **set** of distinct element values; a `null` element is **refused at write** (V54) | the set of distinct `q` values across elements; a `null` `q` is **refused at write** (V54) |

- **Paths.** A field is named by its path, compared by its exact characters: `name` and `Name` are two fields.
- **Typing.** A value that is not of type *T* is refused when the document is written, by name, and a query value
  that is not of type *T* is refused when the query is read. A stored document therefore always fits its declared
  fields. The declared types and their values (spec 011):
  - `string`: a JSON string, and nothing else; a number or a boolean is never its text.
  - `number`: a JSON number, compared numerically.
  - `boolean`: `true` or `false`.
  - `timestamp`: the instant named by an ISO-8601 text with a date, a time and `Z` or a numeric offset. A text
    without an offset names no instant and is refused; it is never read in a local zone.
  - `guid`: the 16-byte Guid named by any standard UUID spelling; every spelling of one Guid is one value.
- **Strings.** If `ignoreCase`, the value is folded (`ToLowerInvariant`), **then** cut to its first **255 UTF-8
  bytes** without splitting a character. The algebra compares the folded, cut value. Two strings that agree in their
  first 255 bytes are **equal to the algebra**: this is the defined meaning, not an approximation.
- **Arrays are sets** (V40, V45). Order and multiplicity are invisible to the algebra.
- **Tuples.** A scalar field contributes one component. An array field contributes one tuple per value in its set,
  and one marker tuple for Absent or Empty. At most one field of an index may be an array. **Every document has at
  least one tuple in every index of its stow_box**, so `exists false` and sorting can see it.
- **Order of states in the key layout**, ascending: scalar fields **Absent < Null < every value**; array fields
  **Absent < Empty < every value**; then values by type order. Descending reverses it. A declared array is never Null
  (V54), so Empty takes the position Null has for scalars. **Under `sort` the order is different** (§ 3).
- **Order of values** within a type: numbers numerically, booleans `false < true`, timestamps by UTC ticks, Guids by
  their big-endian bytes (their text order, creation order for UUIDv7), and **strings by their UTF-8 bytes** (the
  order the keys sort in; it differs from .NET's UTF-16 ordinal order only around surrogate pairs).

## 3. Operators and their meaning

Each operator is defined on documents through § 2, never through a plan. Whether `where` arrives as a JSON object or
in its text form (V79), the boundary parser produces the same query tree before reaching this algebra.

| Surface | Algebra | A document *d* is in the result when |
|---|---|---|
| `eq v` | σ over `I_x` | the value of *f* is a value equal to *v* (after the fold, for an `ignoreCase` field). Absent, Null and Empty never match |
| `gt` `gte` `lt` `lte` | σ, a range | the value is a value and the comparison holds. Absent, Null and Empty never match |
| `in [v₁…vₙ]` | σ, ⋁ᵢ | `eq vᵢ` holds for some *i* |
| `prefix s` | σ, a range | the value is a **string** that starts with *s*, ordinal, after the fold |
| `exists true` / `false` | σ / ▷ | **present** ⇔ the field is in the document: a value **or an explicit `null`** for a scalar (V24, V40), `[]` or values for an array. Only Absent is not present. `exists false` ⇔ Absent |
| `contains v` | ⋉ | the field is an array and *v* is in its value set |
| `ids [i₁…iₙ]` | σ over `D_b` | `id ∈ {i₁…iₙ}` |
| `all[p₁…pₙ]` | ⋈_id, ∧ | every pᵢ holds |
| `any[p₁…pₙ]` | ⋈_id, ∨ | some pᵢ holds |
| `sort f dir` | τ | order by *f* per the sort ranks below, ascending or descending; **ties are broken by `id` ascending in both directions**. The order is total because `id` breaks every tie |
| `take n` | limit | the first *n* under the order |
| `after t` | σ on position | positions strictly after the continuation position *t* under the same order |
| `select` | π | a projection of the **body** after the algebra has chosen documents |

- **Every query has one shape:** `π_body( D_b ⋈_id σ_p( I_x … ) )`. `D_b` is joined only on `id`.
- **One join predicate**: equality on `id`, only between relations of the same stow_box. A merge of two id-ordered
  streams is linear, and it needs its inputs id-ordered. That precondition is part of the definition, not a hint.
- **Default order** with no `sort`: by `id` ascending (the protocol's `ORDER BY id`).
- **`eq` on an array field means `contains`**, as StowDB has always answered it.
- **Strings in predicates are folded and cut like stored values**: an `ignoreCase` field folds the query value, and
  the query value is cut to 255 UTF-8 bytes before comparing, so `eq` and `prefix` agree with § 2.
- **Sort ranks.** Under `sort`, **Absent and Null are one rank, "no value", before every value**, and ties within it
  are broken by `id` ascending like every other tie. Ordering is a product promise, not a layout fact: the key layout
  keeps Absent and Null apart (§ 2) because `exists` must tell them apart, and the executor merges them under sort.
  Selection is unchanged: only Absent is not present, and no value predicate matches either.
- **The continuation position** encodes the whole order key: `id` for id order, and (*f*'s rank and value, `id`)
  for a sort by field. A token carrying only `id` under a field sort does not identify a position.
- **A page is a non-empty prefix of `take n`.** The server bounds a page by bytes as well as by *n* (V80), so a page
  may hold fewer than *n* documents while more match. It always holds at least one when one matches, and its
  continuation position is that of its last document. The byte bound is not part of a query's meaning: it never
  changes which documents are selected or their order, only where one page ends and the next begins.

### Decisions recorded on 2026-10-07

- **`exists` on a scalar `null`.** An explicit `null` is in the document, so it is present, alone or inside
  `all`/`any`. The HTTP conformance oracle answers the same way.
- **Sort ranks of missing and `null`**: one rank, as above. The HTTP conformance matrix holds the server to this
  order.
- **Ties under sort**: by `id` ascending in both directions. A descending index keeps its id component ascending.

## 4. What is outside the algebra

| Absent | Meaning |
|---|---|
| **¬** negation | parsed only to refuse it |
| **γ** beyond § 7 | `sum`, `avg`, per-group aggregates of a second field, grouping by more than one field, `having`, top-*n* by count. § 7 defines the γ that exists; everything else is outside until defined there first (V43, V53) |
| **⋈ across stow_boxes** | no cross-stow_box joins (V14) |
| fields in no index | not nameable: the query is **ill-typed** |

## 5. Refusal has two kinds, and neither changes meaning

1. **Ill-typed**: the query names a field in no relation, or an operator its relation does not support (`contains`
   on a scalar, a range on an array, `prefix` on a non-string). It has **no meaning**, and it is refused by name with
   the index that would give it one.
2. **No plan**: the query is well-typed and has a meaning under § 3, but the planner has no plan that meets the
   surface's rules (for example a filter plus sort without a compound index). It is refused by name with the index
   that would make it plannable.

**A plan may refuse. It may never answer differently from § 3.**

## 6. How correctness is established

- **The reference evaluator** (`Stow.Algebra.Reference`) is § 2 and § 3 in code. It reads documents and the
  declared fields and answers any well-typed query by evaluating the definition directly: no index, no key, no plan,
  no statistics. **It references only the algebra's vocabulary** (`Stow.Algebra`), never the extractor, planner or
  executor, or it would agree with their bugs by construction. `Stow.Architecture.Tests` enforces this.
- **Every plan equals the evaluator**: the same documents, in the same order, page for page
  (`Stow.Execution.Tests` — `AlgebraConformanceTests`).
- **Every byte-bounded page is a non-empty prefix of the evaluator's answer from the same position, and the pages
  together are the evaluator's answer** (`Stow.Server.IntegrationTests` — `PagesEqualTheAlgebraTests`). The evaluator
  takes no byte bound: it would have to know the written length of a body, which is not the algebra's business.
- **The extractor equals § 2**: for every document and declared field, the tuples written match the states and
  values the evaluator derives.
- **Each planner rule is an equivalence** to § 3 (index scan, intersect, union, drive-from-smaller, sort elision),
  written beside the rule in `AlgebraPlanner`.
- **Aggregates are checked the same way**: the evaluator answers every aggregate of § 7 from the documents, and every
  aggregate plan must equal it, group for group, in the same order.

## 7. Aggregation — γ

> Computed when the query runs, from the index relations, never maintained (V43).
> Defined here before it is planned (V53).

### 7.1 Shape

An aggregate is evaluated over the documents a well-typed predicate selects:

```
S = σ_p(D_b)          (every document of the stow_box when there is no predicate)
γ_op,f(S)             op ∈ { groupBy, distinct, min, max },  f a declared field of b
```

`p` is any predicate § 3 defines; `f` is the **aggregate field**. A field in no index is in no relation, so an
aggregate naming it is **ill-typed** (§ 5). `count` without grouping is `|S|`, the existing `_count`.

### 7.2 The values of *f* in a document

From § 2, for a document *d*:

| State of *f* in *d* | `vals(d)` |
|---|---|
| Values, scalar | `{v}` |
| Values, array (or `p[].q`) | its set of distinct values |
| Absent, Null, Empty | `∅`: *d* has **no value** for *f* |

`vals` uses the algebra's values: strings folded for an `ignoreCase` field, then cut to 255 UTF-8 bytes; numbers
compared numerically, so `1` and `1.0` are one value.

### 7.3 Operators

| Surface | Algebra | Result |
|---|---|---|
| `groupBy f` | γ_f; count | one group per key *k* in `⋃_{d∈S} vals(d)`, with **`count(k) = |{ d ∈ S : k ∈ vals(d) }|`**; and one group with key **`null`** counting `|{ d ∈ S : vals(d) = ∅ }|`, present only when that count is above zero |
| `distinct f` | π_f, δ | the keys of `groupBy f`, in the same order, `null` included under the same rule |
| `min f` | γ_min | the least value of `⋃_{d∈S} vals(d)` under § 2's order; **`null`** when that union is empty |
| `max f` | γ_max | the greatest value of the same union; **`null`** when it is empty |

- **A document counts once per key.** Arrays are sets (V40, V45): `tags: ["a","b","a"]` counts once in `a` and once
  in `b`. For a scalar field the counts sum to `|S|`; for an array field they sum to at least the number of documents
  with a value.
- **Missing and `null` are one group, `null`**, as they are one rank under `sort` (§ 3). An array's `[]` joins it:
  it has no element value to be grouped under. `exists` still tells the three apart; γ does not.
- **Keys are the algebra's values, not the body's text.** For an `ignoreCase` field, `"Paid"` and `"paid"` are one
  group, reported as `"paid"`. Two strings that agree in their first 255 UTF-8 bytes are one group, reported as that
  cut value. `min` and `max` report values the same way.
- **Order**: groups and distinct values are in ascending key order under § 2, with `null` first. The order is total,
  so the result is deterministic.
- **One snapshot**: an aggregate reads one consistent view of the stow_box (V47). It never mixes two states of a document.

### 7.4 Refusals

- **Ill-typed** (§ 5): `f` or a field of `p` is in no relation; `min`/`max` on a `boolean` field is well-typed
  (`false < true`) and is not refused.
- **No plan** (§ 5): the aggregate is defined, but no single relation serves both `p` and `f` (for example
  `groupBy status` filtered by `country` without an index on `(country, status)`, or `groupBy tags` filtered by
  `tags contains "a"`, whose selected documents have other elements that are grouped too). Refused by name with the
  index that would serve it.
- **Too broad** (V32): the aggregate would read more than the engine can answer within the 50 ms promise. Refused
  as `broad_aggregate` with the filter or index that would narrow it.

**An aggregate is never answered approximately, partially or from a sample.** It is answered exactly or refused.

