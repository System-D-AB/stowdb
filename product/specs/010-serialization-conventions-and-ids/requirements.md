# 010 — Serialization conventions and ids

> **Status:** implemented 2026-10-25 (approved 2026-10-24, all tasks chosen; see `tasks.md` for what was done
> differently). **Series:** the first of the client correctness specs (V73), ahead of
> 009. **Decides from:** V73 (the client first, or dropped), V3 (the wire is public; any language), V4 (.NET
> clients are typed), V10 (indexed fields are typed; the payload is free), V24 (`null` is a value), D27 and D27.1
> (`Id` and UUIDv7; the 32-hex form), V12 (no migrations; the id type fixed at creation), V37 (paging by id; the
> revision is the ETag), V71 (no legacy). **Proposes:** a new decision on the id (§ *Decisions*). **Depends on:**
> 008. **Changes:** 009, whose name and id items move here (R9).

## Introduction

How a C# property reaches the server is decided in two places that do not talk to each other:

- **The client's serializer names documents.** It uses `System.Text.Json` with a camelCase policy and honours
  `[JsonPropertyName]`. That holds only until an application passes its own `JsonSerializerOptions`, which replace
  every default: names, the Guid form, null handling, dates.
- **A hand-written `ToCamelCase(member.Name)` names queries, sorts, `Select` and patches.** It ignores the
  serializer, so it ignores `[JsonPropertyName]`, the naming policy and nested paths.

The id is no clearer:

- the client takes `Id`, `{TypeName}Id` or `[Key]` as the id, but writes it under the serializer's name;
- the server accepts any spelling of `Id`, writes `"Id"` when it adds one, and supports `Guid`, `Long` and `String`
  ids per stow_box.

A probe on a live server on 2026-10-24 showed what follows:

| # | Situation | Result |
|---|---|---|
| N2 | The id property is `OrderId` | The serializer wrote `orderId`; the server saw no id and **generated a different one**. The client's receipt claims `OrderId`; `GetAsync(OrderId)` → `not_found` |
| N3 | The application's own options, without a camelCase policy | Stored `"UserName"`; queries send `userName` → **0 documents, no error**. The Guid became hyphenated and dates lost their offset |
| N4 | `[JsonPropertyName("cust_id")]` | Stored `cust_id`; queries send `customerId` → refused |
| N8 | Enums serialised as strings | Stored `"role":"Admin"`; the query sends `1` → **0 documents, no error** |
| N1 | The defaults | `null` dropped (V24), enum written as a number, and a `DateTime` of kind `Unspecified` written without an offset |

This spec makes the name and the representation of every property **one decision, made once by the client**, used
alike for documents, queries, sorts, projections and patches. It makes the id **one rule on both sides**: a UUIDv7,
carried as a string named `id`. Only the server's handling of the id changes on the server. Server checks on other
representations (a real `guid` index type, timestamps without an offset, a string index refusing numbers) are a
later spec.

## Requirements

### R1 — The id

- **R1.1** Every document's id is a **UUIDv7**. On the wire it is a JSON string, always named **`id`**. The server
  stores and returns it in the canonical form: 32 lowercase hexadecimal characters (D27.1).
- **R1.2** The server **generates** the id when a document arrives without one. It **refuses** a supplied id that
  is not a UUID, or not version 7, with `400 invalid_parameter`. The message names the value, and the remedy says:
  *use `Guid.CreateVersion7()`, or leave the id empty*. Any standard UUID spelling (hyphenated, braced, upper-case)
  is accepted and canonicalised.
- **R1.3** The server writes the id it adds as `"id"`. A top-level property spelled like the id but not exactly
  `id` (`Id`, `ID`) is refused with `400 invalid_parameter`, naming the spelling, so no document carries two id
  fields.
- **R1.4** The per-stow_box id type retires:
  - `idType` on stow_box creation and in the stow_box list;
  - the `Long` and `String` id types;
  - the long-id and string-id paging and key rules.

  Creating a stow_box takes a name only. The catalogue's layout version rises, so a store written by an earlier
  build is refused on open, by name (there is no data to migrate, V71).
