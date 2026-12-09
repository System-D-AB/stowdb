# 002 — Server distribution: tasks

> **Approved 2026-11-29. Implemented 2026-12-03, all groups chosen, except F3** (the service scripts' manual check,
> which needs an elevated Windows session and a Linux host with systemd; what was checked instead is beside it).
> Drafted 2026-10-24 from V69 (moved from version 1's records). The open questions are answered in
> `requirements.md`'s addendum of 2026-11-29, which also reshapes the tools part: `stowdb` already exists (006,
> implemented 2026-11-28) and ships as **its own archive of the same release** (V69 as amended). Depends on 001; 005
> and 006 are implemented. What was done differently is recorded beside each task. Nothing is committed: that needs
> the maintainer's go-ahead.

**Baseline before this spec:** Release build, 0 errors; 13 test projects, 1,403 tests, 0 failed.
**After:** see F1.

## Group A — Hosting library and the server executable

- [x] **A1** `src/Stow.Hosting`: configuration loader, `STOWDB_*` overrides, masked printer, exit codes (R1.4, R1.7,
  R3; design § 2, § 6). The option types move here from `src/Stow.Server/Hosting/` (`StowServerOptions` and its
  nested classes, `ConfigurationValidator`, `ConfigurationValidationException`; design addendum § 1), and
  `Stow.Server` references `Stow.Hosting`. Done when its unit tests pass and `Stow.Tools` references it without
  taking ASP.NET Core (the architecture guards say so).
  *Done differently:*
  - *The moved types are in the namespace `Stow.Hosting`; 24 files gained the `using`. `ClusterOptions` moved with
    them.*
  - *`TlsOptions.Apply` needs Kestrel, so it stayed in `Stow.Server` as the extension `TlsListen.Apply`.*
  - *`ConfigurationValidator` was written against `IConfiguration`, which `Stow.Hosting` cannot take without a
    configuration package, and nothing in `src` called it. It now checks the parsed JSON file, and names **every**
    unknown key, not the first.*
  - *`ConfigurationValidationException` derives from the copied `ConfigurationException`, so a host catches one type.*
  - *New: `ConfigurationSchema`, every setting read once by reflection. The overrides, the printer and the
    unknown-key check use that one list. Highway's printer lists its settings by hand.*
  - *The printer's lines are `  {full.dotted.key} : {value}`, one a setting, which is the format the scripts read.*
  - *The file is read by a source-generated JSON context (playbook § 9), not by reflection.*
  - *The loader also validates values (ports, addresses, TLS with no certificate, limits below 1), each by its key.*
  - *A `cluster` section binds onto `StowServerOptions.Cluster` (spec 003 says `stowdbs` maps it). Its certificates
    are objects given in code and are not settings of the file.*
  - *Guard added: `The_shared_hosting_library_and_the_tools_take_no_web_host`.*
- [x] **A2** `src/Stow.Server.Host` (`stowdbs`): arguments, run mode, `--version`, `--validate`, host factory with
  Serilog file logs, `AddWindowsService`, `AddSystemd` (R1.1–R1.5, R1.8, R2.4, R8.1; design § 1–§ 4). The new
  packages are added to the approved list in `Directory.Packages.props`, and `BoundaryTests` admits
  `Stow.Server.Host` as a composition root, each guard shown failing with a planted violation (design § 1). Done when
  `stowdbs --version` prints the storage format and the architecture tests pass.
  *Done differently:*
  - *`--version` prints `storage format : SystemD.Crystal 1.0.0 / layout 5`. Design § 4 wanted SystemD.Crystal's
    store format number; Crystal publishes it only on an open store (`StoreStatus.Format`), and its constant is
    internal. **A request to Crystal:** expose the store format as a public constant. Until then the kernel is named
    by its version.*
  - *`--validate` uses the same discovery as run mode, so it shows what a run would load.*
  - *`StowServerApp.Build` gained a `configure` hook for what belongs to the process (logs, lifetimes, shutdown
    window). `EngineLifetime`, registered first so it stops last, closes the engine after Kestrel has drained.*
  - *Packages: `Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd` 10.0.0, `Serilog.Extensions.Hosting`
    9.0.0, `Serilog.Sinks.File` 7.0.0, `Serilog.Sinks.Console` 6.0.0.*
  - *Planted violations, each restored after: an unapproved package fails `Packages_are_the_approved_set`; the
    server library referencing the storage adapter fails `The_core_and_the_server_meet_only_in_the_adapter` and
    `Public_projects_reach_no_storage_project`; ASP.NET Core in `Stow.Hosting` fails the new web-host guard; the
    development tool named `stowdb` again fails `Each_executable_has_its_own_command_name`.*
