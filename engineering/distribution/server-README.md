# StowDB Server (`stowdbs`)

StowDB {version} is a document database server: HTTP/JSON, one writer and many readers, on the SystemD.Crystal
storage kernel. This guide is for the operator who runs it. It ships in the server archive as `README.md`.

---

## 1. Quickstart

1. Download the server archive (`stowdb-server-{version}-win-x64.zip`) from the release on
   https://github.com/System-D-AB/stowdb/releases and unpack it into your StowDB root, for example `C:\stowdb`.
   It creates `server\{line}\`, this version line's own directory (see [Directory layout](#2-directory-layout));
   every path below is inside it.
2. In `server\{line}\`, double-click `scripts\run.bat` (or run `scripts\run.ps1` in PowerShell).
3. The server starts with the shipped configuration:
   - **HTTP API:** `http://127.0.0.1:5000`
   - **Explorer:** `http://127.0.0.1:5001`
   - **Data:** `server\{line}\data`, a SystemD.Crystal store. Leave it to the server, and keep nothing else in it.
   - **Backups:** `server\{line}\backups`
4. On its first start the server creates the admin credential and writes its token **once** to
   `config\admin.token` (see [The first admin token](#the-first-admin-token)). Read it from there:

   ```powershell
   $token = Get-Content config\admin.token
   Invoke-RestMethod http://127.0.0.1:5000/v2/_whoami -Headers @{ Authorization = "Bearer $token" }
   ```
5. Press `Ctrl+C` in the console window to stop cleanly.

On Linux the same steps are `bash scripts/run.sh` and `sudo cat config/admin.token`.

> **Reaching the server from another machine.** The API (`api.host`) and the Explorer (`explorer.host`) both listen
> on **loopback (`127.0.0.1`)** by default, so from another machine nothing answers. To serve other machines, set
> `api.host` to `0.0.0.0` **and** turn TLS on (`api.tls`): the server refuses to start on a non-loopback address
> without TLS. The Explorer is a separate listener with the same rule: exposing the API does not expose the
> Explorer.

---

## 2. Directory layout

Each **major version line** has its own directory under `server\`, with its own binaries, configuration, data, logs
and backups. The data format never changes within a major version, so every `{line}.x` release upgrades in place in
`server\{line}\`; a new major installs **beside** it, on new data, and the old line stays untouched until you remove
it. That is what makes a major upgrade reversible (see [runbook 8](#8-runbook-upgrading-to-a-new-major-version-side-by-side)).

```
C:\stowdb\                      Your StowDB root (any directory; /opt/stowdb on Linux)
└── server\
    └── {line}\                 This line; everything below
        ├── bin\
        │   ├── stowdbs.exe     The self-contained server
        │   └── *.dll           Its runtime
        ├── config\
        │   ├── stowdb.json     The configuration (dataDir "../data", backup.root "../backups")
        │   └── admin.token     The first admin token, written once on the first start
        ├── backups\            This line's backup sets
        ├── data\               This line's SystemD.Crystal store
        ├── logs\               Rolling daily logs (stowdb-YYYYMMDD.log)
        ├── scripts\
        │   ├── run.bat, run.ps1                Run in the foreground
        │   ├── install-service.bat, .ps1       Install the StowDB service from this line
        │   └── uninstall-service.ps1           Remove the StowDB service
        ├── LINE                The line's name ({line}), read by the service scripts
        ├── README.md           This guide
        ├── LICENSE
        └── THIRD-PARTY-NOTICES.md
```

Two lines are installed side by side but **never run at once**: there is one `StowDB` service, and installing a line
points it at that line (section 3). On Linux the same tree sits under `/opt/stowdb/server/{line}/`, with `run.sh`,
`install-service.sh`, `uninstall-service.sh` and the `stowdb.service` unit template.

**The tools are a separate archive.** `stowdb`, the operator's tool for backup and restore, ships as
`stowdb-tools-{version}-<rid>` and is unpacked wherever you want it (`C:\stowdb\tools`, `/opt/stowdb/tools`): on the
server, on a workstation or on a scheduler host. See [section 6](#6-the-tools).

---

## 3. Windows service

### Installing

From the line's directory, run `scripts\install-service.bat` (it asks for Administrator elevation). It installs and
starts the **`StowDB`** service from this line, with this line's configuration.

- If a `StowDB` service already exists and runs **another line**, the script stops it, removes it and says which
  line it replaced. That line's data and configuration are not touched, so running *its* `install-service` again goes
  back.
- It refuses while the API port or the Explorer port is held (a server started by hand, or another program), naming
  the process and its id.

The bare equivalent, without the line handling:

```powershell
bin\stowdbs.exe --install --start --config config\stowdb.json
```

**What is installed:**

- **Start:** automatic, on system boot.
- **Recovery:** restart after 5 seconds on the first failure, 30 seconds on the second, 60 seconds on the third;
  the count resets after 24 hours.
- **Stop:** graceful. Requests in flight finish, the store syncs its write-ahead log and closes, the directory lock
  is released; the window is 30 seconds.

### Service verbs

```cmd
bin\stowdbs.exe --status               Report the service's state (Running, Stopped, ...)
bin\stowdbs.exe --stop                 Stop the service cleanly
bin\stowdbs.exe --start                Start the service
bin\stowdbs.exe --uninstall            Stop and remove the service; data, configuration and logs stay
```

`scripts\uninstall-service.ps1` does the last one with elevation.

### Logs

The server writes rolling daily files to `logs\`, `logs\stowdb-YYYYMMDD.log`, whether it runs in a console or as a
service. A service has no console, so these files are the place to look. A file also rolls at 1 GB, and the 31
newest are kept. The live one:

```powershell
Get-Content -Path .\logs\stowdb-*.log -Tail 50 -Wait
```

### Several servers on one machine

Give each its own service name and a configuration with its own ports and data directory:

```powershell
bin\stowdbs.exe --install --start --service-name "StowDB-5100" --service-display "StowDB Server (5100)" --config config\stowdb-5100.json
```

`api.port`, `explorer.port`, `dataDir` and `backup.root` in `stowdb-5100.json` must each be that server's alone.

---

## 4. Linux (systemd)

```bash
sudo bash scripts/install-service.sh            # the unit is named stowdb; pass another name to change it
sudo bash scripts/uninstall-service.sh          # stops, disables and removes it; data and logs stay
bash scripts/run.sh                             # in the foreground instead
```

`install-service.sh` writes `/etc/systemd/system/stowdb.service` from `scripts/stowdb.service` with this line's
directory, re-points a unit that ran another line (naming it), refuses a held port, then enables and starts the
unit. The unit is `Type=notify`: `systemctl start` returns when the server is serving. An archive made on Windows
carries no execute bit, so the scripts are run with `bash` and set the bit on `bin/stowdbs` themselves.

Secrets belong in `config/stowdb.env` (mode `0600`), named by the unit's commented `EnvironmentFile=` line, never in
the unit or in `stowdb.json`.

---

## 5. Configuration

Edit `config\stowdb.json`. It is JSON with comments, and every setting is in it with its default. A path in it is
relative to the file's own folder, so `"dataDir": "../data"` is this line's `data\`.

### Checking it

```cmd
bin\stowdbs.exe --validate --config config\stowdb.json
```

loads and checks the file and prints every setting in force, with secrets masked, without starting anything. A key
StowDB does not know is refused by name: a mistyped setting never passes silently. It exits `0` when the
configuration can be used and `2` when it cannot.

### Environment overrides

Every setting has a variable: `STOWDB_` and the setting's path with dots as underscores, in capitals.

```
api.port                      STOWDB_API_PORT=5100
dataDir                       STOWDB_DATADIR=D:\stowdb-data
api.tls.certificatePassword   STOWDB_API_TLS_CERTIFICATEPASSWORD=...
```

The order is: the command line (`--port`, `--bind`, `--data-dir`), then the environment, then the file, then the
built-in defaults. Secrets belong in the environment, not in the file.

### The first admin token

On its first start against an empty data directory, the server creates the admin credential and writes its token to
`config\admin.token`, readable only by the account the server runs as and by Administrators (mode `0600` on Linux).
The log names the file and never the token.

- The file is written **once**. The server never reads it again, and deleting it does not revoke the token. Read it,
  keep it somewhere safe, and use it to create the users your applications need.
- For an automated install, set `STOWDB_ADMIN_TOKEN` to a token of your own (`stow_<id>_<secret>`) **before the
  first start**: the server uses it instead of generating one. It is ignored once an admin credential exists.
- The tools read this file when you name the configuration (section 6).

### Health and readiness, for load balancers and orchestrators

The server answers two routes on the **API port**, with no token:

| Route | Purpose | Meaning |
|---|---|---|
| `GET /health/live` | **Liveness** | `200` whenever the process is up. Restart the process when it fails. |
| `GET /health/ready` | **Readiness** | `200` only when this server can take requests now; otherwise `503`, with the reason in the body. |

Point traffic at `/health/ready`, not `/health/live`.

NGINX, checking each server of a group:

```nginx
upstream stowdb {
    server 10.0.0.1:5000;
    server 10.0.0.2:5000;
}
# health_check uri=/health/ready interval=2s;   (NGINX Plus)
```

Kubernetes:

```yaml
livenessProbe:  { httpGet: { path: /health/live,  port: 5000 } }
readinessProbe: { httpGet: { path: /health/ready, port: 5000 } }
```

**Loopback caveat.** The routes are on the API listener, which is on `127.0.0.1` by default: a probe from another
machine reaches nothing until `api.host` is set to an address it can reach, which needs TLS (section 1).

### Exit codes

| Code | Meaning |
|---|---|
| `0` | Ran and stopped cleanly; a verb succeeded. |
| `1` | Unexpected, or an argument the server does not know (the known ones are listed). |
| `2` | The configuration cannot be used; the message names the key. |
| `3` | The data directory cannot be used: another process holds it, it holds another line's data, or its path is refused. |
| `4` | A service verb needs Administrator and did not have it. |
| `5` | The service is not in the state the verb needs: installed already, or not installed. |
| `6` | The verb is not supported on this platform (the service verbs are Windows'; Linux uses the scripts). |

---

## 6. The tools

`stowdb` takes backups and restores them. It is its own archive of this release; unpack it anywhere and run
`bin\stowdb`. Its guide is the `README.md` in that archive.

**A tool finds its server by configuration.** Name this line's file and it needs nothing else:

```powershell
C:\stowdb\tools\bin\stowdb.exe --config C:\stowdb\server\{line}\config\stowdb.json backup
```

From that file it takes the data directory, the backup root and the API's address, and it reads the admin token from
`admin.token` beside the file. `STOWDB_CONFIG` names the file instead of `--config`. While the server runs, the tool
works through its API; while it is stopped, the tool opens the data directory itself.

`stowdb --version` prints the same *storage format* line as `stowdbs --version`. A tool refuses a data directory or a
backup set of another line by that format, before touching it.

---

## 7. Runbook: upgrading within a line

Every `{line}.x` release reads this line's data as it is.

1. Stop the service: `bin\stowdbs.exe --stop` (Linux: `sudo systemctl stop stowdb`).
2. Replace the contents of `bin\` with the new release's `bin\`. Leave `config\`, `data\`, `backups\` and `logs\`.
3. Start it: `bin\stowdbs.exe --start` (Linux: `sudo systemctl start stowdb`).

`bin\stowdbs.exe --version` says what is installed.

---

## 8. Runbook: upgrading to a new major version (side by side)

A new major version has its own data format and **does not open the old line's data**. The upgrade is a planned
short stop: back up on the old line, install the new line in its own directory, restore into it. The old line and
its data are not touched, so the way back stays open.

1. **Back up on the old line.** With its tools:
   `stowdb --config <old line>\config\stowdb.json backup --label before-upgrade`
2. **Unpack the new line beside the old.** The new server archive creates `server\<new>\`. Unpack the new line's
   tools archive in a folder of its own (`C:\stowdb\tools-<new>`): each line's tools read only that line's data.
3. **Copy your settings** into `server\<new>\config\stowdb.json`: ports, addresses, TLS, limits. Leave `dataDir` and
   `backup.root` as shipped (`../data`, `../backups`).
4. **Stop the old service** (`bin\stowdbs.exe --stop` in the old line).
5. **Move the data across** with the new line's tools, into the new line's empty data directory:
   `stowdb restore <set> --root <old line>\backups --to <new line>\data`
   The users and their grants come with it, so your existing tokens keep working. A new major's release notes say
   which earlier lines' backup sets its `restore` reads.
6. **Install the new line:** `scripts\install-service.bat` in `server\<new>\`. The `StowDB` service now runs the new
   line.

### Going back

Run the **old line's** `scripts\install-service.bat`. Its data is exactly as you left it; what was written while
the new line ran stays in the new line.

### Removing the old line

Once the new line is trusted, delete the old line's directory, data, logs and all. Nothing in the new line refers
to it.

### What refuses, and what you will see

- **A server pointed at another line's data** (a copied configuration with the old `dataDir`) refuses to start,
  naming the directory, and exits `3`. Nothing is lost: point `dataDir` back at `../data`.
- **The install script refuses because a port is in use.** A server from the other line is still running by hand;
  stop it.
- **A tool given a data directory or a backup set it does not read** refuses it by its format, before touching it.
