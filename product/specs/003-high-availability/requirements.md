# 003 — High availability: warm standbys and client-assisted failover on SystemD.Crystal

> **Status:** implemented 2026-10-26 (approved the same day, all tasks chosen except the host's cluster parts, which
> move to 002 (R14); open questions answered below; see `tasks.md` for what was done differently). **Decides from:** V41 (replication
> policy: server-level topology, the epoch enforced in the write path, the partition window made recoverable by
> quarantine, the loss window shown, replication by default), V64 (replication is SystemD.Crystal's), V65 and its
> addendum (failover is automatic and made by the clients, Highway's model; a takeover is refused while the primary is
> available; automatic rejoin with quarantine; writes during a failover are refused and reported, never replayed), V66
> and its addendum (standbys serve reads, built by `004-reads-that-scale-out`; read-only clients never take part in
> failover), V62 (StowDB on SystemD.Crystal), V69 (the cluster parts of the host arrive with high availability), V6
> (idempotency keys), V78 (a connection is a server and a credential; here, a cluster and a credential).
> **Depends on:** 001 (one engine; `Stow.Server` a library), 009 (the client never resends a write), 014 (the
> connection string). **Not on 002:** every node is a `StowLocal` server, the whole server (V21), in the tests as in
> development; 002's `stowdbs` maps its configuration file onto the same `StowServerOptions.Cluster` when it is built. **Followed by:** `004-reads-that-scale-out`, which
> amends R1.2, R3.1, R5.3, R6.3, R7 and R10.6. **Uses, from `005-backup-and-restore`:** restoring a backup set as a
> copy, to inspect a quarantine (R8.3).

## Introduction

StowDB today runs as one server on SystemD.Crystal: one data directory, one Crystal store, every database written and
read there. If that server is lost, the data is unavailable until it is back. This spec makes a cluster: one primary,
warm standbys that follow it, and failover that needs no operator.

**What SystemD.Crystal 1.0 gives** (V64): the data path, and the safety under it. Crystal's own description is its
`engineering/replication.md` and its public API `tests/SystemD.Crystal.Architecture.Tests/PublicApi.txt`, named by
their paths in Crystal's repository.

| Need | SystemD.Crystal 1.0 |
|---|---|
| ship committed writes | WAL shipping, per replicated database, over one authenticated connection per standby (shared secret, TLS optional), batched in a 10 ms gather window |
| seed and re-seed | snapshot bootstrap: checkpoint, CRC-32C manifest, resumable download, atomic install; for a new database, a gap, a divergence and a rejoin alike |
| replicas refuse writes | a standby refuses every local write to a replicated database, in the write path (`NotPrimaryException`) |
| promote | `Promote(reason, minimumEpoch)`: epoch and role persisted before a write is admitted |
| demote on a higher epoch | built in, from an authenticated peer; two primaries at one epoch reported as a conflict, neither applied |
| a zero-loss handover | `StepDownAsync(standbyNodeId, timeout)`: stops writes, waits until the standby acknowledged everything, then demotes |
| fence and lift | `Fence`; `Unfence` at the same epoch, refused if another node has been primary since |
| a standby's view of its primary | position, primary latest and lag per database; connected or not; the time of the last reply |
| a divergent tail | exact-history detection; the diverged database re-bootstraps; a reconciliation report counts what was not replicated, per Crystal box |
| new databases replicate | `CreateDatabase(name, replicated: true)` is the default; database create, drop, rename and swap replicate by UID |

**What StowDB decides** (V65) is who leads. The model is Highway's (its `docs/design/replication-and-failover.md`,
named by its path in Highway's repository), which in Highway's own herd test fails over in about 12 seconds with
nothing acknowledged lost, 20 times out of 20:

- **Clients make failover happen.** Every client carries all the nodes. A client that cannot see the primary tells
  the nodes, in priority order.
- **The next in line decides for itself.** The highest-priority standby that cannot see the primary either, and
  hears of no higher-priority node alive, promotes, on that client's request. No timer ever promotes; no node
  promotes without a client asking.
- **A takeover is refused while the primary is available**: reachable from the node asked, from a peer, or seen by
  the client that asks.
- **Safety nets:**
  - the epoch fences a returning primary;
  - the lower priority yields when two promote at one epoch;
  - an isolated primary with neither clients nor peers stops taking writes;
  - a node that rejoins keeps its unreplicated writes in quarantine, never merged.
- **No automatic failback.** Priority order returns only by `goodbye`.

## Requirements

### R1 — The cluster is configured

- **R1.1** `StowServerOptions.Cluster` (set by the composition root: `StowLocalOptions.Cluster` today, and the
  section `cluster` of 002's configuration file when `stowdbs` is built) holds:
  - `secret`, given by the composition root (002's host reads it from `STOWDB_CLUSTER_SECRET` or a file, never from
    its configuration file);
  - `replicationEndpoint` (`host:port`) on which SystemD.Crystal listens;
  - TLS: a certificate, the trusted peers, and whether client certificates are required;
  - `quarantineRoot`;
  - the timings (R1.3);
  - `autoRejoin` (R8.1);
  - `nodes`, the roster: each node's `name`, API URL, replication endpoint and `priority` (1 is first).
- **R1.2** Every node has the same roster and finds itself in it by `name`. A node missing from its own roster, or two
  nodes with one priority above 0, is refused at start, by name. Priority 0 is a read-only node
  (`004-reads-that-scale-out`), and any number of nodes may have it.
- **R1.3** Timings, validated at start:
  - `willingAfter` (**W**, default **7 s**, the maintainer's answer): how long a standby must have lost its primary
    before it can be willing;
  - `fenceAfter` (default **10 s**): how long a primary may go without any client request and any peer contact before
    it fences.

  `0 < W < fenceAfter`. Clients learn **W** from `/v2/_capabilities` and keep their health timeout at or below it
  (R10.2).
- **R1.4** With no `cluster` section the server runs alone, exactly as it does today.

### R2 — Starting a node

- **R2.1** Every node in a cluster calls SystemD.Crystal's `Listen()`.
- **R2.2** Roles come from SystemD.Crystal (`node.epoch`) and from node-local state in the non-replicated database
  `-node-`:
  - a new node with priority 1 starts primary;
  - a new node with any other priority starts as a standby of the primary its peers report;
  - a node that was a standby, demoted or fenced comes back a standby, and never makes itself primary at start.
- **R2.3** **A node is syncing until it has caught up** (Highway's rule): while it bootstraps or replays, until it
  has once applied everything its primary has (lag 0), it is *syncing*. It is never willing, and its link-silence
  clock does not run. It becomes a standby the first time it has caught up. A re-bootstrap makes it syncing again.
  A node that restarts holding data it had caught up to before is a standby from start.

### R3 — What a standby refuses

- **R3.1** A standby or syncing node answers every **write** and every read asking for the primary with **`503
  not_primary`**: documents, stow_boxes, indexes, databases, users, grants, `_backup` and `_import`. The error carries
  the primary's API URL and epoch when the node knows them. **Reads that allow other nodes are served by
  `004-reads-that-scale-out`** (V66). Until 004 is built, a standby refuses every read too.
- **R3.2** It serves health, stats, capabilities, `/v2/_whoami` and the cluster endpoints. Authentication there uses
  the replicated users and grants in `-sys-` and each database's `-auth-`, as they stand on this node: a revocation
  made on the primary takes effect here within the replication lag, and a credential this node has not loaded is
  looked up in `-sys-` before it is refused.

### R4 — The epoch rides on every response

- **R4.1** Every response carries `Stow-Epoch` and, when known, `Stow-Primary` (the primary's API URL).
- **R4.2** A request carrying `Stow-Epoch` higher than this node's epoch is refused with `503 not_primary`, and the
  node checks its peers at once (R7).

### R5 — Automatic failover, assisted by clients (V65)

- **R5.1** **The client's trigger.** A client walks the roster when its primary:
  - refuses its connection;
  - does not answer within the client's health timeout (≤ W);
  - or answers `503` with no `primary` to follow.

  A `not_primary` that names a primary at an epoch not below the client's is followed directly, with no walk.
- **R5.2** **The walk.** In priority order, the client sends `POST /v2/_cluster/_elect` to each node, with what it
  saw: the primary it lost and the epoch. Each node answers one of:

  | Answer | Meaning | The client |
  |---|---|---|
  | `primary` | this node is primary at `epoch` | uses it |
  | `promoted` | this node was willing and has promoted, at `epoch` | uses it |
  | `follow` | this node sees a primary (`primary`, `epoch`) | goes there, if the epoch is not below its own |
  | `unwilling` | this node cannot take over (the reason is given) | asks the next |

  When every node answers `unwilling` or cannot be reached, the client backs off and walks again until its request's
  deadline. Then it fails with each node's last answer.
- **R5.3** **Willing.** A node answers `promoted` only if every condition holds at that moment:
  1. it is a standby, not syncing (R2.3);
  2. it has lost the primary for at least **W**, by either of two signals (answered, open question 2): SystemD.Crystal's
     link (not connected, and its last reply from the primary older than W), or StowDB's own contact (the peer
     watcher's `_peer/status` calls to the primary, every second, R7.2, none answered for W). The second catches a
     primary gone without closing its connection, which SystemD.Crystal reports as connected for about 35 s;
  3. the primary's API does not answer it as primary, on one probe within W;
  4. no higher-priority node is primary, willing, or following a primary it is still connected to. It asks them now
     (`_peer/status`). A peer counts as gone only when it refuses the connection or has failed to answer for at least
     W; a peer that is slow, or that this node has no answer from yet, counts as alive, so the node answers
     `unwilling` and waits;
  5. the client's own report is consistent: the client lost the primary at an epoch not above this node's.

  Otherwise it answers `follow` (when it sees a primary) or `unwilling`, with the condition that failed.
- **R5.4** **Promotion** happens on the `_elect` that found the node willing, one at a time per node. The epoch floor
  is one above the highest epoch the node has heard of: its own, its peers', and the client's. The node then
  announces itself to every peer (R7). A probe, a status call, a peer's answer or a timer never promotes.
- **R5.5** **Yield.** A primary that learns of a primary at a **higher** epoch fences at once, then rejoins (R8). Of
  two primaries at the **same** epoch, the **lower-priority one yields**: it demotes, quarantines and rejoins the
  other.
- **R5.6** **The fence backstop.** A primary with **no client request and no peer contact** for `fenceAfter` fences
  (SystemD.Crystal's `Fence`): it stops taking writes and answers `503 not_primary`. When a client or a peer reaches it
  again, it unfences at the same epoch (`Unfence`). If SystemD.Crystal refuses that, because another node has been
  primary since, the node follows R5.5. A cluster whose standbys are up never fences an idle primary, because peer
  contact counts.
- **R5.7** **No automatic failback.** A returning higher-priority node joins as a standby and stays one. Priority
  order returns only by `goodbye` (R6.3).

### R6 — Operator commands

All are `admin` on `*`, under `/v2/_cluster`.

- **R6.1** `GET /v2/_cluster` returns:
  - this node: name, SystemD.Crystal node id, role (`primary`, `standby`, `syncing`, `fenced`) and epoch;
  - the primary it knows;
  - its peers, each reachable or not, with their reported role and epoch;
  - on a primary, per standby and database: acknowledged position, lag in sequences and time, and slot state;
  - on a standby, per database: position, the primary's latest, lag, whether it is connected, and the last reply;
  - whether this node would be willing now, and why not.
- **R6.2** **Manual takeover**, on a standby, for when no client is running. It is two calls:
  1. `POST /v2/_cluster/_takeover` returns the **loss report** per database (position, the primary's last latest,
     the difference, the last reply) and a one-use confirmation token, valid for 5 minutes;
  2. `POST /v2/_cluster/_takeover` with `{ "confirm": token }` promotes.

  It is refused under the same rule as R5.3's conditions 2–4: while the primary or a higher-priority peer is
  available.
- **R6.3** **Goodbye**, on the primary: `POST /v2/_cluster/_goodbye` with `{ "to"?: name, "timeoutSeconds"?: 30 }`:
  1. step down to the named standby, or by default the next by priority (`StepDownAsync`);
  2. ask it to promote (node to node);
  3. follow it.

  Nothing is lost. It is refused, and this node stays primary, when the successor is unreachable or does not catch up
  in time.
- **R6.4** `_fence`, `_unfence` (SystemD.Crystal's rules) and `_rejoin` (R8).

### R7 — Nodes talk to each other

- **R7.1** Node-to-node calls (`/v2/_cluster/_peer/…`: `status`, `announce`, `promote`) are authenticated by an HMAC
  of the request with the cluster secret, never by user credentials.
- **R7.2** Each node asks every peer for its `status` every second, and at once on R4.2 or an `_elect`.
- **R7.3** **On learning of a primary:**
  - a standby follows a primary announced at an epoch not below its own;
  - a primary follows R5.5.
- **R7.4** Peer contact counts as contact for R5.6. A peer's answer never promotes (R5.4).

### R8 — Rejoin with quarantine (V65)

- **R8.1** **Before a node that has been primary follows another**, StowDB:
  1. fences it, if it is still primary;
  2. demotes it, which makes SystemD.Crystal write its reconciliation report;
  3. takes a **SystemD.Crystal backup set** of the whole store into `quarantineRoot`, labelled
     `quarantine-e{epoch}-{node}`, with the report beside it, its Crystal box ids named as stow_boxes.

  Then the node follows. `autoRejoin` is on by default.
- **R8.2** A rejoin that cannot quarantine (no root configured, or the backup fails) is refused, and the node stays
  fenced, unless the operator calls `_rejoin` with `{ "discardDivergent": true }`. That is logged at `Warning` with
  the report.
- **R8.3** `GET /v2/_cluster/quarantine` lists the quarantine sets and their reports. A quarantined database is
  inspected by restoring it as a copy, which the backup and restore spec (to come) provides.

### R9 — Writes during a failover are refused and reported (V65 addendum)

- **R9.1** During a failover StowDB **refuses every write and reports it**: a standby, a syncing node and a fenced
  node answer `503 not_primary` before running the write.
- **R9.2** **Neither StowDB nor `Stow.Client` resends a write on its own.** The application sends it again once a new
  primary is up.
- **R9.3** `Stow.Client` tells the application exactly what happened to each write:
  - **`NotAppliedException`**: refused before it ran (`not_primary`, or no primary found by the walk's deadline). It
    is safe to send again;
  - **`OutcomeUnknownException`**: the connection broke or timed out after the request was sent. The write may or
    may not be applied, and the application checks (by id and revision) or sends it again.

  Each exception carries the node that answered, the epoch, and the primary to use when known.
- **R9.4** After a failed write the client still walks (R5.1), so the application's next call reaches the new
  primary. Reads are retried once on the new primary, since a read changes nothing.
- **R9.5** Idempotency keys (V6) keep working within one node, in memory, as today. They are not carried across a
  failover (V65 addendum).

### R10 — Clients

- **R10.1** `Stow.Client` takes a roster: the connection string's `Server` lists every node, comma-separated
  (`Server=http://a:6101,http://b:6102,http://c:6103`), and one connection serves the cluster (V78). One URL is a
  roster of one, and a roster of one never walks: it behaves as 009 made it.
- **R10.2** The client keeps a health timeout `x` (default 3 s, the connection string's `HealthTimeout`), and reads
  **W** from `/v2/_capabilities`. It refuses to run with `x > W`, and says why.
- **R10.3** The client remembers the highest epoch it has seen and sends it as `Stow-Epoch`. It never uses a node
  that answers below that epoch.
- **R10.4** One walk at a time per client: concurrent requests wait for its outcome.
- **R10.5** The client raises a role-change event when its primary changes, naming the old and new nodes and the
  epoch.
- **R10.6** **Only clients that can write take part in failover.** A read-only client (V66 addendum, built by
  `004-reads-that-scale-out`) never walks for a primary and never sends `_elect`. Its roster may hold no primary at
  all, and that must never look like a lost primary.

### R11 — Health, capabilities, observability

- **R11.1** `/health/ready` answers `200` only on a primary that takes writes, so a load balancer routes only to it.
  A syncing node answers `503` with `bootstrapping`.
- **R11.2** `/v2/_capabilities` drops `replication` from `unsupportedFeatures` on a cluster node, and states the
  node's role and W.
- **R11.3** `/stats` gains `cluster` (R6.1). SystemD.Crystal's replication events are logged with stable ids. Its
  `crystal.replication.*` metrics and StowDB's `stow.cluster.role`, `stow.cluster.epoch` and
  `stow.cluster.elections` are exported.
- **R11.4** Every role change is loud: one `Warning` log naming the old and new primaries and the epoch, and an
  event on the client.

### R12 — Proof

- **R12.1** Behaviour tests run two or three `StowLocal` nodes on loopback, each with its own data directory, with a
  real client. Each node's API and replication port is reached through a loopback relay the test can cut, so a node is
  "killed" by stopping it, and "cut off" (power loss, a cut cable) by the relay going silent with its connections
  left open:
  1. **automatic failover:** with a client writing, the primary is killed; the client walks, the priority-2 standby
     promotes, and writes continue, with nothing acknowledged and replicated lost;
  2. **refused while available:** with the primary up, an `_elect` and a manual takeover are both refused;
  3. **next in line:** with three nodes, the priority-2 standby promotes and priority 3 defers; with priority 2 also
     dead, priority 3 promotes once priority 2 has been silent for W;
  4. **the returning primary** sees the higher epoch, fences, quarantines and rejoins, and its quarantine set
     restores as a copy holding its unreplicated writes;
  5. **two primaries at one epoch** (made by hand): the lower priority yields;
  6. **the fence backstop:** a primary cut off from its peers with no client fences after `fenceAfter`, and an idle
     cluster with its peers up does not;
  7. **goodbye** with nothing lost; a refused goodbye to a lagging successor;
  8. **writes during the failover (R9):** a write sent to a standby or a fenced node is raised as
     `NotAppliedException` and is not in the data; a write whose connection broke at the kill is raised as
     `OutcomeUnknownException`; neither is resent by the client; the application's next write reaches the new primary;
  9. **a primary cut off without closing its connections** (R5.3 condition 2): the priority-2 standby promotes within
     about W, not SystemD.Crystal's 35 s.
- **R12.2** No measurement or probe is added.

### R13 — Documents

- **R13.1** The protocol file, `engineering/STOW-PROTOCOL.md`:
  - the `/v2/_cluster` endpoints, with `_elect` and its answers;
  - `Stow-Epoch` and `Stow-Primary`;
  - `not_primary` and the other new codes;
  - the client's walk and its rules (R5.1, R5.2, R10);
  - `_capabilities`' cluster fields (R11.2).
- **R13.2** `engineering/high-availability.md` (new): the model, the willingness rules, the guarantees and limits,
  what SystemD.Crystal guarantees and what StowDB decides.
- **R13.3** `engineering/failover.md` (new): the runbook for each scenario of R12.1, by endpoint. The rolling upgrade
  and the host's verbs are added by 002 (R14).
- **R13.4** The documents of what changes: `engineering/storage.md` (the database `-node-`), `engineering/server-host.md`
  (the cluster service, readiness by role),
  `engineering/client.md` (the roster, the walk, the two exceptions, retries), `engineering/observability.md` (the
  metrics and logs), and `product/intro.md`'s status.

### R14 — The host's cluster parts (V69): moved to 002

*Moved 2026-10-26 by the maintainer: they are packaging, and arrive with `stowdbs`. Everything they call is built
here as an endpoint (`_takeover`, `_goodbye`, `GET /v2/_cluster`); 002 wraps them. Kept below as 002's input.*

- **R14.1** **The replication port.** `cluster.replicationEndpoint` is part of the shipped `config/stowdb.json`
  (commented out, so a fresh install runs alone), `stowdbs --validate` prints it among the effective ports, and the
  service scripts refuse it when it is held by hand, as they do the API and Explorer ports (002).
- **R14.2** **`stowdbs --promote [reason]`**: the manual takeover of R6.2 against the running node on this host. It
  prints the loss report and asks for confirmation; `--yes` confirms without asking (for scripts). It is refused as
  R6.2 is.
- **R14.3** **`stowdbs --goodbye [--to <name>] [--timeout <seconds>]`**: R6.3 against the running primary on this
  host. **`stowdbs --drain-and-stop`**: on a primary, goodbye and wait for it to complete, then stop the service; on
  any other node, stop the service. A refused goodbye leaves the node primary and running, and exits non-zero naming
  the reason.
- **R14.4** The rolling-upgrade runbook (in `engineering/failover.md` and the server's operational guide of 002):
  upgrade each standby in turn and wait until it is caught up; `--drain-and-stop` the primary; upgrade it; on start it
  rejoins as a standby; optionally `--goodbye` back. Copied from Highway's runbook.
- **R14.5** The verbs reach the running node over its API on loopback, with the admin token (002's `config/admin.token`
  or `STOWDB_ADMIN_TOKEN`), and map each refusal to one of 002's exit codes, naming the cause.

## Guarantees and limits

- **At most one primary takes writes at an epoch,** by rule, without votes:
  - a standby defers to any live higher-priority node;
  - two at one epoch settle by priority;
  - a returning primary is fenced by the higher epoch.
- **The clean-partition window is accepted and recoverable** (V41). If a partition splits the clients, those that
  still see the old primary keep using it, while those that do not may elect a standby. When the partition heals:
  - the higher epoch wins;
  - the old primary fences;
  - its writes from the window are kept in quarantine, never merged.

  A standby cannot hear from clients that never ask it, so "seen by a client" means the client that asks (V65).
- **RPO is the replication lag** at the moment the primary is lost, shown per database by `GET /v2/_cluster` and in
  the loss report. SystemD.Crystal ships asynchronously.
- **No exactly-once across a failover** (V65 addendum). A write refused during the failover is reported as not
  applied; a write cut off mid-flight is reported as of unknown outcome; the application resends.

## Out of scope

- **Reads on other nodes:** `004-reads-that-scale-out` (V66).
- **Synchronous replication.** A wait on a standby's acknowledgement is a SystemD.Crystal 1.x request, if ever wanted.
- **A roster that changes while running** (Highway's `JOIN`). The roster is configuration, the same on every node;
  changing it is a rolling restart.
- **Restoring a backup set as a copy,** and the `stowdb` tool verbs: the backup and restore spec (to come). This spec
  only takes backup sets, for quarantine.
- More than one cluster per server, and sharding (D23).

## Answered (maintainer, 2026-10-23)

1. **Writes across a failover** (V65 addendum): refused and reported, never replayed by StowDB or `Stow.Client`; the
   application resends (R9). The replicated idempotency record proposed earlier is declined.

## Answered (maintainer, 2026-10-26)

1. **Timings:** a standby may take over once it has lost the primary for **7 s** (W), and only when a client asks it
   (`_elect`); the next in priority promotes and announces itself to every node. The client's health timeout stays
   3 s (≤ W), so clients start asking early and keep asking until a standby is willing. `fenceAfter` is **10 s**
   (it must exceed W).
2. **A primary gone without closing its connection:** StowDB's own peer contact counts, as Highway's does (R5.3
   condition 2).
3. **Opting out of replication:** not now. Every user database replicates; `-node-` is the only one that does not.
4. **The client's retries:** answered by 009, which already made the client never resend a write: a write never sent
   is reported as not sent, one cut off as of unknown outcome; reads keep their retries. A roster of one stays as 009
   made it.
5. **The replication port:** 002's, with the host (R14). Tests choose their own ports.
6. **Databases promoted with a pending re-bootstrap:** warned and served. The loss report names them before the
   operator confirms; after the promotion they are logged at `Warning`, named in `GET /v2/_cluster`, and served as
   they stand.

## Open questions (as drafted, answered above)

1. **The default timings:** a client health timeout of 3 s, W = 3 s, and `fenceAfter` = 5 s, as in Highway?
2. **A primary that vanishes without closing its connection** (power loss, a cut cable): SystemD.Crystal's follower
   reports itself connected until a reply is overdue, which is its long-poll bound (`LongPollMax`, 5 s by default) plus
   30 s. Under R5.3 condition 2 as written, a standby is not willing for that long, so failover takes about 35 s
   instead of W. Should link silence also count StowDB's own contact with the primary, as Highway's hello does
   (the peer watcher's `_peer/status` call to the primary, every second, design § 7), so a standby is silent when
   *either* SystemD.Crystal's link or the peer contact has been silent for W? Or should this be a request to
   SystemD.Crystal for a shorter, configurable reply deadline? Proposed: count the peer contact, as Highway does.
3. **Opting a database out of replication** (V41: replication is the default on a cluster; opting out is explicit).
   No wire field exists for it. Proposed: every user database replicates until a spec adds the opt-out (a `replicated`
   field on `POST /v2/dbs`); `-node-` is the only database that does not.
4. **The client's existing retries.** `Stow.Client` today retries a `503` and transient connection errors, writes
   included, with an automatic `Idempotency-Key`. R9.2 forbids resending a write across a failover. Proposed: a write
   is never resent on `not_primary`, a transport failure or a timeout (R9.3), on every roster, including a roster of
   one; the existing retry stays for reads, and for writes only on answers given before the write ran that are not
   about the primary (`write_queue_full`). Should a roster of one keep idempotency-keyed write retries, which V6 makes
   safe on one node?
5. **The default replication port.** Highway puts its replication port next to its main port. Proposed: `5502`, next to
   002's API `5500` and Explorer `5501`, settled together with 002's open question on ports.
6. **Databases promoted with a pending re-bootstrap.** SystemD.Crystal's `PromotedWithPendingResync` names databases a
   promotion left marked for re-bootstrap, and leaves it to the product whether to serve them. An elected node is
   caught up (R5.3 condition 1), but a manual takeover (R6.2 checks conditions 2–4 only) may promote one that is not.
   Proposed: the loss report names those databases before the operator confirms; after the promotion they are logged
   at `Warning`, named in `GET /v2/_cluster`, and served as they stand. Or should they refuse requests by name until
   the operator acknowledges them?
