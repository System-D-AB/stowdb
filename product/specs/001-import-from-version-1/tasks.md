# 001 — Import from version 1: tasks

> **Implemented 2026-10-24**; every task done, nothing committed. Approved 2026-10-24 by the maintainer ("yes do that"): write this spec, then carry it out. Nothing is committed
> without the maintainer's go-ahead.

## Group A — Copy

- [x] **A1** Copy the allowlist of R1.1 with build output, IDE state and run data excluded; write `Stow.slnx` from the
  copied projects (R1.1–R1.3). Done when the solution restores and builds.
  *Done 2026-10-24: 27 projects. Build failed only on the dev host's reference to an engine not copied (removed by B1), as R1.4 expects. **Incident:** later, the copy script was re-run by mistake to regenerate `Stow.slnx`; it re-copied the allowlist over the work of B and C. Recovered by replaying B and C from their saved scripts (identical results: the same 18 tests removed, the same files changed) before D continued; `Stow.slnx` is now written by a separate script that copies nothing.*

## Group B — One engine

- [x] **B1** Remove the engine selection from `Stow.Server.Local` and its callers; `DataDirectory` per design § 3
  (R2.1).
  *Done.*
- [x] **B2** Remove the switch's test helpers; tests open `CrystalEngine`; delete the tests of R2.3 (R2.2, R2.3).
  *Done: 18 tests removed (index conformance 5; integration 13, two files left empty and deleted); the refusal baseline is the one file `unadvertised-refusals-baseline.json`.*
- [x] **B3** Trim `Directory.Packages.props` (R2.4); remove exceptions and codes nothing raises and the protocol does
  not publish (R2.5). Done when the solution builds, every suite passes and none skips for an engine.
  *Done: 18 packages remain. `EmbeddedEngineUnavailableException` and its `engine_unavailable` mapping removed. Kept as published (R2.5): `slot_pool_exhausted`, `format_version`, the whole-index direction rule. Suites green except the four protocol-shape tests, which read the v2 protocol document and pass after E.*

## Group C — Dead code

- [x] **C1** Remove the dead and no-op code of R3.1.
  *Done. Kept, differently from R3.1: the `replication` entry of `_capabilities`' **unsupported** features, which is true; `IndexState.Retired` and `Swapping` (wire-visible enum, left for the decision on V13's swap). Removed also: the `WalStream` operation and its authorizer branch and test. `/health/ready`'s service list is now empty.*
- [x] **C2** `POST /v2/_backup` refuses with `422 not_supported` (R3.2; design § 6).
  *Done: `not_supported` (422) added to `StowErrorCodes`, its `All` list and the protocol's error table.*
- [x] **C3** Remove the older health routes (R3.3). Done when green.
  *Done; the four tests that used the old routes or the old backup answer were updated. Suites green except the four protocol-shape tests.*

## Group D — Renames

- [x] **D1** Project renames of R4.1 and the folded `Directory.Build.props` (R4.1, R4.3).
  *Done. Namespace consequence: `Stow.Storage.Kernel` is no longer nested under the layout's namespace, so kernel files import `Stow.Layout`, alias `KeyRange` and `KeyValue` (also SystemD.Crystal names), and name `Stow.Layout.Layout.DocumentCodec` in full. Architecture tests restated with an explicit core-project set; the internal-reference guard now scans all of `src` and `tests` and found two reports written to version 1's internal folders, now `artifacts/conformance/`.*