- [x] **A3** `DataDirectory` moved to `Stow.Server`; data-directory failures mapped to exit `3` by type (R1.7;
  design § 3). *It is in the namespace `Stow.Server.Hosting`. The three types are `StorageLockedException`,
  `InvalidDataException` (the engine's format refusal) and `DataDirectoryException`.*
- [x] **A4** The first admin token: `config\admin.token` with restricted permissions, `STOWDB_ADMIN_TOKEN`; the data
  directory token path removed from `StowServerApp`, the development host's own handling kept in `StowLocal` (R6;
  design § 5).
  *Done differently:*
  - *The credential is made **before** `StowServerApp.Build`, and the catalogue handed in, so the security posture
    is checked with an admin in place. A first start on a non-loopback address with TLS therefore works.*
  - *The file is written before the credential is saved, and removed if the save fails: a credential whose token was
    never written down could not be used.*
  - *A token supplied by `STOWDB_ADMIN_TOKEN` is written to the file too, as design § 5 says.*
- [x] **A5** Windows service verbs: copied SCM manager and service identity, failure actions (R1.6, R4.1, R4.6).
  *`WindowsServiceManager` is Highway's file with the namespace changed. `ServiceIdentity` is reduced to what one
  executable needs: the name and display name from the verb's options, or StowDB's defaults. `--status` for a
  service that does not exist and `--install` without elevation (exit `4`) are tested; an actual install is F3.*

## Group B — The tool reads its server

- [x] **B1** `ToolContext`: `--config`, else `STOWDB_CONFIG`, loaded by A1's loader with the overrides; `dataDir`,
  `backup.root` and the API endpoint as the defaults of `--dir`, `--root` and `--url`; `admin.token` beside the file
  as the third token place, the refusal naming all three; the default `--url` follows `stowdbs`'s default endpoint
  (R7.2, R7.3; design addendum § 6). Done when `stowdb --config <path> backup list` needs no other option, and the
  process tests of F1 pass.
  *Done differently: the dispatcher took the verb as the first word, so `stowdb --config <path> backup` (the form
  R12.3 and this task write) was refused as an unknown verb. Options are now accepted before the verb as well as
  after it. A server that listens on every interface is reached on loopback.*
- [x] **B2** `engineering/distribution/tools-README.md`: the *built ahead* banner and the `dotnet run` lines replaced
  by installing the archive, finding the server, and the two-lines case (R7.4); `stowdb --help` names `--config` and
  `STOWDB_CONFIG`.

## Group C — Scripts, configuration, packaging

- [x] **C1** `config/stowdb.json`: every leaf, every default, commented, with the `backup` section (`root`
  `../backups`, `rateLimitBytesPerSecond` unset, `backgroundOperations` `2`) (R3.1 as amended; design § 8). The ports
  are the code's defaults; nothing moves (open question 1 as answered).
  *Two shipped values are the layout's and not the code's: `backup.root` (as design § 8 says) and `dataDir`
  (`../data`; the code has none). `ShippedConfigurationTests` states both. The `cluster` section is not listed.*
- [x] **C2** `scripts/`: run, install-service, uninstall-service for Windows and Linux, `stowdb.service` (R4.2–R4.5,
  R5; design § 7). *Copied from Highway's and renamed. `install-service` checks the Explorer's port only when the
  Explorer is on, and refuses an invalid configuration before installing anything.*
