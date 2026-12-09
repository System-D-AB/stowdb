# 008 — Design

> Requirements: [`requirements.md`](requirements.md). The inventory below was taken on 2026-10-24 from the
> repository. It combines a search for each type's consumers with a compile of `Stow.Client` without its
> `Stow.Abstractions` reference. The compiler is the final word (R4.1): any difference it finds is recorded in
> `tasks.md`.

## 1. The shape after

```
                 the wire: STOW-PROTOCOL.md (the only shared contract)
                 ─────────────────────────────────────────────────────
  client side                                   server side
  ───────────                                   ───────────
  Stow.Client  ◄── Stow.Explorer                Stow.Server ──────────┐
   (own types,     Stow.Analyzers.Tests          (HTTP host;           │
    no StowDB      samples/Stow.Data.Sample       QueryParser,         ▼
    reference)                                    AggregateParser)  Stow.Engine
                                                Stow.Storage.Crystal ─►(engine contract,
  Stow.Analyzers (no reference;                 Stow.Server.Local ──►  framework only)
   matches attributes by name)                  server test projects ─┘
```

- **Client side.** `Stow.Client` references no StowDB project. Everything an application touches is declared in it.
- **Server side.** `Stow.Engine` is `Stow.Abstractions` with the client's types taken out and the wire parsers
  moved up into `Stow.Server`. It keeps the role the old project's comment gave it ("pure contracts, no engine
  dependency"), now for the server only.
- **Composition roots.** `Stow.Server.Local` and the sample's `--run-server` host reference both sides, as
  composition roots do. The sample's own code uses only `Stow.Client` (R7.1).

## 2. Every type marked

**Where each type goes:**
- **C** moves to `Stow.Client`, namespace `Stow.Client` (open question 2).
- **E** moves to `Stow.Engine`, namespace `Stow.Engine`.
- **S** moves to `Stow.Server`.
- **C+E** is declared on both sides, each its own copy, held together by R6's conformance test.
- **✗** is deleted.

The consumer columns count files: Srv `Stow.Server`, Cry `Stow.Storage.Crystal`, Loc `Stow.Server.Local`, Cli
`Stow.Client`, Exp `Stow.Explorer`, Smp the sample, T tests.

### Root files

| File | Type | Consumers | Mark | Note |
|---|---|---|---|---|
| `Attributes.cs` | `BoxAttribute`, `DatabaseAttribute`, `StowIdAttribute`, `IndexedAttribute` | Cli; analyzers by name; T | **C** | Application-facing. `[Box]`, `[Database]` and `[StowId]` are read by the client's model mapping; `[Indexed]` only by the analyzer, by name |
| `DevHandoff.cs` | `DevHandoff`, nested `Handoff` | Exp, Smp | **C** | R5. Namespace per open question 3 |
| `Enums.cs` | `IdType` | Srv, Cry, Cli, Exp, Smp, T | **C+E** | Crosses the wire as `"Guid"`, `"Long"`, `"String"` |
| | `IndexKind` | Srv, Cry, Cli, T | **C+E** | Crosses the wire |
| | `IndexState` | Srv, Cry, Cli, T | **C+E** | Crosses the wire |
| | `SortDirection` | Srv, Cry, Cli, Exp, T | **C+E** | Crosses the wire. The client's copy only if the compiler needs it |
| | `DurabilityMode` | Srv, Cry, Loc, T | **E** | A server setting |
| | `BoxState` | none | **✗** | |
| `GuidHexConverter.cs` | `GuidHexConverter` | Cli, Smp | **C** | The client's JSON writes ids as 32 hex characters (D27.1) |
| `ReadResult.cs` | `ReadResult`, `ExistsResult` | none | **✗** | |
| `ReservedNames.cs` | `ReservedNames` | Srv, Cry, T | **E** | The server enforces names. The client sends what it is given and shows `name_reserved` |
| `SaveResult.cs` | `SaveResult`, `WriteOutcome`, `DocumentResult` | Cli | **C** | Client results |
| `StowException.cs` | `StowException` (base) | the exceptions below | **E** | Base of the server's exceptions. The client has its own hierarchy |
| | `ConcurrencyException` | Srv, Cry | **E** | |
| | `InvalidParameterException` | Srv, Cry | **E** | |
| | `DocumentExistsException` | Cli | **C** | Re-based on the client's own exception base |
| | `IndexTypeMismatchException`, `UniqueConstraintException`, `UnorderableValueException`, `ValueTooLargeException` | none outside the file | **✗** | Deleted unless the compiler shows a use |
| `StowId.cs` | `StowId` | Srv, Cli, analyzers by name, T | **C+E** | The id value. Its accepted spellings are the protocol's (*Document ids on the wire*) |

### `Engine/`: all server side