- [x] **D2** Type renames of R4.2. Done when green.
  *Done differently: `CrystalCatalog` → **`StowCatalog`** (`Catalog` clashes with its namespace `Stow.Layout.Catalog`); `SlotValue` → **`TypedValue`** (`FieldValue` is the reference evaluator's). Others as written. Counts: Algebra 1, Planning 43, Layout 83, Architecture 18, Analyzers 6, Server 186, HTTP conformance 83, Index conformance 39, Client 29, Kernel 58, Execution 247, Integration 238 of 242 (the four protocol-shape tests).*

## Group E — Boxes and protocol v2

- [x] **E1** Collection → box in public names and identifiers (R5.1).
  *Done by a script with framework names held aside (`System.Collections`, `ICollection`, `IServiceCollection`, xUnit's `[Collection("…")]` for its three named collections, `collation`, `collapse`): 161 files rewritten, 6 files and folders renamed (the Explorer's `Pages/Databases/Boxes`). Two files collapsed a name string and a stow_box definition into one `box` and were rebuilt from version 1 with the string as `boxName` (`stowBox` for the catalogue record in `RecoverAsync`). Operator-facing repair messages say box and Crystal box. Crystal's own `BoxInfo` and `BoxNotFoundException` caused no clash.*
- [x] **E2** Routes to `/v2/` and `dbs`; client, Explorer, harness, sample, fixtures follow (R5.2).
  *Done in the same script: `/v1/databases` → `/v2/dbs`, `/v1/_databases` → `/v2/_dbs`, `/v1/` → `/v2/`, `ProtocolVersion` "v2", the access middleware's fail-closed prefix `/v2`. The Explorer's own UI routes (`/databases/…/boxes/…`) are not the API and keep `databases`.*
- [x] **E3** Protocol conformance green against the v2 protocol in both directions (R5.4). Done when green.
  *Done: every suite green; protocol conformance passes in both directions against the v2 document. Counts: Algebra 1, Planning 43, Layout 83, Architecture 18, Analyzers 6, Server 186, HTTP conformance 83, Index conformance 39, Client 29, Kernel 58, Integration 242, Execution 247 (1 035 tests, none skipped).*

## Group F — Comments and guards

- [x] **F1** `stow_box` in comments (R5.3).
  *Done. Outside the storage core, a script converted 119 comment lines (code, strings, identifiers, XML tags and code spans untouched; two wrong hits restored: a .NET collection in the client's expression visitor, and the `[Box]` attribute named in the analyzer). In `Stow.Layout`, `Stow.Storage.Kernel`, `Stow.Storage.Crystal` and their tests, where "box" meant both a stow_box and a Crystal box, each of 96 comment lines was decided by reading it (an agent, comments only, verified by diff and build). Comments citing an internal agent file now cite the playbook (§ 6).*
- [x] **F2** Allowlist architecture tests, each shown failing with a planted violation (R6). Done when green.
  *Done: `RepositoryGuardTests` (project and namespace prefixes; the approved package list, which `Directory.Packages.props` must equal; public projects reach no storage project and never `SystemD.Crystal`; `Stow.Abstractions` references nothing; blocking waits only in a `Dispose` bridge or a line marked BOOTSTRAP, over all of `src`). `BoundaryTests` restated without retired engines (the core set; only the storage projects reference `SystemD.Crystal`). **Each guard shown failing** with a planted violation (a namespace outside Stow, an unapproved package, a public project reaching `Stow.Layout`, a reference from Abstractions, a blocking wait, `SystemD.Crystal` in `Stow.Planning`), then passing once restored. 26 architecture tests.*

## Group G — Repository files

- [x] **G1** `README.md`, `CONTRIBUTING.md`, `AGENTS.md`, `.gitignore`, version 2.0.0 (R7.1–R7.4).
  *Done: `README.md` (v2 paths, `[Box]`, `Box<T>()`, `CreateBoxAsync`), `CONTRIBUTING.md`, `AGENTS.md` (the one agent file), `.gitignore` (agents' local files ignored, `AGENTS.md` kept; reports under `artifacts/`), version 2.0.0; `_capabilities` reports `"server": "2.0.0"`, `"protocol": "v2"`.*
- [x] **G2** A scan finds no other storage engine or database named anywhere (R7.5).
  *Done: no file names another storage engine or database (scan of every source, project, document, page and data file). `src` and the sample by one agent (user-facing messages now state StowDB's own rules, e.g. "An index has one direction for all its fields"; the always-null `QueryExplainResult.Sql` removed, the wire unchanged); the tests by two agents (test names, leak checks now against storage names and exception text, the load harness's report and options). A stray report written by an earlier run into `engineering/internal/` was deleted.*

## Group H — Proof

- [x] **H1** Whole-solution build and test, counts recorded (R8.1).
  *Done: build clean; **1 043 tests pass, none skipped**: Algebra 1, Planning 43, Layout 83, Architecture 26, Analyzers 6, Server 186, HTTP conformance 83, Index conformance 39, Client 29, Kernel 58, Integration 242, Execution 247.*
- [x] **H2** The 3-minute load run at 10 connections with `--verify` (R8.2).
  *Done 2026-10-24: Release `Stow.Server.Local`, Buffered durability, fresh directory, load generator on the same host; 4 databases, 8 boxes, 24 indexes; 65 % reads, 25 % inserts, 7 % updates, 3 % deletes. **3 759 685 operations in 180 s, 20 887 ops/s, p50 0,4 ms, p99 2,7 ms, 0 errors. 0 wrong answers:** 2 443 887 query answers (36,5 M items) checked in flight, 120 536 read-backs, 830 720 documents scanned against the record, 1 665 276 index ids compared. The same run on version 1 the day before gave 15 419 ops/s; runs on this host vary, so the difference is not attributed.*
- [x] **H3** Engineering documents checked against the code and corrected (R8.3).
  *Done: `observability.md` (the removed health pair), `server-host.md` (no background service runs today), `backup-and-restore.md` (`not_supported`); the protocol was changed with C2 and C3.*

## Defects found, not fixed here

- `_explain` returns fixed `kind: "RangeScan"`, `direction: "Forward"`, `estimated_matches: 2`.
- `_queryable` advertises `prefix` on non-string range indexes, which the translator refuses.
- The load harness's V32 suite flags a plan as at risk when its text contains `NATURAL` or `SORT`; StowDB's `_explain`
  never says `NATURAL`, so a full scan of a stow_box (`box <name>`) is not flagged.
- `StowAdminClient.CreatePhysicalBackupAsync` calls `POST /v2/_backup`, which now refuses; it goes with the backup spec.
- `/health/ready` keeps the background-service mechanism with an empty list.
