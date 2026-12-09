# 006 — Database tools: backup and restore: tasks

> **Implemented 2026-11-28, ahead of 002.** Groups A and C first ("execute 005 and 006 one by one"); then, on the
> maintainer's choice of option 2, groups B and D with every location on the command line (`--dir`, `--root`,
> `--url`, `--token`) until 002's configuration and layout exist: see the addendum in `requirements.md`. Both open
> questions were answered as proposed (one `stowdb`; `stowdb drop` included). Nothing is committed without the
> maintainer's go-ahead.
>
> Needs 002 (dispatcher, loader, exit codes) and 005 (server endpoints for the online path, and the backup records).
> 005 is implemented (2026-11-28).

## Group A — The operations

- [x] **A1** The records this spec adds to 005's in `Stow.Engine` (`BackupRequest`, `RestoredDatabase`,
  `ServerRestore`, the damaged manifests in `BackupListing`) (R7.1; design § 3).
  *Done differently: `ServerRestore` (set, directory, the new store's node id, the databases restored, the users left
  with no grant, and whether the engine made an empty `default`) and `BackupPurgePlan` (kept, deleted, engines deleted,
  dry run). `BackupListing.Damaged` came with 005. `BackupRequest` is not needed (a label, and the root's
  `CrystalBackupSettings`, say it all); `RestoredDatabase` is not needed (a restore as a copy returns 005's
  `DatabaseInfo`).*
