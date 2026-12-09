# 006 — Database tools: design

> Drafted 2026-10-24 (moved from version 1's records). Not approved.

## 0. What changed from version 1's draft

The draft was written against version 1's code and its numbering. Corrected here:

- **005 already carries the amendments** version 1's § 7 recorded for the server spec: the command line moved here,
  the second-engine refusals are void, cancel (`DELETE /v2/_backups/_running`) is 005 R2.8, scheduling is the
  operator's. § 7 keeps only the amendment to 002.
- **Grants live in each database** (V52), in its `-auth-` Crystal box, not in `-sys-`. Version 1's R4.6 promised to
  name "any grant that refers to a database left out"; no such grant can exist, because a database left out takes its
  grants with it. R4.6 now names the users left with no grant, which is the consequence an operator needs to see.
- **The online backup holds one request open.** Version 1's R2.2 waited on `?wait=true` while its design started the
  backup without `wait` and polled. R2.2 is kept: the tool awaits `POST /v2/_backups?wait=true`, which returns the
  set, and polls `_running` on a second request for progress (§ 5). No guess is needed to find the new set's id.
- **The architecture guards are 001's.** `RepositoryGuardTests` keeps its `SystemD.Crystal` reference set unchanged
  (the storage projects only). `BoundaryTests`' list of composition roots allowed to reference `Stow.Storage.Crystal`
  (`Stow.Server.Local`; `Stow.Server.Host` added by 002) gains `Stow.Tools`, deliberately (§ 3).
- **An offline verb never creates a store.** Opening the engine on a missing or empty directory would create one;
  every verb except `restore --to` refuses a data directory that holds no store (exit `3`), naming it (§ 2).
- **The runbook** is the one 005 adds to `engineering/backup-and-restore.md`; the tools guide's template is 002's
  `engineering/distribution/tools-README.md`.
- **Wire and names:** `/v2/_backups…`, `/v2/dbs/{db}/_swap`, `/v2/dbs/{db}` (V72).

## 1. Verbs

```
stowdb backup            [--label <text>] [--rate-limit <MB/s>]            take a set
stowdb backup list                                                         sets, newest first
stowdb backup show       <set|latest>
stowdb backup verify     <set|latest> [--deep] [--scratch <dir>]
stowdb backup purge      --keep <n> [--dry-run]
stowdb restore           <set|latest> --to <new dir> [--database <name>…] [--deep]     whole server, offline
stowdb restore           <set|latest> --database <name> --as <new name>                one database as a copy
stowdb swap              <database> --with <other> [--yes]
stowdb drop              <database> [--yes]

common: --config <path>  --root <path>  --dir <data dir>  --online | --offline  --token <t>  --json
```

Each verb is an `IToolVerb` registered in 002's dispatcher (002 design § 6); `backup` is a verb with sub-verbs
(`list`, `show`, `verify`, `purge`), parsed the same way.

## 2. The context

```
ToolContext.Resolve(args):
  configuration ← 002's loader: --config, else ..\..\server\{line}\config\stowdb.json, else discovery
  dataDir       ← --dir, else configuration.dataDir
  root          ← --root, else configuration.backup.root
  mode          ← --online / --offline, else probe:
                     try CrystalEngine.Open on dataDir → opened: Offline (keep it: the lock is held)
                                                       → StorageLockedException: Online
  server        ← configuration.api (scheme from TLS, host, port); token ← --token | STOWDB_TOKEN | config\admin.token
```

The probe uses `DataDirectory`'s lock translation (shared by both hosts, 002 design § 3): a held lock is
`StorageLockedException`, which means *a server runs here*. Offline, the probe's open becomes the verb's engine: the
lock is never released between the check and the work. Before the probe, a directory that does not exist or holds no
store is refused (exit `3`), so the probe never creates one. The verbs that work on the root alone (`backup list`,
`show`, `verify`, `purge`) and `restore --to` need no store: they open the root directly, and turn to the server
only where R3.1 says (the root busy while a server runs).

## 3. `CrystalBackups` (in `Stow.Storage.Crystal`)

```csharp
public sealed class CrystalBackups
{
    // offline, on a store this process holds
    public static Task<BackupSet> BackupAsync(CrystalEngine engine, string root, BackupRequest request, IProgress<BackupProgress> progress, CancellationToken ct);
    public static Task<IReadOnlyList<RestoredDatabase>> RestoreCopyAsync(CrystalEngine engine, string root, string setId, string database, string asName, CancellationToken ct);
    public static Task SwapAsync(CrystalEngine engine, string first, string second, CancellationToken ct);

    // no store
    public static BackupListing List(string root);                         // sets + damaged manifests
    public static BackupSet Show(string root, string setId);
    public static Task<BackupVerification> VerifyAsync(string root, string setId, bool deep, string? scratch, CancellationToken ct);
    public static BackupPurge Purge(string root, int keepLast, bool dryRun);

    // a new directory
    public static Task<ServerRestore> RestoreServerAsync(string root, string setId, string newDataDir, IReadOnlyCollection<string>? databases, CancellationToken ct);
}
```

The records (`BackupSet`, `BackupProgress`, `BackupListing`, `BackupVerification`, `BackupPurge`) are 005's, in
`Stow.Engine`, the same ones 005's `IStowBackup` returns; the offline path uses them. The online path reads the same
fields from the wire into `Stow.Client`'s own records (spec 008: the client and the server share no assembly), and
both print through one formatter over the fields, so online and offline print the same thing. This spec
adds `BackupRequest`, `RestoredDatabase` and `ServerRestore`, and `BackupListing` gains the damaged manifests.
Crystal's exceptions map as 005 design § 3 maps them (`BackupRootLockedException`, `BackupInProgressException` →
busy; `BackupDamagedException`, `BackupSetNotFoundException` → by name; `CrystalFormatException` → another line's
format). The offline swap goes through the same engine method as 005's (the gate, the drain, the map swap).

