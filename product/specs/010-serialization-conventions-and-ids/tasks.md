# 010 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Approved 2026-10-24 with all
> tasks chosen; implemented 2026-10-25. Nothing is committed: committing waits for the maintainer's go-ahead.

**Failing first, honestly stated (R8.1).** The tests here were written alongside the code rather than one by one
before it. The evidence that each case failed before 010 is the probe of 2026-10-24, run against the pre-010 client
and server and recorded in the requirements' introduction (N1–N4, N8). It was rerun with the new client at F3. In
addition, each guard of R8.3 was shown failing with the code broken on purpose (F1).

## A — Groundwork

- [x] **A0** Baseline.
  *Done: build clean (0 errors, 85 warnings); **1 051 tests pass**: Algebra 1, Planning 43, Layout 83,
  Architecture 31, Analyzers 6, Server 186, HTTP conformance 86, Index conformance 39, Client 29, Kernel 58,
  Integration 242, Execution 247.*
- [x] **A1** Decisions (R7).
  *Done:*
  - ***V74** (the id is a UUIDv7, carried as a string named `id`; a type may have no id property).*
  - ***V75** (the .NET client owns serialization; names and enums are conventions; the fixed rules).*
  - *Dated addenda to D27, V12, V24 and V37.*

  *Recorded as decisions, not proposals, because the spec was approved first.*

## B — The client's serializer and names

- [x] **B1** `StowSerializer`, `UtcDateTimeConverter`, `StowSerializationException`;
  `StowClientOptions.JsonSerializerOptions` removed, `Converters` added (R4.1, R4.5, R4.6).
  - **Done differently: documents and envelopes are separated.** Documents use the convention-driven serializer. The
    client's own protocol envelopes keep a fixed wire serializer, so a naming convention never renames a protocol
    field. Documents travel inside envelopes as pre-serialised JSON, and query results come back as raw JSON for the
    document serializer to read.
  - **`DateTime.MinValue` and `MaxValue`** are written as UTC sentinels, not refused as `Unspecified`. Otherwise every
    unset `DateTime` property would fail to save.
  - **`TimeOnly`** is written `HH:mm:ss`, with the fraction only when non-zero (the `System.Text.Json` form). R4.5
    wrote `.fffffff`; the protocol now says `[.fffffff]`.
  - **Reading an instant stored without an offset** raises `StowProtocolException` rather than guessing a zone.
- [x] **B2** `StowConventions`, `INamingConvention`, `IEnumConvention` and the built-ins. Application converters go
  beneath the fixed rules, and a converter for `Guid` or `DateTime` is refused at construction (R4.2–R4.4).
- [x] **B3** `[StowField]`, `[StowIgnore]` and the modifier: `[StowField]` > `[JsonPropertyName]` > convention
  (R3.1, R3.3).
- [x] **B4** `StowTypeMap`. The translator, `OrderBy`, `Select`, the aggregates and `PatchBuilder` read names from it;
  the three `ToCamelCase` copies are deleted; query values are written with the member's declared type (R3.2, R4.7).
  - **Done differently: `PatchBuilder` refuses a nested member** before sending. That is 009's #5, delivered here
    because the resolver change touched it.
  - **`Select(params string[])` takes wire paths as given**, and a typed `Select` was added.
  - **`StowPage<T>` gained `Entries`** (id, revision, document) beside `Items`, rather than changing `Items`' type.
- [x] **B5** The `[StowField]`/`[JsonPropertyName]` analyzer (R3.4).
  - **Done differently: it is `STOW006`**, because `STOW005` was already taken by the range-filter/sort rule. Design
    § 4 said STOW005.

## C — The id in the client

- [x] **C1** `StowId` is a UUIDv7 value: `New`, `From`, `Parse`, `TryParse`, `IsUuidV7`; the `long` and string forms
  are removed (R2.6).
- [x] **C2** `IdRules`, the rewritten `IdAccessor` (`Prepare`, `GetId`, `Assign`), the id written as `id`, and
  `StowMappingException` (R2.1–R2.4). `ModelMetadataCache` is lazy, so a refused type raises its own exception, not
  a `TypeInitializationException`.
- [x] **C3** Id-less types: the id comes from the insert response, batch items and `StowPage.Entries`; and
  `SaveAsync(StowId, T)` (R2.5).