- [x] **A2** `CrystalBackups` in `Stow.Storage.Crystal`: offline backup, list, show, verify, purge with dry run,
  restore as a copy, swap, and the whole-server restore with StowDB's open check (R2.3, R3, R4, R5; design § 3, § 4).
  *Done: on the root alone, the static `List`, `Show`, `Resolve` (`latest`), `VerifyAsync` (with a scratch folder),
  `Purge` (with a dry run that never calls Crystal's purge) and `RestoreServerAsync`. Offline backup, restore as a copy
  and swap are 005's instance `CrystalBackups` over an engine the tool opens, so online and offline share one code path.
  `RestoreServerAsync` follows design § 4: `--to` absent or empty, verify (deep on request), a new Crystal store and
  Crystal's all-or-nothing restore (the named databases and `-sys-` always), then `CrystalEngine.Open` and every
  database's catalogue, the users and the grants loaded through StowDB's own open path. The SystemD.Crystal options
  the engine opens a store with moved into one method (`CrystalEngine.StoreOptions`), so the restore opens the new
  store exactly as the engine does.*
  *Found: a partial restore that leaves out `default` gets a new, empty `default` from the engine's bootstrap when the
  directory is first opened. It is reported (`DefaultCreated`) rather than hidden.*
  *Proof: `tests/Stow.Server.IntegrationTests/BackupOfflineTests.cs`, 4 tests, all passing. Two sets are taken by a real
  server, which is then stopped. On the root alone: list, show, `latest`, quick and deep verify, purge dry run and real,
  `--keep 0`. A whole server restored into a new directory is served by a server started on it, with the first set's
  documents, and the clerk reads `shop` with the restored grant and nothing else. A restore of `shop` alone names the
  auditor as left with no grant. Nothing is ever written into a directory that holds anything (the live data
  directory, an occupied folder), and a missing database and set are refused by name.*

## Group B — The tool

- [x] **B1** `ToolContext`: configuration, root, data directory, the refusal of a directory with no store, the
  online/offline probe holding the lock, the token (R1; design § 2).
  *Done differently (option 2): no configuration file; `--dir`, `--root`, `--url` and `--token`/`STOWDB_TOKEN` instead
  (`src/Stow.Tools/ToolContext.cs`). The probe is design § 2's: a directory that does not exist or has no `db-*`
  folder is refused (exit 3) before anything is opened; `CrystalEngine.Open` succeeding means offline, with the lock
  kept for the verb; `StorageLockedException` means online. `--offline` on a held directory is busy (exit 8).*
- [x] **B2** The verbs `backup`, `backup list|show|verify|purge`, `restore` (both forms), `swap`, `drop`, with `latest`,
  confirmation and Ctrl+C (R2–R5; design § 1).
  *Done: `src/Stow.Tools/Verbs.cs`, and the dispatcher, `--help` and `--version` of 002 B1 (`Program.cs`). Online,
  `backup` awaits `StartBackupAsync(wait: true)` on a client with no request timeout while a second request reads
  progress each second; Ctrl+C sends `CancelBackupAsync` and waits for the first to end. Offline, it polls Crystal's
  progress the same way. Confirmation asks for the database's name at a terminal and refuses without `--yes`
  otherwise. Done differently: `--rate-limit` is offline only (online, the server's setting applies, and the tool says
  so); `--scratch` is offline only; an online `purge --dry-run` is computed from the server's listing, which has no dry
  run of its own. The offline swap and restore as a copy go through new static `CrystalBackups.SwapAsync` and
  `RestoreCopyAsync`, the same engine methods the server calls.*
- [x] **B3** Output: human and `--json`, progress on standard error, exit codes `7` and `8` (R6.1–R6.3; design § 6).
  *Done: `Printer.cs` over view records that both the engine's and the client's records map to (`Views.cs`), JSON
  source-generated (`ToolJson`). Sizes in binary units, times local with the offset. Every refusal goes through one
  map to its exit code (`Program.Map`); a server's refusal keeps its code and remedy. `--version` reads the storage
  kernel's version through the adapter (`CrystalEngine.StorageVersion`), so the tool names no SystemD.Crystal type.*
- [x] **B4** `Stow.Tools` references `Stow.Storage.Crystal` and `Stow.Client`; `BoundaryTests` names it as a
  composition root, shown failing first (R7.1; design § 0, § 3).
  *Done: with the project added and the lists unchanged, `BoundaryTests.The_core_and_the_server_meet_only_in_the_adapter`
  and `RepositoryGuardTests.Engine_is_referenced_only_by_the_server_side` failed; then `Stow.Tools` was named in each,
  with the reason, and both pass. It also references `Stow.Engine`, for the offline records.*

## Group C — Online

- [x] **C1** `StowAdminClient`'s backup methods; `CreatePhysicalBackupAsync` removed (R7.2; design § 5). Requires
  005's endpoints.
  *Done: `StartBackupAsync(label, wait)`, `GetRunningBackupAsync`, `CancelBackupAsync`, `ListBackupsAsync`,
  `GetBackupAsync`, `VerifyBackupAsync`, `PurgeBackupsAsync`, `RestoreBackupCopyAsync`, `SwapDatabasesAsync` on
  `IStowAdminClient` and `StowAdminClient`, reading the wire into the client's own records (`BackupSetInfo` and the rest,
  in `AdminModels.cs`, spec 008). "None running" is a success with `null` or `false`, not a failure. Done differently:
  `CreatePhysicalBackupAsync` no longer existed, so there was nothing to remove. A waiting `StartBackupAsync` is bounded
  by the client's request timeout; the tool will set its own.*
  *Proof: `tests/Stow.Server.IntegrationTests/BackupClientTests.cs`, 2 tests, passing, against a real server and root.*

*Whole solution after A and C (2026-11-28): **1,394 of 1,395 passed**, 1 failed: Layout 84, Algebra 1, Planning 43,
Analyzers 16, Storage.Kernel 58, Architecture 32, Server 288, Http.Conformance 87, Client 136, Index.Conformance 39,
Execution 254, Server.IntegrationTests 356 of 357 (+6 tests from this spec). The failure is
`Cluster.FailoverTests.Scenario_7_goodbye_hands_over_with_nothing_lost`, under load only: the 12 failover tests pass run
alone. It is recorded as an open finding in 005's `tasks.md`, not root-caused.*

## Group D — Proof and documents

