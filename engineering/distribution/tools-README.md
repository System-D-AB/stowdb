# StowDB tools: `stowdb`

`stowdb` is the operator's tool for backup and restore. It works on a running server through its HTTP API, or,
when no server runs, on the data directory and the backup root itself. Every byte it copies is SystemD.Crystal's
backup set; the tool chooses the way in and says what happened.

This is StowDB {version}'s tools archive. It ships beside the server archive of the same release, as its own
download, from https://github.com/System-D-AB/stowdb/releases.

## Installing

Unpack the archive anywhere: `C:\stowdb\tools` or `/opt/stowdb/tools` on the server, or a folder on a workstation
or a scheduler host. It holds `bin\` (`stowdb` and its runtime; nothing else to install), this guide, `LICENSE`
and `THIRD-PARTY-NOTICES.md`. Run `bin\stowdb`; on Linux, `chmod +x bin/stowdb` first, since an archive made on
Windows carries no execute bit. To upgrade within a major version, replace `bin\`.

`stowdb --version` prints the tool's version and its *storage format*, the same line `stowdbs --version` prints. A
tool refuses a data directory or a backup set of a format it does not read, before touching it, so compare the two
lines when in doubt.

**Two major versions side by side.** During an upgrade to a new major version, unpack each line's tools in a folder
of its own (`tools-2`, `tools-3`) and use each with its own line's server.

## Finding the server

**Name the server's configuration file and the tool needs nothing else:**

```bash
stowdb --config C:\stowdb\server\{line}\config\stowdb.json backup
```

`--config`, or the variable `STOWDB_CONFIG`, names the server's `stowdb.json`. The tool reads it exactly as the
server does, `STOWDB_*` overrides included, and takes from it:

| From the file | The default of |
|---|---|
| `dataDir` | `--dir`, the data directory |
| `backup.root` | `--root`, the backup root |
| `api.host`, `api.port`, `api.tls` | `--url`, the server's address |

Each option still overrides its default. A file that cannot be used is refused by name (exit `2`).

**The admin token**, needed online, is looked for in three places, in this order: `--token`, the variable
`STOWDB_TOKEN`, and `admin.token` beside the configuration file, where the server wrote its first admin token.
That file is readable only by the server's account and Administrators, so run the tool as one of them, or give the
token another way. With none found, the refusal names the three places.

With no configuration named, every location is on the command line, and `--url` defaults to the server's default
address, `http://127.0.0.1:5000`.

## Online or offline

**The tool decides; you do not have to.** Give it the data directory with `--dir`:

- **The directory is free** (no server runs on it): the tool opens the store itself and holds it until the verb ends,
  so no server can start under it. This is **offline**, and the backup root comes from `--root`.
- **A server holds the directory:** the tool goes **online**, through that server's API at `--url`, with the admin
  token (see *Finding the server*). The server's own `backup.root` applies. The tool says which it chose, on
  standard error.

With no `--dir`, a verb that needs a store goes online. `--online` and `--offline` force the choice; `--offline` on a
directory a server holds is refused (exit `8`). The tool **never creates a store**: a directory that holds none is
refused (exit `3`).

The verbs on the backup root alone (`backup list`, `show`, `verify`, `purge`) need no store and no server: give
`--root` and they open the root. Without `--root` they ask the server. While another process holds the root, a
listing asks the server when a token is at hand, and is otherwise refused (exit `8`).

## Verbs

