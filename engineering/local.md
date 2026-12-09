# StowDB.Local: development server and in-process testing

This document describes the design, profiles, directory checks, coexistence rules and test-suite guidance for
`StowDB.Local`, the development host (`stowdb-local`).

It is for development and for the test suites. **The server an operator installs is `stowdbs`**
([`server-host.md`](server-host.md) § 9), and `stowdb` is the operator's tools executable alone.

## 1 · Architecture and identity

`StowDB.Local` (`src/Stow.Server.Local/`) runs the **same `Stow.Server` host** through `StowServerApp.Build`, on
loopback (V21.4).

```
[ Application / Test Suite ]
             |
       (Loopback HTTP)
             v
   [ Stow.Server Host ]
             |
  [ AuthorizingStowEngine ]
             |
      [ SystemD.Crystal (C25) ]
```

> **StowDB.Local is not an embedded database (V21.2).**
> - **Wire path:** a Kestrel listener over loopback TCP, with JSON serialization.
> - **Cost:** about **130–140 µs** per request on loopback, measured on `/health/live`, which reaches no storage.
> - **Benefit:** tests run the production wire path. Several processes can reach one local instance over HTTP, and
>   parallel test instances run without contending for a directory lock.

---

## 2 · One code path, two profiles

Both profiles run the same `StowServerApp.Build` composition:

| Profile | Ephemeral (`StowLocal.StartAsync()`) | Persistent (`StowLocal.StartAsync(opts)`) / `stowdb-local` |
|---|---|---|
| **Target** | Automated test suites (xUnit/NUnit) | Local development host |
| **Directory** | Temp directory, deleted on disposal | Explicit directory, survives disposal |
| **Port** | `0` (OS ephemeral) | `5500`, Explorer `5501` (apart from `stowdbs`'s `5000` and `5001`; the two never share a default) |
| **Credential** | Generated in memory per instance | Generated once, stored hashed with the data, stable across restarts |
| **Block cache** | Small per-instance cache | Server default |

---

## 3 · Data directory checks and refusals

`DataDirectory` (in `Stow.Server`, shared with the server executable) checks the path before the engine opens it:

1. **Resolution:** canonicalized to an absolute path.
2. **Cloud-sync refusal (C2):** OneDrive, Dropbox, iCloud and Google Drive paths are refused. An LSM store's
   write-ahead logs and SST files cannot tolerate asynchronous file-sync engines. Overridable with
   `--allow-cloud-sync` / `AllowCloudSync`.
3. **Network/UNC refusal (C3):** `\\...` UNC network paths are refused, because remote file locking is unreliable.
   Overridable with `--allow-network-path` / `AllowNetworkPath`.
4. **Leaf creation (C1):** the leaf directory is created if absent; a parent that does not exist is refused, never
   created.
5. **Format (C4):** the directory is a SystemD.Crystal store, and Crystal checks its own format stamp
   (`crystal.format`) before taking the lock. A missing or empty directory becomes a new store. Unstamped content, a
   foreign stamp or a future one is refused by name, with the way forward: StowDB does not migrate data written by
   an earlier build, so start with an empty directory. The development host writes nothing at the root of the store
   except `.stow_admin_token`; the server executable writes nothing there at all.
6. **Storage settings:** `StowLocalOptions.Storage` sets SystemD.Crystal's block cache (`BlockCacheMb`, 256), the
   write-buffer budget (`WriteBufferBudgetMb`, 512), the most databases open at once (`MaxOpenDatabases`, 256) and
   the key-lock stripes (`KeyLockStripes`, 256). `DurabilityMode` (`Buffered` by default) and `SyncIntervalMs` are
   the store's durability ([`storage.md`](storage.md)).

---

## 4 · Coexistence with another instance (C25)

SystemD.Crystal owns its directory from one process, with an exclusive lock on `crystal.lock` (C25); a second
process is refused at start, saying the directory is in use.

| Scenario | Behaviour |
|---|---|
| **Different directory, different port** | Both instances run at once, independently. |
| **Same directory (lock collision)** | The second process is refused at once with `DataDirectoryLockedException`. The first instance is **unaffected** and goes on serving (D5). |
| **Same port** | Refused, naming the port and advising `--port <port>`. |
| **Alternating directory sharing** | **Unsupported.** |
| **Copy-based backup** | Only of a cleanly stopped instance. A live file copy produces an inconsistent LSM state. Backup sets are described in [`backup-and-restore.md`](backup-and-restore.md). |

---

## 5 · Console host (`stowdb-local` tool)

Packaged as a `dotnet tool` (package `StowDB.Local`, `ToolCommandName = stowdb-local`).

- **`--backup-root <path>`** sets the backup root (`BackupOptions.Root`), so the backup endpoints and `stowdb
  backup` work against the development host. Without it they answer `backup_not_configured`.

- **Configuration precedence:** command-line argument > environment variable (`STOWDB_*`) > default.
- **Startup banner:** prints the absolute data directory, the bound URL, the authentication posture, the admin token
  and the development warning, unmissably.
- **Open access (development default).** The console host serves callers **without a credential**,
  as an administrator over every database, so `dotnet run` is immediately usable: no bearer header
  and no TLS. What makes it safe is the binding, not the intent: anonymous access is enabled only
  while the API is bound to loopback, and the host refuses non-loopback binding outright
  (below). `Stow.Server`, the production host, never enables it.
  - A **wrong** token is still rejected with `401`. Silently promoting a bad credential to admin
    would teach a developer that their authentication works when nothing was checked.
  - `--require-auth` (or `STOWDB_REQUIRE_AUTH=true`) demands a token, to rehearse the production
    posture. The generated admin token is printed and written to `.stow_admin_token` either way.
  - Every local host also answers to the well-known development token `stow_admin_admin`, an ordinary credential
    authenticated by the ordinary path, contained by the loopback-only binding.
- **Graceful shutdown:** intercepts Ctrl+C / SIGINT / SIGTERM, drains Kestrel's requests, closes the store (syncing
  every WAL that holds unsynced writes) and releases the directory lock.
- **Non-loopback refusal:** the console host never binds a non-loopback interface; `--host` is refused with
  instructions pointing to the production server package.

---

## 6 · Graduation path

A data directory written by `StowDB.Local` is an ordinary SystemD.Crystal store holding StowDB's databases, with the
same layout and the same credential hashing as any host built on `StowServerApp.Build`: nothing about it is
development-only, so it needs no export, import or migration to be served by another host on that composition.

---

## 7 · Test-suite guidance

1. **Per-stow_box fixtures:** each start opens a store and builds a host, so suites should share an instance across
   a test stow_box fixture (`ICollectionFixture<StowFixture>`) rather than start one per test.
2. **Parallel isolation:** tests needing complete database isolation can start parallel ephemeral `StowLocal`
   instances. Each gets its own temp folder and OS-assigned port, with no C25 lock contention.
3. **Batch operations:** loopback HTTP costs about 130–140 µs per operation, so work over many items should use the
   multi-get and batch endpoints.