- [x] **D1** The process tests of R8.1 (design § 8).
  *Done differently (option 2): `tests/Stow.Tools.Tests/StowdbTests.cs`, 8 tests, all passing (28 s). They run the
  built `stowdb.dll` as a process, with standard input redirected and `STOWDB_TOKEN` removed unless given, against
  stores and servers started with the development host, not a published `stowdb` and `stowdbs`. Covered:
  - the dispatcher: `--version`, `--help`, no verb, an unknown verb, an unknown option;
  - offline: backup (the guarantee printed), list newest first, show `latest`, deep verify, purge with and without a
    dry run, `--keep 0`, a missing set;
  - a whole server restored into a new directory and served by a server started there, with its documents and the
    clerk's grant; a non-empty `--to`; a partial restore naming the user left with no grant;
  - the offline rollback: restore as a copy, swap refused without `--yes` and nothing changed, swap, drop, and the
    data read back; `-sys-` refused as a copy;
  - online, with a server on the directory: backup (it says it went online), list with no `--root` and the token from
    `STOWDB_TOKEN`, verify, restore as a copy, swap, drop; `--offline` on the held directory (exit 8); no token
    (exit 2, naming both places); a refused token (exit 4);
  - exit 3 for an empty and a missing directory, with nothing created; exit 7 for a set with a data file deleted, by
    verify and by restore; exit 8 while Crystal's own root lock is held (`CrystalBackups.HoldRoot`, internal, visible
    to this project too).*
  *Mutation check: removing the "holds no StowDB store" refusal fails
  `A_directory_with_no_store_is_unusable_and_the_tool_never_creates_one`. Restored.*
  *Real run, by hand: the development host on loopback with a seeded `shop`; `stowdb backup --dir … --url …` went
  online and relayed `backup_not_configured` with its remedy (exit 2, the development host has no root); then, the
  server stopped, offline `backup`, `backup list`, `backup purge --dry-run` and `restore --to` printed as designed,
  and a second `restore --to` into the now-filled directory was refused (exit 2).*
- [x] **D2** The tools guide: every verb, the online/offline rule, the rollback, scheduling with Task Scheduler and
  cron (R6.4). `engineering/backup-and-restore.md` names the tools; its runbook (005 R8.3) uses them and gains the
  restore of a whole server.
  *Done: `engineering/distribution/tools-README.md` (the template 002 ships into `tools\{line}\README.md`), named
  in `product/intro.md`'s table; `backup-and-restore.md` names the tool and gains the whole-server runbook.*
- [x] **D3** Apply design § 7's amendments to 002; record in this file what was done differently.
  *Done as a dated addendum in 002's `requirements.md`, not by rewriting it (playbook § 4): `Stow.Tools` exists with
  these verbs; what 002 still owes the tool (the line's configuration, `config\admin.token`, the self-contained
  publish, and the development host's rename to `stowdb-local`); the extra references.*

*Whole solution after B and D (2026-11-28): **1,402 of 1,403 passed**, 1 failed: Algebra 1, Layout 84, Planning 43,
Analyzers 16, Architecture 32, Server 288, Http.Conformance 87, Client 136, Storage.Kernel 58, Index.Conformance 39,
Tools 8 (new), Execution 254, Server.IntegrationTests 356 of 357. The failure is
`Cluster.ClientFailoverTests.A_not_primary_that_names_the_primary_is_followed_without_a_walk`, the same failure point
as the earlier one (a cluster node not joining within the fixture's 60 s, under load only; the 36 cluster tests pass
alone). Recorded in 005's `tasks.md`; not root-caused.*

## What is left

- **The cluster tests under load** (above): a spec 003 finding to root-cause.
- **002's part:** the configuration file and discovery, `config\admin.token`, the install layout and the
  self-contained publish. Until then every location is on the command line.
- **Two commands named `stowdb`:** the development host's `dotnet tool` command is still `stowdb` (002 R11.1 renames
  it `stowdb-local`). The tools guide says so.
- **Ctrl+C** cancels as R2.5 says, but is not covered by a process test (a test cannot send Ctrl+C to a child process
  portably); the cancel it sends is 005's, which `One_backup_at_a_time_…` covers at the server.

## Amended by other specs

- **2026-10-24, spec 008** (the client and the server own their types): `Stow.Abstractions` no longer exists. The records go in `Stow.Engine` for the offline path, and `StowAdminClient` reads the same fields into its own records; both print through one formatter (design § 3 and task A1 updated).
- **2026-11-29, spec 002** (approved; the tools are their own archive of the same release, V69 as amended): R1.1's
  relative discovery (`..\..\server\{line}\config\stowdb.json`) is replaced by `--config`, else `STOWDB_CONFIG` (002
  R7.2 as amended); R1.4's third token place is `admin.token` beside that file (002 R7.3). The tools guide ships in
  the tools archive, not in `tools\{line}\`. 002 B1 and B2 build this; nothing in this spec changes until then.