| Verb | What it does |
|---|---|
| `stowdb backup [--label <text>] [--rate-limit <MB/s>]` | A set of every database, `-sys-` included. Online, it waits for the set and prints progress each second; offline, the same. The rate limit applies offline; online, the server's `backup.rateLimitBytesPerSecond` does. Ctrl+C cancels: no set is written and earlier sets are untouched. |
| `stowdb backup list` | The sets, newest first, and any damaged manifest (never used). |
| `stowdb backup show <set\|latest>` | One set in full: node, times, every database and every omission. |
| `stowdb backup verify <set\|latest> [--deep] [--scratch <dir>]` | Quick: the manifest and every file present at its size. Deep: each database restored to scratch and every byte read (it needs the largest database's size free). Exit `7` on damage. |
| `stowdb backup purge --keep <n> [--dry-run]` | Keeps the newest `n` sets and deletes the rest. `--dry-run` says what would go and deletes nothing. |
| `stowdb restore <set\|latest> --to <dir> [--database <name>…] [--deep]` | A **whole server**, offline, into a directory that does not exist or is empty: the set verified first, then every database (or the named ones, with `-sys-` always) restored all or nothing, then opened by StowDB's own engine. It names users left with no grant, and prints the steps to switch the server over. |
| `stowdb restore <set\|latest> --database <name> --as <new name>` | **One database as a copy**, beside the live one, online or offline. It prints the rollback commands. |
| `stowdb swap <database> --with <other> [--yes]` | Exchanges two databases' names in one step. Asks, naming both, unless `--yes`. |
| `stowdb drop <database> [--yes]` | Drops a database. Asks unless `--yes`. |

`latest` names the newest complete set wherever a set id is taken. `--json` prints one JSON document on standard
output for scripts; progress and notes stay on standard error. `--help` lists the verbs and the options, `--version`
prints the tool's version and its storage format. Options may come before the verb or after it.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | Done. |
| `1` | Unexpected, an unknown verb, a server that could not be reached, or cancelled. |
| `2` | The command line is wrong or incomplete, or a name is refused (no such set, a taken name, `-sys-`, `--keep 0`, a `--to` that is not empty, not confirmed). |
| `3` | The data directory does not exist, holds no store, or holds one, or a set, of a format this build does not read. |
| `4` | The token was refused, or is not an admin's. |
| `7` | Damage found: a verify that found a problem, or a restore that refused what it restored. |
| `8` | Busy: a backup is running, or the backup root or the data directory is held by another process. |

A scheduler alerts on anything but `0`.

## Rolling one database back

```bash
export STOWDB_CONFIG=/opt/stowdb/server/{line}/config/stowdb.json
stowdb restore latest --database shop --as shop-restored
# check shop-restored through the API or the Explorer, then:
stowdb swap shop --with shop-restored --yes
# check shop, then drop what was live before:
stowdb drop shop-restored --yes
```

The commands are the same whether the server runs or not. Without a configuration file, give `--dir` and `--root`
offline, or `--url` and `--token` online. To undo before the drop, swap again.

## Restoring a whole server

```bash
stowdb --config <the server's stowdb.json> restore latest --to <new data directory>
```

Then stop the server, point its data directory at the new one (or swap the folders' names) and start it. The restored
directory is its own node: replicated databases start a fresh history, and standbys must rejoin from it.

## Scheduling

Scheduling is the operator's; the tool makes it one line each. Against a running server, naming its configuration,
so the address and the token are read from the server's own files and neither is on a command line:

**Windows Task Scheduler** (an elevated prompt; the task runs as SYSTEM, which may read `admin.token`):

```bat
schtasks /Create /TN "StowDB nightly backup" /SC DAILY /ST 02:00 /RU SYSTEM ^
  /TR "cmd /c set STOWDB_CONFIG=C:\stowdb\server\{line}\config\stowdb.json&& C:\stowdb\tools\bin\stowdb.exe backup --label nightly && C:\stowdb\tools\bin\stowdb.exe backup purge --keep 7"
```

**cron** (root's crontab, or the account the server runs as):

```cron
0 2 * * *  STOWDB_CONFIG=/opt/stowdb/server/{line}/config/stowdb.json /opt/stowdb/tools/bin/stowdb backup --label nightly && STOWDB_CONFIG=/opt/stowdb/server/{line}/config/stowdb.json /opt/stowdb/tools/bin/stowdb backup purge --keep 7
```

The server's root must be configured (`backup.root`; the shipped configuration sets it to the line's `backups\`);
without one the backup answers `backup_not_configured` (exit `2`). After each backup, copy the root off the machine:
a root on the data directory's disk does not survive that disk.
