# 005 — Backup and restore: design

> Drafted 2026-10-24 (moved from version 1's records). Implemented 2026-11-28; where the build differs from this
> design, `tasks.md` says so beside the task (the backup surface is `CrystalBackups` beside the engine, not the engine
> itself; there is no writer drain).

## 0. What changed from version 1's draft

The draft was written against version 1's code. Corrected here to the code as 001 left it and to SystemD.Crystal's
API as it is:

- **The command line is 006's.** Version 1's § 5 (`stowdb restore`, `stowdb backup list|verify|purge`,
  `stowdb compact` in the development host's `CommandLine`) moved to `006-database-tools`, in the `stowdb` tools
  executable of `002-server-distribution`. The development host gains no verbs.
- **No second engine** (V68). The `not_supported` answer on an engine without backup, its `unsupportedFeatures`
  entry and the suite's skips are gone. `unsupportedFeatures` lists `ttl`, `change_feed` and `replication` today and
  is not changed.
- **`IStowBackup` is new here.** 001 removed version 1's unused `IStowBackup` and `BackupResult`; this spec
  introduces the interface as § 2 defines it. Nothing remains to remove.
- **`not_supported` already exists** (001 added it for the refusing `POST /v2/_backup`); three codes are added, not
  four.
- **The options class is `StowServerOptions`**, and the server is a library hosted by a composition root
  (`Stow.Server.Local` today; `Stow.Server.Host` with 002). Version 1's draft left implicit how the engine learns the
  root; here the composition root builds `IStowBackup` and hands it to the server (§ 2).
- **Crystal's API, read exactly:** `CrystalBackupRoot.Open` holds the root's lock until disposed, so listing cannot
  read manifests "without the lock" as version 1's R3.5 said; it answers from the last listing while a backup holds
  the root (§ 3). `ListSets` returns oldest first; StowDB reverses it. `SwapDatabases` takes two open
  `CrystalDatabase` handles, not names. `BackupStatus` and `BackupInProgressException` carry no start time, so the
  server records when its own backup started (§ 3). Crystal refuses a root that contains the data directory as well
  as one inside it; R1.1 says both.
- **Cancel** (`DELETE /v2/_backups/_running`, R2.8) is added for 006's Ctrl+C.
- **The runbook** goes into `engineering/backup-and-restore.md`: the repository has no separate operations folder.
- **Wire and names:** `/v2/_backups…`, `/v2/dbs/{db}/_swap` (V72); stow_box in prose (V70).

## 1. Shape

```
admin HTTP (/v2/_backups…, /v2/dbs/{db}/_swap)                 006: stowdb backup | restore (online path)
            │                                                         │
       IStowBackup (Stow.Engine, StowDB types only)      ◄──────────┘ (through the HTTP API)
            │
       CrystalEngine (Stow.Storage.Crystal)  ── CrystalStore.BackupAsync / RestoreAsync / SwapDatabases / Status
                                             ── CrystalBackupRoot.Open → ListSets / VerifyAsync / Purge
```

Nothing in StowDB copies files or reads manifests itself: every byte is Crystal's.

## 2. `IStowBackup`

```csharp
public interface IStowBackup
{
    Task<BackupSet> BackupAsync(string? label, CancellationToken ct);
    BackupProgress? Running { get; }
    bool CancelRunning();
    Task<BackupListing> ListAsync(CancellationToken ct);
    Task<BackupSet?> GetAsync(string setId, CancellationToken ct);
    Task<BackupVerification> VerifyAsync(string setId, bool deep, CancellationToken ct);
    Task<BackupPurge> PurgeAsync(int keepLast, CancellationToken ct);
    Task<DatabaseInfo> RestoreCopyAsync(string setId, string database, string asName, CancellationToken ct);
    Task SwapDatabasesAsync(string first, string second, CancellationToken ct);
}
```

`BackupSet`, `BackupProgress`, `BackupListing` (sets and `stale`), `BackupVerification` and `BackupPurge` are StowDB
records in `Stow.Engine` that mirror Crystal's field for field (`BackupSetInfo`, `BackupStatus`,
`BackupVerifyResult`, `BackupPurgeResult`). No Crystal type crosses: 001's architecture guards (R6.1) keep
`Stow.Engine` and `Stow.Server` free of storage references. `BackupProgress` adds the start time the server
recorded (§ 3). 006 shares these records, so online and offline print the same thing.

**Wiring.** `StowServerOptions` gains `Backup` (`Root`, `RateLimitBytesPerSecond`, `BackgroundOperations`). The
composition root, which already constructs `CrystalEngine`, checks the root (R1.1), constructs the engine's
`IStowBackup` with it and passes it to `StowServerApp.Build`. With no root, none is passed and every backup endpoint
answers `backup_not_configured`. `ConfigurationValidator` learns the new keys. If 002's shipped `config/stowdb.json`
exists when this is built, it gains the `backup` section and its defaults (002's shipped-configuration test checks
every leaf).

**The start check** (R1.1), in the composition root, before the server serves (bootstrap, and it says so):
absolute; not inside the data directory and not containing it (full paths compared, as Crystal compares them); a
folder that does not exist or is empty passes; a non-empty folder is opened with `CrystalBackupRoot.Open`, which
refuses one that is not a root, and is disposed at once. A root held by another process (`BackupRootLockedException`)
is a root, and passes. Each refusal names the setting, the path and the rule.

## 3. Mapping to Crystal

| StowDB | Crystal |
|---|---|
| `BackupAsync(label)` | `store.BackupAsync(root, new BackupOptions { Label, RateLimitBytesPerSecond, BackgroundOperations }, ct)`. Crystal documents that it yields; the request awaits it or not (§ 4) |
| `Running` | `store.Status().Backup`, with the start time the server recorded |
| `CancelRunning` | cancels the token the background worker passed to `BackupAsync` |
| `ListAsync`, `GetAsync` | `CrystalBackupRoot.Open(root)` → `ListSets()`, reversed to newest first; disposed at once |
| `VerifyAsync` | `root.VerifyAsync(setId, deep, scratchDirectory: null, ct)` (scratch under the root) |
| `PurgeAsync` | on one open root: `ListSets()` (the newest `keepLast` by completion are kept, the rest named as deleted), then `Purge(keepLast)` for the counts |
| `RestoreCopyAsync` | `store.RestoreAsync(root, setId, new RestoreOptions { Databases = [db], Rename = { [db] = asName }, NewIdentity = true }, ct)`, then the engine's own open path (`OpenDatabaseAsync`: catalogue load and recovery) |
| `SwapDatabasesAsync` | under the engine gate: both databases opened, their writers drained, `store.SwapDatabases(a, b)` on the two handles, then the engine's name → database map swapped |

**Errors.** `BackupRootLockedException` and `BackupInProgressException` → `409 backup_in_progress`. Its message
names when the server's own backup started; when another process holds the root (006's tool, offline on the same
root), it says so and names the root. `BackupSetNotFoundException` → `404 not_found`. `BackupDamagedException` →
`422 backup_damaged`. `CrystalFormatException` → `422 format_version`, with Crystal's way forward.
`DatabaseNameTakenException` → `409 conflict`.

