# 002 — Server distribution

> **Status:** approved 2026-11-29; the addenda of 2026-11-28 and 2026-11-29 bind where they differ from the text
> above them. Drafted 2026-10-24 (moved from version 1's records). **Decides from:** V69 as amended 2026-11-29
> (StowDB is distributed as Highway is; the tools are their own archive of the same release), V16 (StowDB is a
> server), V21 (the local server is the whole server, packaged separately, named `stowdb-local`), V17 (no
> unauthenticated mode), V34 and V71 (the first public release is 2.0), V67 (StowDB 2.0 ships from this repository:
> this spec's output is what it ships). **Depends on:** 001 (one engine, one name: the host is built on
> `CrystalEngine` only; `Stow.Server` is a library).
> **Followed by:** the backup and restore spec (to come), which builds the first verbs of the tools tree, and
> `003-high-availability`, which adds the cluster parts of the host.
> **Model:** Highway's `docs/distribution/README.md`, `src/Highway.Server.Host/`, `src/Highway.Client.Hosting/`
> (service management), `scripts/` and `config/highway.json`, named by their paths inside Highway's repository.
> *Copy, then rename*: every behaviour below is Highway's unless a row of **R0** says how StowDB differs.

## Introduction

StowDB today runs only through `Stow.Server.Local`, a development host whose tool command is `stowdb` and whose banner
says *"Development use only. Not for production deployment."* `Stow.Server` is a library with no entry point of its
own. There is no production executable, no installable service, no shipped configuration, no file log and no release
archive.

Highway solved all of this and runs in production with it. This spec copies it: an operator unpacks one archive,
double-clicks `run.bat` to try it, runs `install-service.bat` to keep it, and upgrades a major version beside the old
one with a one-step way back. StowDB adds one thing Highway does not have: a **tools** tree, where the operator's
offline and administrative tools live (backup and restore first, built by the backup and restore spec).

## R0 — Where StowDB differs from Highway

| Highway | StowDB | Why |
|---|---|---|
| `highways` (server) | **`stowdbs`** (server) | the same convention: *s* for server |
| — | **`stowdb`** (tools), in `tools\{line}\bin\` | V69: the operator's tools, beside the server |
| `config\highway.json` | `config\stowdb.json` | |
| `HIGHWAY_<SECTION>_<KEY>` | `STOWDB_<SECTION>_<KEY>` | |
| RESP listener `6500`, replication `6501`, dashboard `7500` | HTTP API **`5500`**, Explorer **`5501`** (open question 1); replication port defined by `003-high-availability` | the ports the development host uses today; the code's own defaults are `5000` and `5001` |
| `/health`, `/ready` on the dashboard port | `/health/live`, `/health/ready` on the **API** port | the protocol already defines them |
| shared password (`HIGHWAY_PASSWORD`) | **admin token**, created on first start (R6) | StowDB authenticates by bearer token (V17, V52) |
| `Highway` service, `highway` unit | `StowDB` service, `stowdb` unit | |
| `highway-YYYYMMDD.log` | `stowdb-YYYYMMDD.log` | |
| `--compact`, `--wipe-data` | **not on the server**: offline verbs are tools (`stowdb compact`, the backup and restore spec) | V69: offline work belongs to the tools tree |
| `--promote`, `--goodbye`, `--drain-and-stop`, replication port, rolling-upgrade runbook | **this spec's, from `003-high-availability` R14** (moved there 2026-10-26) | they wrap 003's endpoints; 003 runs its nodes as `StowLocal` |
| `Highway.Client.Hosting` (shared NuGet package) | its code **copied** into StowDB's hosting projects | StowDB does not depend on Highway; the code is small |

## Requirements

### R1 — The server executable `stowdbs`

- **R1.1** A new project `src/Stow.Server.Host` builds the executable **`stowdbs`**: self-contained, globalization
  invariant, published per runtime identifier (`win-x64`, `linux-x64`; `linux-arm64` and `osx-arm64` build but are
  not packaged by default). It hosts `StowServerApp` on `CrystalEngine`, as `Stow.Server.Local`'s persistent profile
  does today, and adds configuration loading, service-lifetime integration and the verbs; **no database behaviour**.
- **R1.2** **Run mode** (no verb): load configuration (R3), open the data directory, serve until Ctrl+C, `SIGTERM` or a
  service stop, then shut down gracefully within 30 s: Kestrel drains, the engine closes (Crystal syncs every WAL with
  unsynced writes), the directory lock is released.
- **R1.3** `stowdbs --version` prints `stowdbs {version}`, the storage format (SystemD.Crystal's format version and
  StowDB's layout version) and the runtime identifier, then exits.
- **R1.4** `stowdbs --validate [--config <path>]` loads and validates the configuration, prints the effective settings
  with secrets masked (`********`) and exits; nothing is opened. An unknown key in the file is an error naming the
  key (the existing `ConfigurationValidator`); an unknown `STOWDB_*` variable is ignored.
- **R1.5** Command-line overrides: `--config <path>`, `--port <n>` (API port), `--bind <addr>` (API bind address),
  `--data-dir <path>`. Unknown arguments are refused with the list of known ones.
- **R1.6** **Service verbs** (the first argument decides): `--install [--start]`, `--uninstall`, `--status`,
  `--start`, `--stop`, with `--service-name <name>` and `--service-display <name>`. On Windows they drive the Service
  Control Manager directly (Win32, no `sc.exe`); elsewhere they exit with *platform unsupported* and the systemd
  scripts (R5) are the way. A verb combined with a run-mode override is refused, naming both.
- **R1.7** **Exit codes** as Highway's register: `0` success, `1` unexpected, `2` configuration invalid, `3` data
  directory unusable, `4` privilege insufficient, `5` service state conflict, `6` platform unsupported. The message
  always names the cause; the host maps codes and never paraphrases a storage error.
- **R1.8** Windows service and systemd integration are both registered and each no-ops off its platform
  (`AddWindowsService`, `AddSystemd`); under systemd the host signals readiness (`Type=notify`).

### R2 — The directory layout

- **R2.1** The StowDB root (any directory: `C:\stowdb`, `/opt/stowdb`) holds two trees, each per major version line:

  ```
  stowdb\
  ├── server\
  │   └── {line}\
  │       ├── bin\            stowdbs(.exe) and its runtime
  │       ├── config\         stowdb.json; admin.token after the first start (R6)
  │       ├── data\           this line's SystemD.Crystal store
  │       ├── logs\           stowdb-YYYYMMDD.log
  │       ├── scripts\        run, install-service, uninstall-service (+ stowdb.service on Linux)
  │       ├── LINE            the line's name, read by the scripts
  │       ├── README.md       the operational guide (R8)
  │       ├── LICENSE
  │       └── THIRD-PARTY-NOTICES.md
  └── tools\
      └── {line}\
          ├── bin\            stowdb(.exe) and its runtime
          ├── LINE
          └── README.md       the tools guide (R7)
  ```

- **R2.2** **The line is the major version.** The data format never changes within a major, so every `{line}.x`
  release upgrades in place by replacing `bin\`; a new major installs beside the old one on new data, and the old line
  stays untouched until it is removed. This is what makes a major upgrade reversible.
- **R2.3** Two lines are installed side by side but **never run at once**: there is one `StowDB` service, and
  installing a line points it at that line (R4.3).
- **R2.4** Paths in the configuration are relative to the configuration file's directory, so `"dataDir": "../data"`
  is the line's `data\`. Logs are written to `bin\..\logs`, resolved from the executable, never the working directory
  (a Windows service's working directory is `System32`); there is no setting for it.

### R3 — Configuration

- **R3.1** `config\stowdb.json` (JSON with comments) holds every setting of `StowServerOptions`, grouped and commented
  as Highway's `highway.json`: the API endpoint (`api.port`, `api.host` `127.0.0.1`, `api.tls`), the Explorer
  (`explorer.enabled`, `explorer.port`, `explorer.host` `127.0.0.1`, `explorer.tls`), `dataDir` (`../data`),
  durability (`durabilityMode` `Buffered`, `syncIntervalMs` 50), storage (`storage.blockCacheMb`,
  `storage.writeBufferBudgetMb`, `storage.maxOpenDatabases`, `storage.keyLockStripes`), query limits (`query.*`),
  aggregate limits (`aggregates.*`) and rate limiting (`rateLimit.*`). The ports are those settled by open question 1.
  The shipped file states every default explicitly.
- **R3.2** **Discovery** when `--config` is not given: the working directory's `stowdb.json`, then its `config\`, then
  beside the executable, then its `config\`. None found: run on code defaults with a warning naming where it looked
  (loopback, data beside the executable).
- **R3.3** **Environment overrides:** every leaf key has `STOWDB_` plus its dotted path with dots as underscores,
  upper-cased (`api.port` → `STOWDB_API_PORT`). Precedence: command line, then environment, then file, then code.
- **R3.4** Secrets (the TLS certificate passwords; the admin token's value is never in the file) are masked by
  `--validate` and never logged. Secrets belong in the environment (or `config\stowdb.env` for the systemd unit).

### R4 — Windows service

- **R4.1** `bin\stowdbs.exe --install --start --config config\stowdb.json` installs the **`StowDB`** service
  (display name *StowDB Server*, description *StowDB document database server.*): automatic start; recovery restarts
  after 5 s, 30 s and 60 s, reset after 24 h. It refuses without elevation (exit `4`) and when the service exists
  (exit `5`).
- **R4.2** `scripts\install-service.bat` / `.ps1` asks for elevation, finds `stowdbs.exe` (in `bin\`, else the
  repository's Release publish or Debug build, for development), and installs and starts the service from this line
  with this line's configuration.
- **R4.3** **One service, re-pointed per line.** When `StowDB` already exists the script stops and removes it first,
  saying whether it ran this line (reinstall) or another (named, with how to go back: run that line's
  `install-service`). The other line's data and configuration are not touched.
- **R4.4** **A port held by hand is refused.** Before installing, the script reads the effective ports from
  `stowdbs --validate` and refuses if any is held, naming the process and its pid.
- **R4.5** `scripts\uninstall-service.ps1` (elevating) stops and removes the service, leaving data, configuration and
  logs.
- **R4.6** Several servers on one host: `--service-name`, `--service-display` and a configuration with distinct ports
  and data directory, as Highway documents.

### R5 — Linux (systemd)

- **R5.1** `scripts/stowdb.service` is the unit template: `Type=notify`, `WorkingDirectory` and `ExecStart` with
  `__ROOT__` placeholders, `Restart=on-failure`, `RestartSec=2`, an optional `EnvironmentFile=__ROOT__/config/stowdb.env`
  (commented), `NoNewPrivileges=true`, `ProtectSystem=full`.
- **R5.2** `sudo bash scripts/install-service.sh [unit]` (default `stowdb`) bakes the root into the unit, re-points a
  unit that ran another line (named), refuses a held port (`ss`), and enables and starts it. `chmod +x bin/stowdbs`
  first: archives made on Windows carry no execute bit.
- **R5.3** `sudo bash scripts/uninstall-service.sh [unit]` stops, disables and removes the unit, leaving data and logs.
- **R5.4** `bash scripts/run.sh` runs in the foreground with the line's configuration unless `--config` is given.

### R6 — The first admin token

- **R6.1** On its first start against an empty data directory, `stowdbs` creates the admin credential and writes its
  token **once** to `config\admin.token`, readable only by the account the server runs as and Administrators (an ACL
  on Windows, mode `0600` on Linux). The log names the file, never the token.
- **R6.2** Afterwards the file is only read by people; the server never needs it again. Deleting it does not revoke
  the token. `STOWDB_ADMIN_TOKEN`, set before the first start, supplies the token instead of generating one (for
  automated installs); it is ignored once an admin credential exists.
- **R6.3** The `.stow_admin_token` file in the data directory, which the development host writes and
  `StowServerApp.Build` reads today, is **not** used by `stowdbs`: `stowdbs` writes nothing of StowDB's at the root of
  a Crystal store.

### R7 — The tools tree

- **R7.1** A new project `src/Stow.Tools` builds **`stowdb`** (self-contained, as R1.1) into `tools\{line}\bin\`. It is
  a verb dispatcher: `stowdb <verb> [options]`, `stowdb --version`, `stowdb --help` (and `stowdb <verb> --help`).
- **R7.2** **This spec ships the dispatcher, not the verbs.** `--help` lists the verbs that exist; with none built it
  says so and names what is coming (backup, restore, compact). An unknown verb exits `1` naming the known ones.
- **R7.3** A tool verb finds its server by the line: `tools\{line}\` belongs with `server\{line}\` and reads its
  configuration (`..\..\server\{line}\config\stowdb.json`) unless `--config` or `--dir` is given. A tool never runs
  against another line's data: the line's format is checked first.
- **R7.4** `tools\{line}\README.md` is the tools guide: what the tools are, how they find the server, the verbs
  shipped in this release (none in this spec).
- **R7.5** The verbs of the backup and restore spec (`stowdb backup …`, `stowdb restore …`, `stowdb compact …`) are
  built in this executable; that spec adds them to R7.2's list and to the tools guide.

### R8 — Logs and the operational guide

- **R8.1** Rolling daily files `logs\stowdb-YYYYMMDD.log`, also rolled at 1 GB, 31 files kept, written whether the
  server runs interactively or as a service, plus the console when there is one. Microsoft categories at `Warning`
  except host lifetime. Format: `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}`.
- **R8.2** `README.md` in `server\{line}\` is **this product's operational guide**, copied from Highway's structure:
  quickstart, directory layout, Windows service, logs, several instances, configuration and validation, environment
  overrides, health and readiness for load balancers (with the NGINX and Kubernetes examples, against
  `/health/live` and `/health/ready`), the loopback caveat for the API and the Explorer, and the runbooks of R9.
  `{version}` and `{line}` are substituted at packaging.

### R9 — Upgrades

- **R9.1** **Within a line:** stop the service, replace `bin\`, start it. The data is read as it is.
- **R9.2** **Across lines** (a new major): unpack the new line beside the old (it creates `server\{new}\` and
  `tools\{new}\`), copy the settings into its `config\stowdb.json`, move the data across by backup and restore with the
  tools (when the backup and restore spec ships them), run the new line's `install-service`. Going back is the old
  line's `install-service`; its data is as it was left. The runbook says this and says what refuses: a server pointed
  at another line's data refuses by name (R1.7, exit `3`).
- **R9.3** The cluster runbooks (rolling upgrade of a replica set, hand-off) are `003-high-availability`'s.

### R10 — Packaging

- **R10.1** `scripts/package.ps1 -Version <v> -Rid <rid>` (and `package.bat`) writes
  `artifacts\dist\stowdb-{version}-{rid}.zip` for Windows and `.tar.gz` otherwise (for example
  `stowdb-2.0.0-win-x64.zip`), holding `server\{line}\` and `tools\{line}\` as R2.1, with empty `data\` and `logs\`
  present.
- **R10.2** Zip entries use forward slashes and empty directories have explicit entries (Highway's reasons: the
  archive must unpack on Linux and macOS). Linux scripts are written with LF endings. Windows' own `tar.exe` is used
  for `.tar.gz`.
- **R10.3** The archive carries only the operator's scripts for its platform (Windows: `run.bat`, `run.ps1`,
  `install-service.bat`, `install-service.ps1`, `uninstall-service.ps1`; Linux: `run.sh`, `install-service.sh`,
  `uninstall-service.sh`, `stowdb.service`).
- **R10.4** The repository gains `LICENSE` and `THIRD-PARTY-NOTICES.md` (SystemD.Crystal and the native libraries it
  carries, and the .NET libraries shipped), copied into the archive (open question 3).

### R11 — The development tool

- **R11.1** `Stow.Server.Local` stays the development and test host (ephemeral and persistent profiles, used by the
  suites). Its tool command becomes **`stowdb-local`** (package `StowDB.Local`), as V21 already names it, so `stowdb`
  is only the tools executable. Its banner keeps *"Development use only"* and names `stowdbs` for production.
- **R11.2** `Stow.Server` is a library (`StowServerApp`) hosted by `stowdbs` and `stowdb-local`. *Already true: 001
  removed its `Main`.*

### R12 — Proof

- **R12.1** Tests of the host as Highway's: argument parsing (every verb, every override, every refusal), exit codes,
  configuration discovery order, environment override names for every leaf, masking, the log directory resolved from
  the executable, and the host started and stopped in-process against a temporary directory (graceful stop releases
  the lock).
- **R12.2** A packaging test unpacks the Windows archive and checks the layout of R2.1, the `LINE` files, forward
  slashes and the empty directories; then runs `bin\stowdbs --version` and `--validate` from it, and `tools\…\stowdb
  --help`.
- **R12.3** An end-to-end run from the unpacked archive: `run.ps1` starts the server on a free port, the first admin
  token is read from `config\admin.token`, a database, a stow_box and a document are created and read back over
  HTTP, Ctrl+C stops it, a second start reads the same data. The service scripts are checked manually on Windows and
  on a Linux host, by the steps in the README; they need elevation and are not run by the suite.
- **R12.4** `engineering/server-host.md` describes the host, the layout and the verbs; `engineering/local.md` the
  renamed development tool; `product/intro.md`'s document table and status name both.

## Out of scope

- The tool verbs themselves (the backup and restore spec); the cluster parts (`003-high-availability`).
- Installers (MSI, `.deb`, `.rpm`), container images, package managers. The archive is the distribution, as Highway's.
- Code signing of the executables (Highway signs its release separately; StowDB decides that before 2.0 is
  released from this repository, V67).
- Any change to the wire: `engineering/STOW-PROTOCOL.md` is unchanged.

## Open questions

1. **Ports:** keep `5500` (API) and `5501` (Explorer) as StowDB's defaults, or move to a range of their own beside
   Highway's 6500/7500 (for a host running both)? Proposed: keep 5500/5501, which the development host and the samples
   use. Today the code's defaults (`EndpointOptions`, `ExplorerOptions`) are `5000` and `5001`, the protocol's
   examples use `5000`, and the development host chose `5500` to sit apart from the server's `5000`
   (`engineering/local.md`). Whichever is chosen, the code's defaults, the protocol's examples and the development
   host are made to agree, and `stowdbs` and `stowdb-local` must not share a default port.
2. **The Explorer in the server archive:** shipped and on by default on loopback (as Highway's dashboard), or off by
   default? Proposed: shipped, on, loopback only, as Highway's dashboard. This concerns the Explorer listener that
   `Stow.Server` hosts (`explorer.enabled`); the server-rendered console `Stow.Explorer` runs as its own process (V22)
   and is not in the archive by this spec.
3. **The notices file and the repository rule:** `THIRD-PARTY-NOTICES.md` must name every third-party component the
   archive carries, including the native storage library inside SystemD.Crystal, while the repository rule (001 R7.5)
   names no storage engine other than SystemD.Crystal outside package identifiers the build needs. Proposed: the
   notices file is an exception to that rule, stated in it, because a licence notice must name what it licenses.

## Addendum 2026-11-28 — `stowdb` exists before this spec (from 006 design § 7)

The maintainer chose to build 006's tool ahead of this spec, with every location on the command line. So, when this
spec is built:

- **`src/Stow.Tools` already exists** and builds `stowdb` (assembly `stowdb`), with the dispatcher, `--help`,
  `--version` and 006's verbs. B1's empty verb registry is overtaken: R7.2's list is 006's verbs (`backup`,
  `backup list|show|verify|purge`, `restore`, `swap`, `drop`), and the tools guide is
  `engineering/distribution/tools-README.md`, already written.
- **What this spec still owes the tool:** R7.3's discovery of the line's configuration (`--config`, then
  `..\..\server\{line}\config\stowdb.json`) through the shared loader of A1; `config\admin.token` (A4) as the third
  place 006 R1.4 looks for a token; the self-contained publish into `tools\{line}\bin\` (R1.1, C3); and R11.1's rename
  of the development host's command to `stowdb-local`, which until then is also called `stowdb`.
- **`Stow.Tools` references `Stow.Storage.Crystal`, `Stow.Client` and `Stow.Engine`**, not only `Stow.Hosting` and
  `Stow.Engine` (design § 1). `BoundaryTests` names it as a composition root beside `Stow.Server.Local`, and
  `RepositoryGuardTests.EngineReferencers` lists it.
- **The upgrade across lines** (R9.2) moves the data with `stowdb backup` and `stowdb restore`, which now exist.

## Addendum 2026-11-29 — approved; the tools are their own archive of the same release

The maintainer approved this spec on 2026-11-29 and decided that **`stowdb` is not a tree beside the server but a
second archive of the same release** (V69, amended the same day). One packaging run builds both; both carry the same
version and are attached to the same release. Where this addendum differs from R0–R12 or from the addendum of
2026-11-28, this addendum binds.

### What changes

- **R0, the tools row:** `stowdb` (tools) is **its own archive**, unpacked anywhere. The `--compact` row loses its
  tool: there is no `stowdb compact` (see R7.1 below).
- **R2.1:** the StowDB root holds `server\{line}\` only; the `tools\` branch is gone. `server\{line}\` gains
  **`backups\`**, the default backup root (R3.1 below). A tools install is wherever the operator unpacks the tools
  archive (`C:\stowdb\tools`, `/opt/stowdb/tools` in the guides), laid out as:

  ```
  bin\                    stowdb(.exe) and its runtime
  README.md               the tools guide (R7.4)
  LICENSE
  THIRD-PARTY-NOTICES.md  the tool embeds the storage engine for offline work, so it carries the server's notices
  ```

  An operator who runs two lines side by side during a major upgrade (R9.2) unpacks each line's tools in a folder of
  its own; the guide says so. Otherwise a tools upgrade replaces `bin\` in place.
- **R3.1:** `stowdb.json` gains the **`backup`** section of 005 R1.1: `backup.root` **`../backups`** (resolved against
  the file's directory as R2.4, so it is the line's `backups\`; 005's rule that the root is neither inside the data
  directory nor containing it holds), `backup.rateLimitBytesPerSecond` unset (no limit), `backup.backgroundOperations`
  `2`. The root is shipped **set**, so a default install can take a backup; an operator who wants it elsewhere changes
  one line.
- **R7 is replaced:**
  - **R7.1** `src/Stow.Tools` builds **`stowdb`** (self-contained, as R1.1) into the tools archive's `bin\`. It is the
    dispatcher and the verbs 006 built: `backup`, `backup list|show|verify|purge`, `restore`, `swap`, `drop`,
    `--version`, `--help`. **There is no `compact` verb:** none is specified anywhere; one would be a spec of its own.
  - **R7.2** **A tool finds its server by configuration, never by relative path.** `--config <path>`, else
    `STOWDB_CONFIG`, names the server's `stowdb.json`, read with the shared loader of A1 with the `STOWDB_*` overrides
    applied; from it the tool takes the defaults of `--dir` (`dataDir`), `--root` (`backup.root`) and `--url`
    (`api.host`, `api.port`, `api.tls`). With neither given, every location is on the command line, as 006 built it,
    and the default `--url` is `stowdbs`'s default endpoint (open question 1 below).
  - **R7.3** Online, the token is `--token`, else `STOWDB_TOKEN`, else **`admin.token` beside the configuration file
    R7.2 found** (R6). With none readable the refusal names the three places tried (006 R1.4).
  - **R7.4** `README.md` in the tools archive is the tools guide: `engineering/distribution/tools-README.md`, written
    by 006. Its *built ahead of the distribution* banner and its `dotnet run` lines are replaced by how the archive is
    installed and how a tool finds its server (R7.2, R7.3).
  - **R7.5** A tool refuses another line's store or set by its format before touching it (006 R1.5), and
    `stowdb --version` prints the storage line that `stowdbs --version` prints, so an operator or a script compares
    the two.
- **R9.2:** unchanged in substance. The new line's tools archive is unpacked beside the old one's, and the data moves
  with `stowdb backup` and `stowdb restore <set> --to <the new line's data>`.
