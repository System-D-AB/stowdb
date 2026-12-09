# 002 — Server distribution: design

> Drafted 2026-10-24 from V69 (moved from version 1's records). Every section names the Highway file it copies, by its
> path inside Highway's repository. *Copy* means: take the file, rename Highway to StowDB, apply R0 of the
> requirements, and keep the rest, including its comments' reasons. Each copied file begins with a comment naming its
> origin (playbook § 1).

## 0. What changed from version 1's draft

The draft was written against version 1's code. Corrected here to the code as 001 left it:

- **`Stow.Server` is already a library** (001 removed its `Main`), so version 1's task to remove it is gone; R11.2
  records the fact.
- **The development tool is still `stowdb`** (`ToolCommandName` in `Stow.Server.Local.csproj`), although V21 names
  it `stowdb-local`. That gap is a defect, fixed here by R11.1.
- **Configuration keys follow `StowServerOptions` as it is:** the bind address is `api.host` / `explorer.host`
  (`EndpointOptions.Host`, `ExplorerOptions.Host`), not `bindAddress`; there is no observability section, because
  `ObservabilityOptions` is not part of `StowServerOptions` (the server constructs it with defaults). It joins the
  file only if it becomes an option.
- **Ports:** the code's defaults are `5000` / `5001`; only the development host uses `5500` / `5501`. Open question 1
  now states this.
- **The Explorer:** the Explorer on its own port is the listener `Stow.Server` hosts (`ExplorerEndpoints`, a static
  page under a strict CSP). `Stow.Server.Host` does not reference `Stow.Explorer`, the server-rendered console that
  runs as its own process (V22).
- **The repository's guards:** `Directory.Packages.props` is the approved package list enforced by
  `RepositoryGuardTests`, and `BoundaryTests` allows only `Stow.Server.Local` to reference `Stow.Storage.Crystal`
  ("only the composition root constructs the engine"). Both are widened, deliberately, for the new host (§ 1).
- **Documents:** the engineering documents are `engineering/server-host.md` and `engineering/local.md`; the index of
  documents is `product/intro.md`'s table. There is one agent file, `AGENTS.md`. Session notes go into `tasks.md`
  (playbook § 10).

## 1. Projects

```
src/Stow.Hosting          → library  (configuration loader, overrides, printer, exit codes; shared, § 6)
src/Stow.Server.Host      → stowdbs  (Exe; references Stow.Hosting, Stow.Server, Stow.Storage.Crystal)
src/Stow.Tools            → stowdb   (Exe; references Stow.Hosting and Stow.Engine only, until the backup and
                                      restore spec adds what its verbs need)
src/Stow.Server.Local     → stowdb-local (dotnet tool; unchanged but for its command name and banner)
src/Stow.Server           → library  (already; 001)
```

`Stow.Server.Host` takes `InvariantGlobalization`, `IsPackable=false`, `InternalsVisibleTo Stow.Server.Host.Tests`,
and the packages Highway's host takes: `Microsoft.Extensions.Hosting.WindowsServices`,
`Microsoft.Extensions.Hosting.Systemd`, `Serilog.Extensions.Hosting`, `Serilog.Sinks.File`, `Serilog.Sinks.Console`.
They are added to `Directory.Packages.props`, which is the approved list (`RepositoryGuardTests` fails on a package
not in it), with their versions. `Stow.Server` already brings ASP.NET Core.

`BoundaryTests.The_core_and_the_server_meet_only_in_the_adapter` names the composition roots allowed to reference
`Stow.Storage.Crystal`: `Stow.Server.Local` today, `Stow.Server.Host` added. `Stow.Tools` references no storage
project in this spec.

## 2. Files of `Stow.Server.Host`, and what each copies

| File | Copies (Highway) | Changes |
|---|---|---|
| `Program.cs` | `src/Highway.Server.Host/Program.cs` | verbs, `--validate`, run mode, `DiscoverConfigFile`, `PrintVersion`, `Usage`; **without** `--promote`, `--goodbye`, `--drain-and-stop` (`003-high-availability`), `--compact`, `--wipe-data` (tools). Data-directory failures are recognised by type (`StorageLockedException`, the `InvalidDataException` of `CrystalEngine.Open`'s format refusal, the `DataDirectory` checks), not by message text |
| `HostArguments.cs` | `src/Highway.Server.Host/HostArguments.cs` | the same parser and refusals, less the deferred verbs |
| `ExitCodes.cs` (in `Stow.Hosting`) | `src/Highway.Client.Hosting/ExitCodes.cs` | values `0`–`6` copied (R1.7) |
| `HostFactory.cs` | `src/Highway.Server.Host/HostFactory.cs` | `WebApplication` instead of the generic host: `StowServerApp.Build` returns the app; the factory adds Serilog, `AddWindowsService`, `AddSystemd`, `ShutdownTimeout` 30 s, and the first-token step (§ 5) |
| `HostLogging.cs` | `src/Highway.Server.Host/HostLogging.cs` | `stowdb-.log`; otherwise identical |
| `Service/WindowsServiceManager.cs`, `Service/ServiceIdentity.cs` | `src/Highway.Client.Hosting/WindowsServiceManager.cs`, `ServiceIdentity.cs` | copied (Win32 SCM P/Invoke, failure actions 5 s / 30 s / 60 s, reset 24 h); identity defaults `StowDB`, *StowDB Server*, *StowDB document database server.* |
| `Configuration/ConfigurationLoader.cs` (in `Stow.Hosting`) | `src/Highway.Server.Host/Configuration/ConfigurationLoader.cs` | loads JSON with comments into `StowServerOptions`; relative paths against the file's directory (or the working directory for an override that set them, as Highway does); then `ConfigurationValidator` for unknown keys |
| `Configuration/EnvironmentOverrides.cs` (in `Stow.Hosting`) | `src/Highway.Server.Host/Configuration/EnvironmentOverrides.cs` | prefix `STOWDB_`, leaves discovered by reflection over `StowServerOptions`; no aliases |
| `Configuration/EffectiveConfigurationPrinter.cs` (in `Stow.Hosting`) | `src/Highway.Server.Host/Configuration/EffectiveConfigurationPrinter.cs` | prints every leaf, masks `api.tls.certificatePassword`, `explorer.tls.certificatePassword` |
| `Configuration/ConfigurationException.cs` (in `Stow.Hosting`) | `src/Highway.Server.Host/Configuration/ConfigurationException.cs` | |

`StowServerOptions` keeps its shape; the JSON is its camel-cased serialisation. `TlsOptions.Certificate`
(an `X509Certificate2`) is not a configuration leaf and is excluded from discovery. `RateLimitOptions.Window` is a
`TimeSpan` and is written in the file as `"00:00:01"`.

Highway's shared register also has `7` (invalid arguments), used by `Highway.Client.Hosting`'s verb parser; the
server host's register is `0`–`6`, and so is StowDB's. An unknown argument exits `1` with the known arguments
listed, as Highway's server host does (`Program.Run` on a `CommandLineException`).

## 3. Run mode

```
Parse → (verb? → SCM) → LoadConfiguration → DataDirectory.Validate(dataDir) → CrystalEngine.Open (bootstrap, sync,
says so) → StowServerApp.Build(options, engine) → HostFactory adds logging, service lifetime → app.Run()
```

`DataDirectory`'s checks (exists or creatable, writable, not cloud-synced or a network path unless allowed, lock
translation) are the development host's, moved from `Stow.Server.Local` to `Stow.Server` so both hosts use them.
Shutdown is `StowServerApp`'s: Kestrel drains, the engine closes. Opening the engine is bootstrap and carries the
comment that says so (playbook § 6).

## 4. Version

`stowdbs --version`:

```
stowdbs 2.0.0
  storage format : crystal {SystemD.Crystal format} / layout {CatalogStore.LayoutVersion}
  runtime        : win-x64
```

Both numbers come from code (`SystemD.Crystal`'s exposed format version, `CatalogStore.LayoutVersion` in
`Stow.Layout`), never typed. The product version comes from `Directory.Build.props`, as `_capabilities` reports it.

## 5. The first admin token

After the engine opens and the auth catalogue loads, before Kestrel starts: if no admin credential exists, take
`STOWDB_ADMIN_TOKEN` or generate one (`TokenHasher`), save the credential (it lives in `-sys-`, `-users-`), and write
the token to `config\admin.token` next to the loaded configuration file (or beside the executable with no file).
Permissions: Windows — an ACL granting full control to the running identity and `BUILTIN\Administrators` only, with
inheritance removed; Linux — create with mode `0600`. The log line: *"Admin token written to {path}. Read it and keep
it; StowDB does not show it again."*

`StowServerApp.Build` today reads `.stow_admin_token` from the data directory and registers it when no admin
credential exists. That path is removed from `StowServerApp` (R6.3); the development host keeps its own token
handling in `StowLocal`, which writes that file, and takes over the read if it still needs it.

## 6. `stowdb` (tools)

```
src/Stow.Tools/Program.cs        dispatcher: --version, --help, <verb> …
src/Stow.Tools/IToolVerb.cs      Name, Summary, RunAsync(args, ToolContext, ct) → exit code
src/Stow.Tools/ToolContext.cs    the line's server configuration, found as R7.3, loaded with the host's loader
src/Stow.Tools/ToolVerbs.cs      the registry: empty in this spec
```

The configuration loader is shared: it lives in the small library `src/Stow.Hosting` (the loader, the overrides, the
printer, the exit codes), referenced by both executables, so a tool reads `stowdb.json` exactly as the server does.
Because the loader binds `StowServerOptions` and calls `ConfigurationValidator`, `Stow.Hosting` references
`Stow.Server` for those types, or the two types move into `Stow.Hosting`; the implementation picks the move if
`Stow.Tools` would otherwise carry ASP.NET Core, and records it in `tasks.md`. `--version` prints the same storage
line as `stowdbs`, so an operator can check that tools and server agree.

## 7. Scripts and packaging

`scripts/` at the repository root, copied from Highway's `scripts/` with the renames: `run.bat`, `run.ps1`, `run.sh`,
`install-service.bat`, `install-service.ps1`, `install-service.sh`, `uninstall-service.ps1`, `uninstall-service.sh`,
`stowdb.service` (from `highway.service`), `package.bat`, `package.ps1`. `install-service.ps1` reads ports from
`--validate`'s lines `  api.port : {port}` and `  explorer.port : {port}` (the printer's format is fixed for this).