- [x] **C4** `STOW004` reworked: an id of the wrong type, two ids, `[StowField]` on the id, and a `{TypeName}Id` on a
  type without `Id` or `[StowId]`. A type with no id is no longer reported (R2.2).

## D — The id on the server

- [x] **D1–D3** (done together) The id rule, the per-stow_box id type removed, and the test data moved to UUIDv7
  (R1, R6).
  - **Done differently in order:** the server change went in first, then every test it exposed was fixed. Green was
    the gate either way.
  - **Server:**
    - `DocumentId`: one UUID parser, version 7 enforced, with a remedy.
    - `DocumentIdentity`: `id` exactly; `Id`/`ID` refused; an added id written `"id"`.
    - Document, batch and admin endpoints: a stow_box is created by name, and `idType` is refused as an unknown field;
      `_export`/`_import` carry no id type.
  - **Engine:** `IdType`, `BoxCreateOptions` and the per-stow_box id fields are removed; the engine's `StowId` is
    UUID-only.
  - **Storage:** `CatalogStore.LayoutVersion` is now 4. The adapter creates every API stow_box with the UUID id spec.
    - **Done differently: the layout's generic id encoder is kept.** It is the key machinery its own suites test
      with `Long` ids as fixtures (about 60 sites across the layout, kernel, planning and execution suites). The
      server's internal `-users-` and `-auth-` stow_boxes keep their string specs, and no API path reaches them
      (V52). Product, wire, engine contract and server have no `Long` or `String` ids. Design § 7 said the record
      would drop its id fields.
  - **Tests deleted (V68), their only subject being `Long` or `String` ids:**
    - `DocumentIdTypeTests`: the string-shaped-id cases (3) and string case sensitivity (1). Its UUID
      canonicalisation and malformed-id cases moved to the new `DocumentIdRuleTests`.
    - `ClientSuppliedIdTests.A_natural_key_box_works_only_because_clients_supply_ids`.
    - `DocumentIdentityTests.Natural_keys_preserve_exact_casing_and_punctuation`.
    - `ModelMappingTests`' four `IdAccessor` tests; `IdMappingTests` replaces them.
  - **Tests rewritten:**
    - `DocumentIdentityTests`: UUIDv7 ids; a number-valued id refused; the `Id`/`ID` spellings refused.
    - HTTP conformance `E3`: now *by name only; `idType` refused*.
    - `ClientTypeAgreementTests`: `IdType_round_trips` is now `The_id_rule_is_the_same_on_both_sides`.
    - `STOW004`'s two tests are now six.
  - **Test data:**
    - `idType` removed from every test that created a stow_box (25 files).
    - The conformance corpus's customer and ledger ids removed. The server generates them, in the same insertion
      order.
    - Readable test keys (`"a"`, `"d1"`, `"101"`) go through a new shared helper, `tests/Shared/TestIds.cs`. It
      packs a key's bytes into a UUIDv7, reversibly and order-preserving, and has tests of its own (`TestIdsTests`).
  - **The committed refusal baseline** (`unadvertised-refusals-baseline.json`) was regenerated: 412 entries became
    364. Every removed or added entry is a refused operator on `id` (`contains`, `gt`, `prefix`…) whose probed values
    went from `Long`/`String` forms to UUID forms. No non-id shape changed.
- [x] **D4** `STOW-PROTOCOL.md` (R5).
  *Done:*
  - *§ 1: `id` is a rule; document ids are UUIDv7 strings; the new *Document representation*;*
  - *§ 2: the stow_box and insert rows;*
  - *§ 5: the stow_box shape and the paging note;*
  - *the quick start.*

  *Protocol conformance passes in both directions.*

## E — Everything that follows

- [x] **E1** The Explorer, the sample and the load harness (R6.1).
  *Done:*
  - *The Explorer lost its id-type picker and labels.*
  - *The sample creates stow_boxes by name; its ids were already UUIDv7.*
  - *The load harness needed nothing: it already created stow_boxes by name and read the ids the server generates.*
- [x] **E2** Documents.
  *Done:*
  - *`engineering/client.md`: a new section, *Documents on the wire*, and the analyzer table (STOW004 reworded,
    STOW005 now listed, STOW006);*
  - *`storage.md`: layout 4, the stow_box record;*
  - *`query-operations.md`, `backup-and-restore.md`, `http-conformance.md`, `explorer.md`;*
  - *`README.md`: `CreateBoxAsync` without an id type.*
