# 001 — Import from version 1

> **Status:** implemented 2026-10-24. **Decides from:** V71 (this is StowDB 2; only what version 1 proved is carried),
> V67 (no compatibility with version 1's repository), V61, V62 (StowDB on SystemD.Crystal), V68 (one engine, one
> name), V70 (boxes; `stow_box` in internal text), V72 (`/v2/dbs/{db}/boxes/{box}/…`). **Depends on:** nothing.

## Introduction

StowDB 2 starts from version 1's code on SystemD.Crystal. Version 1's repository also holds what version 2 does not
carry: earlier storage engines and their tests, an engine switch, spikes and probes, measurements of retired designs,
dead code, and names that predate decisions V68, V70 and V72.

This spec brings the code across **selectively**: only what StowDB 2 keeps is copied, then it is cleaned and renamed
here, in small steps, each leaving the solution building and every suite green. Version 1's repository is not changed;
it stays a working reference while version 2 is brought up.

When this spec is done, the code agrees with the documents already in `product/` and `engineering/`: one engine, one
name per thing, stow_boxes, and protocol v2.

## Requirements

### R1 — Copy only what survives

- **R1.1** Copied from version 1 (an allowlist; nothing else is copied):

  | Kind | Copied |
  |---|---|
  | Source | `Stow.Abstractions`, `Stow.Analyzers`, `Stow.Client`, `Stow.Explorer`, `Stow.Server`, `Stow.Server.Local`, `Stow.Storage.Crystal`, and the six projects under `src/Crystal/` (renamed by R4) |
  | Tests | `Stow.Analyzers.Tests`, `Stow.Client.Tests`, `Stow.Http.Conformance`, `Stow.Index.Conformance`, `Stow.Server.IntegrationTests`, `Stow.Server.Tests`, `Stow.LoadHarness`, and the six projects under `tests/Crystal/` (renamed by R4) |
  | Samples and assets | `samples/Stow.Data.Sample`, `assets/logo` |
  | Root | `.editorconfig`, `.gitignore` (trimmed, R7.3), `global.json`, `Directory.Build.props`, `Directory.Packages.props` (trimmed, R2.4) |

- **R1.2** Never copied: build output (`bin/`, `obj/`), IDE state, run data, version 1's internal records, agent
  files, and any project not in R1.1.
- **R1.3** The solution file `Stow.slnx` lists exactly the copied projects.
- **R1.4** After the copy, before any change, the solution builds. Tests that need what was not copied fail to build or
  fail; R2 removes them.

### R2 — One engine

- **R2.1** The engine selection is removed: `StowEngineKind`, `StowEngines`, the `--engine` option, the `STOW_ENGINE`
  variable, the `stow.engine` and `stow.format_version` files, `EngineMismatchException`, the format-version check,
  and every reference from `Stow.Server.Local` to a project not copied. `StowLocal` opens `CrystalEngine`, and only it.
- **R2.2** The test helpers for the switch are removed (`tests/Shared/SkipOnEngine.cs`, `EngineDifferences`,
  `EngineUnderTest`, the both-engines script), and the tests that opened another engine open `CrystalEngine`.
- **R2.3** Tests that describe only a retired engine are removed: every test skipped on Crystal as a recorded
  difference, every test that constructs a retired engine or reads its files, and every test with a constant skip.
  **After R2, no suite skips a test for an engine.**
- **R2.4** `Directory.Packages.props` lists only the packages the copied projects use, and the `SystemD.Crystal` pin.
- **R2.5** Exceptions and error codes that only a retired engine raised are removed from code where nothing raises
  them and the protocol does not publish them. Those the protocol still publishes (`slot_pool_exhausted`, the
  whole-index direction rule) stay, as `decisions.md` § *Rules still enforced, under review* records.

### R3 — Dead code

- **R3.1** Removed: the server's `Program.Main` that only refuses to start (`Stow.Server` becomes a library), the
  no-op WAL sync service, the no-op index-build service and its entry in `/health/ready`, the placeholder background
  services file, the statistics-text parser and its tests, the replication operation and role wording and the
  `replication` capability, the synchronous `IDocumentStore` contract, the unused `IStowBackup`/`BackupResult` types,
  and types nothing references (the unused statistics, encoding, Explorer and JSON-context types; `IndexState`
  values nothing sets).
- **R3.2** `POST /v2/_backup`, which today answers `200` and writes nothing, **refuses** with `422 not_supported`,
  naming SystemD.Crystal backup sets as the coming replacement. A silent success is a defect, not a behaviour to keep.
- **R3.3** The second, older pair of health routes (`/health`, `/ready` in the stats endpoints) is removed; the
  protocol's `/health/live` and `/health/ready` remain.

### R4 — One name per thing

