# Failover runbook

What happens, and what an operator does, in each case. The model is [`high-availability.md`](high-availability.md);
the endpoints are [`STOW-PROTOCOL.md`](STOW-PROTOCOL.md) § 7. Every command below is an admin request to one node's
API; `GET /v2/_cluster` on any node shows its role, its epoch, the primary it knows, its peers, and each standby's lag.
The host's verbs that wrap these calls come with `002-server-distribution`.

## The primary is lost (crash, power loss, cut cable)

**Nothing to do.** The next client that cannot reach it walks the roster; the highest-priority standby that has caught
up promotes once it has lost the primary for W (7 s by default), and announces itself; the other standbys follow it.
Writes in flight are reported to the application as not applied or of unknown outcome; its next call reaches the new
primary. *Checked by:* `FailoverTests` scenario 1, `ClientFailoverTests` scenario 8, `RejoinTests` scenario 9.

If **no client is running** and the cluster must take writes again, take over by hand on the standby that should lead:

1. `POST /v2/_cluster/_takeover` with no body: the **loss report** (per database: position, the primary's last
   latest, the lag; the last reply from the primary; databases still to re-copy) and a confirmation token, valid for
   5 minutes. It is refused with `409 primary_available` while the primary, or a node ahead of this one, is available.
2. Read the loss report. Then `POST /v2/_cluster/_takeover` `{ "confirm": "<token>" }` promotes.

## The old primary comes back

**Nothing to do.** It sees the higher epoch from its peers, stands down, takes a backup set of its store into its
quarantine root with SystemD.Crystal's report of what no standby received, and follows the new primary; databases it
wrote alone are re-copied. `GET /v2/_cluster/quarantine` lists the sets. To read one, restore it as a copy (with
`005-backup-and-restore`; until then SystemD.Crystal's `RestoreAsync` into a new store, with `NewIdentity`), and carry
over by hand anything the application still wants. *Checked by:* `RejoinTests` scenario 4.

If it has **no quarantine root**, it stays fenced and logs an error. Configure one and restart it, or, if its
unreplicated writes may be discarded, `POST /v2/_cluster/_rejoin` `{ "discardDivergent": true }`.

It stays a standby: there is no automatic failback. To make it primary again, say goodbye from the current primary.

## Planned maintenance on the primary

`POST /v2/_cluster/_goodbye` `{ "to"?: "<node>", "timeoutSeconds"?: 30 }` on the primary. It refuses writes, waits
until the successor has acknowledged everything, stands down, has the successor promote, and follows it. **Nothing is
lost.**

| Answer | Means | Do |
|---|---|---|
| `200` | handed over | maintain the old primary; it comes back a standby |
| `409 successor_unreachable` | no standby answers as caught up | check the standbys; this node stays primary |
| `409 successor_behind` | the successor did not catch up in time | this node stays primary and takes writes again; retry with a longer timeout |
| `502 handover_incomplete` | this node stood down and the successor did not promote | the clients' next walk elects the successor, which is now willing |

*Checked by:* `FailoverTests` scenario 7.

## Two primaries at one epoch

Only by hand (two takeovers during a partition). When they see each other, the lower priority stands down, quarantines
and follows. The log records a `Critical` conflict. *Checked by:* `FailoverTests` scenario 5.

## A primary that is cut off from everyone

With no client request and no contact from any other node for `fenceAfter`, it fences itself and answers
`not_primary`. When contact returns it lifts the fence, unless another node has been primary since, in which case it
stands down as above. *Checked by:* `FailoverTests` scenario 6.

## Reads (spec 004)

- **Add a read-only node:** give it priority 0 in the roster on every node (any number may have it), and start it. It
  follows the primary, serves reads, and is never elected.
- **Set the policy:** `PUT /v2/_cluster/_read-policy` `{ "mode": "any" | "primary", "maxLagMs": 5000 }` on the primary.
  `primary` sends every read to the primary until set back. The cluster keeps it across a failover.
- **Read the lag:** `GET /v2/_cluster` on a node shows `reads`: reads served and refused as stale, its lag per database,
  the policy and the map's version. `GET /v2/_cluster/_read-map` on the primary shows every node's readability and lag.
  A reader past the bound answers `stale_read`, naming its lag and the primary.

## By hand

- `POST /v2/_cluster/_fence` stops a node taking writes; `POST /v2/_cluster/_unfence` lifts it at the same epoch, and
  is refused if another node has been primary since.
- `POST /v2/_cluster/_rejoin` makes a node that is not primary quarantine and follow the primary it sees.
