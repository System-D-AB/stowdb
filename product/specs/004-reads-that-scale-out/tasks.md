# 004 — Reads that scale out: tasks

> **Approved 2026-10-26**, every group chosen except E (deferred). Open questions answered (see the requirements).
> Builds on 003 as implemented. Nothing is committed without the maintainer's go-ahead.

## Group 0 — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-10-26: 1 237 tests, 95 warnings (003).*

## Group A — The read path on a reader

- [x] **A1** The endpoint classes: `.ReadEndpoint()`/`.WriteEndpoint()`/`.NodeEndpoint()` on every route, the
  protocol catalogue's `Class` column, and the conformance test both ways; `_batch` classified by its operations
  (R1.4, R1.5; design § 2). Done when every route has one class and an unclassified route fails the test.
  *Done, differently: the class is derived from the route's \`StowAccess\` (\`ClassName\`), not a second declaration:
  \`node\` when served by every node, \`read\` for the \`reader\` role and the caller's database lists, \`write\` otherwise.
  One declaration cannot disagree with itself. The catalogue gained the \`Class\` column, and \`AccessDeclarationTests\`
  compares it both ways. A get-only \`_batch\` is a read; \`AccessMiddleware.Require(Writer)\` refuses it as
  \`not_primary\` on a reader once it is seen to write.*
- [x] **A2** The filter branch for readers, `Stow-Read-From`, `Stow-Max-Lag`, `stale_read` with lag and primary,
  `Stow-Lag` and `Stow-Node` (R1.1, R1.2, R2; design § 2). Done when a standby serves an `any` read within the bound,
  refuses one past it, and refuses a `primary` read.
  *Done: \`ClusterGateMiddleware.AdmitReadAsync\`; \`StaleReadException\` → \`422 stale_read\` with \`lag\` and \`primary\`.
  Tests: \`ReadsTests\`.*
- [x] **A3** `LagFor` from SystemD.Crystal's status, erring high (R3; design § 3). Done when a connected caught-up
  standby reports 0, a disconnected one reports at least its silence, and an unknown rate with a positive lag refuses.
  *Done: \`ClusterService.LagFor\`; the primary samples \`IStowReplication.LatestPositions\` each second and publishes the
  commit rates in its peer status. \`Stow-Lag: unknown\` when the node cannot tell. Tests: \`ReadsTests\` (a reader held
  behind refuses a 200 ms bound).*

## Group B — Freshness

- [x] **B1** The reader's check of the catalogue version on the read's snapshot, reload and one retry, including on a
  stale plan; a test that every catalogue batch bumps the version (R4; design § 4). Done when a stow_box and an index
  created on the primary are queryable on a reader right after replication.
  *Done: \`CrystalDatabase.EnsureCurrentAsync\` on every open of a view on a node that is not primary; a view whose
  SystemD.Crystal database a re-bootstrap replaced is opened again. 003's once-a-second drop of every view is gone (a
  read in flight would have lost its view). The check is on the latest \`version\`, not the read's snapshot; a plan that
  meets a catalogue changed after it is re-planned by 013's \`GuardQuery\`. Test: \`ReadsTests\`.*
- [x] **B2** The security versions, written in the change's batch, and the reader's reload (R5; design § 4). Done
  when a grant revoked on the primary is refused on a reader right after replication.
  *Done, simpler: one key, \`security\`, in the \`-meta-\` of the database whose \`-users-\` or \`-auth-\` changed, staged by
  the document writer into the change's own batch (\`DocumentWriter.AlsoStage\`); \`IStowSecurityStore.SecurityStampAsync\`
  reads \`-sys-\`'s and the database's. The reader reloads its credentials when the stamp moved, before authorizing.
  Test: \`ReadsTests\` (revoked grant).*

## Group C — The read map and the policy

- [x] **C1** `ReadMapService` on the primary: nodes, readability, lag from slots, load from peers, commit rate,
  buckets and version; `inFlight` added to `_peer/status` (R6.1; design § 5). Done when `GET /v2/_cluster/_read-map`
  shows each field, and the version moves only on a bucket, role, readability or policy change.
  *Done: \`ClusterService.Reads.cs\` (\`ReadMap\`, \`UpdateReadMap\`); \`inFlight\` counts data requests only, not the
  cluster's own calls (which made every standby look busier than the primary).*
- [x] **C2** The policy: defaults, `PUT /v2/_cluster/_read-policy` kept in `-sys-`, the automatic switch to
  `primary` and back (R6.2, R6.3). Done when pausing every reader's replication switches the mode to `primary` and
  resuming it switches back, and the operator's `primary` is never overridden.
  *Done. One reading recorded: a reader qualifies (R6.3) when it is within the bound on every database it follows; an
  idle database shows no lag, so a reader that has stopped applying would otherwise still qualify through it. Test:
  \`ReadsTests\`.*
- [x] **C3** `Stow-Read-Map` on every response; readers learn the rate and policy from peer status (R6.4; design
  § 5.2). Done when a reader's answers carry the map version it last learned.
  *Done: \`PeerReport\` carries the policy, the published mode, the commit rates and the version; readers learn them each
  second.*

## Group D — Read-only nodes

- [x] **D1** Priority 0: follows, serves reads, never willing, skipped by `goodbye`; uniqueness only above 0 (R7;
  design § 8). Done when a priority-0 node serves reads and is not elected when the primary is killed.
  *Done: 003 had made it unwilling and skipped by \`goodbye\`; it now serves reads. Test: \`ReadsTests\`.*

## Group E — Events: deferred

- [-] **E1** *Deferred 2026-10-26 to a later spec.* `GET /v2/_cluster/_events`: `read-map`, `policy` and `primary` events, keep-alive, bounded subscribers,
  current-map-on-reconnect, the reader's limited stream (R8; design § 6). Done when a subscriber receives a policy
  change within a second, a slow subscriber is closed without stalling others, and a reconnect gets the current map.

## Group F — The client

- [x] **F1** `ReadFrom` and `MaxLag`, client-wide and per call; the read map by events and by header; selection by
  fewest in flight, map load and round-robin; fallback down to the primary (R1.3, R9; design § 7). Done when one
  client's reads reach every readable node, a stale reader's refusal is retried elsewhere, and a client with its
  event stream blocked still follows a policy change (by header: there is no stream).
  *Done: \`ReadFrom\`, \`MaxLag\` (options and connection string), \`StowClient.ReadingFrom\` for a scope (one override for
  every read method, rather than a parameter on each), the map by \`Stow-Read-Map\`, selection and fallback in
  \`StowHttpTransport\`. The client's primary reads now send \`Stow-Read-From: primary\`, so a former primary that is a
  standby refuses them rather than answer stale. Added: \`StowResult.Node\` and \`Lag\` on document reads. Test:
  \`ReadsTests\`.*
- [x] **F2** The read-only mode: `ReadOnly` and `mode=readonly`, `ReadOnlyClientException` before sending, reads
  spread over its own roster only with no `Stow-Read-From`, no `_elect`, no walk (R9a; design
  § 7.1). Done when a read-only client given two standbys reads from both, refuses a write without a request leaving
  it, keeps reading through a failover, and sends no `_elect`.
  *Done: \`ReadOnly\`, \`StowReadOnlyClientException\`. Test: \`ReadsTests\`.*
- [x] **F3** Header-less reads on a non-primary node, served unbounded with `Stow-Lag` unless `Stow-Max-Lag` is sent
  (R1.2a; design § 2). Done when a plain HTTP `GET` to a standby is answered with `Stow-Lag`, and the same request
  with `Stow-Max-Lag` below its lag is `stale_read`.
  *Done. Tests: \`ReadsTests\`.*

## Group G — Proof and documents

- [x] **G1** Every scenario of R11.1 with 003's `ClusterFixture` (003 design § 14), with a test switch that pauses a
  node's replication. Done when every scenario passes.
- [x] **G2** The protocol file (R12.1, including the caution verbatim), `engineering/storage.md` (the `security` and
  `grants` keys), the high-availability document's *Reads that scale out*, the failover runbook (R12.2), and
  `product/intro.md` (R12.3). Done when each describes what was built, and the conformance test reads the new headers,
  endpoints and the endpoint class column.
  *Done: \`STOW-PROTOCOL.md\` (\`Class\` column, the two endpoints, the headers, \`stale_read\`, § 7 *Reads that scale out*
  with the caution verbatim); \`storage.md\` (\`security\`, \`read-policy\`); \`high-availability.md\` § 6; \`failover.md\`;
  \`client.md\`; \`observability.md\` (R10's metrics). \`product/intro.md\` already describes reads on standbys without a
  status, so it is unchanged.*

  *Done with no switch in the product: a reader is held behind by \`StopFollowing\` on its engine. Tests: \`ReadsTests\`
  (8); 003's \`RolesAndRequestPathTests\` now expects reads served on a standby.*

## Closing

- [x] **G3** Whole-solution build and test, counts compared with A0; recorded here.
  *Done 2026-10-26: clean build, 0 errors, 95 warnings (A0: 95). **1 245 tests passing** (A0: 1 237; +8 `ReadsTests`).
  A server that runs alone takes the same path as before, so no load run was made.*