- **R4.1** Projects renamed, with folders, namespaces, assembly names and `InternalsVisibleTo`:

  | Version 1 | StowDB 2 |
  |---|---|
  | `src/Crystal/Crystal.Algebra` | `src/Stow.Algebra` |
  | `src/Crystal/Crystal.Algebra.Reference` | `src/Stow.Algebra.Reference` |
  | `src/Crystal/Crystal.Planning` | `src/Stow.Planning` |
  | `src/Crystal/Crystal.Execution` | `src/Stow.Execution` |
  | `src/Crystal/Crystal.Storage` | `src/Stow.Layout` |
  | `src/Crystal/Crystal.Storage.Kernel` | `src/Stow.Storage.Kernel` |
  | `tests/Crystal/Crystal.*.Tests` | `tests/Stow.Algebra.Tests`, `Stow.Planning.Tests`, `Stow.Execution.Tests`, `Stow.Layout.Tests`, `Stow.Storage.Kernel.Tests`, `Stow.Architecture.Tests` |

- **R4.2** Types renamed: `CrystalCatalog` → `Catalog`, `CrystalIds` → `DocumentIds`, `SlotType` → `FieldType`,
  `SlotValue` → `FieldValue`, `CrystalAsyncConventionTests` → `AsyncConventionTests`,
  `CrystalCollectionRecoveryTests` → `BoxRecoveryTests`. Types that adapt the library keep its name (`CrystalEngine`,
  `CrystalEngineOptions`, `CrystalDatabase`, `Stow.Storage.Crystal`).
- **R4.3** The two `Directory.Build.props` under `src/Crystal/` and `tests/Crystal/` fold into the root one, keeping
  only settings still needed.

### R5 — Boxes and protocol v2

- **R5.1** **Collection becomes box** everywhere public (V70): routes, JSON fields, error bodies and messages, the
  client API (`IDocumentBox<T>`, `Box<T>()`, `[Box("…")]`, `CreateBoxAsync`, …), the Explorer, the analyzers'
  diagnostics, the sample, the load harness. Code identifiers follow (`BoxInfo`, `CreateBoxAsync`, `RenameBoxAsync`,
  …). No `collection` remains as a synonym; xUnit's own `ICollectionFixture` names are not StowDB's and stay.
- **R5.2** **The wire is v2** (V72): every route under `/v2/`; the database segment is `dbs`
  (`/v2/dbs/{db}/boxes/{box}/…`); the listing alias is `/v2/_dbs`; `_capabilities` reports `"protocol": "v2"`. Nothing
  is served at `/v1/`. The client, Explorer, harness and sample call the new paths.
- **R5.3** Internal text says **stow_box** (V70): every code comment and XML documentation comment that means StowDB's
  box writes `stow_box`; SystemD.Crystal's is a *Crystal box*. Identifiers are not changed by this rule.
- **R5.4** The protocol conformance suite reads `engineering/STOW-PROTOCOL.md` as it now is and passes in both
  directions.

### R6 — Guards

- **R6.1** `Stow.Architecture.Tests` enforces, by allowlists rather than lists of forbidden names:
  - every project, namespace and assembly starts with `Stow`;
  - only `Stow.Storage.Kernel` and `Stow.Storage.Crystal` reference `SystemD.Crystal`, and `Stow.Abstractions`,
    `Stow.Server` and `Stow.Client` reference no storage project;
  - every package referenced is in `Directory.Packages.props`, which holds an approved list;
  - `IStowEngine` exposes no storage type;
  - the async rules: no blocking waits on async work anywhere in `src`, and the inline-call rule for Crystal.
- **R6.2** Each guard is shown to fail with a violation planted, then the violation removed.

### R7 — The repository's own files

- **R7.1** `README.md` for StowDB 2: what it is, a quick start on the new paths and names, links to `product/` and
  `engineering/`. `CONTRIBUTING.md`: layout, build, tests, the protocol rule, pointing to the playbook.
- **R7.2** `AGENTS.md`: the one agent file, pointing to `product/playbook.md`, with the rules every agent must not miss
  (no code without a spec; never commit without approval; stow_box; one protocol file; the async rules).
- **R7.3** `.gitignore` without version 1's internal folders; version 2 keeps agent working files and local tool
  instructions out of the repository (playbook § 10).
- **R7.4** The product version is **2.0.0** (`Directory.Build.props`); `--version` and `_capabilities` report it.
- **R7.5** No file in the repository names a storage engine or database other than SystemD.Crystal, outside package
  identifiers the build needs.

### R8 — Proof

- **R8.1** After each group, `dotnet build` and `dotnet test` on the whole solution pass; the counts are recorded in
  `tasks.md` beside the group.
- **R8.2** At the end, the HTTP load harness runs for 3 minutes at 10 connections with `--verify` against a Release
  build: zero errors and zero wrong answers. The numbers are recorded with their conditions (durability, build, host).
- **R8.3** The engineering documents are checked against the code: a statement that no longer holds is corrected in
  the same change.

## Out of scope

- Changing a rule recorded as *still enforced, under review* (V32, V33.1, V33.2).
- New features: server distribution, backup and restore, high availability, scale-out reads. Each is its own spec.
- The `_explain` placeholders (fixed `kind`, `direction`, `estimated_matches`) and `_queryable`'s `prefix` on
  non-string range indexes: recorded as defects in `tasks.md`, fixed by their own spec.
- Committing. Nothing is committed without the maintainer's go-ahead.

## Open questions

None.
