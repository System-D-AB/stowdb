# 011 — Design

> Requirements: [`requirements.md`](requirements.md). The changes are on the server (`Stow.Engine`, `Stow.Layout`,
> `Stow.Storage.Crystal`, `Stow.Server`), in the reference evaluator (`Stow.Algebra.Reference`), and in every caller
> that declares an index or reads `_count`, `_explain` or `_shape`. Crystal is not touched.

## 1. Approach

**Test first, then one rule in one place.** Each defect T1–T5, D1–D3, A1–A5 becomes a test against `StowLocal`, shown
failing before its fix (R10.1). Type and path rules land in the shared code that the write path, the query path and
the reference evaluator already call, so each rule is written once and the three cannot drift:

| Rule | Written once in | Called by |
|---|---|---|
| A JSON value as a declared type (R2.1–R2.5) | `Stow.Layout/Values/TypedJson.cs` (new) | `DocumentExtractor.Value` (write), `QueryTranslator.Value` (query), `ReferenceEvaluator` (algebra) |
| A timestamp's text (R2.4) | `TypedJson.TryParseInstant` | the same three |
| A path's equality (R1) | `string.Equals(a, b, StringComparison.Ordinal)` at each site; `FieldPaths.Same` names it | translator, projection, `_queryable`, declaration rules |

## 2. Paths (R1)

Every case-insensitive comparison of a **field path** becomes ordinal:

- `QueryTranslator`: `Field(path)`, the readiness check for a filter field, index selection for a filter and for a
  sort (`OrdinalIgnoreCase` at lines 96, 223, 247–251, 278 today).
- `CrystalDatabase.ProjectFields` (R1.4) and the `_queryable` field dictionary (R1.5).
- `IndexDeclarationRules`' duplicate-path set (R1.3).

`IsId` keeps one spelling, `id`, as 010 made it on write (`DocumentIdentity` already refuses `Id` and `ID`).

The refusal for a path declared only in another case (R1.2) reuses `UnindexedQueryException`. Before throwing,
`Field` looks for an ordinal-ignore-case match among the ready paths and, when it finds one, names it in the remedy.
That lookup is the **only** remaining case-insensitive comparison of paths, and it only shapes a message.

**Algebra.** § 2 already names a field by its path. A sentence makes it explicit: a path is compared by its exact
characters, so `p` and `P` are two fields.

## 3. Values (R2)

### `TypedJson`

```csharp
internal static class TypedJson
{
    // A value of a declared type, or null with the reason it is not one. Strings are not folded or cut here.
    public static bool TryRead(JsonElement element, FieldType type, out TypedValue value, out string expected);
    public static bool TryParseInstant(string text, out DateTime utc);
    public static bool TryParseGuid(string text, out Guid guid);
}
```

- **`string`**: `JsonValueKind.String` only. The `GetRawText()` fallback in `DocumentExtractor` and the
  `NumberValue`/`BoolValue` arms in `QueryTranslator.Value` are deleted (T1).
- **`timestamp`**: `DateTimeOffset.TryParseExact` against the ISO-8601 forms with an offset designator:
  `yyyy-MM-ddTHH:mm:ss[.F…]Z` and `…zzz`, invariant culture, `DateTimeStyles.None`. The result is
  `UtcDateTime`. `DateTime.TryParse(…, RoundtripKind)` and `ToUniversalTime()` are deleted from the extractor, the
  translator and the reference evaluator (T2). A text without an offset never reaches a conversion.
- **`guid`**: `Guid.TryParse` (all standard spellings). `IndexFieldTypes` gains `Guid = "guid"`, mapped to the
  existing `FieldType.Guid`; the layout's encoder already writes a Guid as its big-endian bytes (T3).
  `QueryTranslator.Value` gains the `FieldType.Guid` arm, producing `AlgebraValue.Guid`, which the algebra already
  has.
- **`id` in a query** (R2.6, T4): `IdValue` parses with `DocumentId.Parse`, the parser the write path uses, and
  compares the canonical id. A value that is not a UUIDv7 is refused with `DocumentId.Remedy`.

### Responses

`AggregateJson` writes a `Guid` key as `ToString("N")`, the form `id` takes (R2.5). Timestamps stay
`yyyy-MM-ddTHH:mm:ss.fffffffZ`, as § 5.13 already states.