**Listing never waits.** While a backup holds the root, `CrystalBackupRoot.Open` is refused. Listing then answers
from the last successful listing, kept in memory and refreshed by every listing and every backup that completes,
marked `stale: true`. With no earlier listing it answers `409 backup_in_progress`.

**A swap and open handles.** Crystal swaps aliases: each `CrystalDatabase` handle keeps addressing its own database
under its new name. The engine's databases are keyed by name, so the swap exchanges the two entries of its open map
under the gate. A request that resolved a database before the swap finishes on the database it started on (R4.4).

**Grants after a copy.** A restored copy carries its `-auth-` Crystal box: grants by user id (V52), which are the same
users on this server. Who may use `shop-restored` is who could use `shop` when the set was taken. After a swap, the
swapped-in database's grants are its own. The documentation states this.

## 4. HTTP

| Method | Path | Body | Answer |
|---|---|---|---|
| `POST` | `/v2/_backups[?wait=true]` | `{ "label"? }` | `202` + `Location: /v2/_backups/_running`, or `200` + set |
| `GET` | `/v2/_backups/_running` | — | `200` progress, or `404` |
| `DELETE` | `/v2/_backups/_running` | — | `204`, or `404` |
| `GET` | `/v2/_backups` | — | `200 { sets: [...], stale? }` |
| `GET` | `/v2/_backups/{set}` | — | `200` set, or `404` |
| `POST` | `/v2/_backups/{set}/_verify` | `{ "deep"?: false }` | `200` result per database |
| `POST` | `/v2/_backups/_purge` | `{ "keepLast": n }` | `200 { kept, deleted, enginesDeleted }` |
| `POST` | `/v2/_backups/{set}/_restore` | `{ "database", "as" }` | `201` database |
| `POST` | `/v2/dbs/{db}/_swap` | `{ "with" }` | `200` |

