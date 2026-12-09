# StowDB

**A document database server for .NET-first teams: correct, concise document storage, one writer and many readers,
with automatic failover.**

StowDB stores plain C# objects as JSON documents, answers queries through declared indexes, and serves applications
over a public, versioned **HTTP/JSON** API. The .NET client is a typed convenience over that same API; any other
language calls it directly.

StowDB is built on **[SystemD.Crystal](https://www.nuget.org/packages/SystemD.Crystal)**, a storage kernel.
Crystal keeps bytes safe: databases, Crystal boxes, atomic batches, snapshots, bounded scans, durability, replication and
backup. StowDB gives the bytes meaning: documents, indexes, the query algebra, the planner and executor, security, the
API and the operator's tools.

## What StowDB is

- **Plain documents.** Ordinary C# types and `System.Text.Json`; no base classes, no mapping files. Ids are UUIDv7 by
  default (`long` and `string` are also supported, fixed when a stow_box is created).
- **True CRUD.** Insert, read, save, patch and delete, with batches for larger workloads.
- **Per-document atomicity.** A document and all its index entries change in one Crystal batch, or not at all.
  Revisions are ETags; `If-Match` refuses a stale write; idempotency keys make a write safe to retry.
- **A closed query surface, published.** A query may use only what a stow_box declares an index for. Each stow_box
  publishes what it can answer at `_queryable`, before any query runs. A query it cannot answer is refused by name,
  with the index that would answer it.
- **Correct by definition.** What a query means is defined by a small algebra over document values
  ([`../engineering/algebra.md`](../engineering/algebra.md)) and its reference evaluator. A plan may refuse a query; it
  never answers differently from the definition.
- **No migrations.** There is no schema. Index changes are the only structural change, and they are made online.
- **One writer, many readers.** A primary takes the writes; standbys and read-only nodes serve reads, with their lag
  shown and bounded on request. Failover is automatic, made with the clients' help, and refuses to split the cluster.
- **Operable.** Health and readiness probes, a diagnostic snapshot, metrics through `System.Diagnostics.Metrics`, query
  explanation, a visual Explorer, online physical backup with verify, retention and one-database rollback, and logical
  export and import of a database.
- **Installed from an archive.** The server is one self-contained executable, `stowdbs`, with its configuration
  file, its logs and scripts that run it as a Windows service or a systemd unit. The operator's tool, `stowdb`, is a
  second archive of the same release. Each major version installs beside the last, so a major upgrade can be undone.

## What StowDB is not

StowDB deliberately has **no**:
- queries on fields without a declared index;
- joins, aggregation pipelines or stored procedures;
- multi-document transactions or sessions;
- an embedded mode: every application talks to a server;
- sharding of a stow_box or a database;
- an embedded full-text engine.

These are the shape of the product, not missing features. The target is small-to-medium .NET applications that want
document-database ergonomics with predictable behaviour and little operations.

## Principles

1. **Correctness before headline throughput.** Atomicity, explicit concurrency and named failures are part of the
   contract, not application conventions.
2. **Refuse by name, never silently.** A query that cannot be answered says which index would fix it; a value that
   cannot be encoded is refused at write time; a stale read is refused or shows its lag.
3. **Fast queries are declared, not guessed.** An index is a range of ordered keys; a published query has a plan
   bounded by the data it returns.
4. **One public contract.** [`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md) is the only
   definition of the wire, and conformance tests hold the server to it in both directions.
5. **Bytes are Crystal's, meaning is StowDB's.** A capability StowDB needs from storage is asked of Crystal, never
   worked around.
6. **Specified before built.** Every change starts as a numbered spec ([`playbook.md`](playbook.md)); the decisions it
   rests on are in [`decisions.md`](decisions.md).

## How it is laid out

| Level | StowDB | On SystemD.Crystal |
|---|---|---|
| Server | one data directory | one Crystal store |
| Database | a named namespace of stow_boxes, with its own users' grants | one Crystal database |
| stow_box | documents of one kind, with their declared indexes | one Crystal box: documents, index entries and large bodies in tagged key ranges |
| Catalogue | stow_boxes, indexes, statistics | the Crystal box `-meta-` of each database |
| Server data | users and credentials | the database `-sys-` |

StowDB's container of documents is a **box** on the API (V70). Inside StowDB's own documents and code it is written
**`stow_box`**, because it is stored in one **Crystal box**, the kernel's key space, and the two must never be confused. Names beginning with `_` or `-` are reserved for StowDB itself. The layout is described in
[`../engineering/storage.md`](../engineering/storage.md).

## Documents

| Document | What it describes |
|---|---|
| [`decisions.md`](decisions.md) | The decisions that bind StowDB, and why. |
| [`playbook.md`](playbook.md) | How work is done. Binding on every contributor. |
| [`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md) | The HTTP/JSON wire: every endpoint, header, reply and error code. |
| [`../engineering/algebra.md`](../engineering/algebra.md) | What a query means. |
| [`../engineering/storage.md`](../engineering/storage.md) | How StowDB stores documents, indexes and its catalogue on SystemD.Crystal. |
| [`../engineering/server-host.md`](../engineering/server-host.md) | The server host and security model, and the server executable `stowdbs`. |
| [`../engineering/distribution/server-README.md`](../engineering/distribution/server-README.md) | The operator's guide to the server: install, configure, run as a service, upgrade. It ships in the server archive. |
| [`../engineering/local.md`](../engineering/local.md) | The local development server, `stowdb-local`. |
| [`../engineering/client.md`](../engineering/client.md) | The .NET client and analyzers. |
| [`../engineering/explorer.md`](../engineering/explorer.md) | The Explorer. |
| [`../engineering/observability.md`](../engineering/observability.md) | Health, metrics and diagnostics. |
| [`../engineering/backup-and-restore.md`](../engineering/backup-and-restore.md) | Backup and restore. |
| [`../engineering/distribution/tools-README.md`](../engineering/distribution/tools-README.md) | The operator's tool, `stowdb`. It ships in the tools archive. |
| [`../docs/guide/`](../docs/guide/README.md) | How to use StowDB, one task a page, in C# and TypeScript. |
| [`../engineering/query-operations.md`](../engineering/query-operations.md) | Operating queries. |
| [`../engineering/http-conformance.md`](../engineering/http-conformance.md), [`../engineering/index-conformance.md`](../engineering/index-conformance.md) | The conformance suites. |

## Platform

- .NET 10 (C# 14). `System.Text.Json` only, source-generated.
- SystemD.Crystal from NuGet, pinned to one exact version; a Crystal upgrade is a StowDB release.
- Native AOT and IL trimming are not supported: the native binding under Crystal generates code at runtime.
- Windows and Linux.

## Versions

**This is StowDB 2.** StowDB 1 was internal: built, run and measured, never released. StowDB 2 keeps only the
decisions version 1 proved ([`decisions.md`](decisions.md), V71). Its largest lesson is that storage is a product of
its own: version 1 kept its storage engine inside the database, and version 2 splits it out as **SystemD.Crystal**,
a kernel with its own decisions, while StowDB keeps the meaning. The protocol is the latest, refined by version 1's
use. **The first public release is StowDB 2.0**; there is no 1.x to upgrade from.

*Highway moves it, StowDB keeps it.* StowDB is the sibling of Highway, a message broker on the same kernel; they share
SystemD.Crystal and conventions, not code.
