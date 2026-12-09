# 005 — Backup and restore

> **Status:** implemented (2026-11-28). Drafted 2026-10-24 (moved from version 1's records). **Decides from:** V63 (physical
> backup is Crystal's backup set), V62 (one StowDB database is one Crystal database: the unit that is backed up and
> restored), V52 (users in `-sys-`, grants in each database), V56 and V17 (admin on `*`), V68 (one engine), V72 (the
> wire). **Depends on:** 001 (one engine; `POST /v2/_backup` refusing with `422 not_supported`). **Followed by:**
> 006-database-tools (the `stowdb backup` and `stowdb restore` verbs, which call these endpoints online).
> **Uses:** SystemD.Crystal's backup and restore as they are (`engineering/backup.md` in Crystal's repository).

## Introduction

StowDB has two tiers of backup ([`../../../engineering/backup-and-restore.md`](../../../engineering/backup-and-restore.md)):

- **Tier 1, physical:** not built. `POST /v2/_backup` refuses with **`422 not_supported`** (001 R3.2), naming
  `_export`. Version 1's checkpoint backup, which it replaces, had no manifest, no checksum, no verify, no retention
  and no restore beyond copying a folder back; it was not carried into StowDB 2.
- **Tier 2, logical:** `_export` and `_import` move one database as a `.stow` archive. It stays as it is.

SystemD.Crystal 1.0 gives Tier 1 what version 1 lacked:
- **incremental online backup sets**, captured while the store serves, one database at a time, with a SHA-256
  manifest written last;
- **quick and deep verify**;
- **retention**;
- **restore**, either all-or-nothing into a new store, or one database restored as a **copy** beside the live one
  and then **swapped** in;
- backups taken on a **standby** (`003-high-availability`), which takes the load off the primary.

This spec puts that behind StowDB's admin API: the engine surface, the endpoints and the protocol. The operator's
command line (`stowdb backup`, `stowdb restore`) is `006-database-tools`, which calls these endpoints when a server
runs and Crystal directly when none does. V63 records the decision: a set holds every live database, `-sys-`
included; the whole server is restored offline into a new data directory; online, one database is restored as a copy
and swapped in; logical export and import stay.

## Requirements

### R1 — The backup root

- **R1.1** `StowServerOptions.Backup.Root` (configuration key `backup.root`) names the backup root: an absolute path,
  neither inside the data directory nor containing it, empty or already a Crystal backup root. A root that breaks
  these rules is refused at start, by name.
- **R1.2** With no root configured, every backup endpoint answers **`422 backup_not_configured`**, naming the setting.
  Logical export and import still work.
- **R1.3** `Backup.RateLimitBytesPerSecond` (default none) and `Backup.BackgroundOperations` (default 2) pass
  through to Crystal.

### R2 — Taking a backup

- **R2.1** `POST /v2/_backups` (admin on `*`) backs up every live database, `-sys-` included, into the root. The
  optional body has a `label`.
- **R2.2** It follows the index-creation pattern:
  - without `?wait`: **`202 Accepted`**, with `Location: /v2/_backups/_running`;
  - with `?wait=true`: **`200`** with the finished set when it ends.
- **R2.3** **One backup at a time.** A second request while one runs answers **`409 backup_in_progress`**, naming
  the running backup's start.
- **R2.4** The server keeps serving throughout: reads, writes and DDL.
- **R2.5** Every write acknowledged before a database's copy began is in the set, whatever the durability. Each
  database is captured at its own moment, and the response and the documentation say so.
- **R2.6** `GET /v2/_backups/_running` returns the running backup's progress (databases done of total, bytes
  copied), or `404 not_found` when none runs.
- **R2.7** A backup that fails or is cancelled leaves no set and earlier sets untouched. Its failure is logged and is
  visible in `/stats`. The server's shutdown cancels a running backup.
- **R2.8** `DELETE /v2/_backups/_running` (admin on `*`) cancels the running backup: **`204`**, or `404 not_found`
  when none runs. R2.7 holds for the cancelled backup.

### R3 — Listing, verifying, keeping

- **R3.1** `GET /v2/_backups` lists the sets, newest first, each with:
  - its id, label and node;
  - its start and completion times;
  - per database: name, size, files and sequence;
  - the databases omitted, and why.
- **R3.2** `GET /v2/_backups/{set}` returns one set, or `404 not_found`.
- **R3.3** `POST /v2/_backups/{set}/_verify` checks a set. The body is `{ "deep": false }` by default:
  - **quick:** the manifest and every file present at its size;
  - **deep:** each database restored to scratch and every block checksum read.

  It returns the result per database. A damaged set is a result, not an error.
- **R3.4** `POST /v2/_backups/_purge` with `{ "keepLast": n }` keeps the newest `n` sets and deletes the rest. It
  returns what was kept and deleted. `n` below 1 is refused.