### Stored data

A store written before this spec may hold index entries this spec would refuse (a `string` entry made from `5`, a
timestamp read in a local zone). There is no migration (V12, V71): `CatalogStore.LayoutVersion` rises from 4 to 5,
and a store written by an earlier build is refused by name, as V12's addendum already does. `storage.md` records the
version.

## 4. Declarations (R3)

`AdminEndpoints.CreateIndex` reads its body through a new `IndexDeclarationParser` in `Stow.Server/Protocol`, beside
`QueryParser`, with the same discipline:

| Key | Where | Rule |
|---|---|---|
| `name` | top | required string |
| `kind` | top | one of the protocol's kinds, lower case, else `400 invalid_parameter` naming them (D1); missing is `equality` |
| `direction` | top | `asc` or `desc`, as today |
| `unique` | top | boolean |
| `ignoreCase` | top, field | boolean |
| `fields` | top | required, a non-empty array of **objects** (R3.4) |
| `path` | field | required string |
| `type` | field | `string`, `number`, `boolean`, `timestamp`, `guid`, else refused naming them (D2); missing is `string` |
| `isArray` | field | boolean |
| `collation` | field | `BINARY` or `FOLD_INVARIANT`, as today |

Any other key, at the top or in a field, is refused with the closest valid key by edit distance (D3), reusing
`QueryParser.FindSuggestion`. `IndexFieldTypes.TryNormalize` loses its alias table and becomes an exact lookup of the
five names. `"array"` as a type, `declaredType` on a request, a bare-string field and the top-level `path` form are
gone. Responses are unchanged: `IndexWire` keeps writing `declaredType`.

## 5. Counts (R4)

`IStowDatabase.CountAsync` returns `CountResult(long Count, bool Exact)` and takes the bound:

```csharp
Task<CountResult> CountAsync(string box, Query query, long bound, CancellationToken ct = default);
```

`CrystalDatabase.CountAsync` stops enumerating the executor when `count == bound` and returns
`Exact: false`. The executor is a lazy `IAsyncEnumerable`, so stopping stops reading (R4.3). The endpoint writes
`{"count": n, "relation": "eq" | "gte"}`. `QueryOptions.CountBound` (`Stow:Query:CountBound`) carries the bound, and
`CapabilitiesResponse` publishes it as `countBound` (R4.2).

## 6. `_explain` (R5)

The endpoint writes only what `QueryExplainResult` holds:

```json
{ "index": "by_total", "strategy": "Range", "covered": false,
  "keyRange": { "field": "total", "gte": 3, "lt": 9 },
  "plan": "σ[by_total: total ∈ [3, 9)] → fetch" }
```

`index_id`, `kind`, `direction` and `estimated_matches` are deleted (R5.2). `QueryExplainResult` gains
`KeyRange`, filled from the leading `SigmaNode`'s bounds when the core is a σ over one index, written in the
protocol's value forms; it is absent otherwise (R5.3). The lookup of the matched index by name, which existed only to
publish `index_id`, is deleted.

## 7. `_shape` (R6)

`IStowDatabase.GetShapeAsync(string box, int sample, CancellationToken)` is new; `_shape` stops calling
`GetQueryableAsync`.

- **The sample**: a reverse scan of the stow_box's document range (`store.ScanAsync(range, forward: false)`), the
  newest *S* documents by UUIDv7 id. It reads bodies as `ScanDocumentsAsync` does, through `DocumentCodec`.
- **The walk**: each body is walked with `Utf8JsonReader`. A nested object contributes dotted paths (`address.city`);
  an array contributes `path[]` for its elements, and its object elements contribute `path[].q`. Each path counts
  the documents holding it (`present`) and the JSON types seen (`types: {"string": 812, "null": 3}`). A document
  counts once per path, whatever the array length.
- **Indexed paths**: the ready index fields of the stow_box are joined in by exact path, adding `indexed: true` and
  `declaredType` (R6.3).
- **Bounds**: at most *S* documents read (`QueryOptions.ShapeSample`, `Stow:Query:ShapeSample`, published as
  `shapeSample`), and at most 1 000 distinct paths reported; past that, `truncated: true` says so rather than
  dropping paths silently.

