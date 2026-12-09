# 004 — Reads that scale out: design

> Drafted 2026-10-24 (moved from version 1's records). Approved 2026-10-26, with the amendments of the next section. Builds on 003's cluster: its role view, request
> filter, peer watcher, roster and client walk.

## Amendments of 2026-10-26 (approval)

- **The bound** defaults to 5 s. **The event stream (§ 6) is deferred**; the client learns the map by `Stow-Read-Map`.
- **Built on what 003 built.** The route's class is part of its `StowAccess` declaration (`Read`), beside `AnyNode`:
  a route that needs the primary is a write unless declared a read; a route served on every node is *node*. The
  catalogue's `Class` column is checked against it in both directions. `ClusterGateMiddleware` gains the reader branch
  of § 2. Read-only nodes (§ 8) are already unwilling and skipped by `goodbye` in 003; 004 makes them serve reads.
- **Freshness replaces 003's once-a-second reload.** A reader no longer drops its open views every second (a read in
  flight would lose its view). It checks, on each read: the database's catalogue version (`-meta-` `version`),
  reloading the catalogue when it moved; and the **security stamps** (`-meta-` `security`, in `-sys-` for users and in
  each database for its grants), reloading credentials when they moved. A stamp is written in the batch of every write
  to `-users-` or `-auth-`. A view whose SystemD.Crystal handle a re-bootstrap replaced is opened again.
- **The policy** is kept in `-sys-`'s `-meta-` (`read-policy`), so a new primary inherits it. Readers learn the policy,
  the commit rate per database and the map's version from the primary's `_peer/status`, which 003's watcher already
  asks every second.
