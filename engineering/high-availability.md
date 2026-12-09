# High availability

StowDB runs as a **cluster**: one primary takes every request, and warm standbys keep a copy and take over when it is
lost, with no operator. This document is the model, what it guarantees, and where SystemD.Crystal ends and StowDB
begins. The wire is [`STOW-PROTOCOL.md`](STOW-PROTOCOL.md) § 7; the runbook is [`failover.md`](failover.md); the
decisions are V41, V64, V65 and V66 in [`../product/decisions.md`](../product/decisions.md); the spec is
[`003-high-availability`](../product/specs/003-high-availability/).

## 1. Who does what

| | SystemD.Crystal (V64) | StowDB (V65) |
|---|---|---|
| copying | ships every replicated database's committed writes to each standby over one authenticated connection; bootstraps a new, gapped or divergent database from a snapshot | nothing: every user database and `-sys-` replicate |
| roles | keeps the role and the epoch on disk; a standby refuses every local write | decides who leads |
| safety | demotes on a higher epoch from a peer; reports two primaries at one epoch; `StepDownAsync` hands over with nothing lost; `Fence`, `Unfence` | the willingness rules, the fence backstop, quarantine |
| reporting | positions, lag, the link to the primary, a reconciliation report of what no standby acknowledged | `GET /v2/_cluster`, `/stats`, the role in `_capabilities`, metrics and logs |

`Stow.Server` holds no SystemD.Crystal type: it reaches the engine's replication through `IStowReplication`
(`Stow.Engine`), which `CrystalEngine` implements field for field. The policy is `ClusterService`
(`src/Stow.Server/Cluster/`), a hosted service on every cluster node.

## 2. The cluster

- **The roster** is configuration, the same on every node: each node's name, API URL, replication endpoint and
  priority (1 is first; 0 is a read-only node, never elected). A node finds itself by name. Changing the roster is a
  rolling restart.
- **Timings:** **W** (`willingAfter`, 7 s): how long a standby must have lost its primary before it can take over.
  `fenceAfter` (10 s): how long an isolated primary keeps taking writes. A client's health timeout (3 s) must not
  exceed W, which it reads from `_capabilities`.
- **A node starts** as SystemD.Crystal left it. A new node of priority 1 is primary; a new node of any other priority
  is demoted before it makes anything (an empty store), then follows the primary its peers report. A node that was a
  standby, was demoted or was fenced comes back a standby.
- **Syncing.** A standby is *syncing* until it has once applied everything its primary has; only then is it a
  *standby*, and only a standby can be elected. A re-bootstrap makes it syncing again. The fact is node-local, in
  `cluster-node.json` beside the store.

## 3. Failover

**Clients make failover happen, and no timer ever promotes.** A client that cannot reach its primary asks each node,
in priority order, to `_elect`. A node promotes on that request only if every condition holds:

1. it is a standby that has caught up (not syncing, fenced or read-only);
2. it has lost the primary for at least W, by **either** signal: SystemD.Crystal's link (not connected, last reply
   older than W), or StowDB's own contact (the primary has not answered its `_peer/status` for W). The second catches a
   primary gone without closing its connection, which SystemD.Crystal reports as connected for about 35 s;
3. the primary's API does not answer it as primary;
4. no higher-priority node is alive: one that answers as primary or standby, or that it cannot rule out (a slow or
   unknown peer counts as alive; only a refused connection or W of silence counts as gone);
5. the client has not seen an epoch above its own.

Its new epoch is one above every epoch it has heard of: its own, its peers', the client's. It then announces itself
to every node, and standbys follow it. Because every client walks in the same order and every standby defers to any
live node ahead of it, the highest-priority standby truly cut off from the primary is the only one that promotes.

**An election runs to its end** even if the asking client stops waiting: a client asked, and its next walk finds the
answer as `primary`.

## 4. Guarantees

- **At most one primary takes writes at an epoch**, by rule, without votes: a standby defers to any live node ahead of
  it; two at one epoch settle by priority; a returning primary is fenced by the higher epoch.
- **An isolated primary stops.** With no client request and no peer contact for `fenceAfter` it fences, and lifts the
  fence when contact returns, unless another node has been primary since. A cluster whose standbys are up never fences
  an idle primary: their status calls are contact.