```json
{ "box": "orders", "sampleSize": 1000, "truncated": false,
  "fields": {
    "status":       { "present": 1000, "types": { "string": 1000 }, "indexed": true, "declaredType": "string" },
    "note":         { "present": 214,  "types": { "string": 201, "null": 13 } },
    "lines[].sku":  { "present": 998,  "types": { "string": 998 } } } }
```

## 8. Refusals (R7)

`Stow.Engine` gains `DocumentExistsException(string box, string id)`. `DocumentWriter` throws it for
`MustNotExist` over an existing document, in place of `ConcurrencyException`. `StowErrorMiddleware.Map` maps it to
`409 already_exists` with the message *"Document '{id}' already exists in '{box}'."* and the remedy *"Use PUT to
replace it, or insert with another id."* `StowErrorCodes.AlreadyExists` is added. Because 009 routes a batch item's
failure through the same map, a `_batch` `insert` item reports `already_exists` with no further change (R7.2).

## 9. The document list (R8)

`ListDocuments` asks `ScanDocumentsAsync` for `take + 1`. When it gets more than `take`, it returns `take` documents
and `next`, the last returned id; otherwise no `next`. `hasMore` is deleted. `after` is already strict (the scan
starts after the given id's key).

## 10. Callers (R9.3)

| Caller | Change |
|---|---|
| `Stow.Client` | `IndexField` sends `type` only, lower case, from the CLR type (`string`, `number`, `boolean`, `timestamp`, `guid`); `DeclaredType` leaves the request record. `CountAsync` keeps returning `long`; a new `CountResultAsync` returns `StowCount(Count, IsExact)`. `QueryExplainResult` gains `KeyRange`. `ShapeInfo` reads R6's shape. `WireEnum` and the docs learn `already_exists` |
| `Stow.Explorer` | its index form sends the five types in lower case; the shape view reads `present` and `types`; counts show "≥" for `gte` |
| `samples/Stow.Data.Sample` | `DeclareIndexAsync` sends object fields and canonical types (it sends `"String"` and indexes `createdAt` as a string today; it becomes `timestamp`) |
| `tests/Stow.LoadHarness` | its index declarations, if they use an alias |
| tests | every index declaration through raw HTTP or the client; expectations on `_count`, `_explain`, `_shape`; the conformance test that expects `conflict` for an existing insert (009's `F5`) expects `already_exists` |

## 11. Documents

- **`engineering/algebra.md` § 2**: paths are exact; the value of `string` (a JSON string only), `timestamp` (an
  instant from an ISO-8601 text with an offset), `guid` (16 bytes, any spelling); § 1 lists the five declared types.
- **`engineering/STOW-PROTOCOL.md`**: § 1's value table gains `guid` and states that a `string` field takes strings
  only; the index declaration body becomes a strict table (§ 4 above); `_count`, `_explain` and `_shape` responses are
  documented; `already_exists` joins § 3; the document list documents `next`; `_capabilities` lists `countBound` and
  `shapeSample`.
- **`engineering/storage.md`**: layout version 5.
- **`engineering/client.md`**: counts, `already_exists`, index types.
- **`product/decisions.md`**: V76, once approved.

## 12. What this design deliberately does not do

- It does not estimate entries for `_explain` or keep statistics.
- It does not coerce a "close enough" value to save a write. A refusal names the field and the expected type; the
  caller fixes the value.
- It does not migrate or rewrite stored data, and it does not read a store written before layout version 5.
- It does not change index enum casing on responses, or which index kinds exist.
- It does not sample `_shape` at random. The newest documents are the ones an application is writing now, and a
  reverse scan reads them without a full pass.

## 13. Risks

- **Strictness breaks callers.** Every caller in this repository that declares an index with an alias or a bare
  string field changes in the same task as the parser (R9.3). An application outside the repository gets a
  `400` that names the key or the type and the accepted ones. That is the point of V71 and V76.
- **The algebra conformance suite may hold cases built on coercion** (a number against a `string` field). They
  change with R2, because the algebra changes with it. A case that changes is listed in `tasks.md`.
- **Reverse scans** must be supported by the snapshot read path used for documents. `ScanAsync` takes `forward`
  today; if the document store path does not pass it through, `GetShapeAsync` adds it there, not in Crystal.
