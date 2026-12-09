# 008 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Approved 2026-10-24 with all
> tasks chosen; implemented the same day. Nothing is committed: committing waits for the maintainer's go-ahead.

## Before

- [x] **A0** Record the baseline (R9.1).
  *Done: whole-solution build clean (0 errors, 88 warnings); **1 043 tests pass, none skipped**: Algebra 1,
  Planning 43, Layout 83, Architecture 26, Analyzers 6, Server 186, HTTP conformance 83, Index conformance 39,
  Client 29, Kernel 58, Integration 242, Execution 247. These equal 001's H1 counts.*

## A — The server side

- [x] **A1** Rename `Stow.Abstractions` to `Stow.Engine` (R3.1).
  *Done: folder, project, solution entry and namespace renamed across 109 files on the server side and in tests.
  The project's comment is rewritten for its role (it used to say "keeps the engine replaceable", against V68).
  `<IsAotCompatible>` is dropped (design § 7). The guard `Abstractions_references_nothing_but_the_framework` is now
  `Engine_references_nothing_but_the_framework`. Green: 1 043.*
- [x] **A2** Move `QueryParser` and `AggregateParser` into `Stow.Server/Protocol/` (R3.3).
  *Done: namespace `Stow.Server.Protocol`. `AggregateParser` is split out of `AggregateAst.cs`; the AST stays in
  `Stow.Engine`. Five test files gained `using Stow.Server.Protocol;`. Green: 1 043.*

## B — The client side

- [x] **B1** Move the **C** types into `Stow.Client/Model/` (R2.2, R5.1).
  *Done: `Attributes.cs`, `DevHandoff.cs`, `GuidHexConverter.cs`, `SaveResult.cs` and `DocumentExistsException.cs`,
  namespace `Stow.Client`.*
  - **Done differently: `DocumentResult.Error` changes type.** The non-generic `DocumentResult.Error` was the
    server's `StowException`. The client has its own base, so it is now `StowClientException?`, and
    `DocumentExistsException` derives from `StowClientException`. This is the one public member whose type changed
    (R2.3 said none would). Nothing outside the client used it.
  - **The moved files compile clean under the client's stricter settings.** The client has nullable checks and
    `IsAotCompatible` on, which the old project did not.
    - `DevHandoff` now uses a source-generated `JsonSerializerContext` (playbook § 9). The note's JSON is unchanged:
      the same property names, indented.
    - `DevHandoff.Read()` returns `Handoff?`, as it always could.
    - `StowId.Equals` takes `object?`.
  - `DevHandoff`'s comment no longer claims "it does not sign anybody in" (the Explorer does, in Development), and
    no longer cites version 1's spec numbers.
- [x] **B2** Copy the **C+E** types into `Stow.Client/Model/` (design § 3 step 3).
  *Done: `StowId.cs` and `WireEnums.cs` (`IdType`, `IndexKind`, `IndexState`), each with its counterpart comment.*
  - **Done differently: `SortDirection` is server only (E, not C+E).** The client never uses the enum; it carries
    direction as a string. Design § 2 allowed for this ("only if the compiler needs it").
- [x] **B3** Remove `Stow.Client`'s reference; fix its usings (R2.1).
  *Done: `Stow.Client` builds with no StowDB reference. `dotnet pack` produces `StowDB.Client.2.0.0.nupkg`, whose
  only dependencies are `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Http` and
  `Microsoft.Extensions.Options`.*
- [x] **B4** Repoint the Explorer, the sample and the analyzer tests; drop the unused references.
  *Done:*
  - *`Stow.Explorer` references `Stow.Client` only;*
  - *`Stow.Analyzers.Tests` compiles its sample sources against `Stow.Client`;*
  - *the two conformance projects lost their unused reference;*
  - *`Stow.Client.Tests` now uses `Stow.Client`.*

  *Green: 1 043.*
  - **Done differently: the sample gains a reference.** It did not reference `Stow.Client` before: it seeds with a
    plain `HttpClient` and reached the old types through `Stow.Server.Local`. It now references `Stow.Client` for
    `DevHandoff` and `GuidHexConverter`. R9.3's "seeds through the client" is not so: the seeding code is unchanged
    and still uses raw HTTP. Moving it onto the client belongs to the client spec that follows.

## C — Retired types

- [x] **C1** Delete the **✗** types (R4.1).
  *Done: `BoxState`, `ReadResult`, `ExistsResult`, `UnorderableValueException`, `ValueTooLargeException`,
  `IndexTypeMismatchException` and `UniqueConstraintException` deleted. The build stayed at 0 errors, so the compiler
  found a use for none of them.*
- [x] **C2** Repository-wide search for `Stow.Abstractions`.
  *Done: it remains only in V22's original text (kept, with its addendum), the two addenda, the guard that forbids
  it, and the specs' history.*

## D — Guards and agreement