`package.ps1` stages:

```
temp/server/{line}/  bin (dotnet publish Stow.Server.Host -r {rid} --self-contained), config/stowdb.json,
                     data/, logs/, scripts/ (platform set), LINE, README.md, LICENSE, THIRD-PARTY-NOTICES.md
temp/tools/{line}/   bin (dotnet publish Stow.Tools -r {rid} --self-contained), LINE, README.md
```

then writes the archive (zip by hand with forward slashes and directory entries; `tar.exe` for `.tar.gz`) and removes
the stage. The two `README.md` templates live in `engineering/distribution/` (public): `server-README.md` and
`tools-README.md`, with `{version}` and `{line}` substituted. The server guide is copied from Highway's
`docs/distribution/README.md`.

## 8. Configuration file shipped

`config/stowdb.json` at the repository root, the template the package copies: every `StowServerOptions` leaf with its
default and a one-line comment, in Highway's grouping of `config/highway.json` (API, Explorer, data and durability,
storage, query, aggregates, rate limit). A test checks that it lists every leaf and every default equals the code's;
the ports follow open question 1, and if they differ from the code's defaults, the code's defaults change with them.

## 9. Tests

`tests/Stow.Server.Host.Tests` (xUnit), copying the structure of Highway's `tests/Highway.Server.Host.Tests`:

- `HostArgumentsTests`: every verb and option; refusals; `--install --start`.
- `ConfigurationLoaderTests`: discovery order; relative paths; unknown key refused; precedence.
- `EnvironmentOverridesTests`: a name for every leaf; an unknown `STOWDB_*` ignored.
- `EffectiveConfigurationPrinterTests`: masking; the port lines' format (the scripts read it).
- `ShippedConfigurationTests`: § 8.
- `HostLifecycleTests`: start in-process on a temporary directory and a free port; `/health/ready` answers; stop
  releases the lock (a second open succeeds); the first token file is written once with restricted permissions.
- `PackageLayoutTests` (R12.2, R12.3): run `package.ps1` for `win-x64` into a temporary directory and check the
  archive, then the end-to-end run. Marked as a category the default run includes; it takes a publish.
- `tests/Stow.Tools.Tests`: `--help` with no verbs, an unknown verb, `--version`.

The guards of § 1 (the approved packages, the composition roots) are shown failing with a planted violation, then
passing (playbook § 5).

## 10. Documents

- `engineering/distribution/server-README.md`, `tools-README.md` (public; they ship).
- `engineering/server-host.md`: the host, layout, verbs, first token, logs (extended for `stowdbs`).
- `engineering/local.md`: `stowdb-local`, and its port, which must not collide with `stowdbs`'s.
- `product/intro.md`: the document table, and the status (the distribution exists).
- `README.md` and `CONTRIBUTING.md`: how to run StowDB (archive) and how to develop (development tool). `AGENTS.md`
  names `stowdbs`, `stowdb` and `stowdb-local`.