- **R1.5** In storage the id stays encoded as its 16-byte UUID, in the same key layout. Order by id is creation
  order for every stow_box.

### R2 — The id in C#

- **R2.1** A document type's id property is the property named `Id`, or the one marked `[StowId]`. Nothing else is
  ever the id: no `{TypeName}Id`, no `[Key]`, no other name.
- **R2.2** The id property is a `Guid` or a `string`. Any other type, a second id property, or `[StowId]` on two
  properties is refused when the type is first used, naming the type and the property. The analyzer reports it at
  build time.
- **R2.3** Whatever the C# property is called, it is written and read as `"id"`. `[StowId] public Guid Key` is
  stored as `"id"`, never `"key"`.
- **R2.4** On write, an empty id (`Guid.Empty`, a null or empty string) is filled with `Guid.CreateVersion7()` and
  written back into the property. A supplied id that is not a UUIDv7 is refused before sending, naming the property
  and the value. A string id given in another spelling is canonicalised and written back, so the object equals what
  is stored.
- **R2.5** **A type may have no id property.** Its other properties are ordinary fields: `orderId` stays `orderId`.
  The server generates the id, and the client returns it:
  - in the write receipt;
  - in batch results;
  - on each query result item (`StowPage<T>` gains each item's id and revision).

  The calls that address a document by id work for it: `GetAsync(id)`, `PatchAsync(id, …)`, `DeleteAsync(id)`, and
  a new `SaveAsync(id, document)`.
- **R2.6** `StowId` is a UUIDv7 value: built from a `Guid` or parsed from a string, validated as R2.4 says, and
  shown in the canonical form. Its `long` and arbitrary-string forms are removed.

### R3 — The name of every field

- **R3.1** A property's name on the wire is resolved in this order:
  1. `[StowField("name")]`, if present;
  2. else `[JsonPropertyName("name")]`;
  3. else the registered **naming convention** applied to the C# name (camelCase by default).

  The same resolution applies at every level of a nested object.
- **R3.2** The resolution is made once per type and is the only source of names. Documents, query predicates,
  sorts, `Select`, aggregates and patches all use it. A member chain `o.Address.City` becomes the path of the names
  resolved at each level (`address.city`). The client's own `ToCamelCase` copies are removed.
- **R3.3** `[StowIgnore]` keeps a property out of the document and out of queries; a query naming it is refused
  before sending. `[JsonIgnore]` does the same.
- **R3.4** The analyzer warns when `[StowField]` and `[JsonPropertyName]` on one property give different names, so
  the difference is always deliberate.

### R4 — The serializer and its conventions

- **R4.1** The client builds and owns its `System.Text.Json` configuration. `StowClientOptions.JsonSerializerOptions`
  is removed: no application option replaces the client's configuration.
- **R4.2** An application changes behaviour through **conventions** (`StowClientOptions.Conventions`). This spec
  defines two:
  - **naming:** camelCase by default; as-declared is the alternative. An application may supply its own.
  - **enum representation:** the member name by default; the number is the alternative.
- **R4.3** An application may add converters for its own value types, and may supply a source-generated
  `JsonSerializerContext` for AOT. The client layers its rules on top of both and gives up none of them.
- **R4.4** **Values are never transformed.** An enum written as a name is written exactly as declared (`Admin` →
  `"Admin"`, `admin` → `"admin"`). Strings and dictionary keys are written as given; the naming convention applies to
  property names only.
- **R4.5** **Fixed rules,** which no convention or option changes:

  | C# type | On the wire |
  |---|---|
  | the id | R1, R2 |
  | `null` | written as `null` (V24) |
  | `Guid` | 32 lowercase hex characters |
  | `DateTime` | ISO-8601 in UTC with `Z`. `Local` is converted to UTC; **`Unspecified` is refused at write**, naming the property |
  | `DateTimeOffset` | ISO-8601 with its offset |
  | `DateOnly`, `TimeOnly` | `yyyy-MM-dd`, `HH:mm:ss.fffffff` strings |
  | `decimal`, integers | JSON numbers, exact |
  | `double`, `float` | JSON numbers, round-trip. NaN and infinities refused |
  | `TimeSpan`, `byte[]` | the `"c"` string, base64 |

- **R4.6** Reading is exact: property names match as written, never case-insensitively. A stored field the type
  does not declare is ignored (V10: the payload is free).
- **R4.7** A query value is written exactly as the document's value would be. `o.Role == Role.Admin` sends
  `"Admin"` under the name convention, and `1` under the number convention.

### R5 — The protocol states the representation

- **R5.1** `STOW-PROTOCOL.md` defines the id (R1) and states the representation rules a client in any language
  writes. It covers R4.5's forms in JSON terms: canonical UUID text, ISO-8601 instants with an offset or `Z`,
  calendar dates and times as strings, and `null` as a value.
- **R5.2** The protocol's id table (`Guid` / `Long` / `String`) and the stow_box shapes lose the id type, and the
  `POST …/boxes` row loses "with fixed idType".

### R6 — Everything built on the old rules follows

- **R6.1** The server, the storage layer, the Explorer, the sample, the load harness, the conformance suites and
  the tests drop the `Long` and `String` id types. Conformance covers R1 in both directions: generated, refused,
  canonicalised, the `Id` spelling refused.
- **R6.2** `_export` and `_import` carry no id type. An archive's documents keep their ids, which must be UUIDv7.

### R7 — Decisions

- **R7.1** A new decision records: *the id is a UUIDv7, carried as a string named `id`; the server generates it or
  refuses one that is not; a type may have no id property.*
- **R7.2** Dated addenda to D27 (the id rule), V12 (no per-stow_box id type), V37 (every id is time-ordered) and V24
  (the client writes nulls by a fixed rule).
- **R7.3** A new decision records: *the client owns serialization; names and enum representation are conventions;
  the fixed rules of R4.5 are not.*

### R8 — Verification

- **R8.1** Each probe case (N1–N4, N8) and each requirement has a test against a real `StowLocal`, written first
  and shown failing against today's client or server. The failures are recorded in `tasks.md`.
- **R8.2** A naming test runs a matrix through documents, queries, sorts, `Select` and patches, and asserts that the
  stored field and the queried field are the same name in every case. The matrix covers both naming conventions,
  `[StowField]`, `[JsonPropertyName]`, both together, nested types, and both enum conventions.
- **R8.3** Mutation checks:
  - make queries use the C# name again: the naming matrix fails;
  - accept a version-4 UUID: the id refusal test fails;
  - accept `Unspecified` dates: the date test fails.
- **R8.4** Whole-solution build and test green. A real run with the sample and the Explorer. A load run with
  `--verify`.

### R9 — Spec 009 follows

- **R9.1** 009's items #6 (nulls), #10 and #24 (field names), #25 (revision names, for the id part), #27 (string
  ids) and R4.1, R5.2 and R9.2 are delivered here. 009 is amended to say so and to depend on 010.

## Out of scope

- **Server checks on representations other than the id:** a `guid` index type compared as a Guid; timestamps
  without an offset refused rather than read in the server's zone; a string index refusing numbers and booleans
  (V10). These are a server spec of their own.
- 009's other fixes: errors, retries, batches, results, the broken calls.
- Untyped documents and runtime-built queries: the next client spec.

## Open questions

None remain from the discussion of 2026-10-24:
- names: `[StowField]`, then `[JsonPropertyName]`, then the convention;
- a client-owned serializer with conventions;
- enum values as declared;
- the fixed rules of R4.5;
- conventions, converters and a source-generated context as the only ways to change behaviour;
- ids: UUIDv7 strings, an id property optional.