- [x] **D1** `ClientTypeAgreementTests` (R6).
  *Done: `IdType_round_trips`, `IndexKind_and_state_parse` and `StowId_spellings`, reading the server's raw JSON
  (the client's own parsing falls back silently; see defect 2).*
  - **Shown failing:** with `Binary = 3` planted in the client's `IdType` alone, `IdType_round_trips` failed with
    *Expected listed[box] to be "Binary" … because the server must report IdType.Binary back as written, but
    "Guid"*. With the plant removed it passes.
  - The test checks what the server reports back, not whether it accepts the declaration, because the server
    accepts unknown values (defect 3).
- [x] **D2** The architecture guards of design § 5 (R7.1).
  *Done:*
  - *`No_shared_abstractions_project_remains`*
  - *`Client_references_no_StowDB_project`*
  - *`Engine_is_referenced_only_by_the_server_side`*
  - *`Explorer_references_the_client_only`*
  - *`Client_side_code_never_names_the_engine`, which ignores comments so the counterpart comment in the client's
    `StowId` can name the engine copy, and also scans `.cshtml`*

  *With the existing `Engine_references_nothing_but_the_framework`, that is 31 architecture tests, all passing.*
- [x] **D3** Each guard shown failing with a planted violation (R7.2):

  | Plant | Guards that failed |
  |---|---|
  | empty `src/Stow.Abstractions/Stow.Abstractions.csproj` | `No_shared_abstractions_project_remains` |
  | `Stow.Client` → `Stow.Engine` reference | `Client_references_no_StowDB_project`, `Engine_is_referenced_only_by_the_server_side` |
  | `Stow.Engine` gains a `PackageReference` | `Engine_references_nothing_but_the_framework`, `Packages_are_the_approved_set` |
  | `Stow.Explorer` → `Stow.Engine` reference | `Explorer_references_the_client_only`, `Engine_is_referenced_only_by_the_server_side` |
  | `using Stow.Engine;` in a sample file | `Client_side_code_never_names_the_engine` |

  *Every plant was removed, and the guards pass again. The first attempt at the two reference plants wrote a
  malformed path (its backslashes were lost), and `Engine_is_referenced_only_by_the_server_side` rightly ignored it.
  The plants were redone with a correct path, and the guard failed as it should.*

## E — Documents and other specs

- [x] **E1** Documents (R8.1, R8.2).
  *Done:*
  - *`README.md`: both examples are `using Stow.Client;`;*
  - *`engineering/client.md`: the client owns its types, and the package's dependencies;*
  - *`engineering/storage.md` § 1: `Stow.Engine` in the project list and the arrows;*
  - *`engineering/server-host.md` § 1: `Stow.Engine`, the parsers' new home, the AOT sentence removed;*
  - *`engineering/explorer.md` § 1: `Stow.Client` only.*
- [x] **E2** Addenda to V68 and V22, dated 2026-10-24, original text kept (R8.3).
- [x] **E3** Specs 002, 003, 005, 006 and 007 amended, each with a note under *Amended by other specs* in its
  `tasks.md` (R8.4).
  - *006's records: the offline path uses `Stow.Engine`'s, the online path reads the same fields into the client's
    own, and one formatter prints both.*
  - *007: open question 1 marked resolved, and it now depends on 008.*

## F — Finish

- [x] **F1** Whole-solution build and test (R9.1, R9.2).
  *Done from a clean tree: every `bin` and `obj` deleted first, so no copy of the old assembly could hide a missing
  reference. Build: 0 errors, 85 warnings (88 before; none new). **1 051 tests pass, none skipped**: the baseline
  1 043, plus 3 agreement tests and 5 architecture guards. HTTP conformance (86) and index conformance (39) pass,
  both directions of the protocol check included. `STOW-PROTOCOL.md` is unchanged.*
- [x] **F2** The real run (R9.3).
  *Done 2026-10-24:*
  - *`samples/Stow.Data.Sample --run-server --preset micro` seeded a local server and wrote the handoff note through
    `Stow.Client.DevHandoff`, in the same JSON shape as before;*
  - *the Explorer (Development) found it through the client's `DevHandoff`, signed in, and listed `default` and
    `ecommerce`;*
  - *the protocol quick start ran with `curl`: `_capabilities`, the stow_box list, a query answered with `200`, and
    an unindexed query refused as `index_required` with its field and remedy.*

  *Both processes stopped afterwards. The seeding itself is raw HTTP (see B4).*

## Defects found, not fixed here

Found while doing this spec. None is caused by it, and fixing any would change behaviour, which R9 forbids. Each
needs its own fix or spec.

1. **The client's batch delete reports every failure as "does not exist".** `DocumentBox.DeleteManyAsync`, when a
   chunk's response is not a success, marks every id in it with `DocumentExistsException(id, false)`, whatever the
   server answered (authorisation, validation, transport). That is a made-up cause.
2. **The client turns an index kind or state it does not recognise into a default.** `StowAdminClient`: an unknown
   `kind` becomes `Equality` and an unknown `state` becomes `Ready`, silently. A future state would show as
   ready.
3. **The server turns an unknown `kind` or `idType` into a default.**
   - An index declared with an unknown `kind` is created as `Equality` (`AdminEndpoints`, the same pattern spec 037
     fixed for `direction`).
   - A stow_box created with `idType: "Binary"` answers `201` and is created as `Guid` (seen in D1's mutation
     check).
   - Both should be refused by name (`invalid_parameter`).
4. **`README.md` says `dotnet add package Stow.Client`**, but the package is `StowDB.Client`.