- **R3.5** While a backup runs, the operations that need the root's lock (verify, purge, restore) answer
  `409 backup_in_progress`. **Listing never waits for a backup:** while one holds the root, it answers from the last
  successful listing, marked `stale`.

### R4 — Restoring one database online

- **R4.1** `POST /v2/_backups/{set}/_restore` (admin on `*`) with `{ "database": "shop", "as": "shop-restored" }`
  restores one database of the set **as a copy**: a new name and a new identity, beside the live database. The
  server keeps serving. It answers `201` with the restored database.
- **R4.2** The new name must be free (`409 conflict`, as creating an existing database answers) and pass the name
  rules. Restoring `-sys-` online is refused (`422 name_reserved`).
- **R4.3** The restored copy is a complete database: its stow_boxes, indexes, statistics, grants (its `-auth-` Crystal
  box) and documents as they were in the set. It is opened like any database.
- **R4.4** `POST /v2/dbs/{db}/_swap` with `{ "with": "shop-restored" }` (admin on `*`) exchanges two databases'
  names in one atomic step (Crystal's `SwapDatabases`).
  - Requests in flight finish against the database they started on.
  - Requests after the swap see the swapped names.
  - Neither database may be `-sys-`.
- **R4.5** Restore as a copy, then swap, then drop the old copy is the documented online rollback of one database.

### R5 — Restoring the whole server offline

**Moved to `006-database-tools`** (its R4, `stowdb restore <set> --to <directory>`). V63's offline restore of every
database, `-sys-` included, into a new, empty data directory is a tool, not an endpoint: no server runs on a directory
being restored.

### R6 — The command line, without a server

**Moved to `006-database-tools`** (its R3: `stowdb backup list | show | verify | purge`, which work on a root with no
server running). Offline compaction (`stowdb compact`) is a later verb of the same dispatcher (006, out of scope).

### R7 — The engine surface

- **R7.1** `IStowBackup` describes the whole surface (backup, running, cancel, list, get, verify, purge, restore as
  a copy, swap), in StowDB types only. The Crystal engine implements it.
- **R7.2** *Void (one engine, V68).* Version 1 answered `not_supported` on an engine without physical backup. StowDB
  has one engine; `/v2/_capabilities`' `unsupportedFeatures` does not list `backup` today and does not gain it.

### R8 — The protocol and the documents

- **R8.1** The protocol file:
  - replaces `POST /v2/_backup` with the endpoints of R2–R4;
  - adds the codes `backup_not_configured`, `backup_in_progress` and `backup_damaged` (`not_supported` is already
    in the table, added by 001);
  - names `_backups` and the database `_swap` in the authorization table's `admin` row, in place of `_backup`;
  - states R2.5's guarantee.
- **R8.2** `engineering/backup-and-restore.md` is rewritten: Tier 1 is Crystal's backup set, its root, verify,
  retention and the online rollback. Tier 2 is unchanged.
- **R8.3** `engineering/backup-and-restore.md` gains the operator's runbook over the API: a nightly backup and
  purge, verifying, rolling back one database. Restoring a whole server is 006's, and its runbook is added there.
- **R8.4** `product/intro.md`'s status no longer lists physical backup as coming.

### R9 — Verification

- **R9.1** The server integration suite covers each endpoint:
  - backup while writes run;
  - list, get and quick verify;
  - cancel a running backup, and no set written;
  - purge;
  - restore as a copy and swap, then read through the swapped name;
  - the refusals of R1.1, R1.2, R2.3 and R4.2.
- **R9.2** *Moved to `006-database-tools`* (its R8.1): the offline restore and the command-line verbs, run as the
  `stowdb` executable.
- **R9.3** No measurement or probe is added.

## Out of scope

- **Scheduled backups inside the server.** Scheduling is the operator's: a scheduler runs `stowdb backup` and
  `stowdb backup purge` (006 R6.4), or calls `POST /v2/_backups` and `_purge`.
- **Backup to object storage.** The root is a filesystem path; copying it elsewhere is the operator's.
- **Point-in-time recovery** between sets.
- **Restoring a database under its own name online.** Restore as a copy, then swap, then drop: R4.5.
- **The command line** (006).

## Answered (maintainer, 2026-10-23 and 2026-10-24)

1. **V63** is adopted as written, and recorded in `decisions.md`.
2. **The old endpoint.** `POST /v2/_backup` is replaced, not kept: nothing has shipped (V67).
3. **A schedule in the server** (`Backup.Schedule`)? No: scheduling is the operator's, made one line by
   `stowdb backup` (006 R6.4).

## Open questions

1. **`not_supported` after this spec.** The backup endpoint is the only thing that raises it today; once this spec
   replaces the endpoint, nothing does. Keep the code in the protocol's table as a general refusal, or remove it?
   Proposed: keep it; removing a published code needs a decision.
   *Answered 2026-11-28: kept, as proposed. The premise did not hold: `GET /v2/_cluster` on a server that runs alone
   still answers `422 not_supported`.*