| File | Types | Consumers | Mark |
|---|---|---|---|
| `IStowEngine.cs`, `IStowDatabase.cs`, `IStowSecurityStore.cs`, `IStowEngineMetrics.cs` | `IStowEngine`, `IStowDatabase`, `IStowSecurityStore`, `StoredPrincipal`, `IStowEngineMetrics`, `EngineMetrics` | Srv, Cry, Loc, T | **E** |
| `CatalogDtos.cs` | `BoxCreateOptions`, `BoxInfo`, `DatabaseInfo`, `IndexDeclaration`, `IndexFieldDeclaration`, `IndexFieldInfo`, `IndexInfo` | Srv, Cry, T | **E** |
| `DocumentDtos.cs` | `SaveDocumentRequest`, `SaveDocumentResult`, `StorageBatchOperation`, `StorageBatchOperationResult`, `StorageBatchRequest`, `StorageBatchResult`, `StoredDocument` | Srv, Cry, T | **E** |
| `QueryDtos.cs` | `AggregatePrefix`, `AggregateSurface`, `DocumentItem`, `QueryExplainResult`, `QueryResult`, `QueryableDescriptor`, `QueryableFieldDescriptor`, `QueryableIndexDescriptor` | Srv, Cry | **E** |
| `DatabaseNameRules.cs`, `IndexDeclarationRules.cs`, `IndexFieldTypes.cs`, `IndexCollation.cs` | the same names | Srv, Cry, T | **E** |
| `StorageExceptions.cs` | 32 exceptions, from `ArrayElementLimitException` to `WrongDirectionSortException` | Srv, Cry, Loc, T | **E** |

The client already declares its own `BoxInfo`, `DatabaseInfo`, `IndexInfo` (`Stow.Client.Admin`) and
`QueryExplainResult` (`Stow.Client.Query`). The search showed them as "used by the client" by name only. They are the
client's own, and the engine's copies stay on the server.

### `Query/`: the wire AST server side, the parsers in the host

| File | Types | Consumers | Mark |
|---|---|---|---|
| `QueryAst.cs` | `Query`, `Filter`, `Predicate`, `RangePredicate`, `AllOf`, `AnyOf`, `QueryOperator`, `QueryValue`, `StringValue`, `NumberValue`, `BoolValue`, `ListValue`, `Bound`, `SortKey`, `QueryParseMode`, `QueryParseException` | Srv, Cry, T | **E** |
| `AggregateAst.cs` | `AggregateRequest`, `AggregateOperation`, `AggregateResult`, `AggregateGroup`, `AggregateLimits` | Srv, Cry, T | **E** |
| | `AggregateParser` | Srv, T | **S** |
| `QueryParser.cs` | `QueryParser` | Srv, T | **S** |

The search also matched `Query` and `Filter` in the client, the Explorer and the sample. Those are their own members
named `Query()` or `Filter`; the compile without the reference does not list them.

## 3. How the move is made

1. **Create `Stow.Engine`** by renaming the project `Stow.Abstractions`: folder, `.csproj`, root namespace and every
   `namespace Stow.Abstractions;`. The files of `Engine/` and `Query/` keep their paths inside it. This is
   mechanical: one namespace rename across the server side and its tests.
2. **Move the C files** (`Attributes.cs`, `DevHandoff.cs`, `GuidHexConverter.cs`, `SaveResult.cs`, the client part
   of `StowException.cs`) into `src/Stow.Client/Model/`, with `namespace Stow.Client;`.
3. **Copy the C+E types** (`StowId`, `IdType`, `IndexKind`, `IndexState`, and `SortDirection` if needed) into
   `src/Stow.Client/Model/`. Each copy begins with a comment naming its counterpart in `Stow.Engine` and R6's test.
   The two copies are equal when the move is made. After that, each side changes only through a protocol change.
4. **Move the parsers** into `src/Stow.Server/Protocol/` (`QueryParser.cs`, `AggregateParser` split out of
   `AggregateAst.cs`).
5. **Delete the ✗ types.**
6. **Repoint references:**

   | Project | Before | After |
   |---|---|---|
   | `Stow.Client` | `Stow.Abstractions` | none |
   | `Stow.Explorer` | `Stow.Abstractions`, `Stow.Client` | `Stow.Client` |
   | `samples/Stow.Data.Sample` | `Stow.Abstractions`, `Stow.Client`, `Stow.Server.Local` | `Stow.Client`, `Stow.Server.Local` |
   | `Stow.Server`, `Stow.Storage.Crystal` | `Stow.Abstractions` | `Stow.Engine` |
   | `tests/Stow.Analyzers.Tests` | `Stow.Abstractions`, `Stow.Client` | `Stow.Client`. Sample sources and `MetadataReference` use `Stow.Client`'s assembly |
   | `tests/Stow.Http.Conformance`, `tests/Stow.Index.Conformance` | `Stow.Abstractions` (unused) and others | the reference removed |
   | `tests/Stow.Server.Tests`, `tests/Stow.Server.IntegrationTests` | `Stow.Abstractions` | `Stow.Engine` |

