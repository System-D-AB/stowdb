# Backup and restore

> **Status: both tiers are built** (physical backup by spec 005). The routes are defined in
> [`STOW-PROTOCOL.md`](STOW-PROTOCOL.md) § 2 and § 5.15. The operator's command line, `stowdb` (spec 006), works
> online through these routes and offline on the store and the root itself: see
> [`distribution/tools-README.md`](distribution/tools-README.md).

StowDB has two tiers:

1. **Physical backup**: a consistent copy of every database on the server, to restore after the loss of a node or
   to roll one database back. It is **SystemD.Crystal's backup set** (V63): an online, incremental copy of each
   database with a SHA-256 manifest written last, listed, verified and purged by set.
2. **Logical archive (`.stow`)**: one database exported to a portable archive and imported into any StowDB server,
   under the same name or a new one.

**Implementation:** `IStowBackup` (`src/Stow.Engine/Engine/IStowBackup.cs`, StowDB's types only);
`CrystalBackups` and `CrystalEngine.Backup.cs` in `src/Stow.Storage.Crystal` (every byte is Crystal's);
`BackupService` (`src/Stow.Server/Backups`, the hosted worker that owns a running backup) and `BackupEndpoints`
(`src/Stow.Server/Protocol`).

---

## 1. Physical backup

### The backup root

`backup.root` (`StowServerOptions.Backup.Root`) names the folder the sets are kept in. It is checked at start, before
the store is opened, and a root that breaks a rule stops the server, naming the setting, the path and the rule:

- it is an **absolute** path;
- it is **neither inside the data directory nor containing it** (full paths compared, as Crystal compares them);
- it **does not exist, is empty, or is already a Crystal backup root**. A non-empty folder that is not a root is
  refused. A root another process holds is a root, and passes.

With no root configured every backup route answers **`422 backup_not_configured`**, and its remedy names the setting.
`_export` and `_import` work without one. `backup.rateLimitBytesPerSecond` (default: none) and
`backup.backgroundOperations` (default 2) pass through to Crystal.

**Where to put the root.** A root on the data directory's disk survives a process failure but not a disk failure.
Keep it on another disk, or copy it elsewhere after each backup; StowDB writes only to the root.

### What a set guarantees

*Each database is captured at its own moment; every write acknowledged before a database's copy began is in the set.*
A set holds every live database, `-sys-` included, so users and every database's grants are in it. The set does not
capture one moment across databases: data that must be consistent across a backup belongs in one database.

A database dropped while the backup runs is listed under `omitted` with the reason `dropped`.

### Taking a backup

`POST /v2/_backups` starts one on a hosted worker that owns it and answers `202` with
`Location: /v2/_backups/_running`. `?wait=true` waits and answers `200` with the set; a client that disconnects stops
waiting, never the backup. The server keeps serving reads, writes and DDL throughout.

- **One at a time.** A second request answers `409 backup_in_progress`, naming when the running one started.
- **Progress** is `GET /v2/_backups/_running` (databases done of total, bytes copied), and the `backup` section of
  `/stats`.
- **Cancel** is `DELETE /v2/_backups/_running`. A backup that is cancelled, fails or is cut short by shutdown leaves
  **no set**, and earlier sets are untouched. Its outcome is logged and shown in `/stats`.
- **Cancellation and shutdown wait for the database being copied.** Crystal checks for cancellation between its
  steps; a copy of one database already under way runs to its end. Shutdown waits for it in the same way. With a low
  `rateLimitBytesPerSecond` on a large database that can be long. *(Found by spec 005's tests; a prompter stop is a
  request to SystemD.Crystal.)*

### Listing, verifying, keeping

- `GET /v2/_backups` lists the sets newest first, with `damaged` naming any manifest that is unreadable or fails its
  checksum (never used, never listed as a set). `GET /v2/_backups/{set}` answers one.
- `POST /v2/_backups/{set}/_verify` is **quick** by default (the manifest, and every file present at its size) or
  **deep** with `{ "deep": true }` (each database restored to scratch under the root and every block checksum read).
  It answers a result per database: **a damaged set is a result, not an error**.
- `POST /v2/_backups/_purge` with `{ "keepLast": n }` keeps the newest `n` sets by completion and deletes the rest,
  naming both.

Verify, purge and restore need the root's lock, as a backup does: while one holds it they answer
`409 backup_in_progress`. **Listing never waits:** it answers the last listing, marked `"stale": true`, and with no
earlier listing since the server started it answers `409`.

### Restoring one database while the server runs

`POST /v2/_backups/{set}/_restore` with `{ "database": "shop", "as": "shop-restored" }` restores one database of the
set **as a copy**: a new name and a new identity, beside the live one, opened as any database is (catalogue, recovery,
its `-auth-` Crystal box). `-sys-` is never restored online (`422 name_reserved`); a taken name is
`409 already_exists`.

`POST /v2/dbs/{db}/_swap` with `{ "with": "shop-restored" }` exchanges two databases' names in one atomic step
(Crystal's `SwapDatabases`). A request already past its lookup finishes against the database it started on; the next
sees the swapped names. Neither may be `-sys-`. StowDB has no writer drain: the window is the requests already past
their lookup, and no longer.

**Grants after a copy.** A copy carries its own `-auth-` Crystal box: grants by user id (V52), the same users on this
server. Who may use `shop-restored` is who could use `shop` when the set was taken. After a swap each database's
grants are its own, so they move with it.

Restoring a **whole server** (every database, `-sys-` included, into a new data directory) is done offline, with no
server running on the directory: `stowdb restore <set> --to <new directory>` (spec 006). It verifies the set, lets
Crystal restore every database (or the named ones, with `-sys-` always) all or nothing into a new store, then opens
the directory with StowDB's own engine and loads every catalogue, the users and the grants; a directory that passes
is one the server starts on. It never writes into a directory that holds anything. The new store is its own node.
`CrystalBackups.RestoreServerAsync` does the work, so a host can do the same without the tool.

### Runbook

**A nightly backup, keeping a week:**

```bash
curl -s -X POST "http://127.0.0.1:5500/v2/_backups?wait=true" -H "Authorization: Bearer $STOWDB_TOKEN" \
  -H "Content-Type: application/json" -d '{ "label": "nightly" }'
curl -s -X POST http://127.0.0.1:5500/v2/_backups/_purge -H "Authorization: Bearer $STOWDB_TOKEN" \
  -H "Content-Type: application/json" -d '{ "keepLast": 7 }'
```

A scheduler runs both; any status other than `200` is the alert. Then copy the root off the machine.

**Verifying:** a quick verify after each backup; a deep verify of the newest set regularly (it needs the scratch space
of the largest database, and reads every byte).

**Rolling one database back** (`shop`, to set `S`):

1. `POST /v2/_backups/S/_restore` `{ "database": "shop", "as": "shop-restored" }`
2. Check `shop-restored` through the API or the Explorer.
3. `POST /v2/dbs/shop/_swap` `{ "with": "shop-restored" }`. `shop` is now the restored data.
4. Check `shop`; then `DELETE /v2/dbs/shop-restored`, which is now the data that was live.

To undo before step 4, swap again. With the tool, the same four steps are `stowdb restore latest --database shop --as
shop-restored`, `stowdb swap shop --with shop-restored`, and `stowdb drop shop-restored`, online or offline.

**Restoring a whole server** (a lost disk, a new machine):

1. `stowdb backup verify latest --root <backups> --deep` (exit `7` means damage: take the set before it).
2. `stowdb restore latest --root <backups> --to <new data directory>`.
3. Stop the server, point its data directory at the new one (or swap the folders' names), start it.
4. Standbys rejoin from it: it is a new node, and replicated databases start a fresh history.

Nothing writes into the old data directory, so going back is pointing the server at it again.

---

## 2. Logical archive

### Export — `GET /v2/dbs/{db}/_export` (`reader`)

Answers a zip archive, content type `application/vnd.stow.archive+zip`, file name `{db}.stow.zip`:

```
{db}.stow.zip
├── manifest.json            { database, exportedAt, boxes: [ { name } ] }
└── boxes/
    ├── customers.json       { name, documents: [ … ] }
    └── orders.json
```

- Each stow_box's documents are written in id order, as stored, with their `Id`.
- **Every document of each stow_box is exported.** The export reads a stow_box page after page to its end (spec 017);
  there is no cut at a count.
- **Index declarations are not exported**; declare them again after an import.
- The archive is built in memory before it is sent.

### Import — `POST /v2/dbs/{db}/_import?overwrite=false` (`admin`)

The body is an archive as above. The target name `{db}` comes from the path, so an archive can be imported under a
new name.

- If `{db}` exists and `overwrite` is not `true`, the import is refused and nothing changes. With `overwrite=true`
  the existing database is **dropped** first.
- The database is created, then each stow_box by name, then its documents in one batch per stow_box.
- **Ids are kept**: each document keeps the id it was exported with, which must be a UUIDv7 like any other (spec 010). Revisions are new.
- Other databases and the server's users are untouched.
- Answers `200 { "database": "{db}", "status": "restored" }`.

### Refusals

| Scenario | Status | Code |
|---|---|---|
| Import into an existing database without `overwrite=true` | `409` | `conflict` |
| Body is not a zip archive, or the archive is empty | `400` | `malformed_json` |
| Caller lacks the role (`admin` for `_import`, `reader` on the database for `_export`) | `403` | `forbidden` |
| Caller holds no grant on the database | `404` | `not_found` |