- [x] **E3** Spec 009 amended: #5, #6, #10, #24 and #27 are delivered by 010.

## F — Finish

- [x] **F1** Mutation checks (R8.3), each shown failing once, then restored:

  | Mutation | Tests that failed |
  |---|---|
  | `StowTypeMap.Path` returns the C# member name instead of the stored name | 12: 11 translator tests and `NamingMatrixTests.JsonPropertyName_and_StowField_name_the_field_everywhere` |
  | The server accepts a UUID of another version | `DocumentIdRuleTests.A_uuid_of_another_version_is_refused` |
  | The client accepts a `DateTime` of kind `Unspecified` | `FixedRuleTests.An_unspecified_DateTime_is_refused_before_sending` |

  - The first mutation exposed a server defect: query field names are matched case-insensitively (see below). That
    is why the camelCase naming case did not fail under it. The stored-name and patch assertions catch the mutation
    regardless.
- [x] **F2** Whole-solution build and test, from a clean tree (every `bin` and `obj` deleted first).
  *Done: 0 errors, 86 warnings (85 at A0). **1 085 tests pass, none skipped**: Algebra 1, Planning 43, Layout 83,
  Architecture 31, Analyzers 11, Server 186, HTTP conformance 86, Index conformance 39, Client 57, Kernel 58,
  Integration 243, Execution 247.*
  - *The 34 more tests:*
    - *Client +28: −4 old id tests, +8 translator, +24 conventions, ids and fixed rules.*
    - *Analyzers +5.*
    - *Integration +1: −6 id-type, −1 natural key, +4 id rule, +1 spelling, +3 `TestIdsTests`.*
    - *Conformance: two tests rewritten in place.*
  - **Warnings:** the client's new mapping uses reflection and draws trimming/AOT warnings (IL2026, IL2070, IL3050),
    like its transport already did. AOT goes through the source-generated context (R4.3). Whether the client should
    claim `IsAotCompatible` is a separate question (008 design § 7).
- [x] **F3** The real run and the load run (R8.4).
  *Done 2026-10-25:*
  - ***Sample:** `--run-server --preset micro` created its four stow_boxes by name and seeded them. Its 15-query
    gallery answered 12 and refused the 3 it refuses on purpose.*
  - ***Explorer:** found the server, browsed databases, stow_boxes, documents (UUIDv7 ids) and indexes, with no id
    type anywhere.*
  - ***The probe, rerun with the new client:***
    - *N1: `"nick":null`, `"role":"Admin"`, `"joined":"…Z"`;*
    - *N2: `orderId` is an ordinary field, and the receipt carries the real server id;*
    - *N3: the as-declared convention stores `UserName` and the query finds the document;*
    - *N4: `[JsonPropertyName]` is stored and queried as `cust_id`;*
    - *N8: string enums are stored and queried as `"Admin"`;*
    - *N5–N7, the server representation defects, unchanged as scoped.*
  - ***Load:** Release `Stow.Server.Local`, Buffered durability, fresh directory, the load generator on the same host,
    `--ramp 10:180 --verify`; 4 databases, 8 stow_boxes, 24 indexes, 2 000 seed documents. **3 854 312 operations in
    188 s, 20 502 ops/s, p50 0,3 ms, p99 2,6 ms, 0 errors. 0 wrong answers:** 2 506 950 answers checked in flight,
    123 607 read-backs, 852 186 documents scanned, 1 708 241 index ids compared. Runs on this host vary (001: 20 887
    ops/s), so no difference is attributed.*

## Defects found, not fixed here

1. **The server matches query field names case-insensitively** (`QueryTranslator`, `OrdinalIgnoreCase` on field
   paths), while documents are indexed by exact-case paths. A query for `UserName` is answered from an index on
   `userName`, so two fields differing only in case would be confused. This belongs with the server representation
   checks (requirements, *Out of scope*).
2. **The server representation defects of the probe are unchanged, as scoped:**
   - N5: a `guid` index compares as text, so the same Guid in two spellings is two values;
   - N6: a timestamp without an offset is read in the server's time zone;
   - N7: a string index accepts numbers, so `5` equals `"5"`.