- **R10.1:** one run of `scripts/package.ps1 -Version <v> -Rid <rid>` writes **two archives**,
  `stowdb-server-{version}-{rid}` and `stowdb-tools-{version}-{rid}` (`.zip` for Windows, `.tar.gz` otherwise), into
  `artifacts\dist\`. The server archive holds `server\{line}\` as R2.1, with empty `backups\`, `data\` and `logs\`
  present; the tools archive holds the layout above. **R10.3** is the server archive's. **R10.4**'s `LICENSE` and
  `THIRD-PARTY-NOTICES.md` go into both.
- **R11.1:** `stowdb-local` gains **`--backup-root <path>`**, passing 005's `BackupOptions` to `StowLocal`, so a
  developer can exercise backup against the development host (005's finding: until now no host could turn backup on
  from outside code).
- **R12.2:** the packaging test unpacks **both** archives and checks each layout; then runs `bin\stowdbs --version`
  and `--validate` from the server's, and `bin\stowdb --version` and `--help` from the tools'.
- **R12.3** adds, from the two unpacked archives: `stowdb --config <the server's stowdb.json> backup` goes online with
  the token read from `admin.token` and takes a set into the line's `backups\`; then `restore --as`, `swap`, and a
  read through the new name over HTTP.
- **The addendum of 2026-11-28:** what it said this spec still owes the tool is now R7.2 (`--config`,
  `STOWDB_CONFIG`), R7.3 (`admin.token`), R10.1 (the tools archive) and R11.1 (the rename). Its relative discovery
  (`..\..\server\{line}\config\stowdb.json`) is dropped: a tool is not installed beside a server.