Every route declares `.RequireAccess(StowAccess.Admin)` (V56). A set id is Crystal's
(`yyyyMMddTHHmmssfffZ-xxxxxxxx`), which sorts by time and never begins with `_`, so `_running` and `_purge` cannot
collide with one.

**A background backup** is started on a hosted worker that owns it, never on the request's thread. The request
returns at once; the worker's task is awaited at shutdown after cancellation (R2.7). With `?wait=true` the request
awaits the same task, with the request's token linked so that a client disconnect stops waiting, but never the
backup. Cancel (R2.8) cancels the worker's token.

**Errors.** Codes added to the protocol's table:

| Code | Status | Meaning |
|---|---|---|
| `backup_not_configured` | 422 | No backup root is configured. **`remedy` names the setting** |
| `backup_in_progress` | 409 | A backup holds the root. **`message` names when it started**, or that another process holds the root |
| `backup_damaged` | 422 | The set's manifest, or a database's backup in it, is damaged; restore refused |

`RequestMetricsMiddleware` already tags paths containing `/_backup` as the operation `backup`; `/_backups` matches it.

## 5. `/stats`

`/stats` gains `backup`: the running backup (progress and start), and the last backup's outcome (set id and
completion, or the failure's message and time).

## 6. Documents

- **The protocol file:** the endpoint catalogue rows of § 4 in place of `POST /v2/_backup`; the three codes; the
  authorization table's `admin` row; R2.5's sentence, verbatim: *"Each database is captured at its own moment; every
  write acknowledged before a database's copy began is in the set."* The conformance suite reads the new rows in both
  directions.
- **`engineering/backup-and-restore.md`:** Tier 1 rewritten on Crystal's backup sets (the root, what a set guarantees,
  verify, retention, the online rollback, grants after a copy) and the runbook of R8.3; Tier 2 unchanged.
- **`engineering/observability.md`:** the `backup` section of `/stats`.
- **`product/intro.md`:** the status.

## 7. Risks

- **The swap and in-flight requests.** A request that looked a database up by name before the swap writes to the
  database it found. That is correct (it started there), and the drain of writers before the swap keeps the window
  to requests already past lookup.
- **The root on the same disk.** A root on the data directory's disk survives a process failure but not a disk
  failure. The runbook says so. Configuring the root is the operator's choice; StowDB refuses only a root inside the
  data directory or containing it.
- **The client in between.** `StowAdminClient.CreatePhysicalBackupAsync` calls `POST /v2/_backup`, which refuses
  today and is removed by this spec. 006 replaces the method with the new endpoints (006 R7.2); until then it fails
  as it does now.
- **On a cluster** (003), restoring a replicated database needs the primary; Crystal refuses it on a standby
  (`NotPrimaryException`). 003 maps that refusal with its other primary-only refusals.

## 8. What this design deliberately does not do

- No command line (006), no schedule, no remote target, no point-in-time recovery.
- No file copy, manifest or format of StowDB's own: Crystal's set is the backup.
- No online restore under a live name: copy, swap, drop.
