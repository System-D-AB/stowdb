# 006 — Database tools: backup and restore

> **Status:** implemented (2026-11-28), ahead of 002, with every location on the command line (addendum below). Drafted
> 2026-10-24 (moved from version 1's records). **Decides from:** V69 (the tools
> tree `tools\{line}\` and its executable `stowdb`), V63 (physical backup is a SystemD.Crystal backup set; backup and
> restore are operator tools), V68 (one engine), V52 (users in `-sys-`, grants in each database). **Depends on:**
> 002-server-distribution (the `stowdb` dispatcher, the shared configuration loader, the exit codes, the line
> layout), 005-backup-and-restore (the server's backup endpoints, which the online path calls, and the backup records).
> **Uses:** SystemD.Crystal's backup and restore as they are (`CrystalStore.BackupAsync`, `RestoreAsync`,
> `SwapDatabases`, `CrystalBackupRoot.ListSets`, `DamagedManifests`, `VerifyAsync`, `Purge`; `engineering/backup.md`
> in Crystal's repository). StowDB adds no backup format of its own.

## Introduction

002 ships `tools\{line}\bin\stowdb` with an empty verb list (002 R7.2). This spec gives it the operator's backup and
restore: take a set, list it, verify it, keep the newest few, restore a whole server into a new data directory, and
roll back one database while the server runs.

Everything that touches data is Crystal's. A set is a Crystal backup set in a Crystal backup root; StowDB's part is to
find the root and the server, choose online or offline, check that what it restored is a StowDB data directory it can
serve, and say what happened in an operator's words.

## One utility, not two

**Proposed: one executable, `stowdb`, with `backup` and `restore` verbs** (awaiting the maintainer's confirmation; it
is open question 1). The reasons:

- **They share everything but the last call:** finding the line's configuration and backup root, the server's address
  and admin token, the online-or-offline choice, the format check, the exit codes, the output. Two executables would
  carry two copies of that or a third library both depend on.
- **Restore needs backup's verbs.** An operator restoring first lists the sets and verifies the one they chose; a
  restore-only tool would need `list` and `verify` too.
- **Crystal's API is one surface** (a store that backs up and restores, a root that lists, verifies and purges), and
  the tool mirrors it.
- **V69 and V63 already name one:** `stowdb` in `tools\{line}\bin\`, with `stowdb backup` and `stowdb restore` as its
  verbs. The later tools (`compact`, a catalogue `check`) join the same dispatcher.

Two executables would buy nothing an operator sees: `stowdb backup` and `stowdb restore` already read as two tools.

## Requirements

### R1 — Finding the root, the data and the server

- **R1.1** A verb reads the configuration of its own line's server (`..\..\server\{line}\config\stowdb.json`, then
  002's discovery, 002 R3.2 and R7.3) unless `--config <path>` is given. From it: the data directory, the backup root
  (`backup.root`, 005 R1.1), the API endpoint and TLS.
- **R1.2** `--root <path>` overrides the backup root; `--dir <path>` overrides the data directory. A verb that needs
  a root and has none says which setting or option to give.
- **R1.3** **Online or offline is decided, never declared.** The tool tries the data directory's store lock: held
  means a server runs on it, and the verb goes **online**, through that server's HTTP API (005); free means
  **offline**, and the verb opens the store itself and holds the lock until it ends, so a server cannot start under
  it. `--online` and `--offline` force the choice and fail by name when it cannot hold (an online verb with no server
  answering; an offline verb on a held directory).
- **R1.4** **Online, the tool authenticates as an admin:** `--token <t>`, else `STOWDB_TOKEN`, else the line's
  `config\admin.token` (002 R6). With none readable it says which three it tried.
- **R1.5** A verb refuses a backup root, set or data directory of **another line's format** before touching it, naming
  both formats (the set manifest's `versions`, `stowdbs --version`'s storage line, 002 R1.3).

### R2 — `stowdb backup`: take a set

- **R2.1** `stowdb backup [--label <text>] [--rate-limit <MB/s>]` takes a set of every live database, `-sys-`
  included (V63), into the root.
- **R2.2** **Online:** `POST /v2/_backups?wait=true` on the running server, printing progress from
  `GET /v2/_backups/_running` every second (databases done of total, bytes copied). The server keeps serving.
- **R2.3** **Offline:** opens the store and calls `CrystalStore.BackupAsync`, with the same progress from
  `StoreStatus.Backup`.
- **R2.4** On success it prints the set: id, label, each database's name, size, files and sequence, and anything
  omitted with Crystal's reason (`dropped`, `replaced`). The guarantee is printed once, in words: *every write
  acknowledged before a database's copy began is in the set; each database is captured at its own moment.*
- **R2.5** Ctrl+C cancels: online, the tool asks the server to cancel (`DELETE /v2/_backups/_running`, 005 R2.8);
  offline, the token stops Crystal's copy. Either way no set is written and earlier sets are untouched, and the tool
  says so.
- **R2.6** A backup already running (online, or another tool holding the root) is refused with `409
  backup_in_progress`'s message, naming when it started or that another process holds the root.

### R3 — `stowdb backup list | show | verify | purge`

- **R3.1** `stowdb backup list` lists the root's sets, newest first: id, label, completed, databases, total size; and
  any damaged manifest Crystal reports (`DamagedManifests`), marked damaged. It needs no server and no data
  directory: it opens the root (`CrystalBackupRoot.Open`). While a backup holds the root, online it asks the server
  (which answers from its last listing, marked stale, 005 R3.5); offline it says the root is busy.
- **R3.2** `stowdb backup show <set>` prints one set in full: the manifest's versions, node, start and completion,
  every database and every omission.
- **R3.3** `stowdb backup verify <set> [--deep] [--scratch <dir>]`: Crystal's quick or deep verify, printed per
  database (`ok`, or Crystal's problem). `--deep` warns first that it restores each database to scratch (the space it
  needs: the largest database's size) and reads every byte.
- **R3.4** `stowdb backup purge --keep <n>` keeps the newest `n` complete sets and deletes the rest (Crystal's
  `Purge`), printing what was kept and deleted. `n` below 1 is refused. `--dry-run` prints what would go and deletes
  nothing.
- **R3.5** `latest` names the newest complete set wherever a set id is taken.

### R4 — `stowdb restore`: a whole server, offline

- **R4.1** `stowdb restore <set> --to <directory>` restores **every database of the set**, `-sys-` included, into a
  **new data directory**: one that does not exist or is empty. All or nothing (Crystal's restore): a failure leaves the
  directory without a usable store and says so.
- **R4.2** It never writes into a data directory that holds a store, whether or not a server runs on it. Replacing the
  live data is the operator's step: stop the server, point `dataDir` at the restored directory (or swap the folder
  names), start it. The tool prints those steps with the paths filled in.
- **R4.3** Before restoring it quick-verifies the set; `--deep` deep-verifies first.
- **R4.4** **After Crystal's restore, StowDB checks what it restored:** it opens the new directory with StowDB's
  engine and loads every database's catalogue, the users and the grants, and refuses (exit `7`) on anything it cannot
  load, naming the database. A directory that passes is one `stowdbs` starts on.
- **R4.5** The restored server is **its own node** (Crystal gives a new store its own node id). A restored
  replicated database starts a fresh replication history (Crystal's `engineering/backup.md` § 6); the output says
  that standbys must rejoin from it (`003-high-availability`).
- **R4.6** `stowdb restore <set> --to <dir> --database <name>…` restores only the named databases into the new
  directory, with `-sys-` always included so its users exist. Grants live in each database (V52), so a database left
  out takes its grants with it; the output names every user left with no grant in the restored directory.

### R5 — `stowdb restore`: one database as a copy, and the swap

- **R5.1** `stowdb restore <set> --database <name> --as <new name>` restores one database **as a copy** (a new name
  and a new identity) beside the live one. **Online** through `POST /v2/_backups/{set}/_restore` (005 R4.1);
  **offline** by opening the store and calling `RestoreAsync` with `Rename` and `NewIdentity`. `-sys-` is refused as a
  copy (005 R4.2). The new name must be free and pass the name rules.
- **R5.2** `stowdb swap <database> --with <other>` exchanges two databases' names in one step: online through
  `POST /v2/dbs/{db}/_swap` (005 R4.4), offline by `SwapDatabases`. It asks for confirmation, naming both, unless
  `--yes`.
- **R5.3** The rollback of one database is three commands, printed by `restore --as` when it finishes:
  `stowdb swap shop --with shop-restored`, check, `stowdb drop shop-restored` — the last through the server's
  `DELETE /v2/dbs/{db}` (online) or the engine (offline). `drop` asks for confirmation unless `--yes`.

### R6 — Output, exit codes, scripting

- **R6.1** Human text by default; `--json` prints one JSON document (the set, the verify result, the restore result)
  for schedulers and scripts. Progress goes to standard error, so `--json` output stays clean.
- **R6.2** Exit codes are 002's register (002 R1.7: `0` success, `1` unexpected, `2` configuration invalid, `3` data
  directory unusable, `4` privilege insufficient, `6` platform unsupported) plus **`7` damage found** (a verify that
  found a problem, a restore whose check refused) and **`8` busy** (a backup running, the root or directory held). A
  scheduler alerts on non-zero.
- **R6.3** Every refusal names the cause and the way forward, as the server's errors do.
- **R6.4** The tools guide (`tools\{line}\README.md`, 002 R7.4) documents each verb, the online/offline rule, and
  scheduling: a nightly `stowdb backup --label nightly` and `stowdb backup purge --keep 7`, with a Windows Task
  Scheduler and a cron example. Scheduling is the operator's (005, *Answered* 3), made one line by the tool.

### R7 — Where the code lives

- **R7.1** The operations that call SystemD.Crystal live in `Stow.Storage.Crystal` (with `Stow.Storage.Kernel`, the
  only StowDB projects that reference the package, playbook § 9): `CrystalBackups` (offline backup, list, show,
  verify, purge, restore into a new directory, restore as a copy, swap) in StowDB's own records. `Stow.Tools`
  references it and never `SystemD.Crystal` directly; the guard on `SystemD.Crystal` references stays as it is.
- **R7.2** The online path uses `Stow.Client`'s admin client, which gains 005's endpoints and loses
  `CreatePhysicalBackupAsync`, whose endpoint (`POST /v2/_backup`) 005 removes.
- **R7.3** The restore check of R4.4 is `CrystalEngine` opened on the new directory and every database opened through
  it: the same code the server runs.

### R8 — Proof

- **R8.1** Tests run the `stowdb` executable (a published build) against a temporary line layout:
  - offline: backup, list, show, quick and deep verify, purge with `--dry-run` and without, restore into a new
    directory, and a server started on that directory serving the same documents, users and grants;
  - online: the same backup and restore-as-copy against a running `stowdbs`, writes running during the backup, then
    swap and read through the swapped name;
  - the refusals: a non-empty `--to`, a held directory with `--offline`, a missing token online, another line's set,
    a damaged manifest, `--keep 0`;
  - exit codes `7` (a set with a deleted table file fails deep verify) and `8` (a second backup while one runs).
- **R8.2** No measurement or probe is added.

## Out of scope

- The server's endpoints themselves (005).
- Compact and a catalogue check (`stowdb compact`, `stowdb check`): later verbs of the same dispatcher.
- Encryption, compression and remote targets for the root (Crystal has none; the operator copies the root).
- Point-in-time recovery between sets.
- Logical export and import (`.stow`, Tier 2), which stay server endpoints.

## Open questions

1. **One utility or two** — proposed one, `stowdb`, as argued above.
2. **`stowdb drop`** in this spec (as the third step of the rollback), or leave dropping to the API and the Explorer?
   Proposed: in this spec, with confirmation; it completes the rollback without another client.

## Addendum 2026-11-28 — built ahead of 002, with every location on the command line

The maintainer chose (2026-11-28) to build the tool before 002, rather than wait for it or build 002's foundation
first, and answered both open questions **as proposed**: one executable, `stowdb`, with verbs; and `stowdb drop` in
this spec, with confirmation.

What that changes, until 002 is built:

- **R1.1, R1.2:** there is no line configuration to read. `--dir` (the data directory), `--root` (the backup root),
  `--url` (the server, default `http://127.0.0.1:5500`) and `--token` are given on the command line. `--config` is
  not offered.
- **R1.4:** the token is `--token`, else `STOWDB_TOKEN`. `config\admin.token` comes with 002 A4; the refusal names
  the two places it tried.
- **R1.5:** another line's store or set is refused by the engine's and Crystal's format checks (exit `3`), naming
  what each says; there is no `stowdbs --version` to compare with yet.
- **R6.4:** the tools guide is `engineering/distribution/tools-README.md`, the template 002 ships.
- **R8.1:** the process tests run the built `stowdb.dll` (not a self-contained publish) against stores and servers
  the tests start with the development host, not against `stowdbs`.
