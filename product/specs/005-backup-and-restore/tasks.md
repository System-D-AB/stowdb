# 005 — Backup and restore: tasks

> **Implemented 2026-11-28** on the maintainer's instruction ("execute 005 and 006 one by one"), which is taken as
> approval of the spec and the choice of every group. The open question (`not_supported`) is answered as proposed:
> **kept**, because it is not only this endpoint's: `GET /v2/_cluster` on a server that runs alone still raises it.
> Nothing is committed without the maintainer's go-ahead.
>
> Depends on 001. The command line is 006.

## Group A — The engine surface

- [x] **A1** `IStowBackup` and its records per design § 2, in `Stow.Engine` (R7.1). Done when
  `Stow.Engine` builds with no storage reference and the architecture guards pass.
  *Done: `src/Stow.Engine/Engine/IStowBackup.cs`. Done differently: the records are named `BackupSet`,
  `BackupDatabaseEntry`, `BackupOmission`, `BackupProgress`, `BackupListing` (with `Damaged`, which 006 needs),
  `BackupVerification`, `DatabaseVerification`, `BackupPurge`. `CancelRunning` is not on the interface: cancel is the
  server's worker's (`BackupService.Cancel` cancels the token it passed), because the engine's call is the one being
  cancelled. Five typed exceptions are added (`BackupInProgressException`, `BackupSetNotFoundException`,
  `BackupDamagedException`, `BackupFormatException`, `BackupNotConfiguredException`). Architecture 32/32.*
- [x] **A2** `CrystalEngine` implements it per design § 3: backup, running, cancel, list (with the `stale`
  fallback), get, verify, purge, restore as a copy, swap under the gate (R2–R4). Done when each call works against a
  temporary store and root, and a swap leaves in-flight requests on their database.
  *Done differently: implemented by `CrystalBackups` (`src/Stow.Storage.Crystal/CrystalBackups.cs`) over one
  `CrystalEngine` and one root, not by `CrystalEngine` itself, so an engine without a root carries no backup surface.
  The two operations that change what the engine holds open (restore as a copy, swap) are on the engine under its
  gate (`CrystalEngine.Backup.cs`). **There is no writer drain** (none exists in StowDB): the swap removes both views
  from the open map without closing them, so a request that already holds a view finishes on its database and the
  next one opens the swapped name. Shown by `A_backup_taken_while_writes_run_…` (reads through the swapped names); the
  in-flight case is not tested at an exact interleaving. Set times are normalised to UTC (found by the real run: a set
  Crystal has just written carries the local offset, one read from its manifest UTC).*
- [x] **A3** `StowServerOptions.Backup` (`Root`, `RateLimitBytesPerSecond`, `BackgroundOperations`), the composition
  root's start-time check and wiring (R1; design § 2). Done when a relative root, a root inside the data directory, a
  root containing it and a non-empty folder that is not a root are each refused at start, by name.
  *Done: `BackupOptions.Validate` (`Stow.Server`, the path rules) and `CrystalBackups.CheckRoot` (the adapter, a
  non-empty folder must already be a root), both called by `StowLocal` before the store opens;
  `StowServerApp.Build(…, backup:)` registers it. `A_backup_root_that_breaks_the_rules_is_refused_at_start_by_name`
  covers all five cases. `ConfigurationValidator` learns the keys by reflection, with no change. There is no
  `config/stowdb.json` yet (002), so nothing shipped gains the section.*

## Group B — HTTP

- [x] **B1** The endpoints of design § 4, the background worker, `?wait=true`, cancel, and the three new codes
  (R2–R4, R1.2). `POST /v2/_backup` and its `not_supported` answer are removed. Done when each endpoint answers as its
  row says.
  *Done: `Protocol/BackupEndpoints.cs`, `Backups/BackupService.cs` (an `[OperationalHostedService]`), the codes in
  `StowErrorCodes` and `StowErrorMiddleware`. Done differently: a waiting request whose backup is cancelled answers
  `409 conflict` saying so (the design did not say); a body is closed to its own keys (`400 invalid_parameter` naming an
  unknown key); a swap of a database with itself is `400`. The tests that pinned the old stub
  (`BackupAndRestoreIntegrationTests`, `AdminEndpointTests`, the authorization matrix's destructive set) now pin
  `backup_not_configured`.*
- [x] **B2** `/stats` per design § 5. Done when `/stats` shows a running backup and the last outcome, success and
  failure.
  *Done: `backup.running` and `backup.last` (snake_case, as the rest of `/stats`); `null` with no root.*

## Group C — The command line

*Moved to `006-database-tools`.*

## Group D — Proof and documents

- [x] **D1** Integration tests per R9.1. Done when they pass.
  *Done: `tests/Stow.Server.IntegrationTests/BackupEndpointsTests.cs`, 9 tests, all passing: no root (every route);
  the start-time refusals; a new root; a backup while an explicit writer thread writes (200 writes, none refused),
  list, get, quick and deep verify, restore as a copy, swap and read through the swapped names, drop; `202` and
  `Location`; purge; the refusals of R4.2; one at a time, cancel, the waiting request, `/stats`, and shutdown during a
  backup; and SystemD.Crystal's own root lock held at an exact point (listing stale; verify, purge, restore and backup
  refused; a restarted server on an existing root).*
  *Done differently, and why: the first version of the one-at-a-time test slowed a real copy to 1 byte/second and hoped
  to catch it running. It hung. Its live stacks showed SystemD.Crystal inside one database's native copy
  (`NativeRocks.BackupCreate`), which its cancellation does not interrupt, and `CrystalStore.Dispose` waiting for it.
  It was replaced by a hook (`GatedBackup`, a decorator in front of the real `CrystalBackups`) and a seam that holds
  Crystal's real root lock (`CrystalBackups.HoldRoot`, internal, visible to the integration tests only), so both are
  reached at an exact point with no timing (playbook § 5).*
  *Mutation checks: removing the one-at-a-time refusal fails `One_backup_at_a_time_…`; removing the "inside the data
  directory" rule fails `A_backup_root_that_breaks_the_rules_…`. Both restored.*
  *Real run: a throwaway host started the real server with a root on loopback; over HTTP, a backup (`-sys-`, `default`,
  `shop`), list, deep verify, restore as a copy, read through the copy, swap, purge, `_running` 404 and `/stats`.*
  *Whole solution: `dotnet test Stow.slnx` passed **1,389 tests**, 0 failed: Layout 84, Algebra 1, Planning 43,
  Analyzers 16, Storage.Kernel 58, Architecture 32, Server 288, Http.Conformance 87, Client 136, Index.Conformance 39,
  Execution 254, Server.IntegrationTests 351 (342 before, +9).*