- **Nothing is merged and nothing is silently lost.** A node that stands down (a higher epoch, or the lower priority at
  one epoch) first takes a backup set of its whole store into its quarantine root, with SystemD.Crystal's report of what
  it committed beyond every standby, by stow_box; then it follows, and SystemD.Crystal re-bootstraps each database it
  wrote alone. Without a quarantine root it stays fenced until an operator rejoins it with `discardDivergent`.
- **The loss window is the replication lag** at the moment the primary is lost: replication is asynchronous. It is
  shown per database by `GET /v2/_cluster` and in a takeover's loss report. A goodbye loses nothing.
- **The partition window is accepted and recoverable** (V41). If a partition splits the clients, those that still see
  the old primary keep writing there while the others elect a standby. When it heals, the higher epoch wins, the old
  primary fences, and its writes from the window are kept in quarantine, never merged.
- **No exactly-once across a failover** (V65 addendum). A write refused during a failover is reported as not applied; a
  write cut off mid-flight is reported as of unknown outcome; the application resends. Idempotency keys hold within one
  node only.

## 5. Credentials on a standby

Users and grants replicate with `-sys-` and each database's `-auth-`. A node that is not primary re-reads its open
databases and its credentials every second, since replication writes beneath its memory: a user made, deleted or
re-granted on the primary takes effect on every node within the replication lag and a second. At promotion they are
read once more before the first request is admitted.

## 6. Reads that scale out (spec 004)

**A read from a node that is not the primary may miss writes the primary has already acknowledged, up to the lag it
reports. A caller that cannot accept that reads from the primary, which is the default.**

- **Who serves what.** Every endpoint has a class in the protocol's catalogue: `write` (the primary's), `read` (the
  primary's, or a standby's or read-only node's when the request allows it) or `node` (every node's). A standby and a
  read-only node (priority 0, never elected) serve a read sent with `Stow-Read-From: any` within the bound
  (`Stow-Max-Lag`, or the cluster's), and a read sent with no header at all, unbounded: the caller chose that node.
  Every such answer carries `Stow-Lag` and `Stow-Node`. Past the bound it refuses with `422 stale_read`; syncing or
  fenced, it serves no reads.
- **Lag errs high.** Zero while connected and caught up; otherwise the age of the last reply from the primary plus the
  unapplied sequences at the primary's commit rate (which the primary publishes in its peer status). A node that cannot
  tell refuses every bounded read.
- **A reader is current in what it describes and whom it admits.** Before a read it checks the database's catalogue
  version and the security stamps of `-sys-` and the database (point reads), and reloads what moved. A new stow_box
  or index is queryable there once replicated; a revoked grant stops working there once replicated.
- **The primary keeps the read map**: each node's role, readability and lag per database (from SystemD.Crystal's slots),
  and load (requests in flight), with a version that moves only when a role, readability, the policy, or a lag or load
  bucket changes. Every response carries `Stow-Read-Map`; readers learn the version, the policy and the commit rates
  from the primary each second.
- **The policy** (`PUT /v2/_cluster/_read-policy`): `any` within 5 s by default, kept in `-sys-`. While no reader keeps
  up within the bound on every database it follows, the published mode is `primary`, and reads go to the primary with
  no one switching anything; an operator's `primary` is never overridden.
- **The client** spreads an `any` read over the readable nodes, the primary included, fewest of its own reads in flight
  first, then the map's load, then round-robin; a refusal or failure passes the read to the next, and finally to the
  primary. A **read-only client** (`ReadOnly=true`) is given standbys only: it refuses writes before sending them, reads
  over its own servers, and never takes part in failover.

## 7. What is not here

- The event stream that would push the read map to clients (spec 004 R8, deferred): clients follow it by header.
- Synchronous replication; a roster that changes while running; failback without a `goodbye`.
- The host's verbs (`stowdbs --promote`, `--goodbye`, `--drain-and-stop`), the replication port in its configuration,
  and the rolling-upgrade runbook: `002-server-distribution`, which wraps this spec's endpoints.
- Restoring a quarantine set for the operator: `005-backup-and-restore`. Until then it is restored with
  SystemD.Crystal's `RestoreAsync` into a new store, as the cluster tests do.
