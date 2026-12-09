# 004 — Reads that scale out: one writer, many readers

> **Status:** implemented 2026-10-26 (approved the same day, every group chosen except E, the event stream, deferred to
> a later spec; open questions answered below; see `tasks.md` for what was done differently). **Decides from:** V66 and its
> addendum (a cluster is one writer and many readers; reads on other nodes on request, primary-only the default;
> staleness bounded and visible; StowDB spreads reads and the primary announces the read policy by server-sent events;
> read-only nodes at priority 0; read-only clients connected to standbys directly). Also V65 (the cluster, failover and
> writes), V64 (replication is Crystal's) and V41 (propagation is piggybacked; push is an optimisation). **Depends
> on:** 001, 003 (the cluster, roles, the roster, peer status, the client's roster), 014 (the connection string).
> Every node is a `StowLocal` server, in the tests as in 003.

## Introduction

Spec 003 makes a cluster survive the loss of its primary. Its standbys hold every replicated database, within the
replication lag, and SystemD.Crystal serves snapshot reads on a standby while it refuses writes there. **Each standby
is therefore a full read copy of the data, and its read capacity sits unused.**

This spec turns that capacity into a feature: **reads that scale out.**
- One primary takes every write.
- Every other node, standbys and read-only nodes, serves the reads that allow it.
- StowDB itself spreads those reads evenly.
- Staleness is bounded by the caller and visible on every answer. When the readers fall behind, as under a heavy
  insert load, reads go back to the primary without anyone switching anything.

**The caution, stated once and kept in the protocol:** a read from a node that is not the primary may miss writes
the primary has already acknowledged, up to the lag it reports. A caller that cannot accept that reads from the
primary, which is the default.

This spec amends parts of 003, each stated where it applies: what a standby refuses (003 R3.1), the unique priorities
(003 R1.2), willingness (003 R5.3), `goodbye`'s default successor (003 R6.3), peer status (003 R7), and the read-only
client (003 R10.6).

## Requirements

### R1 — The read policy of a request

- **R1.1** **`Stow-Read-From: primary`** reads from the primary only: the strict mode, and `Stow.Client`'s default.
  **`Stow-Read-From: any`** allows any readable node, and lets the client choose one (R9).
- **R1.2** **`Stow-Max-Lag`** (a duration, e.g. `500ms`) bounds what an `any` read accepts. Without it, an `any` read
  takes the cluster's bound (R6.2).
- **R1.2a** **A read sent straight to a node that is not the primary, with no `Stow-Read-From`, is served there** (V66
  addendum). The client chose that node. The node answers at its current state, with `Stow-Lag`. It is bounded only if
  the request carries `Stow-Max-Lag`. A plain HTTP client pointed at a standby therefore reads from it.
- **R1.3** `Stow.Client` has the same two settings: client-wide (`ReadFrom`, `MaxLag`) and per call. A per-call
  setting wins.
- **R1.4** These endpoints are reads, and may be served by a node that is not the primary:
  - **document reads:** `GET /v2/dbs/{db}/boxes/{box}/documents/{id}`, `GET …/documents/{id}/raw`,
    `GET …/documents`;
  - **query endpoints:** `POST …/_query`, `_count`, `_aggregate` and `_explain` (POST by shape, reads by meaning);
  - **descriptions:** `GET …/_queryable`, `GET …/_shape`, `GET /v2/dbs/{db}/boxes`, `GET …/indexes` and
    `GET …/indexes/{name}`;
  - **exports and caller views:** `GET /v2/dbs/{db}/_export`, `GET /v2/dbs`, `GET /v2/_dbs` and `GET /v2/_whoami`;
  - **`POST …/documents/_batch`,** only when every operation in it is a `get`.

  Every other endpoint of the data, users, grants, backup and import (writes, DDL, users, grants, `_backup`,
  `_import`) is the primary's, as in 003 R3.1. Health, stats, capabilities and the cluster endpoints are served by
  every node, as 003 R3.2 says.
- **R1.5** The classes of R1.4 are one table in the protocol file, marking each endpoint *read*, *write* or *node*
  (served by every node, 003 R3.2). A conformance test parses it against the server's routes in both directions, so a
  new endpoint cannot ship without a class.

### R2 — A node that is not the primary serves reads

This amends 003 R3.1, under which a standby refuses every read until this spec is built.

- **R2.1** A standby, or a read-only node (R7), serves a read request whose policy allows it (`any`, or none as R1.2a
  says), if its lag is within the request's bound when there is one. It refuses a `primary` read with
  `503 not_primary` (as 003), and every write with `503 not_primary`.
- **R2.2** A node past the bound refuses with **`422 stale_read`**: refused rather than silently stale. The refusal
  carries this node's lag and the primary's URL. (The code is in the protocol today with a meaning nothing raises
  any more; this spec gives it this one. See the design, § 9.)
- **R2.3** A node that is **syncing** (bootstrapping or catching up, 003 R2.3) or **fenced** serves no reads.
- **R2.4** Every answer from a node that is not the primary carries **`Stow-Lag`** (milliseconds, its estimate for
  the database read) and **`Stow-Node`** (its name). The primary's answers carry `Stow-Lag: 0`.

### R3 — The lag a node reports

- **R3.1** A node's lag for a database is estimated from what SystemD.Crystal reports on that node:
  - **0** while it is connected, its last reply showed that database caught up, and that reply is younger than the
    long poll's limit;
  - otherwise the age of its last reply from the primary, plus the database's lag in sequences turned into time with
    the commit rate the primary last reported (R6.1).
- **R3.2** The estimate errs high, never low: a node unsure of its lag refuses an `any` read rather than serve one
  too stale. A node not connected to its primary for longer than the bound refuses every bounded read.

### R4 — A reader's catalogue is current

- **R4.1** Every catalogue change on the primary bumps the **catalogue version** in `-meta-`, written in the change's
  own batch. (This holds today: the key `version`, staged by every catalogue batch. A test asserts it, since R4.2
  depends on it.)
- **R4.2** A reader checks the version of the database it reads (one point read) before planning. When it moved, it
  reloads the catalogue (from `-meta-` and SystemD.Crystal's list of Crystal boxes) before answering.
- **R4.3** A plan made on a catalogue that changed during the request is re-planned once: on a reader, StowDB's
  existing stale-plan refusal is caught and the request planned again on the reloaded catalogue. Every read is
  answered by a plan valid for the catalogue of the snapshot it read.

### R5 — A reader's users and grants are current

- **R5.1** A user or grant change bumps a **security version**: in `-sys-` for users, and in the database's `-meta-`
  for its grants (`-auth-`).
- **R5.2** A reader checks both versions on each request and reloads what moved before it authorizes. **A revoked
  grant stops working on a reader as soon as the revocation is replicated there.** A test asserts it.

### R6 — The read map

- **R6.1** The primary keeps the **read map** of its cluster:
  - per node: name, API URL, role, whether it is readable, its lag per database (from SystemD.Crystal's slots: lag in
    time), and its load (requests in flight, reported by the node in `_peer/status`);
  - the cluster's **read policy:** `mode` (`any` or `primary`) and `maxLag`;
  - the commit rate per database (R3.1);
  - a **version**, incremented whenever any of it changes beyond a small tolerance.
- **R6.2** `mode` and `maxLag` default to `any` and **5 s** (the maintainer's answer). An operator sets them:
  `PUT /v2/_cluster/_read-policy` with `{ "mode", "maxLag" }`, admin on `*`. They are kept in `-sys-`, so they
  survive a failover.
- **R6.3** **Automatic policy.**
  - A reader whose lag exceeds `maxLag` for any database it serves is marked not readable for that database.
  - When **no** reader qualifies, the published mode becomes `primary` until one does.
  - An operator's `mode: primary` is never overridden.
- **R6.4** `GET /v2/_cluster/_read-map` (any authenticated principal) returns the map. Every response from any node
  carries **`Stow-Read-Map: {version}`**, so a client learns of a change on its next request (V41: propagation is
  piggybacked).

### R7 — Read-only nodes

- **R7.1** A roster node with **`Priority: 0`** is a read-only node:
  - it follows the primary as a standby does;
  - it serves reads as R2 says;
  - it is **never willing and never elected** (amends 003 R5.3), and is skipped by `goodbye`'s default successor
    (amends 003 R6.3).
- **R7.2** Any number of nodes may have priority 0. 003 R1.2's unique priorities apply to priorities above 0.

### R8 — Server-sent events: the primary tells clients

*Deferred 2026-10-26 by the maintainer to a later spec: events are an optimisation (R8.3), and the headers of R6.4 keep
a client correct without them. Kept below as that spec's input; R9.1 learns the map by header only.*

- **R8.1** `GET /v2/_cluster/_events` (any authenticated principal, `text/event-stream`) streams:
  - `read-map`: the new map, on each version;
  - `policy`: the mode and bound, when they change, including the automatic switch of R6.3;
  - `primary`: a role change, with the new primary and epoch, on any node that learns of one.
- **R8.2** The stream sends a comment every 15 s, so a proxy keeps it open and a client notices a dead stream. A
  client reconnects with backoff, and on reconnect fetches the map once.
- **R8.3** **Events are an optimisation, never the truth.** A client with no stream follows `Stow-Read-Map` and
  `Stow-Epoch` on ordinary responses (R6.4). A node that cannot stream answers `501`, and clients fall back.

### R9 — StowDB spreads reads evenly

- **R9.1** `Stow.Client` keeps the read map. It learns it by events when it can, and by `Stow-Read-Map` otherwise.
- **R9.2** For an `any` read, it chooses among the nodes readable for that database within the request's bound,
  **the primary included**, the one with the **fewest of this client's reads in flight**. Ties go round-robin. Load
  the map reports (R6.1) is a second key, so many clients spread over nodes, not only one client.
- **R9.3** On `stale_read`, `not_primary` or a transport failure, a read is tried on the next candidate, and finally
  the primary. A read is never refused to the application because one reader fell behind.
- **R9.4** A `primary` read, and every write, goes only to the primary, as in 003.

### R9a — Read-only clients (V66 addendum)

- **R9a.1** `Stow.Client` has a **read-only mode**: the option `ReadOnly = true`, or `ReadOnly=true` in the
  connection string (014 R4, 003 R10.1). Its roster may name standbys and read-only nodes only, and need not name the primary.
- **R9a.2** A read-only client **refuses every write before sending it**, with `ReadOnlyClientException` naming the
  operation. A write reaching a non-primary node anyway (from any client) is refused there with `not_primary`.
- **R9a.3** It spreads its reads over the nodes of its own roster, as R9.2 does. On a refusal or failure, it tries
  the next of them. When none answers, it raises the last node's answer. It never reads from a node it was not given.
- **R9a.4** **It never takes part in failover** (003 R10.6): it never sends `_elect`, never walks for a primary, and
  ignores `Stow-Primary`. It still sends the highest `Stow-Epoch` it has seen, so a node behind the cluster does not
  serve it.
- **R9a.5** Its reads carry no `Stow-Read-From`, so the node serves them as R1.2a says. Its option `MaxLag`, when
  set, is sent as `Stow-Max-Lag`.
- **R9a.6** A read-only client keeps working through a failover. A standby it reads from that becomes primary goes on
  answering reads. A syncing or fenced node refuses, and the client moves to the next node.

### R10 — Observability

- **R10.1** `/stats` and `GET /v2/_cluster` show:
  - per node: reads served, reads refused as stale, current lag per database, readable or not;
  - the policy and the map's version.
- **R10.2** Metrics, on the meter `Stow`:
  - `stow.read.served` and `stow.read.stale_refused`, tagged by node and policy;
  - `stow.read.lag` per database;
  - `stow.cluster.read_mode`.
- **R10.3** A policy change logs at `Information` (operator) or `Warning` (automatic, naming the readers behind).

### R11 — Proof

- **R11.1** Behaviour tests on loopback with `StowLocal` nodes and a real client (003's `ClusterFixture`). A reader is
  held behind by stopping its replication directly (`IStowReplication.StopFollowing`), with no switch in the product:
  - an `any` read is served by a standby within the bound, and its answer carries `Stow-Lag` and `Stow-Node`;
  - a standby held behind (its replication paused by a test switch) refuses with `stale_read`, and the client's read
    succeeds on the primary;
  - with no reader within the bound, the primary's published mode becomes `primary`, an event says so, and it
    returns to `any` when a reader catches up;
  - a stow_box and an index created on the primary are queryable on a reader at once after replication;
  - a revoked grant is refused on a reader after replication;
  - a priority-0 node serves reads and is never elected when the primary is killed;
  - reads from one client over three readable nodes reach every node;
  - a plain HTTP read to a standby, with no header, is answered with `Stow-Lag`; a write to it is `not_primary`;
  - a read-only client given only two standbys reads from both, refuses a write without sending it, keeps reading
    when the primary is killed, and never sends `_elect`;
  - a client follows a policy change through `Stow-Read-Map` (there is no event stream: R8 is deferred).
- **R11.2** No measurement or probe is added.

### R12 — Documents

- **R12.1** The protocol file, `engineering/STOW-PROTOCOL.md`:
  - the read/write/node endpoint classes (R1.5);
  - the headers `Stow-Read-From`, `Stow-Max-Lag`, `Stow-Lag`, `Stow-Node` and `Stow-Read-Map`;
  - `stale_read`'s meaning, now the lag bound, with `lag` and `primary` in its body;
  - `/v2/_cluster/_read-map`, `_read-policy` and `_events`, with their events;
  - **the caution of the introduction, verbatim.**
- **R12.2** The high-availability engineering document that 003 writes (`engineering/high-availability.md`) gains
  *Reads that scale out*. 003's failover runbook gains: adding a read-only node, setting the policy, reading the lag.
- **R12.3** `product/intro.md`'s *One writer, many readers* drops "being built" for read routing once this spec is
  done.

## Out of scope

- **Reading your own write on another node.** It needs a commit that returns its replication position: a
  SystemD.Crystal addition (V66). Until then, `primary` or a tight `Stow-Max-Lag`.
- **Routing writes through a reader** (a reader forwarding a write to the primary). Clients send writes to the
  primary, as 003 says.
- **Readers outside the roster**, and readers across clusters.

## Answered (maintainer, 2026-10-26)

1. **The cluster's default bound:** **5 s**.
2. **Who may read the map:** any authenticated principal. (The event stream is deferred.)
3. **A revoked grant on a reader** stops working as soon as the revocation is replicated (R5.2, as drafted), rather
   than within 003's one-second reload.
4. **The event stream (R8)** is deferred to a later spec; clients follow the map and the epoch by header.
