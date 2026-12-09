# 013 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec, answers its open questions, and chooses the tasks. **Starts after 014 is closed.**
> Each change starts as a test that fails, recorded beside its task. The solution builds and every test passes after each task.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-10-25: 1 161 tests, 88 warnings (014).*
- [x] **A1** Failing tests first:
  - a type with `[Indexed]` and `[Index]`, declared and queried (no call exists);
  - `_swap` answering `200` and changing nothing (before the swap was withdrawn);
  - a second index of the same name answering `conflict`.
  *Done. **Failing first:** `SwapAndExistsTests` (the server's first): 3 of 4 failed against the server as it was:
  - `already_exists` for an existing database, stow_box and index: `conflict` came back;
  - `_swap` answered `200 {"swapped":…}` and changed nothing;
  - its refusals answered `200`.

  The fourth, queries during swaps, passed only because the stub did nothing. Once a real swap was built it failed
  with a 500 (below). The client's declaration tests did not compile: there was no `DeclareAsync`, `[Index]` or typed
  `[Indexed]`.*

## B — The server (R6.1–R6.2, R8)

- [x] **B1** `already_exists` for databases, stow_boxes and indexes; the protocol row; the tests that expected
  `conflict` (R8).
  *Done: `DatabaseAlreadyExistsException`, `BoxAlreadyExistsException` and `IndexAlreadyExistsException` map to `409 already_exists`; the protocol's row widened.*
- [x] **B2** *Rewritten 2026-10-25 when the swap was withdrawn:* delete `_swap`, the client's `SwapIndexAsync` and the
  `Retired`/`Swapping` states (R6.4); one catalogue snapshot per query and re-planning on `StalePlanException` (R6.5).
  Test: queries and writes while an index is changed five times (declare beside, drop the old) are all answered.
  *Done, after a turn:*
  - *the real swap was built first (one catalogue batch renaming the replacement, repointing the alias, dropping the
    old index), and its tests passed;*
  - *the maintainer then withdrew it. Queries choose an index by field, never by name, so a stable name buys nothing,
    and building the new index costs the same either way. The swap code, the `_swap` endpoint, the client's
    `SwapIndexAsync` and the unused `Retired`/`Swapping` states were deleted. V13 gained an addendum, and R6 was
    rewritten;*
  - *what stayed: **a real defect the swap test exposed.** A query planned on an index that is dropped before it reads
    answered `500` (`StalePlanException` was never caught), and dropping an index during a query has always had this
    race. Each query path now takes one catalogue snapshot for translating, planning and executing, and
    `ExceptionMap.GuardQuery` re-plans on `StalePlanException` (three attempts). Test: queries and writes while an
    index is changed five times by declare-then-drop, all answered, 5 runs of 5;*
  - *Index Conformance's `E6_Swap_QueryableThroughout` had pinned the stub (it passed because the stub answered 200 to
    an empty body); it is now `E6_Change_QueryableThroughout`, declare beside, then drop.*

## C — The client

