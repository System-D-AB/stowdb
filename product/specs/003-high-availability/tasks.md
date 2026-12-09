# 003 — High availability: tasks

> **Approved 2026-10-26**, every group chosen except F, which moves to 002 with the host. Open questions answered (see
> the requirements). Drafted 2026-10-24 (moved from version 1's records). Nodes are `StowLocal` servers; nothing here
> needs 002. Nothing is committed without the maintainer's go-ahead.

## Group 0 — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-10-26: 1 200 tests, 95 warnings (012).*

## Group A — Configuration and the engine surface

- [x] **A1** `StowServerOptions.Cluster` and its checks: own name in the roster, unique priorities above 0, a secret,
  `0 < willingAfter < fenceAfter`, a `host:port` replication endpoint (R1; design § 2). Done when each wrong
  configuration is refused at start, by name, and `--validate` masks the secret.
  *Done: `ClusterOptions` and `ClusterNode` (`Stow.Server.Hosting`), `StowServerOptions.Cluster`, `StowLocalOptions.Cluster`;
  `Validate()` names each problem; `ConfigurationValidator` knows a list's keys (`Cluster:Nodes:0:Name`). Defaults W = 7 s,
  `fenceAfter` = 10 s. Test: `ClusterOptionsTests` (9). `--validate` is 002's, with the host (R14).*
- [x] **A2** `IStowReplication` and its SystemD.Crystal implementation, including `QuarantineAsync`;
  `NotPrimaryException` added to `Stow.Engine` and mapped by `ExceptionMap`; the engine opened with replication
  options (design § 3, corrections). Done when a primary and a standby in one test process replicate a document, a new
  stow_box and a new database, and a write on the standby is refused as `NotPrimaryException`.
  *Done: `IStowReplication` and `NotPrimaryException` (`Stow.Engine`); `CrystalEngine.Replication.cs`;
  `CrystalEngineOptions.Replication` (`CrystalReplicationSettings`). Added to the design: `RefreshAsync` (drops every
  open database view, and on a primary makes the missing system databases) and `HasSystemDatabase`. On a node that is
  not primary the engine makes nothing and repairs nothing (`CrystalDatabase.OpenAsync(repair: false)`). Test:
  `EngineReplicationTests` (3).*

## Group B — Roles and the request path

- [x] **B1** The role view with `syncing` and `caughtUp` in `-node-` (non-replicated); start-up by role, a new node
  of priority above 1 demoted before it serves (R2; design § 4). Done when a new priority-1 node starts primary, a new
  priority-2 node follows it and turns from syncing to standby at lag 0, and `-node-` never reaches a peer.
  *Done, differently: the node's own state (`caughtUp`) is a file, `cluster-node.json` beside the store, written by
  rename, as SystemD.Crystal keeps its own node-local state (`node.epoch`), rather than a non-replicated database:
  it is one boolean, and a file cannot replicate by mistake. A new node of priority other than 1 is demoted inside
  `CrystalEngine.Open`, before it makes `-sys-` or `default` (the design's correction). Test: `RolesAndRequestPathTests`.*
- [x] **B2** The middleware: `not_primary`, the epoch check, the headers, client contact; `/v2/_whoami` and R3.2's
  endpoints served on every node (R3, R4; design § 5). Done when a standby refuses a read, a write and a DDL call with
  the primary's URL, and serves health, capabilities and `/v2/_cluster`.
  *Done: `ClusterGateMiddleware`; `StowAccess.AnyNode` and `NeedsPrimary` decide per route (every route with a
  credential is the primary's unless declared otherwise: `/v2/dbs` and `/v2/_dbs` too, which R3.1 counts as reads);
  `StowAccess.SelfOnAnyNode` for `_whoami` and `_elect`. Test: `RolesAndRequestPathTests` (6).*
- [x] **B3** Caches after promotion; re-open on a replaced handle; credentials and grants read from storage on a node
  that is not primary (R3.2; design § 5). Done when a promoted standby writes at once to a stow_box created on the old
  primary just before it stopped, and a user deleted on the primary is refused on the standby once replicated.
  *Done, differently: a node that is not primary reloads its views and its credentials every second
  (`IStowReplication.RefreshAsync`, `IAuthCatalog.ReloadAsync`), rather than reading each request's credential from
  storage: the same effect within the replication lag and a second, with no storage read on the request path. At
  promotion both run before the first request. Tests: `FailoverTests` scenario 1, `RejoinTests`.*

## Group C — Peers, elections, the backstop

- [x] **C1** HMAC node-to-node auth; `_peer/status` (with the SystemD.Crystal node id), `_peer/announce`,
  `_peer/promote` (R7.1; design § 7.1). Done when a wrong secret, an unknown node and a stale time are each refused,
  and the access declaration test covers the `_peer` routes.
  *Done: `ClusterAuth`, `AccessScope.Cluster` (catalogue name `cluster`), admitted in `AccessMiddleware`. Test:
  `FailoverTests.Node_to_node_calls_need_the_cluster_secret`.*
- [x] **C2** The peer watcher, announce and yield (R5.5, R7; design § 6.3, § 7). Done when a returning old primary
  fences on the higher epoch, and of two primaries at one epoch the lower priority yields.
  *Done: `ClusterService`. A peer's answer counts as what it is now for three seconds (this poll and the one before),
  not W, so a short W in tests does not hide a live primary. Tests: `FailoverTests` scenarios 3 and 5, `RejoinTests`
  scenario 4.*
- [x] **C3** `_elect` with R5.3's conditions in order, the election gate and the epoch floor (R5.2–R5.4; design
  § 6.2). Done when each condition, failed alone, answers `unwilling` or `follow` naming it, and a node with all of
  them true promotes once for two concurrent elections.
  *Done. One reading recorded: R5.3 condition 4 counts a higher-priority node as alive when it answers as a standby
  (not only when willing or still linked), so the next in line is never skipped because it noticed the loss a moment
  later. An election runs to its end even if the client stops waiting (its next walk finds `primary`). Tests:
  `FailoverTests` scenarios 2 and 3, `An_election_from_a_client_ahead_of_the_node_is_unwilling`,
  `Two_clients_electing_at_once_promote_one_node_once`, `A_node_that_has_never_caught_up_is_never_elected` (a node that
  restarts without its record and cannot reach its primary). A new, empty node is refused sooner: it knows no credential
  to elect it with (`401`).*
- [x] **C4** The fence backstop (R5.6; design § 7). Done when an isolated primary with no client fences after
  `fenceAfter` and unfences on contact, and an idle primary with live standbys never fences.
  *Done. Test: `FailoverTests` scenario 6.*

## Group D — Operator commands and rejoin

- [x] **D1** `GET /v2/_cluster` with `wouldBeWilling` (R6.1). Done when it shows each field on each role.
  *Done: `ClusterService.Describe`; read by the tests on primary, standby and fenced nodes.*
- [x] **D2** Manual takeover with the loss report and token, refused while the primary is available (R6.2). Done when
  it is refused with the primary up, and promotes after it is killed.
  *Done. Tests: `FailoverTests` scenario 2, `A_manual_takeover_reports_the_loss_then_promotes_on_confirmation`.*
- [x] **D3** Goodbye and its three failure answers (R6.3; design § 10). Done when a goodbye hands over with nothing
  lost, and a lagging successor is refused with this node still primary.
  *Done. Tests: `FailoverTests` scenario 7 (both).*
- [x] **D4** Rejoin with quarantine, automatic and by command, and `GET /v2/_cluster/quarantine` (R8; design § 8).
  Done when a rejoin quarantines the store with a report naming stow_boxes, then follows; and the set, restored into a
  temporary store with SystemD.Crystal's `RestoreAsync`, holds the divergent writes.
  *Done: the quarantine root holds `sets/` (SystemD.Crystal's backup root) and `reports/{setId}.json` (label, node,
  epoch, databases, and SystemD.Crystal's report). A fenced node's demotion writes no report, so a rejoining fenced node
  is unfenced first when SystemD.Crystal allows it. Without a root it stays fenced, refused once and quietly after.
  Tests: `RejoinTests` (3), the restored set holding the lone write.*

## Group E — Clients

- [x] **E1** The roster (`Endpoints`, the connection string), `HealthTimeout` against W, the highest epoch, the
  serialized walk, `PrimaryChanged` (R10; design § 6.1, § 11). Done when the client tests show a walk landing on the
  willing standby, a redirect followed without a walk, and `x > W` refused.
  *Done: `StowConnectionString.Servers` (`Server` comma-separated; `Server` is the first) and `HealthTimeout`;
  `StowClientOptions.Servers`, `HealthTimeout`; the walk in `StowHttpTransport`; `StowClient.PrimaryChanged`. No
  `Endpoints` option (V78: one connection, from its string). The health timeout is the connect timeout and each
  `_elect`'s timeout, not every request's: a slow query is not a lost primary. Tests: `ClientFailoverTests`.*
- [x] **E2** Writes during a failover: `NotAppliedException` and `OutcomeUnknownException` per design § 9's table,
  each carrying the node, epoch and primary; the transport's retry no longer resends a write (design § 11, as open
  question 4 is answered); a failed read retried once on the new primary (R9). Done when the client tests show each
  row of the table, and no write sent twice.
  *Done: `StowNotAppliedException`; `StowOutcomeUnknownException` gains `Node`, `Primary`, `Epoch`. A connect
  timeout is a connection never made (not sent), which on Windows is how a stopped node answers. In a cluster a read
  is not retried against the same node; the walk is its retry. Tests: `ClientFailoverTests` (4).*

## Group F — The host's cluster parts: moved to 002

- [-] **F1** *Moved to 002 (2026-10-26).* `stowdbs --promote`, `--goodbye`, `--drain-and-stop`; the replication port in `--validate`, the shipped
  configuration and the service scripts' port check (R14; design § 16). Done when each verb's refusals exit with the
  right code and message, and an install script refuses a held replication port.

## Group G — Health, proof and documents

- [x] **G1** `/health/ready` by role, capabilities with role and W, `/stats` `cluster`, logs and metrics (R11;
  design § 13). Done when a load balancer's readiness check passes only on the primary.
  *Done: readiness by role, `_capabilities.cluster` (role, epoch, `willingAfterSeconds`) and `replication` dropped
  from `unsupportedFeatures`, `/stats` `cluster`, `stow.cluster.role`, `stow.cluster.epoch`,
  `stow.cluster.elections`, a `Warning` per role change. Test: `RolesAndRequestPathTests`.*
- [x] **G2** `ClusterFixture` (`StowLocal` nodes behind loopback relays) and R12.1's nine scenarios (design § 14). Done
  when every scenario passes.
  *Done: `ClusterFixture` and `TcpRelay` (stop as a crash; silence as a cut cable). Scenario 9 is now the cut cable
  (R5.3 condition 2), since the host's verbs moved to 002. Tests: `FailoverTests`, `RejoinTests`, `ClientFailoverTests`.*
- [x] **G3** The protocol file (R13.1; design § 12), `engineering/high-availability.md` (R13.2),
  `engineering/failover.md` (R13.3), and the documents of R13.4. Done when
  each describes what was built, and the conformance test reads the new endpoints, headers and codes in both
  directions.
  *Done: `STOW-PROTOCOL.md` (catalogue rows, `cluster` auth, six codes, `502`, `_capabilities.cluster`, § 7
  *Clusters*); `high-availability.md`, `failover.md`; `client.md`, `storage.md`, `server-host.md`,
  `observability.md`. The `/v2/_cluster` routes are mapped on every server, and a server that runs alone answers
  them `422 not_supported`, so the catalogue holds in both directions. `product/intro.md` already describes
  failover and carries no status (it is pure intro), so it is unchanged.*

## Closing

- [x] **G4** Whole-solution build and test, counts compared with A0; recorded here.
  *Done 2026-10-26: clean build, 0 errors, 95 warnings (A0: 95). **1 237 tests passing** (A0: 1 200; +37: the engine's
  replication 3, cluster options 9, roles and the request path 6, failover 12, rejoin 3, the client 4). Each cluster test
  runs two or three `StowLocal` nodes, about 10 s, one at a time. A server that runs alone takes the same path as
  before (no gate middleware, no cluster service), so no load run was made.*

## Amended by other specs

- **2026-10-24, spec 008** (the client and the server own their types): `Stow.Abstractions` no longer exists. `IStowReplication` and `NotPrimaryException` go in `Stow.Engine` (design § 1, § 3 and task A2 updated). The client handles `not_primary` with its own types.