### Why

The online verbs (`backup`, `backup list|show|verify|purge`, `restore --as`, `swap`, `drop`) run over HTTP with a
token, from an operator's workstation or a scheduler host, so the tool had no reason to live on the server's disk.
The offline verbs already refuse another line's data by its format, and `--version` on both executables prints the
storage line, so pairing tools and server by directory added nothing the format check does not give. A fixed tool
ships without touching a running server's install, and one tool serves several servers. And it matches what 006
built: every location is already an option, so the tree's relative discovery would have been new code, and dropping
it is a deletion.

### Open questions, answered

1. **Ports: `stowdbs` serves `5000` (API) and `5001` (Explorer)**, the code's defaults and the protocol's examples,
   unchanged; **`stowdb-local` keeps `5500` / `5501`**, which it chose to sit apart from the server
   (`engineering/local.md`). The two never share a default, and no code default, protocol example, sample or
   development habit moves. The proposal to give `stowdbs` `5500` could not also keep `stowdb-local` on `5500`, and
   moving the development host would have moved every sample. Highway's `6500` / `7500` collide with neither.
2. **The Explorer listener in the server archive:** shipped, on, loopback only, as proposed.
3. **The notices file:** the stated exception to the repository's rule, as proposed. The exception is written in the
   file's first lines, and the file is the only place in the repository where the native storage library is named.
