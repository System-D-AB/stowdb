# 003 — High availability: design

> Drafted 2026-10-24 (moved from version 1's records). Approved 2026-10-26, with the amendments of the next section. **Copies:** Highway's failover model (its
> `docs/design/replication-and-failover.md`) and its host verbs and rolling-upgrade runbook (its
> `docs/distribution/README.md`), named by their paths in Highway's repository; SystemD.Crystal's replication as its
> `engineering/replication.md` and public API describe it.

## Amendments of 2026-10-26 (approval)

- **No `stowdbs` here.** Every node is a `StowLocal` (V21: the whole server). `StowLocalOptions.Cluster` sets
  `StowServerOptions.Cluster`, with the secret and the replication endpoint; 002's host will map its configuration file
  onto the same options. § 2's JSON is that file's future shape. § 16 moves to 002.
- **Timings:** W = 7 s, `fenceAfter` = 10 s, client health timeout 3 s.
- **Link silence** (§ 4) is either signal: SystemD.Crystal's link, or the peer watcher's contact with the primary.
- **The client** (§ 11): the roster is the connection string's `Server`, comma-separated; no `Endpoints` option. 009
  already never resends a write (`StowOutcomeUnknownException` for one cut off, `StowConnectionException` "not sent"
  for one never sent); this spec adds `StowNotAppliedException` for `not_primary` and a walk that found no primary, on
  a roster of more than one. A roster of one never walks.
- **The tests** (§ 14) run `StowLocal` nodes in the test process, each behind loopback relays (API and replication)
  that a test can stop, or cut silently with connections left open. No test switch in the product.
- **A new node that is not priority 1** must not create `-sys-` and `default` before it is demoted: they would clash by
  name with the primary's. The engine opens such a store without its bootstrap, the cluster service demotes it and
  follows, and the wrappers open once replication has brought the databases.

## Corrections from version 1's draft

Version 1's draft was written against version 1's code. These are the places where it no longer held, corrected to
the code as it is now:

- **One engine.** The draft refused a cluster on another engine at start. There is one engine (V68); the check is gone.
- **The server options** are `StowServerOptions`, read from 002's `config/stowdb.json` with camel-case keys and
  `STOWDB_*` overrides; the secret's variable is `STOWDB_CLUSTER_SECRET`. The draft's example used host names and
  absolute paths; § 2 uses loopback and paths relative to the configuration file (002 R2.4).
- **The routes are v2** (V72): the middleware covers `/v2/dbs/**`, `/v2/_dbs`, `/v2/_users`, `/v2/_grants`,
  `/v2/_backup` (singular; it refuses with `422 not_supported` until the backup and restore spec) and the per-database
  `_export`/`_import`. `/v2/_whoami` reads only the caller's principal and is served by every node (R3.2), which the
  draft did not list.
- **`NotPrimaryException` is not mapped today.** `Stow.Storage.Crystal.ExceptionMap` translates SystemD.Crystal's
  exceptions into `Stow.Engine` ones; it gains `SystemD.Crystal.NotPrimaryException` → a new
  `Stow.Engine.NotPrimaryException`, mapped to `503 not_primary`.
- **The step-down result** is SystemD.Crystal's `SteppedDownDatabase` (the draft wrote `HandedOver`), and
  `StepDownAsync` takes the standby's **SystemD.Crystal node id**, not its roster name; `_peer/status` carries the node
  id (§ 7).
- **A new store starts primary.** SystemD.Crystal opens a store with no `node.epoch` as a primary at epoch 1. A new
  node whose priority is not 1 is demoted before it listens or serves (§ 4); the draft assumed it began as a standby.
- **Credentials on a standby.** Today every credential and grant is loaded into memory once at start and written
  through on change (`PersistentAuthCatalog`). On a standby the changes arrive by replication, beneath that memory, so
  a revocation on the primary would never reach the standby's cache. The draft only looked a missing login up in
  `-sys-`; here a standby reads the credential and grants from storage on every authentication (§ 5).
- **The client retries writes today.** `TransientRetryDelegatingHandler` resends on `503` and transient connection
  errors, writes included, under an automatic `Idempotency-Key`. R9.2 forbids that across a failover; § 11 changes it
  (open question 4 of the requirements).
- **The client has one `BaseUrl`** and no connection string today; both the `Endpoints` list and the connection
  string are new (§ 11).
- **The walk's failure** raises `NotAppliedException` for a write, as R9.3 says; the draft's pseudo-code named
  `NotPrimaryException` there.
- **Readiness** today means "store open and every `StowBackgroundService` within its lag bound", and no background
  service runs. The cluster service is the first; readiness gains the role (§ 13).
- **The server is `stowdbs`** (002); version 1's tests launched a server named `stowdb`, which is now the tools
  executable. The host's cluster verbs are new to this draft (R14, § 16), from V69 and 002's deferral.
- **The documents** are `engineering/high-availability.md` and `engineering/failover.md`; this repository's
  engineering documents sit in one folder.
- **Quarantine** takes a backup set with SystemD.Crystal's `BackupAsync` directly; the draft depended on version 1's
  backup spec for the engine call. Restoring a set as a copy, used to inspect a quarantine and by scenario 4's check,
  comes with the backup and restore spec (to come); until then the test restores with SystemD.Crystal's `RestoreAsync`
  (`NewIdentity`, `Rename`) into a temporary store.

## 1. Shape

```
        clients — roster [node-a:1, node-b:2, node-c:3], health timeout x ≤ W, highest epoch seen
          │  requests to the primary; on loss: POST /v2/_cluster/_elect to each node in priority order
   ┌──────┴────────────┐   Crystal replication   ┌───────────────────┐        ┌───────────────────┐
   │ node-a  prio 1    │◄─── PULL / SNAPSHOT ────│ node-b  prio 2    │        │ node-c  prio 3    │
   │ primary  e=4      │──── pages, epoch ──────►│ standby e=4       │        │ standby e=4       │
   │ HTTP :6101        │                         │ HTTP :6102        │        │ HTTP :6103        │
   │ Crystal :7401     │◄─ /v2/_cluster/_peer ──►│ Crystal :7402     │◄──────►│ Crystal :7403     │
   └───────────────────┘   (HMAC, every 1 s)     └───────────────────┘        └───────────────────┘
```

(Loopback ports as the tests use them, one host, three processes.)

- **Data:** SystemD.Crystal's port and protocol. StowDB never touches it.
- **Policy:** StowDB's `ClusterService`, a hosted service in `Stow.Server`. It owns:
  - the roster;
  - the role view (`primary`, `standby`, `syncing`, `fenced`);
  - the peer watcher;
  - `_elect`;
  - the fence backstop;
  - takeover, goodbye, rejoin and quarantine.
- **Engine access:** through `IStowReplication` (§ 3), so `Stow.Server` holds no SystemD.Crystal type and references
  no storage project (the architecture tests' rule).

## 2. Configuration

In 002's `config/stowdb.json`:

```json
"cluster": {
  "name": "node-b",
  "replicationEndpoint": "127.0.0.1:7402",
  "secretFile": "cluster.secret",
  "tls": { "certificatePath": "…", "trustedPeersPath": "…", "requireClientCertificate": true },
  "quarantineRoot": "../quarantine",
  "willingAfter": "00:00:03",
  "fenceAfter": "00:00:05",
  "autoRejoin": true,
  "nodes": [
    { "name": "node-a", "api": "https://127.0.0.1:6101", "replication": "127.0.0.1:7401", "priority": 1 },
    { "name": "node-b", "api": "https://127.0.0.1:6102", "replication": "127.0.0.1:7402", "priority": 2 },
    { "name": "node-c", "api": "https://127.0.0.1:6103", "replication": "127.0.0.1:7403", "priority": 3 }
  ]
}
```

- The secret may also come from `STOWDB_CLUSTER_SECRET`. `--validate` masks it.
- `ConfigurationValidator` checks R1.2 and `0 < willingAfter < fenceAfter`, and that `replicationEndpoint` is
  `host:port` (SystemD.Crystal refuses anything else at `Follow`; refusing at start names it sooner).
- The engine opens with `CrystalOptions.Replication` (`ReplicationOptions`): `Secret`, `ListenEndpoint`,
  `Certificate`, `TrustedCertificates`, `RequireClientCertificate`, and SystemD.Crystal's defaults for the rest. The
  composition root (`stowdbs`, and `Stow.Server.Local` for the tests' in-process cases) builds them; `Stow.Server`
  never sees them.

## 3. `IStowReplication` (Stow.Engine)

```csharp
public interface IStowReplication
{
    ClusterRole Role { get; }                                   // SystemD.Crystal's: Primary | Standby | Fenced
    long Epoch { get; }
    string NodeId { get; }                                      // the store's node id
    void Listen();
    void Follow(string replicationEndpoint);
    void StopFollowing();
    long Promote(string reason, long minimumEpoch);
    void Demote();                                              // SystemD.Crystal writes its reconciliation report
    string? LastReconciliationReport { get; }
    Task<IReadOnlyList<SteppedDown>> StepDownAsync(string standbyNodeId, TimeSpan timeout, CancellationToken ct);
    void Fence(string reason);
    void Unfence(string reason);                                // throws when another node has been primary since
    Task<QuarantineSet> QuarantineAsync(string root, string label, CancellationToken ct);  // BackupAsync of the store
    ReplicationReport Status();                                 // followed[], slots[], connectedToPrimary, lastReplyFromPrimary
    event EventHandler<ClusterEvent> Events;
}
```

`CrystalEngine` implements it over `store.Replication` (and `store.BackupAsync` for quarantine), mapping records
field for field. The calls other than `StepDownAsync` and `QuarantineAsync` are synchronous SystemD.Crystal calls,
made inline (playbook § 6). They are made from `ClusterService`'s worker or from cluster endpoints, under
`ClusterService`'s gate, never inside a document request. SystemD.Crystal delivers its events on its own thread, one
at a time; `ClusterService`'s handler only queues them for its worker.

## 4. The role view

StowDB's role is SystemD.Crystal's, refined by one fact StowDB keeps:

| StowDB role | SystemD.Crystal role | Also |
|---|---|---|
| `primary` | Primary | takes writes |
| `fenced` | Fenced | refuses writes; unfences on contact (§ 7) |
| `syncing` | Standby | has not caught up since its last (re-)bootstrap |
| `standby` | Standby | has caught up at least once since |

**Syncing → standby.** The first time every followed database reports lag 0 while connected, StowDB records
`caughtUp = true` in `-node-` (the non-replicated node database, created with `replicated: false`, whose Crystal box is
`-cluster-`). A SystemD.Crystal `Divergence`, `Gap` or bootstrap event for any database clears it. A node restarting
with `caughtUp = true` is a standby from start (R2.3).

**The link-silence clock** runs only in `standby`. It reads SystemD.Crystal's `ConnectedToPrimary` and
`LastReplyFromPrimary`: silent means not connected, and the last reply is older than W. (Requirements open question 2:
whether the peer watcher's contact with the primary also counts.)

**Start** (R2.2), before anything is served:
- a new priority-1 node stays primary (SystemD.Crystal's default for a new store), then `Listen()`;
- a new node of another priority is `Demote()`d first, since SystemD.Crystal opened it as a primary at epoch 1 (its
  store is empty, so the report is empty); then `Listen()`, asks its peers and `Follow`s the primary they report,
  retrying until one does. It is `syncing` meanwhile and serves only R3.2's endpoints;
- any other node `Listen()`s and follows the primary it last followed, or the one its peers report.

## 5. The request path

**One middleware**, after `AccessMiddleware`'s routing and before any handler, on `/v2/dbs/**`, `/v2/_dbs`,
`/v2/_users`, `/v2/_grants` and `/v2/_backup`:
- **role is not `primary`:** `503 not_primary` with `{ primary, epoch }`, from the role view (memory only);
- **the request's `Stow-Epoch` is above this node's:** `503 not_primary`, and the peer watcher is woken;
- **otherwise:** the request runs. It counts as **client contact** for the fence backstop.

Every response gets `Stow-Epoch` and `Stow-Primary`. `004-reads-that-scale-out` adds the branch for reads.

A write admitted here that meets a demotion is refused by SystemD.Crystal (`NotPrimaryException`), and `ExceptionMap`
maps it to the same `503 not_primary`. SystemD.Crystal's write gate waits for admitted writes before a demotion
completes, so the write either committed before the demotion or was never applied.

**Caches after promotion.** Replication writes beneath StowDB's memory, so promotion runs under the engine's gate:
1. refuse new requests (the role view reads `promoting`, answered as `not_primary` with no primary);
2. `Promote`;
3. re-open every database wrapper (`CrystalDatabase`): the catalogue from `-meta-` and SystemD.Crystal's Crystal box
   list, the sequence block from `-meta-`, the users and grants from `-sys-` and each `-auth-`; databases created or
   dropped by replication since start are found from SystemD.Crystal's registry;
4. admit requests.

**Credentials on a node that is not primary.** The in-memory catalogue (`PersistentAuthCatalog`) is the primary's;
on any other node the authenticator reads the credential from `-sys-` and the grants from the database's `-auth-` on
every request (point reads), and the verified-token cache's fingerprint is taken from what was read. So a changed
secret, a deleted user or a revoked grant takes effect on a standby within the replication lag (R3.2), and only a
token's first use there pays PBKDF2. At promotion the catalogue is loaded into memory again (step 3).

A wrapper whose SystemD.Crystal handle was replaced by a snapshot install is re-opened once on
`DatabaseNotFoundException`, and the call retried.

## 6. Elections

### 6.1 The client's walk

```
walk(lostPrimary, seenEpoch):                        // one walk per client at a time; others await it
  repeat until the request deadline:
    for node in roster by priority:
      answer = POST node/v2/_cluster/_elect { lost: lostPrimary, epoch: seenEpoch }   (timeout x)
      switch answer:
        primary(epoch) | promoted(epoch) when epoch >= seenEpoch:  adopt node; seenEpoch = epoch; return node
        follow(p, epoch) when epoch >= seenEpoch:                  try p (one request); if it serves, adopt; return
        unwilling(reason) | no answer:                             remember it; continue
    back off (0.25 s, 0.5 s, 1 s, 2 s, capped)
  fail: NotAppliedException (for a write; a read fails the same way) listing each node's last answer
```

`_elect` needs an authenticated client: any principal, any role. It changes nothing unless the node itself finds
all of R5.3's conditions true.

### 6.2 The node's answer

```
POST /v2/_cluster/_elect { lost, epoch }:
  if role == primary:                                 → primary(epoch)          (and counts as client contact)
  if request epoch > this epoch:                      wake the peer watcher; → unwilling("behind")
  under ClusterService's election gate:
    if role is syncing or fenced:                     → unwilling(role)
    if Crystal connected, or last reply < W ago:      → follow(primary, epoch) when known, else unwilling("link alive")
    if the primary's API answers as primary (≤ W):    → follow(primary, epoch)
    for each peer with higher priority:               _peer/status now (timeout W)
        primary → follow(it); willing, or following a primary it is connected to → unwilling("peer <name> alive")
        no answer: gone only if refused, or silent ≥ W in the watcher's record; otherwise → unwilling("peer <name> unknown")
    floor = 1 + max(this epoch, request epoch, every peer epoch heard)
    StopFollowing(); Promote("elected by client <principal>", floor); re-open caches (§ 5); announce (§ 7)
    → promoted(epoch)
```

**Why one standby wins.** Every client walks in the same priority order. Every standby defers to any higher-priority
node that is alive, or that it cannot rule out. So the highest-priority standby that is truly cut off from the
primary is the only one that can answer `promoted`. A lower one promotes only once each higher one has been silent
for W. Two clients walking at once meet the same node, and its election gate makes the second one see `primary`.

### 6.3 Yield

| A primary learns (from a peer, an announce, or SystemD.Crystal's `Conflict`) | It does |
|---|---|
| a primary at a higher epoch | `Fence`, then rejoin (§ 8) |
| a primary at the same epoch with a higher priority (lower number) | `Fence`, then rejoin |
| a primary at the same epoch with a lower priority | nothing: the other yields |

## 7. Peers and the fence backstop

**The peer watcher:**
- calls `GET {peer}/v2/_cluster/_peer/status` on every peer every second, and at once when woken;
- uses a 1 s timeout and HMAC (§ 7.1);
- keeps each peer's last answer (name, SystemD.Crystal node id, role, epoch, the primary it follows and whether it is
  connected to it, whether it would be willing) and the time of its last success.

It applies § 6.3 on a primary, and on a standby `Follow`s a primary announced at an epoch not below its own. A
successful answer from any peer counts as **peer contact**.

**Announce.** After a promotion or a goodbye, the new primary calls `POST {peer}/v2/_cluster/_peer/announce`
`{ name, epoch, replication }` on each peer, which acts as the watcher would.

**The fence backstop** (R5.6), on a primary, checked every second:
- no client contact and no peer contact for `fenceAfter`: `Fence("isolated: no client or peer for …")`;
- on the next client request or peer contact: `Unfence`. If SystemD.Crystal refuses (another node has been primary
  since), the node stays fenced and the watcher's next answer drives § 6.3.

In a healthy cluster the standbys' status calls are peer contact, so an idle primary never fences. A single-node
cluster has no peers and no backstop, because there is nothing to fail over to.

### 7.1 Node-to-node authentication

`Stow-Cluster-Auth: {node name}:{unix time}:{base64 HMAC-SHA256(secret, method + path + time + SHA-256(body))}`

It is refused when:
- the time is more than 30 s from the receiver's;
- the name is not in the roster;
- the HMAC does not match.

`_peer` endpoints accept only this header; they are declared with their own access kind (`StowAccess.Cluster`), so
`AccessDeclarationTests` keeps every route declared.

## 8. Rejoin and quarantine

```
rejoin(discardDivergent = false):                    // automatic when autoRejoin, or POST /v2/_cluster/_rejoin
  if role == primary: Fence("rejoining <new primary>")
  Demote()                                            // SystemD.Crystal writes the reconciliation report
  if quarantineRoot:
      set = QuarantineAsync(quarantineRoot, label: "quarantine-e{epoch}-{name}")   // SystemD.Crystal's BackupAsync
      write {quarantineRoot}/reports/{set}.json: the report + database names by UID + stow_box names by Crystal box
  else if !discardDivergent: stay fenced; log Error "rejoin needs cluster.quarantineRoot"; → 409 quarantine_not_configured
  else: log Warning with the report
  Follow(primary.Replication); role = syncing
```

SystemD.Crystal names each Crystal box in its report from its own catalogue, and a Crystal box is a stow_box, named as
it (V62). So the report reads `shop / orders: 312 puts, 4 deletes` with no translation beyond database names by UID.
On `Follow`, SystemD.Crystal's exact-history check finds each database this node wrote beyond the new primary's log and
re-bootstraps it; the others continue.

## 9. Writes during a failover (R9, V65 addendum)

**The server** refuses, never queues. A write reaching a node that is not `primary` is answered `503 not_primary`
by the middleware (§ 5) before it runs. A write already admitted when the node demotes or fences either committed
first or is refused by SystemD.Crystal's write gate (`NotPrimaryException` → the same `503`). Nothing is held for
later.

**The client** maps each outcome to one exception and never resends a write:

| What happened | Raised | Applied? |
|---|---|---|
| `503 not_primary` from the node it sent to | `NotAppliedException` | no |
| the walk found no primary before the request's deadline | `NotAppliedException` | no (the write was never sent) |
| connection refused before the request was sent | `NotAppliedException` | no |
| connection broke, or no answer within `x`, after the request was sent | `OutcomeUnknownException` | unknown |

Each exception carries the node, the epoch, and the primary to use when known. The walk still runs (§ 6.1), so the
application's next call goes to the new primary. A **read** that failed is retried once on the primary the walk
found, because a read changes nothing.

**Idempotency keys** (V6) are unchanged: within one node, in memory (`IdempotencyStore`). They are not carried across
a failover, which is why the client never resends on its own.

## 10. Operator commands

| Endpoint | Node | Behaviour |
|---|---|---|
| `GET /v2/_cluster` | any | R6.1, including `wouldBeWilling` and its failing condition |
| `POST /v2/_cluster/_takeover` | standby | the loss report and a token; refused under § 6.2's rules (`409 primary_available`) |
| `POST /v2/_cluster/_takeover { confirm }` | standby | promote, as `_elect` does after its checks |
| `POST /v2/_cluster/_goodbye { to?, timeoutSeconds? }` | primary | `StepDownAsync(successor's node id)` → `_peer/promote` on the successor → `Follow` it |
| `POST /v2/_cluster/_fence`, `_unfence` | any | SystemD.Crystal's rules |
| `POST /v2/_cluster/_rejoin { discardDivergent? }` | not primary | § 8 |
| `GET /v2/_cluster/quarantine` | any | quarantine sets and their reports |

Goodbye's failure paths:
- the successor is unreachable: `409 successor_unreachable`;
- it times out before catching up: `409 successor_behind`, and SystemD.Crystal reopens writes;
- the successor does not promote after this node stepped down: `502 handover_incomplete`. The cluster then has no
  primary, and the clients' next walk elects the successor, which is now willing (its link is gone and it is caught
  up).

## 11. Clients

- **Options:** `StowClientOptions.Endpoints` (a list; `BaseUrl` stays as a roster of one), or a connection string
  `stow://127.0.0.1:6101,127.0.0.1:6102,127.0.0.1:6103/?…`; `HealthTimeout` (x, default 3 s). At its first contact
  the client reads W from `/v2/_capabilities` and refuses `x > W`.
- **State:** the current primary and the highest epoch seen. No write is kept for resending.
- **Requests:** to the primary, with `Stow-Epoch`. On `not_primary` with a `primary` at an epoch not below its own, a
  **read** is retried there; a **write** is raised as `NotAppliedException` naming that primary, and the client
  switches to it for the next call. On a transport failure, a timeout, or `not_primary` with no primary to follow, it
  walks (§ 6.1), and raises the failed write as § 9's table says.
- **Retries.** `TransientRetryDelegatingHandler` no longer resends a write on `not_primary`, a transport failure or a
  timeout; reads keep its retries. What it does with other answers given before a write ran (`write_queue_full`) is
  requirements open question 4.
- **Events:** `PrimaryChanged(old, new, epoch)`.
- A read-only client (V66 addendum, `004-reads-that-scale-out`) never starts the walk (R10.6).

## 12. Codes added to the protocol

| Code | Status | Meaning |
|---|---|---|
| `not_primary` | 503 | This node does not take requests. **`primary` and `epoch` name the one to use, when known** |
| `primary_available` | 409 | Takeover refused: the primary, or a higher-priority node, is available |
| `successor_unreachable` | 409 | `goodbye` has no reachable successor |
| `successor_behind` | 409 | `goodbye` timed out before the successor caught up; this node stays primary |
| `handover_incomplete` | 502 | The successor did not promote; the clients' next walk will elect it |
| `quarantine_not_configured` | 409 | A rejoin needs `cluster.quarantineRoot`, or `discardDivergent` |

`_elect`'s answers are a body (`{ "answer": "promoted", "epoch": 5 }`), not error codes: every answer is `200`.

**How `engineering/STOW-PROTOCOL.md` changes:** the endpoint catalogue gains the rows of § 10, `POST
/v2/_cluster/_elect` and the `_peer` endpoints (auth `cluster`); a section *Cluster* gains the headers `Stow-Epoch`,
`Stow-Primary` and `Stow-Cluster-Auth`, `_elect`'s answers and the client's walk; the error table gains the codes
above; `_capabilities` gains `cluster: { role, epoch, willingAfter }` and loses `replication` from
`unsupportedFeatures` on a cluster node. The conformance suite reads the new rows in both directions.

## 13. Observability and health

- **Readiness:** `/health/ready` answers `200` only when the store is open, the background services are within their
  bound (as today), and, on a cluster node, the role is `primary`. A syncing node answers `503` with
  `bootstrapping`; a standby or fenced node `503` with its role. Liveness is unchanged.
- **Logs:**
  - every role change at `Warning`, naming the old and new primaries, the epoch and the cause (an election by a
    named principal, a goodbye, a takeover, a yield, the fence backstop);
  - every `_elect` answer at `Debug`;
  - SystemD.Crystal's events with its stable ids (`CrystalLogEvents`; `Conflict` at `Critical`).
- **Metrics:** `stow.cluster.role` and `stow.cluster.epoch` gauges, and a `stow.cluster.elections` counter by answer,
  on the meter `Stow`; beside SystemD.Crystal's `crystal.replication.*` on its own meter.
- **`/stats` `cluster`** = `GET /v2/_cluster`.

## 14. Tests (R12)

`ClusterFixture` in `tests/Stow.Server.IntegrationTests`:
- starts two or three `StowLocal` nodes on loopback, each with its own directory, a shared secret, and short timings
  (W = 1 s, `fenceAfter` = 2 s);
- puts a loopback relay in front of each node's API and replication port; the roster names the relays. A relay can
  **stop** (refuse and close, as a killed process) or **go silent** (keep its connections open and pass nothing, as a
  cut cable);
- runs a real `Stow.Client` against the roster;
- stops a node by disposing its `StowLocal`, and restarts it on the same data directory.

The scenarios are R12.1's nine. Scenario 4's restore-as-copy check uses SystemD.Crystal's `RestoreAsync` into a
temporary store until the backup and restore spec provides the operator's path.

## 15. Risks

- **Re-opening caches at promotion** is where stale state would bite. It runs under the engine's gate before the
  first write, and scenario 1 writes at once to a stow_box created on the old primary just before the kill.
- **A slow peer read as dead** would let a lower priority promote beside a live higher one. The rule counts a slow or
  unknown peer as alive, as Highway's 3.0 fix does, and only a refused connection or W of silence as gone.
- **A primary gone without a closed connection** keeps SystemD.Crystal's follower "connected" for its reply deadline
  (`LongPollMax` plus 30 s), longer than W. Process kills in the tests close the connection, so the tests would not
  show it. Requirements open question 2.
- **Clock skew** affects only the HMAC window (30 s). The timings are local durations, never cross-node timestamps.
- **The partition window** (Guarantees). It is accepted and recoverable by V41: the higher epoch, the fence,
  quarantine.

## 16. The host's cluster parts (R14): moved to 002

*Kept as 002's input; not built here.*

Copied from Highway's host (`highways --promote`, `--goodbye`, `--drain-and-stop`) and its rolling-upgrade runbook,
into 002's `src/Stow.Server.Host`:

| Verb | Does |
|---|---|
| `stowdbs --promote [reason] [--yes]` | `POST /v2/_cluster/_takeover`, prints the loss report, asks, then confirms with the token |
| `stowdbs --goodbye [--to <name>] [--timeout <s>]` | `POST /v2/_cluster/_goodbye` |
| `stowdbs --drain-and-stop` | on a primary, goodbye then wait until `GET /v2/_cluster` names another primary; then stop the service (002's `--stop`); on another node, stop |

- They read the configuration as run mode does, call the API endpoint it names on loopback with the admin token, and
  exit with 002's codes: `0` done, `5` refused by the cluster (the code's name and message printed), `2` no `cluster`
  section, `1` otherwise.
- `--validate` lists `cluster.replicationEndpoint` with the API and Explorer ports, and 002's install scripts refuse it
  when held, by the same check.
- The shipped `config/stowdb.json` carries the `cluster` section commented out, with the default replication port
  (requirements open question 5).

## 17. What this design does not do

- It does not change how SystemD.Crystal replicates, and adds nothing on its port.
- It never merges a divergent tail, never replays a write, and never promotes on a timer.
- It does not serve reads on a standby (`004-reads-that-scale-out`) and does not change the roster while running.
- It does not restore backup sets for the operator (the backup and restore spec, to come).