- [x] **D2** The protocol file (R8.1), `engineering/backup-and-restore.md` (R8.2, R8.3), `engineering/observability.md`
  and `product/intro.md` (R8.4). Done when each describes what was built, and the protocol conformance test reads the
  new endpoint rows and codes in both directions.
  *Done: protocol § 2 (nine rows, in place of `POST /v2/_backup`), § 3 (three codes), the `admin` row, and a new
  § 5.15 with R2.5's sentence verbatim; the conformance, error-table, access-declaration and authorization-matrix
  suites read them in both directions and pass. `backup-and-restore.md` Tier 1 rewritten with the runbook.*

## Findings, and what is left

- **Cancellation and shutdown wait for the database being copied.** SystemD.Crystal checks its token between steps;
  one database's copy already under way runs to its end, and `CrystalStore.Dispose` waits for it. With a small
  `rateLimitBytesPerSecond` on a large database, a cancel or a shutdown can take as long as that copy. Documented in
  `backup-and-restore.md`. A prompter stop is **a request to SystemD.Crystal**, not a workaround here (playbook § 9).
- **No host can turn backup on from configuration yet.** `StowLocal` takes `BackupOptions` in code, but the
  development host's command line has no setting for it (spec 005 gives it no new surface) and `stowdbs` (002) does not
  exist. Until 002, physical backup is reachable only by a host that embeds `StowLocal`. Whether `stowdb-local` should
  gain a `--backup-root` is the maintainer's to decide.
- **Backups on a standby** (design § 1 names Crystal's capability) are not offered: every backup route is `admin` on
  `*` and a standby refuses it `503 not_primary`, as 003 R3.1 says for `_backup`.
- **`StowAdminClient.CreatePhysicalBackupAsync`** (design § 7) no longer existed; nothing to remove. 006 C1 adds the
  client's backup methods.
- **Open finding, not root-caused: `Cluster.FailoverTests.Scenario_7_goodbye_hands_over_with_nothing_lost` failed once
  under the whole-solution run** (2026-11-28, the run after 006 A and C, 1,394 of 1,395 passing). The node never
  reached its role within the fixture's 60 s (`ClusterFixture.StartAsync`, line 56), and the test took 10 min 39 s, so
  the integration suite ran 18 min 51 s instead of about 8 min. Run alone, the 12 failover tests pass (2 min 21 s);
  the run before it (005) passed all 351. Earlier the same day, a whole-solution run before 005 also had one
  integration failure that passed alone and was not captured. What was checked: no stray process or fixed port was in
  the way (the fixture uses dynamic ports), and a cluster node with no backup root takes no path 005 or 006 changed
  (the store options moved into one method unchanged). That is not proof it is unrelated. It is load-dependent and
  belongs to spec 003's cluster timings (W = 1 s, fence after 2 s); playbook § 5 says to root-cause it, which this
  spec did not.*
  *A second occurrence, the same failure point in another test: the whole-solution run after 006's tool
  (2026-11-28, 1,402 of 1,403) failed `Cluster.ClientFailoverTests.A_not_primary_that_names_the_primary_is_followed_without_a_walk`
  in `ClusterFixture.StartAsync` (a second node not reporting `standby` within 60 s). Run alone, the 36 cluster
  tests pass (7 min 45 s). So the pattern is: a node joining a cluster under the whole run's parallel load takes more
  than the fixture's 60 s. 006's process tests add load of their own (processes and stores in parallel with the other
  suites). Still not root-caused.*

## Amended by other specs

- **2026-10-24, spec 008** (the client and the server own their types): `Stow.Abstractions` no longer exists. `IStowBackup` and its records go in `Stow.Engine` (design § 1, § 2 and task A1 updated). Anything the client returns is a client type.