7. **Fix the `using` lines** the compiler names, side by side: `Stow.Engine` on the server side, `Stow.Client` on
   the client side.
8. **Update `Stow.slnx`**, `RepositoryGuardTests` (the `Stow.Abstractions` rows become `Stow.Engine` and
   `Stow.Client` rows), and the `.csproj` comment, which names the boundary.

The build is green after each step, or the step is smaller.

## 4. Wire agreement (R6)

A new suite, `tests/Stow.Http.Conformance/Suites/ClientTypeAgreementTests.cs`, runs against the conformance
fixture's real server through `Stow.Client`:

| Test | Shows |
|---|---|
| `IdType_round_trips` | for each `Stow.Client.IdType` value: create a stow_box, list stow_boxes, read the same value back; and the server lists no id type the client lacks |
| `IndexKind_and_state_parse` | declare one index of each kind the protocol names on a populated stow_box; every `kind` and `state` the server returns (including `Building` while it backfills) parses into the client's enums |
| `StowId_spellings` | every spelling the protocol accepts (hyphenated, braced, upper-case, `N`) writes and reads back as one document, and the client's canonical form equals the server's |
| `SortDirection_values` | each client value is accepted in a sort on a matching index |

The suite uses only `Stow.Client` types, so a drift on either side fails it and names the value.

## 5. Architecture tests (R7)

In `tests/Stow.Architecture.Tests/RepositoryGuardTests.cs`, by reading `.csproj` and source files as the existing
guards do:

| Guard | Planted violation that must fail it |
|---|---|
| No project named `Stow.Abstractions`; no `namespace` or `using Stow.Abstractions` | re-add an empty `Stow.Abstractions.csproj` |
| `Stow.Client` has no `ProjectReference` | add a reference to `Stow.Engine` |
| `Stow.Engine` has no `ProjectReference` and no `PackageReference` | add `Microsoft.Extensions.Logging.Abstractions` |
| `Stow.Engine` is referenced only by `Stow.Server`, `Stow.Storage.Crystal`, `Stow.Server.Local` and the allow-listed test projects | reference it from `Stow.Explorer` |
| `Stow.Explorer` references `Stow.Client` only | reference `Stow.Engine` |
| No `.cs` under `src/Stow.Client`, `src/Stow.Explorer` or `samples/` has `using Stow.Engine` | add the `using` to a sample file |

## 6. Documents and other specs (R8)

- **`README.md`:** both examples become `using Stow.Client;`.
- **`engineering/client.md`:** the namespace in the model example, and a sentence stating that the client package
  has no other StowDB dependency.
- **`engineering/storage.md` § 1:** the project list gains `Stow.Engine` (the engine contract). The arrows are
  unchanged.
- **`engineering/server-host.md` § 1:** "`Stow.Abstractions` has no web dependencies" becomes `Stow.Engine`, and
  the AOT sentence goes with the project (§ 7).
- **`engineering/explorer.md` § 1:** "references `Stow.Client` only".
- **`product/decisions.md`:** dated addenda to V68 and V22 (R8.3).
- **Drafted specs, each with a note in its `tasks.md`:**

  | Spec | Change |
  |---|---|
  | 002 | `Stow.Tools` "references `Stow.Hosting` and `Stow.Abstractions`" becomes `Stow.Engine` where it needs server types |
  | 003 | `IStowReplication` and `NotPrimaryException` go in `Stow.Engine`. The client's `not_primary` handling uses its own types |
  | 005 | `IStowBackup` and its records go in `Stow.Engine`. Anything the client returns is a client type |
  | 006 | the records added to 005's go in `Stow.Engine` (offline tools) and `Stow.Client` (`StowAdminClient`), each side its own |
  | 007 | open question 1 resolved; the architecture rule becomes "`Stow.Client` only" |

## 7. What this design deliberately does not do

- **It adds no shared "contracts" package under another name.** The wire is the contract. Duplicating five small
  wire types on both sides is the price, and R6 keeps it honest.
- **It does not change a public member of the client.** Only namespaces move. The client's missing capabilities
  are the next client spec.
- **It does not carry `<IsAotCompatible>`** from `Stow.Abstractions` to either side. The server is not AOT-capable
  (intro, *Platform*). Whether `Stow.Client` should claim it is a separate question with its own tests.
- **It does not touch the analyzers' code.** They match attributes by name, and the names do not change.

## 8. Risks

- **The two copies drift silently between runs of the conformance suite.** R6 runs in the normal `dotnet test`. A
  protocol change that adds a value fails until both sides have it.
- **Hidden uses in `.cshtml` or generated code.** The Explorer's Razor views compile with the project, so the
  compiler finds them. The JSON source generators are in the projects they serve and follow the namespace change.
- **Specs 002–006 drift if this lands after them.** R8.4 amends them now, while they are drafts.
