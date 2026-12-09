# Server host and security model

This document describes the server host: its architecture, security posture, authentication, authorisation,
background services and health.

## 1 · Architecture and process model

`Stow.Server` is built with **`WebApplication.CreateSlimBuilder`**, which omits ASP.NET Core subsystems StowDB does not
need (IIS integration, regex routing, static web assets) and starts 41% faster than the standard `CreateBuilder`.

```
[ HTTP/JSON Clients ]        [ Web Browser ]
        |                           |
   (API Port)                (Explorer Port)
        |                           |
  [ API Listener ]          [ Explorer Listener ]
        \                          /
         \                        /
       [ TokenAuthenticator Middleware ]
                    |
           (Resolves Principal)
                    |
       [ AuthorizingStowEngine ]  <--- Engine boundary
                    |
         [ Storage Operations ]   <--- Principal-free (V16.5)
```

- **HTTPS re-enabled:** `CreateSlimBuilder` omits HTTPS by default, assuming a TLS-terminating reverse proxy;
  `Stow.Server` re-enables Kestrel HTTPS with `UseKestrelHttpsConfiguration()`.
- **Separation of concerns:** `Stow.Server` is the only assembly referencing ASP.NET Core. The storage projects and
  `Stow.Engine`, the engine contract between the host and the storage adapter, have no web dependencies. The wire
  parsers (`QueryParser`, `AggregateParser`) live in `Stow.Server/Protocol`.

---

## 2 · Dual listeners and security posture

StowDB runs two Kestrel listeners on distinct endpoints (V18.2):
1. **API listener (`opts.Api`):** HTTP/JSON queries, writes and admin commands.
2. **Explorer listener (`opts.Explorer`):** serves the static management SPA.

### The `SecurityPosture` guard

Before any listener binds a socket, `SecurityPosture.Validate` runs:
- **Non-loopback bind without an admin credential:** refused at startup, so no unsecured instance is exposed.
- **Non-loopback bind without TLS:** refused at startup, so traffic across external networks is encrypted.
- **Explorer non-loopback without TLS:** refused at startup.
- **Loopback bootstrap:** allowed when no admin credential exists, with a prominent startup notice and log entry.

---

## 3 · Authentication

Authentication uses **opaque bearer tokens** (`Authorization: Bearer stow_{id}_{secret}`), checked against the
credential catalogue:

```
Authorization: Bearer stow_{id}_{secret}
    |
    v
Parse {id} & {secret}
    |
    v
Verified-token cache hit? (SHA-256 of the token → credential id, stored-hash fingerprint)
    |  yes: skip the hash          no: ↓
    v
Catalogue lookup (in memory, written through to storage) → PBKDF2-HMAC-SHA512, 210 000 iterations (FixedTimeEquals)
    |
    v
Principal { Name, Kind, Grants: (db -> role) }   ← grants always read from the catalogue, never cached
```

- **Hashing (V57):** secrets are PBKDF2-HMAC-SHA512, 210 000 iterations, with a per-credential salt; each credential
  records its scheme.
- **Verified-token cache:** `VerifiedTokenCache` (10 000 entries, least recently used evicted) remembers a token that
  verified, keyed by a SHA-256 of the token, never the token. The entry holds a fingerprint of the credential's stored
  hash: a changed secret or a deleted credential stops matching, with nothing to invalidate. Failures are never
  cached, so guessing always pays the full hash. Only a token's first use pays PBKDF2.
- **Storage (V52):** users are server-wide, in the stow_box `-users-` of the server database `-sys-`; grants are per
  database, in each database's stow_box `-auth-`. Every credential is loaded into memory once at startup, and every
  change is written to storage before it is applied in memory. Names beginning with `-` are refused for user
  databases and stow_boxes, so no request can address these (C38).
- **Revocation:** deleting the credential revokes the bearer token immediately, with no propagation delay and no
  denylist.
- **Constant time and a uniform response:** verification uses `CryptographicOperations.FixedTimeEquals`. A failed
  lookup runs a dummy computation, so every failure is the same `401` with no timing difference.
- **Leakage prevention:** bearer tokens never appear in log entries, metrics, trace tags or error messages.

---

## 4 · Authorisation (V56)

Three layers, each doing one thing:

| Layer | Where | Does |
|---|---|---|
| **Declare** | every `Map…` call: `.RequireAccess(StowAccess.Reader)` etc. | the protocol catalogue's `Auth` column, as route metadata |
| **Decide** | `AccessMiddleware`, after `UseRouting`, before any handler | `401` without a credential; `404` for a database the caller holds no grant on (the same body as a missing one); `403` for a lower role; leaves the principal and the decided role in `HttpContext.Items` |
| **Enforce** | `AuthorizingStowEngine`, the **per-request** `IStowEngine` handlers resolve | opens only databases the caller holds the decided role on, whatever the handler asks; lists only the caller's databases; create and drop need the server admin |