- `engineering/STOW-PROTOCOL.md`: nothing changes on the wire. If open question 1 changes the default port, the
  protocol's `curl` examples follow it.

## 11. What this design deliberately does not do

- No cluster verb, replication port or rolling-upgrade runbook (`003-high-availability`).
- No tool verb (the backup and restore spec).
- No installer, container image or package-manager entry; the archive is the distribution.
- No dependency on Highway: its code is copied, not referenced.
- No new database behaviour in the host: everything it serves is `StowServerApp`'s.

## Addendum 2026-11-29 — two archives; what changes in §§ 1, 6–11

Approved 2026-11-29 with the requirements' addendum of the same date, which binds where this design differs from it.

- **§ 1:** `Stow.Tools` references `Stow.Hosting`, `Stow.Engine`, `Stow.Storage.Crystal` and `Stow.Client` (the last
  three since 006; `BoundaryTests` and `RepositoryGuardTests` already name it). `Stow.Hosting` must not bring ASP.NET
  Core into `stowdb`, so **the option types move**: `StowServerOptions` and its nested option classes (`BackupOptions`
  among them), `ConfigurationValidator` and `ConfigurationValidationException` go from `src/Stow.Server/Hosting/` to
  `Stow.Hosting`, and `Stow.Server` references `Stow.Hosting`. This is decided here, not left to the implementation as
  § 6 had it. `Stow.Server.Local` keeps `DataDirectory` until A3 moves it.
- **§ 6:** there is no `IToolVerb` registry and no `ToolVerbs.cs`: 006 built the dispatcher as a `switch` in
  `src/Stow.Tools/Program.cs`, and nothing is added for its own sake. `ToolContext` (`src/Stow.Tools/ToolContext.cs`,
  006) gains one step before its online/offline probe: `--config`, else `STOWDB_CONFIG`; the file is loaded by
  `Stow.Hosting`'s loader with the `STOWDB_*` overrides applied, and `dataDir`, `backup.root` and the API endpoint
  (`api.host`, `api.port`, `api.tls`) become the defaults of `--dir`, `--root` and `--url`, each still overridable.
  The token's third place is `admin.token` beside that file. With no configuration the context is 006's as built,
  except that the default `--url` follows `stowdbs`'s default endpoint, `http://127.0.0.1:5000`.
- **§ 7:** `package.ps1` stages two trees and writes two archives:

  ```
  temp/server/server/{line}/  bin (dotnet publish Stow.Server.Host -r {rid} --self-contained), config/stowdb.json,
                              backups/, data/, logs/, scripts/ (platform set), LINE, README.md, LICENSE,
                              THIRD-PARTY-NOTICES.md
  temp/tools/                 bin (dotnet publish Stow.Tools -r {rid} --self-contained), README.md, LICENSE,
                              THIRD-PARTY-NOTICES.md
  ```

  into `artifacts/dist/stowdb-server-{version}-{rid}.zip|.tar.gz` and `stowdb-tools-{version}-{rid}.zip|.tar.gz`,
  with the same zip and tar rules for both. `tools-README.md` is substituted as before; its banner goes (requirements
  R7.4 as amended). There is no `LINE` file in the tools archive: the line is in `stowdb --version`.
- **§ 8:** the shipped file gains the `backup` section with `root` `../backups`, `rateLimitBytesPerSecond` absent
  (written as `null`, D9) and `backgroundOperations` `2`. The leaf-and-default test covers it; `backup.root` is the one
  leaf whose shipped value is not the code's default (unset), and the test states that exception. The ports are the
  code's defaults, unchanged (open question 1 as answered).
- **§ 9:** `tests/Stow.Tools.Tests` exists (006, eight process tests against the built `stowdb.dll`). Added there:
  `--config` and `STOWDB_CONFIG` supplying the defaults; `admin.token` as the third token place; the refusal naming
  three places. `PackageLayoutTests` runs `package.ps1` once and checks both archives, then the end-to-end of R12.3
  across the two unpacked archives: the server from its archive, the tool from its own, the token read from
  `config/admin.token`. `tests/Stow.Server.Host.Tests` as written.
- **§ 10:** `engineering/server-host.md` says where the tools live and how a tool finds the server (`--config`,
  `STOWDB_CONFIG`, `admin.token`); `engineering/local.md` gains `--backup-root` and states that `stowdb-local` keeps
  `5500` / `5501` apart from `stowdbs`'s `5000` / `5001`; the protocol's examples are unchanged.
- **§ 11:** add: no `compact` verb, and no relative discovery of a server from the tool's own location.