- [x] **C3** `scripts/package.ps1` / `package.bat`: **two archives**, `stowdb-server-{version}-{rid}` holding
  `server\{line}\` with `backups\`, `data\` and `logs\` empty and present, and `stowdb-tools-{version}-{rid}` holding
  `bin\`, `README.md`, `LICENSE`, `THIRD-PARTY-NOTICES.md`; zip and tar.gz rules (R2.1, R10 as amended; design
  addendum § 7). `LICENSE` and `THIRD-PARTY-NOTICES.md` added to the repository, the notices file stating its
  exception (R10.4, open question 3). Done when both archives unpack as the addendum's layouts.
  - *`LICENSE`: **Apache License 2.0**, chosen by the maintainer on 2026-12-03, with `Copyright 2026 System D AB` in
    its appendix. The text is the standard one, copied from a package in the NuGet cache.*
  - *`THIRD-PARTY-NOTICES.md` lists what the published archives carry, read from the published files and the
    packages' own metadata: the .NET runtime and ASP.NET Core, Microsoft.OpenApi, SystemD.Crystal, the native storage
    library and its .NET binding, ZstdSharp, Serilog. The native library's compression libraries are listed; zlib and
    Zstandard were found in the binary, LZ4 and Snappy are listed as "where the build includes it".*
  - *Sizes for `win-x64`: server 54 MB, tools 42 MB. The `linux-x64` archives were built and inspected as well: the
    Linux scripts and the unit, LF line endings, the layouts as specified.*

## Group D — The development tool

- [x] **D1** `stowdb-local`: the command name and banner (R11.1); `--backup-root <path>` passing `BackupOptions` to
  `StowLocal`; its ports stay `5500` / `5501` (open question 1 as answered). Done when `dotnet tool` installs it as
  `stowdb-local`, `stowdb` is the tools executable alone, and `stowdb-local --dir <d> --backup-root <r>` serves a
  server that takes a backup.
  *Run by hand: started with `--dir`, `--backup-root` and `--port 5741`; `stowdb backup --url … --token …` wrote a
  set into the root. The `dotnet tool` install itself was not run; the command name is held by a guard.*

## Group E — Documents

- [x] **E1** `engineering/distribution/server-README.md` (the operational guide, R8.2; the upgrade runbook of R9 with
  `stowdb backup` and `stowdb restore <set> --to`; where the tools live). The tools guide is B2.
- [x] **E2** `engineering/server-host.md` (§ 9), `engineering/local.md` (`--backup-root`, the ports),
  `product/intro.md`'s document table, `README.md`, `CONTRIBUTING.md`, `AGENTS.md` (R12.4; design § 10 and its
  addendum). *`product/intro.md` gained the document rows and one line of the product's description (installed from
  an archive). It gained no status: that document describes the product only.*

## Group F — Proof

- [x] **F1** `tests/Stow.Server.Host.Tests` per design § 9 (R12.1). `tests/Stow.Tools.Tests` (exists: 006, 8 tests)
  gains `--config` and `STOWDB_CONFIG` supplying the defaults, `admin.token` as the third token place, and the refusal
  naming three places (R7.2, R7.3; 006 R8.1).
  *`Stow.Server.Host.Tests`: arguments, loader, overrides (a variable for every leaf), printer, shipped file,
  `--version`, `--validate`, discovery in all four places, exit codes `1`, `2`, `3`, `4`, `6`, and the host started
  and stopped in-process: readiness, the first token and its permissions, a supplied token, the log file, the
  directory lock held and released. `Stow.Tools.Tests`: 8 → 13. `Stow.Architecture.Tests`: 32 → 35.*
  *Final counts: FINAL_COUNTS*
- [x] **F2** `PackageLayoutTests`: both archives' layouts; `stowdbs --version` and `--validate` from the server's,
  `stowdb --version` and `--help` from the tools'; the end-to-end run of R12.3 across the two unpacked archives,
  including the tool's `backup`, `restore --as`, `swap` and a read through the new name (R12.2, R12.3 as amended).
  *Done differently: the server is stopped by ending its process, not by Ctrl+C: a test host has no console to send
  it from. The graceful stop is proven in-process (`HostLifecycleTests`) and by SIGTERM on Linux (F3). The test is
  Windows-only and uses `powershell.exe`, as the shipped `.bat` files do.*
- [ ] **F3** Manual check of the service scripts on Windows and on a Linux host, by the README's steps; the steps and
  results recorded beside this task (R12.3).
  **Not done.** The Windows scripts need an elevated session, which this work did not have, and the Linux host
  available (WSL, Ubuntu) does not run systemd. What was checked instead:
  - *Linux (WSL), from the `linux-x64` archives, as an ordinary user: `bin/stowdbs --version` and `--validate`;
    `bash scripts/run.sh` served on its ports; `config/admin.token` had mode `600`; the token was an admin's and no
    token got `401`; a database, a stow_box and a document were written; `stowdb --config config/stowdb.json backup`
    took a set online with the token from the file; `SIGTERM` stopped the server gracefully ("Application is
    shutting down", process gone); a second start read the document.*
  - *`install-service.sh` and `uninstall-service.sh`: syntax checked; without root each refuses with exit `1`; the
    port-reading lines, run as written, read `5861 5862` from `--validate`, and `ss` named `stowdbs` as the holder of
    both while it ran; the unit, with its root filled in, has `Type=notify`, `Restart=on-failure`, `RestartSec=2`,
    `NoNewPrivileges`, `ProtectSystem=full` and the commented `EnvironmentFile`.*
  - *Windows: the four `.ps1` scripts parse without error; `run.ps1` starts the server from the unpacked archive
    (F2); `stowdbs --status` reports a service that is not installed; `--install` without elevation exits `4`.*
  **Still to do, by hand:** on Windows, from an unpacked server archive: `scripts\install-service.bat`; the service
  runs and answers; a second run reinstalls; a port held by hand is refused by name; `scripts\uninstall-service.ps1`
  removes it and leaves data. On a Linux host with systemd: `sudo bash scripts/install-service.sh`, `systemctl status
  stowdb`, a held port refused, `sudo bash scripts/uninstall-service.sh`.

## Found while building, for the maintainer

1. **The host's cluster parts are in no spec's tasks.** Spec 003 R14 moved them to this spec (`--promote`,
   `--goodbye`, `--drain-and-stop`, the replication port in `--validate` and the scripts' port check, the commented
   `cluster` section in the shipped file, the rolling-upgrade runbook). This spec's R0 row says they are its own;
   its design § 2 and § 11 and its tasks say they are not built here. What exists: `stowdbs` runs as a cluster node
   from a `cluster` section (A1). The verbs and the runbook are not built.
2. **R7.5 and R9.2 pull against each other.** A tool refuses a backup set of another line by its format (R7.5); the
   upgrade across lines moves the data by restoring the old line's set with the new line's tool (R9.2). It matters
   only when a new major changes the format. The operator's guide says a new major's release notes state which
   earlier lines' sets its `restore` reads.
3. **A request to SystemD.Crystal:** a public constant for the store format, for `--version` (A2).
4. **A cluster's TLS certificates cannot be set from the file** (A1): `ClusterTlsOptions` holds certificate objects.
5. **`--install` with no `--config`** installs a service that finds its configuration by discovery beside the
   executable. The scripts always pass `--config`; the bare verb does as Highway's does.
6. **Two files at the repository root are not part of any project:** `AdminEndpointTests.cs` and
   `BackupAndRestoreIntegrationTests.cs`. They were there before this spec and were left alone.

## Order

A1 → A2 → A3 → A4 → A5; then D1; then B1 → B2; C1 → C2 → C3; E1 → E2; F1 → F2 → F3. A1 comes first because the host
and the tool share it; D1 before C3, so that one command is called `stowdb` when the archives are first built; C3
before F2.

## Amended by other specs

- **2026-10-24, spec 008** (the client and the server own their types): `Stow.Abstractions` no longer exists. `Stow.Tools` references `Stow.Engine` where it needs server types (design § 1 updated).
- **2026-11-28, spec 006** (built ahead of this spec): `src/Stow.Tools`, its verbs, `tests/Stow.Tools.Tests` and
  `engineering/distribution/tools-README.md` exist; see the requirements' addendum of 2026-11-28.