- **Fail closed:** a `/v2` route that declares no access is not served. `AccessDeclarationTests` fails the build when a
  mapped route lacks a declaration or disagrees with the catalogue, in either direction.
- **Storage never sees a principal:** the storage engine is unaware of users. Background services (metrics, health)
  hold the engine itself; handlers cannot resolve it.
- **`_batch`** is declared `reader` and calls `AccessMiddleware.Require(ctx, StowRole.Writer)` before opening the
  database when it holds a save or a delete.
- **Users and grants** are `admin` only; a new user has no grants; `admin` is granted only on `*`; grants are revoked
  with `DELETE /v2/_grants/{id}/{db}`; the last server admin cannot be revoked or deleted (`409`).

- **Data-level isolation:** grants are scoped `(user, database, role)` (C37).
- **Role matrix:**
  - **`admin`:** system-wide superuser across all databases and credentials.
  - **`owner`:** full DDL + DML on one database (create and drop stow_boxes and indexes, read, write, query).
  - **`writer`:** DML only (read, write, delete, query). Never creates or drops indexes or stow_boxes.
  - **`reader`:** read only (point reads, queries, `_queryable`).
- **Default deny:** a route lacking a declaration is refused.
- **Schema disclosure:** `_queryable` requires the `reader` role on the target database.

---

## 5 · Explorer hosting

The Explorer listener serves a static single-page application (SPA):
- **No server-side rendering:** no server session, no backend state, and no data access on the explorer's behalf.
- **Strict Content-Security-Policy:** includes `default-src 'self'; object-src 'none';` and denies framing.
- **Automatic CORS origin:** the server computes the CORS origin for the API listener from the explorer's listener
  address (`http://{host}:{port}`).
- **Architectural tripwire (V18.5):** if the explorer ever needs server-side state or server data access, the
  single-process hosting model must be revisited.

The standalone Razor Pages Explorer is described in [`explorer.md`](explorer.md).

---

## 6 · Background services and lag reporting

- **`EngineMetricsPoller`** reads the engine's metrics (`IStowEngineMetrics`) into StowDB's meter
  ([`observability.md`](observability.md)).
- **Index builds are not a background job:** declaring an index on a populated stow_box backfills it within the
  declaration ([`storage.md`](storage.md)).
- **No background service runs today**, so readiness lists none. A service that applies work behind the write path
  derives from **`StowBackgroundService`** and reports
  `CurrentSequence` and `AppliedSequence`. Its lag (V8) is computed directly:

$$\text{Lag} = \max(0, \text{CurrentSequence} - \text{AppliedSequence})$$

---

## 7 · Health and observability

- **Liveness (`/health/live`):** `200 OK` while the process is up.
- **Readiness (`/health/ready`):** `200 OK` only when the store is open and every `StowBackgroundService` reports
  $\text{Lag} \le 1000$ (a fixed bound); otherwise `503 Service Unavailable`, listing each service's current, applied
  and lag values.
- **Allocation-free counters (`Counters.cs`):** an in-memory array of atomic 64-bit integers (`Interlocked`) indexed
  by enum (`CounterKey`). No allocation on the request path.

---

## 7a · Clusters (spec 003)

With `StowServerOptions.Cluster` set (the `cluster` section of `stowdb.json` for `stowdbs`, `StowLocalOptions.Cluster` for the development host), the server is a cluster node:

- **`ClusterService`** (`src/Stow.Server/Cluster/`), a hosted service, holds the role view, the peer watcher (every
  peer's `_peer/status` every second), elections, the fence backstop, takeover, goodbye, rejoin and quarantine. Every
  role change runs under one gate.
- **`ClusterGateMiddleware`**, after routing and before access, refuses with `503 not_primary` every route that needs
  the primary on any other node, and every request carrying an epoch above the node's; it puts `Stow-Epoch` and
  `Stow-Primary` on every response. A route declares where it is served with `StowAccess.AnyNode`.
- **Node-to-node routes** (`/v2/_cluster/_peer/…`) have their own access scope, `cluster`, admitted by the cluster
  secret's HMAC, never by a user's credential.
- **Readiness** is `200` only on the primary. A node that is not primary makes no credential of its own at start: the
  primary's arrive by replication.
- **A server that runs alone** maps the same `/v2/_cluster` routes and answers them `422 not_supported`.

The model and its guarantees are [`high-availability.md`](high-availability.md); the runbook is
[`failover.md`](failover.md).

## 8 · `Stow.Server.Local`

`StowLocal` provides an in-process testing profile running the same `Stow.Server` host ([`local.md`](local.md)):
- Ephemeral port (`Port = 0`) on loopback `127.0.0.1`.
- An admin credential generated per instance; `CreateClient()` carries the local host's well-known admin token.
- A temporary SystemD.Crystal store, deleted on `DisposeAsync()`.
- `SecurityPosture` is satisfied, never bypassed.

---

## 9 · The server executable, `stowdbs` (spec 002)

`Stow.Server` is a library with no entry point. Three projects compose it into something that runs:

| Executable | Project | For |
|---|---|---|
| **`stowdbs`** | `src/Stow.Server.Host` | production: the server an operator installs |
| `stowdb-local` | `src/Stow.Server.Local` | development and the test suites ([`local.md`](local.md)) |
| `stowdb` | `src/Stow.Tools` | the operator's tools, which open the engine offline ([`backup-and-restore.md`](backup-and-restore.md)) |

`stowdbs` adds configuration loading, logs, service lifetime and verbs to `StowServerApp.Build`. **It adds no
database behaviour**: everything it serves is `StowServerApp`'s. Its files were copied from Highway's server host and
renamed; each says so in its first line. The operator's guide, which ships in the archive, is
[`distribution/server-README.md`](distribution/server-README.md).

### What the executables share: `Stow.Hosting`

`src/Stow.Hosting` holds what `stowdbs` and `stowdb` both need, and takes no ASP.NET Core, so the tools read a
server's configuration exactly as the server does without carrying a web host:

- **The options** (`StowServerOptions` and its sections, `ClusterOptions`). `stowdb.json` is their camel-cased JSON.
  Applying TLS to a Kestrel listener is the one part that needs the web host, and stays in `Stow.Server`
  (`TlsListen`).
- **`ConfigurationSchema`:** every setting, read once by reflection from the options. The environment overrides,
  the printer and the unknown-key check all use this one list, so a setting added to the options is a setting of
  all three.
- **`ConfigurationLoader`:** code defaults, then the file (JSON with comments, read by a source-generated context),
  then the environment, then the command line; then relative paths are resolved and the values validated.
  - A key the file holds and StowDB does not know is refused, naming **every** such key (`ConfigurationValidator`).
  - A relative path from the file is resolved against the file's folder; one from the environment or the command
    line against the working directory.
- **`EnvironmentOverrides`:** `STOWDB_` and the setting's path with dots as underscores, in capitals
  (`api.port` is `STOWDB_API_PORT`). An unknown `STOWDB_*` variable is ignored: the environment is shared space.
- **`EffectiveConfigurationPrinter`:** one line a setting, `  {key} : {value}`, secrets masked. **The format is a
  contract:** the service scripts read `api.port`, `explorer.enabled` and `explorer.port` from these lines.
- **`ExitCodes`:** `0` success, `1` unexpected, `2` configuration invalid, `3` data directory unusable, `4` privilege
  insufficient, `5` service state conflict, `6` platform unsupported.

### The command line

```
stowdbs                              run: serve until Ctrl+C, SIGTERM or a service stop
stowdbs --version                    the product version, the storage format, the runtime identifier
stowdbs --validate [--config <p>]    load and check the configuration, print it masked, open nothing
        --config <path> --port <n> --bind <addr> --data-dir <path>      overrides, for run and validate
stowdbs --install [--start] | --uninstall | --status | --start | --stop
        --service-name <name> --service-display <name>                   the Windows service
```

- **Discovery** without `--config`: `stowdb.json` in the working directory, then its `config/`, then beside the
  executable, then its `config/`. With none found the server runs on code defaults, with a warning that names where
  it looked: loopback, data beside the executable.
- **An unknown argument** exits `1`, listing the known ones. **A service verb with a run override** is refused,
  naming both.
- **The service verbs** drive the Windows Service Control Manager by Win32 (`Service/WindowsServiceManager.cs`): the
  service is `StowDB`, automatic start, restarted after 5 s, 30 s and 60 s, the count reset after 24 h. Elsewhere
  they exit `6`, and the systemd scripts are the way.
- **`--version`** prints the storage line `SystemD.Crystal {version} / layout {n}`. `stowdb --version` prints the
  same line, so the two can be compared. SystemD.Crystal publishes its store format only on an open store, so the
  kernel is named by its version.

### Run mode

```
arguments → configuration → data-directory checks → open the engine (bootstrap) → first admin token
          → StowServerApp.Build (with the host's hook) → run → graceful stop
```

- **The data-directory checks** (`DataDirectory`, in `Stow.Server`, shared with the development host): resolved to
  an absolute path; a network path or a cloud-synced folder refused; the leaf created, a missing parent refused.
- **A data-directory failure exits `3`,** recognised by its type and never by the words of its message: the store is
  held by another process, holds data this build does not read, or its path is refused. The message is the cause's
  own.
- **The host's hook** into `StowServerApp.Build` adds what belongs to the process, not to the server: Serilog as the
  one logging pipeline, the Windows-service and systemd lifetimes (both registered; each does nothing off its
  platform; under systemd the host signals readiness), and a 30-second shutdown window.
- **The graceful stop.** `EngineLifetime` is the first hosted service registered, so it stops last: Kestrel has
  drained and every other service has stopped, then the engine closes (SystemD.Crystal syncs every WAL with unsynced
  writes) and the directory lock is released. A start that fails half-way closes the store as well.
- **A cluster node.** A `cluster` section in the file binds onto `StowServerOptions.Cluster`, and the engine is
  opened with its replication settings, as the development host opens it. The secret belongs in
  `STOWDB_CLUSTER_SECRET`. The cluster's certificates are given in code and are not settings of the file.

### The first admin token

On a start against a store with no admin credential, `stowdbs` makes one before the server is built, so the
security posture is checked with it in place:

- The token is `STOWDB_ADMIN_TOKEN` when that is set, else generated. It is written to **`admin.token` beside the
  configuration file** (beside the executable when there is no file), in a new file only the running account and
  `BUILTIN\Administrators` can read (inheritance removed) on Windows, mode `0600` elsewhere.
- **The file is written before the credential is saved**: a credential whose token was never written down could not
  be used by anyone.
- **It is written once.** With an admin credential in the store, nothing is read or written, and the variable is
  ignored. Deleting the file does not revoke the token.
- **The log names the file, never the token.**
- `stowdbs` writes nothing of StowDB's at the root of the store. The `.stow_admin_token` in a data directory is the
  development host's alone; `StowServerApp.Build` reads no token file.
- A cluster node that is not primary makes no credential: the primary's arrive by replication.

### Logs

Serilog writes the console and rolling daily files, `stowdb-YYYYMMDD.log`, also rolled at 1 GB, 31 kept. Microsoft's
categories are at `Warning`, except the host's lifetime. **The folder has no setting:** it is `logs/` beside the
executable's `bin/`, resolved from the executable and never from the working directory, which for a Windows service
is `System32`.

### The layout, and the two archives

`scripts/package.ps1 -Version <v> -Rid <rid>` writes two archives into `artifacts/dist/`, `.zip` for Windows and
`.tar.gz` otherwise:

```
stowdb-server-{version}-{rid}        server/{line}/   bin, config (stowdb.json), backups, data, logs, scripts,
                                                      LINE, README.md, LICENSE, THIRD-PARTY-NOTICES.md
stowdb-tools-{version}-{rid}         bin, README.md, LICENSE, THIRD-PARTY-NOTICES.md
```

- **The line is the major version.** Every `{line}.x` release upgrades in place by replacing `bin/`; a new major
  installs beside the old one on new data. There is one `StowDB` service, and installing a line points it at that
  line, which is what makes a major upgrade reversible.
- **Zip entries are written with forward slashes, and empty folders have entries of their own,** or the archive
  would not unpack on Linux and macOS, and would drop `backups/`, `data/` and `logs/`.
- **The scripts** (`scripts/`, copied from Highway's): `run`, `install-service` and `uninstall-service` for Windows
  and Linux, and the `stowdb.service` unit template. The install scripts re-point the one service from another line,
  naming it, and refuse a port that is held, naming the holder.
- **`config/stowdb.json`** is the shipped configuration: every setting with its default. Two values are the
  layout's and not the code's: `dataDir` is `../data` and `backup.root` is `../backups`.

### Where the tools live, and how a tool finds its server

`stowdb` is not installed beside the server: it is its own archive, unpacked anywhere. **A tool finds its server by
configuration, never by relative path:**

- `--config`, else `STOWDB_CONFIG`, names the server's `stowdb.json`. It is loaded by `Stow.Hosting`'s loader with the
  `STOWDB_*` overrides applied, and gives the defaults of `--dir` (`dataDir`), `--root` (`backup.root`) and `--url`
  (the API endpoint; a server listening on every interface is reached on loopback).
- The admin token is `--token`, else `STOWDB_TOKEN`, else `admin.token` beside that file. With none found the
  refusal names the three places.
- With no configuration, every location is on the command line, and `--url` defaults to `http://127.0.0.1:5000`.

### Ports

`stowdbs` serves **`5000`** (API) and **`5001`** (Explorer), the code's defaults and the protocol's examples.
`stowdb-local` keeps **`5500`** / **`5501`**. The two never share a default.