`Purge` with `dryRun` reads the sets and reports what `keepLast` would delete without calling Crystal's `Purge`.
`latest` resolves through `List`.

`Stow.Tools` gains references to `Stow.Storage.Crystal` and `Stow.Client`; `BoundaryTests` names it as a composition
root, shown failing first with the reference added and the list unchanged (playbook § 5).

## 4. Restore of a whole server

```
1. --to: absent or empty, else refuse (never a directory holding a store)
2. VerifyAsync(set, deep: --deep)                                          refuse on damage (exit 7)
3. store ← CrystalStore.Open(--to)    (a new store: its own node id)
   RestoreAsync(root, set, Databases = (--database… ∪ {-sys-}) or all)    all or nothing
   store.Dispose()
4. engine ← CrystalEngine.Open(--to)  open every database; load catalogue, users, grants   refuse on failure (exit 7)
   engine.DisposeAsync()
5. print: databases restored, users left without a grant (R4.6), the node note (R4.5), and the operator's next steps
   with paths
```

Step 4 is the server's own open path, so a directory that passes is one `stowdbs` serves. A failure at step 3 is
Crystal's all-or-nothing; at step 4 the directory is left for inspection and the output says to delete it before
trying again. The tool runs before any server serves the directory, so its synchronous opens are bootstrap and say
so (playbook § 6).

## 5. Online

`Stow.Client`'s `StowAdminClient` gains 005's endpoints as methods: `StartBackupAsync(label, wait)`,
`GetRunningBackupAsync`, `CancelBackupAsync`, `ListBackupsAsync`, `GetBackupAsync`, `VerifyBackupAsync`,
`PurgeBackupsAsync`, `RestoreBackupCopyAsync`, `SwapDatabasesAsync`, and uses the existing `DropDatabaseAsync`.
`CreatePhysicalBackupAsync` is removed from `StowAdminClient` and `IStowAdminClient`.

Progress: the tool awaits `StartBackupAsync(label, wait: true)`, which returns the set, while a second task polls
`GetRunningBackupAsync` each second and prints to standard error until the first completes. Ctrl+C calls
`CancelBackupAsync`, then waits for the first request to end (005 keeps the backup running when a waiting client
disconnects, so the cancel is explicit).

## 6. Output

A small printer per record, human and JSON (`System.Text.Json` source-generated, D9). Sizes in binary units
(`1.6 GiB`), times local with the offset, set ids as Crystal writes them. Progress lines go to standard error and are
overwritten in place when it is a terminal.

## 7. Amendments to other specs (recorded here, applied when each is implemented)

- **002:** R7.2's list and the tools guide (`engineering/distribution/tools-README.md`) gain these verbs; `Stow.Tools`
  references `Stow.Storage.Crystal` and `Stow.Client`; the operational guide's upgrade across lines (002 R9.2) names
  `stowdb backup` and `stowdb restore`.
- **005:** none left; its amendments are already folded in (§ 0).

## 8. Tests

`tests/Stow.Tools.Tests` (from 002) gains a fixture that publishes `stowdb` and `stowdbs` once, lays out
`server\{line}\` and `tools\{line}\` in a temporary root, and runs the scenarios of R8.1 as processes, asserting exit
codes, `--json` output and the data read back over HTTP.

## 9. What this design deliberately does not do

- No backup format, manifest or copy of StowDB's own: every byte is Crystal's.
- No server endpoint (005), no schedule (the operator's), no remote target.
- No write into a directory that holds a store, offline or online.