- [x] **C1** The attributes: typed `[Indexed]`, the new `[Index]`, `IndexDirection`; the string constructor removed
  (R1).
  *Done: `IndexedAttribute` (typed `Kind`, `Unique`, `IgnoreCase`, `Direction`, `Name`), `IndexAttribute`, `IndexDirection`; `IndexDefinition.Direction` (which 012's R6 had asked for).*
- [x] **C2** `DeclaredTypes.Of` and `ModelDeclarations`: paths, types and names from the model (R2). Tests: R11.2's
  table, and each refused type.
  *Done: `DeclaredTypes`, `IndexNames`, `ModelDeclarations`. An enum's declared type is learnt by serialising a value
  with the configured convention, so a custom convention is read as it writes. `[Indexed]` is read on the `[Box]`
  type's own properties; a nested member is indexed through `[Index(name, "ShipTo.City")]`. `Stow.Client` gained
  `InternalsVisibleTo` for its tests and the analyzer tests.*
- [x] **C3** `IndexShape` and the `Reconciler`: read, compare, plan (R4.1, R4). Test: declare every kind from
  attributes, read back, all `Present`.
  *Done: `IndexShape` compares uniqueness, direction, the ordered fields (path, type, array, fold), and the kind only
  when the index is not unique, because the server publishes a unique index with the kind `unique` whatever it was
  declared as.*
- [x] **C4** `DeclareAsync` (types and assembly), `DeclareOptions` (`PlanOnly`, `WaitUntilReady`); a missing database refused, never created (R4.3),
  `DeclarationReport`, and `ThrowIfNotInAgreement` (R3, R5). Tests: R11.1's first six cases.
  *Done, with one addition: `DeclarationOutcome.Missing` for what `PlanOnly` would create, so a plan is not mistaken
  for a result. The reconciler turns the transport's role exceptions (401, 403) into `Refused` items with the server's
  error, so one forbidden item does not hide the rest (R7.1).*
- [x] **C5** `Differs` names the change path; a fold or type change reports the server's refusal (R6.2, R6.3). Tests:
  R11.1's change cases.
  *Done: `Differs` carries the change path in its message; a fold change beside the old index is `Refused` with `collation_mismatch` (tested).*
- [x] **C6** The startup step: `.Declare` on the registration builder, `StowDeclarationService`, `OnDiffers` by
  environment (R12). Tests: R11.4.
  *Done: `StowDatabaseBuilder.Declare(…)`, `StartupDeclareOptions`, `DifferencePolicy`, and
  `StowDeclarationService` (`IHostedLifecycleService.StartingAsync`). `Microsoft.Extensions.Hosting.Abstractions` joins
  the client, `Microsoft.Extensions.Hosting` the client tests, and both join the repository's approved package list
  (`RepositoryGuardTests`).*

## D — Analyzers (R9)

- [x] **D1** STOW001 and STOW003 read `[Index]`.
  *Done: STOW001 counts a member leading an `[Index]`; STOW003 accepts `[Indexed(Kind = IndexKind.Range)]` or any
  `[Index]` holding the member, which is looser than the server's covering rule; the code fix writes the new form.*
- [x] **D2** STOW007 and STOW008.
  *Done: `DeclarationAnalyzer` with STOW007 and STOW008. It reads default names under the default naming convention (camelCase, `[StowField]`, `[JsonPropertyName]`); the client checks again under the configured one.*
- [x] **D3** The test that the analyzer's type table and `DeclaredTypes.Of` agree.
  *Done: 22 CLR types, and five paths for the name rule, compared between `DeclarationRules` and the client.*

## E — Users and documents

- [x] **E1** Spec 012's R4 amended; the shop sample declares with `DeclareAsync` and prints the report (R10.1).
  *Done in the spec: 012's R4.1 says the sample creates its database explicitly and declares with `DeclareAsync`; its R6 is marked superseded. The sample itself is 012's to build.*
- [x] **E2** `client.md`, `STOW-PROTOCOL.md`, `storage.md`; V77, and the V13 addendum (R10.2).
  *Done: `client.md` *Declaring from the model*; the protocol's `already_exists` row and the `_swap` row removed; V77 and the V13 addendum in `decisions.md`.*
- [x] **E3** Whole-solution build and test, counts compared with A0; recorded here.
  *Done 2026-10-25: clean build, 0 errors, 94 warnings (A0: 88; the added six are trimming and AOT warnings on the
  declaration code's reflection, of the kind 010 accepted for the client's mapping). **1 194 tests passing** (A0:
  1 161).*
  - ***Load, verified:** 3 908 540 operations in an earlier 180 s run (011, on mains power) gave 21 714 ops/s. Today's
    180 s run: **1 755 869 operations, 9 755 ops/s, p50 0,7 ms, p99 5,2 ms, 0 errors, 0 wrong answers**. The host was
    **on battery** (Windows reports the battery discharging, 53 %, the CPU at its 2,3 GHz base clock). An A/B of 60 s runs
    on the same power showed the code is not the cause: the build with `GuardQuery` gave 10 902 ops/s and the build
    with the plain `Guard` 10 693. Peak throughput is to be re-measured on mains power; none is claimed here.*
  - ***A harness defect, fixed:** a 60 s run reported "2 wrong answers". All three examples were one document, left by
    an insert whose answer never came because the run ended mid-request. The final scan counted it as explained by an
    insert of unknown outcome, and the index check counted it twice more. `Verification.cs` now excludes, from the
    index check, the documents its scan attributed to unknown inserts. The next run: 0 wrong answers.*

## Amended after closing

- [x] **F1** *2026-10-25, the maintainer's option A:* a single-field index is always `[Indexed]` on its property, also
  inside an embedded class; `[Index]` is for compound indexes only, and one of one member is refused (R1.2, R1.3).
  - *Client:* `ModelDeclarations` walks embedded classes and arrays of them, by stored member, with a guard for a class
    that contains itself.
  - *Analyzers:* STOW007 checks `[Indexed]` in every class, STOW008 refuses a one-member `[Index]`, and duplicate names
    are found across embedded paths.
  - *Tests:* an embedded class at two paths, a class that contains itself, an explicit name inside a class embedded
    twice, a one-member `[Index]`, and the analyzer's checks inside embedded classes. 1 198 tests pass.

## Found, not fixed here

1. **Peak throughput on mains power** is not re-measured (E3).
2. **STOW003 is looser than the server's sort rule:** it accepts any `[Index]` holding the sorted member, where the
   server needs the filter's equality field first and the sort field next. Stricter is a change of its own.
3. **`StowClient.Transport` stays public** (from 014); the Explorer still uses it for untyped documents.