- **The client.** `StowClientOptions` gains `ReadFrom`, `MaxLag` and `ReadOnly`; the connection string gains
  `ReadFrom`, `MaxLag` (milliseconds) and `ReadOnly` (§ 7.1's `stow://` URL predates 014).
- **Tests** use 003's `ClusterFixture`; a reader is held behind with `StopFollowing` on its engine.

## 1. Shape

```
                       ┌──────────── read map, policy (SSE /v2/_cluster/_events; Stow-Read-Map on every response)
   clients ────────────┤
     writes, primary reads ─────────────►  node-a  primary   (Stow-Lag: 0)
     any reads (fewest in flight) ──┬───►  node-b  standby   prio 2   (Stow-Lag: 12)
                                    ├───►  node-c  standby   prio 3   (Stow-Lag: 9)
                                    └───►  node-r  read-only prio 0   (Stow-Lag: 30)
```

Nothing new moves data: SystemD.Crystal already ships every replicated database to every node in the roster. This
spec adds:
- the read path on non-primary nodes;
- freshness checks for the catalogue and security;
- the read map, the policy and the event stream on the primary;
- reader selection in the client.

### 1.1 Corrections to the current code

Version 1's draft was written against version 1's code. Where StowDB 2 already differs, this design follows the code
as it is:

- **Routes declare their access as endpoint metadata** (`.RequireAccess(StowAccess.Reader)`, V56), not attributes.
  The endpoint class follows the same pattern (§ 2).
- **The catalogue version already exists.** `-meta-` holds `version` (decimal text), and every catalogue batch
  stages the next one (`CrystalDatabase.CatalogueBatch`); `ReloadAsync` reloads the catalogue from `-meta-` and the
  list of Crystal boxes. R4.1 is therefore met today; this spec adds the reader's check (§ 4), not the key.
- **A stale plan is refused today, not re-planned.** `StalePlanException` is thrown by the catalogue and the executor,
  and nothing catches it. The one re-plan of R4.3 is new, on a reader.
- **`stale_read` is published but nothing raises it.** The protocol's row still names `Stow-Min-Sequence`, a header
  the client dropped (V37). This spec gives the code its meaning (§ 9).
- **The endpoint catalogue has no class column**, and some routes (health, stats, capabilities, the cluster's) are
  neither reads nor writes of data. They get a third class, *node* (§ 2), so the conformance test in both directions
  has an answer for every route.
- **Version 1's draft named a client type `HerdConnection`** that 003 does not define. The read-only client simply
  never starts 003's walk (§ 7.1).
- **The server executable is `stowdbs`** (V69), and cluster tests run it as real processes.
- **The in-flight count exists:** `RequestMetricsMiddleware` already keeps `stow.request.in_flight`. `_peer/status`
  reports that figure (§ 5).

## 2. The request filter

003's middleware gains one branch, keyed by the route's class. The class is route metadata beside the access
declaration: `.ReadEndpoint()`, `.WriteEndpoint()` or `.NodeEndpoint()` on every `Map…` call. The protocol's endpoint
catalogue gains a `Class` column (`read`, `write`, `node`), and the conformance test checks, as
`AccessDeclarationTests` does for access, that each mapped route has exactly one class and that it agrees with the
catalogue, in both directions.

```
class is node                                  → run (003 R3.2)
role == primary                                → run (Stow-Lag: 0)
class is write, or Stow-Read-From is primary   → 503 not_primary          (003)
role is syncing or fenced                      → 503 not_primary          (R2.3)
bound = Stow-Max-Lag
        ?? (Stow-Read-From is any ? policy.maxLag : none)      // no header: the client chose this node (R1.2a)
lag   = LagFor(database)                        (§ 3)
bound is set and lag > bound                   → 422 stale_read { lag, primary }
else                                           → run on this node's snapshot; Stow-Lag: lag, Stow-Node: name
```

A read with no `Stow-Read-From` that reaches a non-primary node is served with no bound unless it names one. That is
what makes a plain HTTP client, or a read-only client (§ 7.1), work against a standby. The lag is never hidden: it is
in `Stow-Lag` on every such answer.

`_batch` is classified by its body. It is declared `read`, and, as it already does for its access (it calls
`AccessMiddleware.Require(ctx, StowRole.Writer)` when it holds a save or a delete), it asks the filter for the write
rule when any operation is not a `get`. A batch with any non-`get` is a write.

A read on a standby runs exactly the code it runs on the primary: one SystemD.Crystal snapshot, the same planner and
executor. A snapshot on a standby is consistent: a standby applies a replicated page as one synced write of whole
batches, so a snapshot never sees half of a primary's batch.

## 3. Lag

From 003's `IStowReplication.Status()` (cached for 100 ms) on the reader, which maps SystemD.Crystal's
`ReplicationStatus` (`Followed`, `ConnectedToPrimary`, `LastReplyFromPrimary`):

```
LagFor(db):
  f = followed[db]
  if connected and f.Lag == 0 and now - lastReply < LongPollMax + 1 s:     return 0
  age = now - lastReply
  rate = readMap.commitRate[db] (commits per second, from the primary)
  return age + (rate > 0 ? f.Lag / rate : (f.Lag > 0 ? ∞ : 0))
```

**It errs high** (R3.2). An unknown rate with a positive sequence lag is infinite, so the read is refused. A
caught-up, connected standby long-polling is answered at once on the next commit (SystemD.Crystal wakes every waiting
pull), so 0 is honest there, within one gather window (`ReplicationOptions.GatherWindow`, 10 ms by default).

## 4. Freshness on a reader

**Catalogue version** (exists; § 1.1).
- `-meta-`'s `version` is bumped in every catalogue batch ([`../../../engineering/storage.md`](../../../engineering/storage.md)
  § 4).
- Before planning, the reader reads `-meta-`'s `version` on the **same snapshot** it reads with, and compares it to
  its loaded catalogue's version.
- When they differ, it reloads (`ReloadAsync`, under the database's catalogue gate) and retries the request once. A
  `StalePlanException` met during the request does the same, once (R4.3).

The catalogue and the data then always come from one snapshot, so a plan never meets keys its catalogue does not
describe.

**Security versions.**
- `-sys-`'s `-meta-` gains `security`, bumped with any change to `-users-`.
- Each database's `-meta-` gains `grants`, bumped with any change to its `-auth-`.
- Both are written in the change's own batch, so they replicate with it.
- Both are checked per request on a reader (two point reads on the reader's snapshot), and the in-memory credential
  and grant catalogues are reloaded when they move. The verified-token cache needs nothing more: its entries hold a
  fingerprint of the stored hash, so a reloaded catalogue without the credential stops matching.

On the primary these reads are unnecessary, because the in-memory catalogues are written through, so the primary
skips them.

`storage.md` § 4 gains the keys `security` and `grants`.

## 5. The read map

`ReadMapService`, part of 003's `ClusterService`, live only on the primary:

| Field | Source |
|---|---|
| nodes, roles | the roster and peer status (003 design § 7) |
| lag per node and database | SystemD.Crystal's slots on the primary: `ReplicationSlot.LagTime` per standby and database |
| load per node | `inFlight` in each peer's `_peer/status` answer: the node's `stow.request.in_flight` (amends 003 R7) |
| commit rate per database | SystemD.Crystal's `LatestPosition` per database, sampled every second, as a difference |
| policy | `-sys-` `-meta-` key `read-policy` (JSON), replicated so a new primary inherits it |
| version | incremented on a change of role, readability, policy, or of a lag or load bucket (§ 5.1) |

**Readable** means: role `standby` or `read-only`, not syncing, connected to the primary (its slot `Active`), and
lag ≤ `maxLag` for that database.

**Automatic policy** (R6.3), evaluated every second:
- the published mode is `primary` when no node other than the primary is readable for any database, and the
  operator's mode is `any`;
- otherwise it is the operator's mode.

A change of the published mode is a version change, an event and a log line.

### 5.1 Version and buckets

So that the version does not move on every millisecond of lag, lag and load are published in buckets (lag: 0,
≤ 10 ms, ≤ 100 ms, ≤ 1 s, > 1 s; load: powers of two). The version changes only when a bucket, a role, readability or
the policy changes.

### 5.2 Readers learn the map

Readers need the commit rate (§ 3) and the policy. They get both from the primary's `_peer/status` answer, which 003's
peer watcher already fetches every second (this adds the two fields to it). On a reader, `Stow-Read-Map` carries the
version it last saw.

## 6. Server-sent events

`GET /v2/_cluster/_events`:
- one long-lived response, `Content-Type: text/event-stream`;
- one `ChannelReader` per subscriber, fed by `ClusterService`;
- the subscriber count is bounded by `Cluster.MaxEventSubscribers` in `ServerOptions` (default 1 000; over it, `503`,
  and the client falls back to headers).

```
event: read-map
id: 42
data: {"version":42,"mode":"any","maxLag":"00:00:01","nodes":[{"name":"node-b","api":"…","readable":{"shop":true},"lag":{"shop":"≤10ms"},"load":"≤8"}]}

event: policy
data: {"mode":"primary","reason":"no reader within 1s","version":43}

event: primary
data: {"name":"node-b","epoch":6}

: keep-alive
```

- **`Last-Event-ID`** on reconnect: the server sends the current map (one event), never a replay of history.
- **On a reader:** `_events` streams only `primary` events, plus the map as the reader last learned it, and says so
  in the first event (`"from":"reader"`). Clients prefer the primary's stream.
- **Kestrel:** no response buffering, and a heartbeat comment every 15 s. Writing to a slow subscriber is bounded:
  its channel holds 16 events, and when it is full the subscriber is closed. It reconnects and gets the current map.

## 7. The client

`Stow.Client` today has one `BaseUrl`; 003 gives it a roster (`Endpoints`, or a connection string), the current
primary and the highest epoch. This spec adds:

```
state:  primary, epoch (003); readMap {version, mode, maxLag, nodes[]}; inFlight[node]
read(req):
  if req.ReadFrom == primary or readMap.mode == primary:  send to primary
  else candidates = nodes readable for req.database with publishedLag ≤ (req.MaxLag ?? readMap.maxLag), plus primary
       order by (inFlight[node], map load bucket, round-robin)
       for node in candidates: send; on stale_read | not_primary | transport failure → next
  every response: if Stow-Read-Map > readMap.version → refresh (GET /v2/_cluster/_read-map); track Stow-Epoch (003)
events: one background subscription to the primary's _events; on drop, backoff, reconnect, refetch
```

`MaxLag` is sent as `Stow-Max-Lag`, so the node judges its own lag at the moment of the read. The map's published
lag is only for choosing.

`StowClientOptions` gains `ReadFrom` (default `Primary`), `MaxLag` and `ReadOnly`; each read method takes the first
two per call.

### 7.1 The read-only mode

`StowClientOptions.ReadOnly = true`, or `mode=readonly` in 003's connection string, e.g.
`stow://127.0.0.1:5501,127.0.0.1:5502/?mode=readonly`.

```
state:  roster (only what it was given), highest epoch seen, inFlight[node]
write(...):  throw ReadOnlyClientException(operation)                 // never sent
read(req):   candidates = roster, ordered by (inFlight, round-robin)
             for node in candidates:
               send without Stow-Read-From; with Stow-Max-Lag if MaxLag is set; with Stow-Epoch
               on 503 not_primary (syncing or fenced) | 422 stale_read | transport failure → next
             none answered → raise the last answer
no _elect, no walk, no event stream, Stow-Primary ignored
```

The mode lives in the client, in one switch in the request pipeline: writes are refused at the top of every write
method, and 003's walk (003 design § 6.1) is never started (003 R10.6). No server endpoint is needed: the server
already refuses writes on every non-primary node, and serves header-less reads there (§ 2).

## 8. Read-only nodes

`Priority: 0` in the roster (amends 003):
- 003's start-up treats the node as a standby that is never willing;
- `_elect` answers it `unwilling("read-only")` before any other check (003 R5.3);
- `goodbye`'s default successor skips it (003 R6.3);
- 003 R1.2's uniqueness applies to priorities above 0.

A read-only node needs the same configuration as any node (secret, roster, replication endpoint), and replicates
every database.

## 9. Codes, headers and endpoints

How [`../../../engineering/STOW-PROTOCOL.md`](../../../engineering/STOW-PROTOCOL.md) changes:

| Kind | Name | Meaning |
|---|---|---|
| request header | `Stow-Read-From` | `primary` (default) or `any` |
| request header | `Stow-Max-Lag` | the staleness an `any` read accepts |
| response header | `Stow-Lag` | this node's lag for the database read (ms) |
| response header | `Stow-Node` | the node that answered |
| response header | `Stow-Read-Map` | the read map's version |
| code | `stale_read` (422, existing) | the node is past the read's lag bound. **Carries `lag` and `primary`.** Its row's reference to `Stow-Min-Sequence`, which nothing sends, is replaced |
| endpoint | `GET /v2/_cluster/_read-map` | the map |
| endpoint | `PUT /v2/_cluster/_read-policy` | `{ mode, maxLag }`, admin |
| endpoint | `GET /v2/_cluster/_events` | the event stream |
| catalogue column | `Class` | `read`, `write` or `node`, per endpoint (§ 2) |

The caution of the requirements' introduction is added verbatim, beside the headers.

## 10. What this design deliberately does not do

- It does not make a reader forward writes, nor read-your-writes across nodes (out of scope).
- It adds no data path: every byte a reader serves came through SystemD.Crystal's replication.
- It does not trust the event stream: headers on ordinary responses are enough to stay correct.

## 11. Risks

- **A reader's catalogue racing a DDL.** It is closed by reading the catalogue version from the same snapshot as the
  data (§ 4), never from memory alone.
- **A revoked grant on a reader.** It is closed by the per-request security versions (§ 4), and asserted by a test
  (R11.1).
- **Lag misjudged low.** The estimate errs high (§ 3); a node unsure refuses. The worst case is a read that goes to
  the primary.
- **Event fan-out to many clients.** It is bounded per subscriber and in count, and headers are the fallback.
