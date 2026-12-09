# STOW-PROTOCOL — the StowDB HTTP/JSON contract

**Version `v2`.** This file is the **single authoritative definition** of the StowDB wire
protocol: every endpoint, every envelope, every header, every error code, and every
cross-endpoint invariant. **No other document restates it.**

**It is enforced, not merely written.** Conformance tests parse the catalogue below and check a
running server **in both directions**:

1. **Documented → exists.** Every endpoint here answers on a running server.
2. **Exists → documented.** Every endpoint the server exposes appears here. **An undocumented
   route fails the build.**

The second direction is the one that matters. A protocol file written after the endpoints is a
transcription of whatever was built; this one cannot be, because the server is not allowed to
have a route that is not in it.

**Any change to an endpoint updates this file in the same change.**

> **The catalogue is never aspirational**: a row exists only when the endpoint does, because
> direction 1 would otherwise fail — which is the property that stops this file drifting into a
> wish list.

---

## 1 · Conventions

### Base path and versioning

All protocol endpoints live under **`/v2/`**, except the health probes, which are unversioned
because an orchestrator must be able to probe a server whose version it does not know.

The version in the path changes only for a **breaking** change. Additive changes — a new
endpoint, a new optional field — do not.

### Reserved names

**A path segment beginning with `_` is reserved by the protocol, and a name beginning with `-` is
reserved for StowDB's own storage** (the server database `-sys-`, and each database's `-meta-`,
`-users-` and `-auth-`). A database, stow_box or index may never be named with either prefix.

This is a **naming rule, not a convention**: it is enforced at creation, and a name that would
collide is refused with `name_reserved`. Without it, a stow_box called `_query` would make
`/v2/dbs/d/boxes/_query/_query` ambiguous, and the ambiguity would only appear once
somebody created that stow_box.

### Content type

`application/json; charset=utf-8` in both directions. A request body that is not valid JSON is
`400 malformed_json` — distinct from a well-formed body the server refuses (§ 3).

### `id` is a rule

**Every stored document carries its own id, and it equals the key the document lives under.**
Not a convention a client may follow — the server writes it when the client does not.

- `POST` without an id: the server generates a UUIDv7 **and writes it into the document**. The
  response `Location`, the response body's `id` and the document's `id` agree.
- `PUT …/{id}`: the id from the address is written into the document.
- A body whose id **contradicts** its address is refused with `400` and **nothing is stored at
  either address**. An id is immutable; silently preferring one of the two would make the other
  instruction vanish without telling anyone.
- **The field is named exactly `id`.** Another spelling (`Id`, `ID`) is refused with
  `400 invalid_parameter`, naming it, so no document carries two id fields. An added id is written
  as `"id"`, first in the document.

Without this a document read back cannot say what it is, and a client deserialising a list gets
an empty id for every row.

### Document ids on the wire

**Every document id is a UUIDv7, written as a JSON string.** JSON has no UUID type, so a client in
PHP, JavaScript, Python or .NET sends exactly the same bytes. There is no per-stow_box id type: a
stow_box is created by name only.

- **Accepted** in any standard UUID spelling — braces, casing and hyphenation resolve to one
  document.
- **Returned and stored** as 32 lowercase hexadecimal characters (the `"N"` form, D27.1).
- **Generated** by the server when a document arrives without one.
- **Refused** with `400 invalid_parameter` when it is not a UUID, not version 7, or not a JSON
  string. The message says what a valid id looks like and the remedy names
  `Guid.CreateVersion7()`. Storing such an id would create a document nobody could address the
  same way twice.

Order by id is creation order for every stow_box. A natural key (a SKU, an email) is not an id: it
is a field with a unique index (V48).

### Document representation

The forms a client writes, in any language, so that every client and every index read a value the
same way (spec 010):

| Value | Written as |
|---|---|
| the id | the rule above |
| `null` | `null`, a value: it is not the same as an absent field (V24) |
| an instant | an ISO-8601 string with `Z` or an offset (`2026-10-24T10:00:00Z`). A time without an offset names no instant |
| a calendar date, a time of day | `yyyy-MM-dd`, `HH:mm:ss[.fffffff]` strings |
| a UUID that is not the id | a string; the 32-hex form is the canonical one |
| a number | a JSON number |
| an enum | its name as a string, as the application declares it, or its number; one form per field |

**An indexed value is exactly its declared type** (spec 011, V76), on write and in a query alike; a value
that is not is refused `400 invalid_parameter`, `field` naming the path:

| Declared type | Takes | Refuses |
|---|---|---|
| `string` | a JSON string | a number, a boolean, an object, an array: `5` is never `"5"` |
| `number` | a JSON number | a string holding digits |
| `boolean` | `true`, `false` | anything else |
| `timestamp` | an ISO-8601 string with a date, a time and `Z` or a numeric offset (`2026-10-24T10:00:00Z`, `2026-10-24T12:00:00+02:00`, fractional seconds allowed). Two spellings of one instant are one value | a time without an offset, a date alone, any other format |
| `guid` | a UUID string in any standard spelling (32 hex, hyphenated, braced; any case). Every spelling of one Guid is one value, ordered by its bytes | anything else |

An `id` in a query (`where`, `ids`) is a UUIDv7 in any standard spelling, compared as the id it names. A
field is named by its **exact path**: `UserName` does not name an index on `userName`; the refusal
(`index_required`) names the path that is declared.

### Authentication

A bearer token in `Authorization`, of the form `stow_{id}_{secret}`. There is no password
grant, no cookie, and no anonymous access to data. Endpoints marked **`none`** in the catalogue
are the only ones reachable unauthenticated, and they disclose nothing about the data.

A verified token is remembered by the server, so only its first use pays the cost of the secret's hash (PBKDF2).
Revoking a grant or deleting a user takes effect on the next request.

### Authorization

**Every endpoint's `Auth` column is enforced, before the endpoint runs.** Grants are `(user, database, role)`;
the roles are ordered:

| Role | On a database | Includes |
|---|---|---|
| `reader` | read documents, `_query`, `_count`, `_aggregate`, `_explain`, `_queryable`, `_shape`, list stow_boxes and indexes, `_export` | |
| `writer` | insert, put, patch and delete documents; `_batch` with saves, inserts or deletes | `reader` |
| `owner` | create and drop stow_boxes and indexes | `writer` |
| `admin` | granted only on `*`: every database, plus create and drop databases, `_rename`, `_import`, users, grants, `_backups`, `_swap` | all |

- **`self`** endpoints answer any authenticated caller about itself. **`none`** endpoints need no credential.
- **`cluster`** endpoints are node to node, between the nodes of one cluster: they take no user credential, only the
  cluster secret's signature (§ 7).
- **A database the caller holds no grant on is `404 not_found`, exactly as if it did not exist.** The caller cannot
  learn that it exists. Database lists show only the caller's databases.
- **A database the caller holds a lower role on is `403 forbidden`**, naming the role the request needs.
- **`_batch`** needs `reader` for gets only and `writer` as soon as it holds a save, an insert or a delete; a refused
  batch applies nothing.
- **A new user has no grants** until an admin grants it a database.

---

## 2 · Endpoint catalogue

**This table is parsed by the conformance suite.** Rows are `Method`, `Path`, `Auth`, `Class`, and a
note. Path parameters are `{braced}`. **`Class`** says which nodes of a cluster serve the endpoint (§ 7): `write`, the
primary only; `read`, the primary or, when the request allows it, any other node; `node`, every node.

<!-- BEGIN ENDPOINT CATALOGUE -->

| Method | Path | Auth | Class | Notes |
|---|---|---|---|---|
| `GET` | `/health/live` | none | node | Process is up. Never touches the engine, so it stays honest when the engine is wedged |
| `GET` | `/health/ready` | none | node | Engine open and background services within tolerance. `503` when not ready |
| `GET` | `/stats` | admin | node | Single-source diagnostic snapshot: uptime, data directory, engine metrics. Unauthenticated on loopback |
| `GET` | `/stats/slow` | admin | node | Circular ring buffer of recent slow operations. Unauthenticated on loopback |
| `GET` | `/v2/_capabilities` | none | node | Protocol version and storage-format version, so a client **fails fast rather than at first error** |
| `GET` | `/v2/dbs/{db}/boxes/{box}/documents/{id}` | reader | read | `ETag` is the **document revision** (V37: there is no `asOf`). Honours `If-None-Match` → `304` |
| `GET` | `/v2/dbs/{db}/boxes/{box}/documents/{id}/raw` | reader | read | **No deserialisation** — the V11.4 repair path. An endpoint that parses cannot serve the one case it exists for |
| `POST` | `/v2/dbs/{db}/boxes/{box}/documents` | writer | write | Insert. `id` from the body (a UUIDv7), or generated |
| `PUT` | `/v2/dbs/{db}/boxes/{box}/documents/{id}` | writer | write | Save/upsert. `If-Match` carries the revision; a mismatch is `409`, never a silent overwrite |
| `PATCH` | `/v2/dbs/{db}/boxes/{box}/documents/{id}` | writer | write | `{"set": {…}, "remove": […], "addToSet": {…}, "removeFromSet": {…}}`. **`null` in `set` means present-and-null; removal is `remove`** — deliberately unlike RFC 7386 Merge Patch (V24). **Arrays change by membership with `addToSet`/`removeFromSet`** (V45) |
| `DELETE` | `/v2/dbs/{db}/boxes/{box}/documents/{id}` | writer | write | Delete |
| `POST` | `/v2/dbs/{db}/boxes/{box}/documents/_batch` | reader | read | High-throughput batch operations (get/save/insert/delete) with per-document results. **`writer` as soon as the batch holds a save, an insert or a delete** |
| `POST` | `/v2/dbs/{db}/boxes/{box}/_query` | reader | read | Query execution over secondary indexes |
| `POST` | `/v2/dbs/{db}/boxes/{box}/_count` | reader | read | Index-only count with its relation, `eq` or `gte` (§ 5.14) |
| `POST` | `/v2/dbs/{db}/boxes/{box}/_aggregate` | reader | read | `groupBy`, `distinct`, `min` or `max` of one indexed field (§ 5.13) |
| `POST` | `/v2/dbs/{db}/boxes/{box}/_explain` | reader | read | The plan the query would run: index, strategy, coverage, key range (§ 5.14) |
| `GET` | `/v2/dbs/{db}/boxes/{box}/_queryable` | reader | read | Dynamic capability introspection document |
| `GET` | `/v2/dbs/{db}/boxes/{box}/_shape` | reader | read | The paths, types and presence observed in the newest documents (§ 5.14) |
| `GET` | `/v2/dbs/{db}/boxes/{box}/documents` | reader | read | Id-ordered document list: `?take=1..1000&after={id}`; a page is bounded by `maxPageBytes` too; `next` only when another page exists (§ 5.14) |
| `GET` | `/v2/_dbs` | self | read | Database listing with internal databases marked; only the caller's databases |
| `GET` | `/v2/_whoami` | self | node | Current principal name, kind, and database grants |
| `GET` | `/v2/dbs` | self | read | List the databases the caller holds a grant on (every database for the server admin) |
| `POST` | `/v2/dbs` | admin | write | Create database |
| `DELETE` | `/v2/dbs/{db}` | admin | write | Drop database |
| `GET` | `/v2/dbs/{db}/boxes` | reader | read | List stow_boxes in database |
| `POST` | `/v2/dbs/{db}/boxes` | owner | write | Create stow_box, by name only: every document id is a UUIDv7 |
| `DELETE` | `/v2/dbs/{db}/boxes/{box}` | owner | write | Drop stow_box |
| `POST` | `/v2/dbs/{db}/boxes/{box}/_rename` | admin | write | Rename stow_box |
| `GET` | `/v2/dbs/{db}/boxes/{box}/indexes` | reader | read | List declared indexes and their build states/progress |
| `GET` | `/v2/dbs/{db}/boxes/{box}/indexes/{name}` | reader | read | Get index definition, build progress, and state |
| `POST` | `/v2/dbs/{db}/boxes/{box}/indexes` | owner | write | Create index (`201 Created` for empty stow_boxes; `202 Accepted` + `Location` on non-empty; supports `?wait=`) |
| `DELETE` | `/v2/dbs/{db}/boxes/{box}/indexes/{name}` | owner | write | Drop index |
| `GET` | `/v2/_users` | admin | write | List users and credentials |
| `POST` | `/v2/_users` | admin | write | Create user credential. **A new user has no grants** |
| `DELETE` | `/v2/_users/{id}` | admin | write | Delete user credential. The last server admin cannot be deleted: `409` |
| `POST` | `/v2/_grants` | admin | write | Grant a role on a database: `reader`, `writer` or `owner`; `admin` only on `*` |
| `DELETE` | `/v2/_grants/{id}/{db}` | admin | write | Revoke one grant (`*` revokes server admin). The last server admin cannot be revoked: `409` |
| `POST` | `/v2/_backups` | admin | write | Physical backup of every database, `-sys-` included, into the backup root (§ 5.15). `202` with `Location`, or `200` and the set with `?wait=true`. One at a time: `409 backup_in_progress`. `422 backup_not_configured` with no root |
| `GET` | `/v2/_backups/_running` | admin | write | The running backup's progress, or `404 not_found` when none runs |
| `DELETE` | `/v2/_backups/_running` | admin | write | Cancel the running backup: `204`, or `404 not_found`. No set is written |
| `GET` | `/v2/_backups` | admin | write | The root's sets, newest first. While a backup holds the root, the last listing, marked `stale` |
| `GET` | `/v2/_backups/{set}` | admin | write | One set, or `404 not_found` |
| `POST` | `/v2/_backups/{set}/_verify` | admin | write | Quick or `{ "deep": true }` verify, a result per database. A damaged set is a result, not an error |
| `POST` | `/v2/_backups/_purge` | admin | write | `{ "keepLast": n }` keeps the newest `n` sets and deletes the rest |
| `POST` | `/v2/_backups/{set}/_restore` | admin | write | `{ "database", "as" }`: one database of the set restored as a copy beside the live one. `201` |
| `POST` | `/v2/dbs/{db}/_swap` | admin | write | `{ "with" }`: exchanges two databases' names in one atomic step. Neither may be `-sys-` |
| `GET` | `/v2/dbs/{db}/_export` | reader | read | Streaming logical database export package (.stow archive) |
| `POST` | `/v2/dbs/{db}/_import` | admin | write | Streaming logical database restore from .stow archive |
| `GET` | `/v2/_cluster` | admin | node | This node, its peers, the primary it knows, replication progress, and whether it would be willing (§ 7). **Every node serves it**; a server that runs alone answers `422 not_supported` |
| `POST` | `/v2/_cluster/_elect` | self | node | A client lost its primary: `{ "lost", "epoch" }`. Answers `primary`, `promoted`, `follow` or `unwilling` (§ 7) |
| `POST` | `/v2/_cluster/_takeover` | admin | node | Manual takeover on a standby. With no body: the loss report and a confirmation token; with `{ "confirm" }`: promotes. `409 primary_available` while the primary or a higher-priority node is available |
| `POST` | `/v2/_cluster/_goodbye` | admin | node | Planned handover on the primary: `{ "to"?, "timeoutSeconds"? }`. **Nothing is lost**: refused, and this node stays primary, if the successor does not catch up |
| `POST` | `/v2/_cluster/_fence` | admin | node | This node stops taking writes |
| `POST` | `/v2/_cluster/_unfence` | admin | node | Lifts a fence at the same epoch; `409` if another node has been primary since |
| `POST` | `/v2/_cluster/_rejoin` | admin | node | Quarantines this node's divergent writes and follows the primary: `{ "discardDivergent"? }` |
| `GET` | `/v2/_cluster/_read-map` | self | node | The read map (spec 004): the published mode and bound, the map's version and, on the primary, each node's readability, lag and load per database (§ 7) |
| `PUT` | `/v2/_cluster/_read-policy` | admin | write | The read policy: `{ "mode": "any" \| "primary", "maxLagMs" }`, kept in the cluster and inherited by a new primary (§ 7) |
| `GET` | `/v2/_cluster/quarantine` | admin | node | The quarantine sets this node took, with their reports |
| `GET` | `/v2/_cluster/_peer/status` | cluster | node | Node to node: role, epoch, the primary it knows, and whether it would be willing |
| `POST` | `/v2/_cluster/_peer/announce` | cluster | node | Node to node: a new primary announces itself |
| `POST` | `/v2/_cluster/_peer/promote` | cluster | node | Node to node: the successor's half of a goodbye |

<!-- END ENDPOINT CATALOGUE -->


**`/health/*` and `/v2/_capabilities` are unauthenticated deliberately.** An orchestrator probes
before it has credentials, and a client must be able to discover version compatibility before
authenticating — otherwise a version mismatch presents as an authentication failure. Neither
discloses data, schema, or the existence of any database.

### Endpoints that are *not* part of this contract

The explorer's static assets are served on a **separate listener** and are **UI hosting, not
protocol**. They are excluded from conformance by an explicit list, not by accident — see
`ProtocolConformanceTests`. As of **V22** the explorer is a separate application entirely, and
this exclusion exists only for the assets the server still serves.

---

## 3 · Errors

Every error, from every endpoint, uses one envelope:

```jsonc
{
  "code": "index_required",           // stable, from the table below
  "message": "…",                     // human-readable, safe to display
  "box": "orders",             // when the error concerns one
  "field": "createdAt",               // when the error concerns one
  "remedy": "Create a range index on 'createdAt'.",
  "queryable": "/v2/dbs/app/boxes/orders/_queryable"
}
```

On a refusal while parsing or checking a text `where` predicate (§ 5.11), `field` is `"where"` and the envelope adds two optional keys (absent on every other refusal): `position` (0-based UTF-16 character offset into the `where` string where the offending token starts) and `token` (the offending token text, truncated to at most 80 characters).

**`remedy` is not optional decoration.** C1 refuses queries that cannot be answered from an
index, and a refusal that does not say what would fix it converts a design property into an
obstacle. Where a remedy exists, it is stated.

### Status mapping

| Status | Meaning |
|---|---|
| `400` | **Malformed.** The request could not be understood — bad JSON, bad parameter type |
| `401` | No credential, or a credential that does not authenticate |
| `403` | Authenticated, but the principal lacks the required role |
| `404` | The named database, stow_box or document does not exist |
| `409` | Concurrency conflict — `If-Match` did not hold |
| `412` | Precondition failed |
| `422` | **Well-formed and refused.** The request was understood and cannot be answered |
| `502` | A cluster handover stopped half-way (`handover_incomplete`) |
| `503` | Not ready; or, in a cluster, not the primary (`not_primary`) |

**`422` is distinct from `400` and the distinction is load-bearing.** A refused query is not a
malformed one: the client sent exactly what it meant, and the server understood it. Collapsing
them tells a developer to check their syntax when the answer is "declare an index".

### Error codes

<!-- BEGIN ERROR CODES -->

| Code | Status | Meaning |
|---|---|---|
| `malformed_json` | 400 | The body is not valid JSON |
| `invalid_parameter` | 400 | A parameter is present but not usable |
| `unauthenticated` | 401 | Absent or unrecognised credential |
| `forbidden` | 403 | Authenticated; role insufficient for the operation |
| `not_found` | 404 | Named database, stow_box or document does not exist |
| `conflict` | 409 | `If-Match` did not match the current revision. **Only that** |
| `already_exists` | 409 | A create names something that exists: a database, a stow_box or an index (by name), or a document (an insert, `POST …/documents` or a `_batch` `insert`, by id; `PUT` replaces). **`message` names it** |
| `duplicate_value` | 409 | A unique index already holds the value for another document, on a write or on declaring the index. **`message` names the index and its fields**; a write does not name the document holding the value |
| `duplicate_operation` | 409 | A batch carries more than one write for the same id. **`message` names the id** |
| `name_reserved` | 422 | A name begins with `_` (the protocol's path segments) or `-` (StowDB's own storage) (§ 1) |
| `unsupported_protocol_version` | 422 | The client requires a protocol version this server does not serve |
| `index_required` | 422 | No index answers the requested shape. **`remedy` names the index that would** |
| `wrong_direction` | 422 | Sort direction does not match declared index direction (V33.1) |
| `broad_aggregate` | 422 | Aggregate matches too many rows to answer in < 50ms (V32) |
| `slot_pool_exhausted` | 422 | stow_box type pool is exhausted (V33.2) |
| `shape_refused` | 422 | The shape itself is refused — `not`, a correlated-array query without an index rooted at the array, an index path that reaches into an array without `[]`, or an array inside an array (§ 5 *Index paths*) |
| `mixed_types` | 422 | Index field type could not be inferred because stored values disagree |
| `payload_too_large` | 422 | Document or batch exceeds a stated cap |
| `array_too_large` | 422 | An indexed array exceeds the ordinal column's addressable range. **Unreachable for any document within the size cap** |
| `precondition_failed` | 412 | `If-None-Match` or another precondition did not hold |
| `stale_read` | 422 | In a cluster, the node is further behind its primary than the read's bound (`Stow-Max-Lag`, or the cluster's when `Stow-Read-From: any`), or cannot tell how far. **Refused rather than silently stale.** Carries `lag` (milliseconds, when known) and `primary` (§ 7) |
| `format_version` | 422 | Stored format version is not one this server reads |
| `sort_probe_limit` | 400 | Sort-driven probe exceeded maxSortProbes per page |
| `write_queue_full` | 503 | Write gate queue is full; client should back off and retry |
| `storage_failed` | 503 | A write or WAL sync failed; the database refuses writes until the server restarts. Reads go on. **`message` says what to check** |
| `ignore_case_type` | 422 | `ignoreCase` was set on a non-string field |
| `ignore_case_conflict` | 422 | `ignoreCase` and `collation` in the same request disagree |
| `not_supported` | 422 | A feature this server does not provide yet; the message names the alternative |
| `collation_not_supported` | 422 | Collation is not `BINARY` or `FOLD_INVARIANT` (no UNICODE_CI) |
| `collation_mismatch` | 422 | A second index on the same path requested a different fold mode |
| `unique_value_required` | 422 | A document has no value, or `null`, or `[]`, for a field of a unique index. **`field` names it** |
| `not_ready` | 503 | Engine not open, or a background service outside tolerance |
| `not_primary` | 503 | This node does not take the request: it is not the cluster's primary, or it is behind the epoch the request has seen. **`primary` and `epoch` name the one to use, when known** (§ 7) |
| `primary_available` | 409 | A takeover refused: the primary, or a higher-priority node, is available |
| `successor_unreachable` | 409 | A goodbye found no standby that answers as caught up; this node stays primary |
| `successor_behind` | 409 | A goodbye timed out before the successor caught up; this node stays primary |
| `handover_incomplete` | 502 | This node stood down and the successor did not promote; the clients' next walk elects it |
| `quarantine_not_configured` | 409 | A rejoin needs a quarantine root to keep this node's divergent writes, or `discardDivergent` |
| `backup_not_configured` | 422 | No backup root is configured. **`remedy` names the setting** (`backup.root`) |
| `backup_in_progress` | 409 | A backup, verify, purge or restore holds the backup root. **`message` names when this server's backup started**, or says another process holds the root |
| `backup_damaged` | 422 | The set's manifest, or a database's backup in it, is damaged; the restore is refused |
| `internal_error` | 500 | Unexpected fault. **Carries no detail** — the detail is logged, never returned |

<!-- END ERROR CODES -->

**Codes are stable and are never reused or renumbered.** A code that becomes obsolete is
retired and its row kept, because a client somewhere still branches on it.

**No error body ever contains a token, a credential, or a raw internal exception.** Asserted by
test, not by review.

---

## 4 · `/v2/_capabilities`

```jsonc
{
  "protocol": "v2",                   // the path segment this server serves
  "storageFormat": 1,                 // on-disk format version
  "server": "2.0.0",
  "durability": {
    "mode": "buffered",
    "syncIntervalMs": null
  },
  "query": {
    "maxSortProbes": 10000,
    "maxPredicateDepth": 8,
    "maxPredicateFanout": 32,
    "maxPredicateLeaves": 64,
    "countBound": 10000,              // _count stops here and answers "gte" (§ 5.14)
    "shapeSample": 1000,              // the newest documents _shape reads
    "whereText": true,                // _query, _count, _explain and _aggregate accept text 'where' (§ 5.11)
    "maxPageBytes": 10485760          // a page stops before the document that would take its document bytes past this (§ 5.11)
  },
  "unsupportedFeatures": [
    "ttl",
    "change_feed",
    "replication"
  ],
  "aggregates": {                     // § 5.13
    "operations": ["groupBy", "distinct", "min", "max"],
    "maxGroups": 1000,                // groups or distinct values one aggregate may return
    "maxEntries": 250000              // index entries one groupBy may read
  },
  "cluster": {                        // only on a cluster node, which drops "replication" from unsupportedFeatures (§ 7)
    "role": "standby",                // primary, standby, syncing or fenced
    "epoch": 4,
    "willingAfterSeconds": 7          // W: a client's health timeout must not exceed it
  }
}
```

**Why it is unauthenticated and first:** a client that cannot speak this server's protocol
should learn that in one round trip, not by sending a real request and interpreting a failure.
A version mismatch that surfaces as `404` or `401` costs an afternoon; `unsupported_protocol_version`
costs a second.

`storageFormat` is separate from `protocol` on purpose — a server can gain endpoints without
changing its on-disk format, and can change format without changing the wire.

---

## 5 · Invariants that span endpoints

Recorded here because they are properties of the protocol rather than of any one endpoint, and
because a rule stated only inside one endpoint's section gets violated by the next one added.

1. **`asOf` is removed** *(V37, 2026-08-17)*. It was specified as a snapshot number and built as
   the last row's sequence over a non-transactional generator — unused by any consumer and wrong
   where it was used. No read returns it. `hasDrift` goes with it: it reported movement past an
   `asOf` that no longer exists.
2. **`ETag` is the document revision**, and it is now the *only* comparison identity on the wire.
   It is per-document. CAS compares `If-Match` against the revision — this never used `asOf` and is
   unaffected by its removal.
3. **Paging tokens are opaque and versioned**, keyed on the **document id**: `WHERE id > @after
   ORDER BY id`. A client must not parse one. Ids are unique and immutable, so a resumed page cannot
   skip or duplicate a row. Every id is a UUIDv7, so id order is creation order.
4. **`failures` is always present** in a partial-result envelope, empty when there are none
   (V11). A client must never have to distinguish "absent" from "empty".
5. **No endpoint degrades to a scan** (C1). A query that cannot be answered from an index is
   refused with a remedy; it is never answered slowly.
6. **`null` is a value; an absent field is not** (V24). `{"status": null}` is indexed and
   matches `exists`; `{}` is not and does not. **`null` never means "remove"** — removal is
   `PATCH` with `remove`, and this differs deliberately from RFC 7386 JSON Merge Patch.
   **Arrays (V40):** `{"tags": []}` is present for `tags exists`; only a document without
   `tags` is absent. **A declared array field is never `null` and holds no `null` element** (V54):
   either is refused at write with `400 invalid_parameter` naming the field. For a path into
   elements, `items[].sku exists` is true only when at least one element has `sku` — so `items: []`
   and `items: [{}]` are absent. The markers that record presence never match a value: `contains`
   and array `eq` are unaffected.
   **`PATCH` grammar.** The body is an object with one or more of
   `set` (an object of top-level field names), `remove` (an array of top-level field names),
   `addToSet` and `removeFromSet` (each an object mapping a top-level field name to a **non-empty
   array** of elements). **A field name may appear in at most one of the four, except that
   `removeFromSet` and `addToSet` may name the same field: removal is applied first, then addition, so
   one element can be replaced atomically; an element named in both lists is refused.** Anything else is
   `400 invalid_parameter` naming the key — `{"inc":…}`, `push`, `pull`, `pullAll`, a misspelt `sett`
   or `addToset`, `remove` given a string, `addToSet` given a scalar where the element list belongs, a
   dotted name such as `address.city` (set the whole parent object instead), `{}`, or one name in two
   operators other than that pair. A refused `PATCH` writes nothing and does not change the revision.

   **Arrays are written as sets (V45)**, matching how they are read (V40). `addToSet` adds each element
   that is not already present, creating the array if the field is absent. `removeFromSet` removes
   **every** instance of each element and **leaves `[]`, never absence** — making a field absent is
   `remove`. Adding a present element or removing an absent one is a no-op, and **a `PATCH` that
   changes nothing writes nothing and does not change the revision**, so a retried request is safe on
   both the document and its `ETag`. Element equality is the equality `contains` uses. **A present
   field that is not an array is refused** naming the field, an explicit `null` included. An element
   is a string, number or boolean: a `null` element is `400 invalid_parameter`, and **object or array
   elements are refused** with `422 shape_refused` and the remedy *"Set the whole array."* until
   element equality for objects is decided. **Without `If-Match`, a `PATCH` is applied to the revision
   the server read**: if another write lands first, the server reads again and re-applies the `PATCH`,
   so two concurrent `PATCH`es to different fields both land.
7. **A stow_box is addressed within a database, and only within it.** A stow_box
   belonging to another database is **`404 not_found`**, never `403` — a `403` would confirm
   its existence to a caller holding no grant that would let them learn it. This is the rule that
   makes the database boundary real rather than a listing convention.
8. **A database is a declared record, not an inference.** It exists because it was created, not
   because a stow_box mentions it, so a database with no stow_boxes is still a database.
   `isInternal` is a stored fact and not a spelling rule — both listing endpoints report it, and
   they report the same shape.
9. **A grant names a database that exists.** `POST /v2/_grants` refuses an unknown database with
   `400 invalid_parameter` rather than storing a grant that could never take effect. Dropping a
   database **removes the grants that named it** and reports how many and whose: a database name
   is reusable, and a retained grant silently reattaching to a later database of the same name
   would be a privilege escalation with nothing to observe.
10. **`Idempotency-Key` write deduplication is process-scoped with sliding LRU eviction** (V6).
    Writing with an `Idempotency-Key` header caches the resulting status code, body, and ETag per `(principal, database, idempotencyKey)`.
    Repeated requests return the cached response with zero re-execution. The cache resides in memory and purges records on server restart or under bounded LRU capacity pressure.
11. **Query composition and sort.** See § 5.11 *Query Grammar* below for the complete, authoritative grammar specification.
    - Predicates can be composed into recursive trees using `where`, `all` (AND), and `any` (OR), subject to caps: depth $\le 8$, fan-out $\le 32$, and total leaf count $\le 64$ checked during parse. An object cannot combine `where`, `all`, and `any`.
    - **Sort wire spellings**: The `sort` property in query payloads accepts:
      - Field name string: `"sort": "createdAt"`
      - Map of field to direction: `"sort": { "createdAt": "desc" }`
      - Explicit field/direction object: `"sort": { "field": "createdAt", "direction": "desc" }`
      - Array of sort specifications: `"sort": [ "createdAt" ]` or `"sort": [ { "field": "createdAt", "direction": "desc" } ]`
    - Combining `sort` with filter predicates resolves via:
      1. **Covering compound scan**: If a compound index prefix covers equality filter fields and its next component matches `sort.field` with compatible direction, the query executes as a single bounded scan.
      2. **Sort-driven probe**: If the filter tree is id-ordered (`eq`, `in`, `contains`), execution walks the sort index and evaluates filter point-membership per document up to `maxSortProbes` (default 10,000). If exceeded within a page, returns `400 sort_probe_limit`.
         - *Note*: `maxSortProbes` is **per page, not per query**. Selectivity may vary across pages, and total work across deep paging is governed by rate limits, not this cap.
      3. **Refusal**: Combining `sort` with a `range` or `prefix` filter on a different field without a covering compound index returns `422 index_required`. If sort direction does not match the index direction, returns `422 wrong_direction`.

### Database and stow_box shapes

```jsonc
// GET /v2/dbs  ·  GET /v2/_dbs   — identical shapes, one an alias of the other
{ "databases": [ { "name": "ecommerce", "isInternal": false } ] }

// GET /v2/dbs/{db}/boxes
{ "boxes": [ { "name": "orders", "database": "ecommerce" } ] }

// DELETE /v2/dbs/{db}
{ "dropped": "ecommerce", "grantsRevoked": 2, "principals": ["stow_ab…", "stow_cd…"] }

// GET /v2/_whoami
{ "id": "…", "kind": "user",
  "grants": { "ecommerce": "writer" },
  "danglingGrants": [] }        // grants naming a database that no longer exists
```

`isInternal` is **stored on the database record**, not derived from the name. The reserved-name
rule (§ 1) still refuses a leading `_` or `-`, but that is a naming policy; internal-ness is a fact, and
a database with an ordinary-looking name may carry it.

**stow_box names are unique within a database, not across the instance.** Two databases may
each hold an `orders`. A stow_box's *code* is unique within its database and never reused there:
a stow_box dropped and created again under the same name gets a new code. Two databases may
hold stow_boxes with the same code.

### Index shapes, and why physical layout is not one of them

Two endpoints describe indexes and they answer **different questions**. Conflating them is what
broke the Explorer: `_queryable` was returning the definition shape, whose fields are objects,
into a client expecting names.

```jsonc
// GET /v2/dbs/{db}/boxes/{box}/indexes        — the DEFINITION
// Also the body of GET …/indexes/{name} and 201 Created from POST …/indexes.
{ "indexes": [ {
    "name":      "by_status",
    "kind":      "Equality",       // Equality | Unique | Multikey | …
    "state":     "Ready",          // Ready | Building | Failed
    "direction": "Ascending",      // whole-index: every field in one direction (V33.1)
    "unique":    false,
    "fields": [ {                  // OBJECTS — order is the compound order
      "position":     1,
      "path":         "status",
      "declaredType": "string",
      "collation":    "BINARY",
      "ignoreCase":   false,
      "isArray":      false
    } ]
} ] }

// GET /v2/dbs/{db}/boxes/{box}/_queryable     — the CAPABILITY (V7)
// What this stow_box can answer, not how it is stored.
{ "database": "ecommerce", "box": "orders",
  "fields":  [ { "path": "status", "type": "string", "isArray": false,
                 "ignoreCase": false, "collation": "BINARY",
                 "supportedOperators": ["eq", "in"],
                 "supportedAggregates": ["groupBy", "distinct", "min", "max"] } ],   // § 5.13, no filter needed
  "indexes": [ { "name": "by_status", "kind": "equality", "direction": "Ascending",
                 "isUnique": false, "ignoreCase": false,
                 "fields": ["status"],                       // NAMES — a capability summary
                 "aggregatePrefixes": [ { "field": "status", "equalityOn": [] } ] } ]
}
```

**Physical layout is never published in a definition.** How an index is stored (its internal id,
its key range) is not a client's concern and is not promised to stay the same, so a client that
cached it would be silently wrong later. Storage detail is an operator concern and belongs in
`_explain` or an admin diagnostic view — never in a definition a client is invited to cache.
`ProtocolShapeConformanceTests` asserts that no `slot` field reaches the wire.

### Case-insensitive indexes (`ignoreCase`)

`POST …/indexes` accepts `"ignoreCase": true` on the index (applies to every string field) or
on a field. After that, `{ "where": { "email": "ABC@X.com" } }` matches `abc@x.com` because
**equality follows the index**. There is no per-query `ignoreCase` / `ieq`.

Implementation is **invariant fold** (`ToLowerInvariant`) of the value before it is encoded into
the index key, plus the same fold on query values. Catalog token `FOLD_INVARIANT` vs default
`BINARY`. Document bodies are not rewritten.

`_capabilities` publishes:

| Field | Value |
|---|---|
| `ignoreCaseRecommendedMaxChars` | `80` — convention: identifier-like strings (email, SKU, username) |
| `ignoreCaseSlotMaxBytes` | `255` — an indexed string is compared on its first 255 UTF-8 bytes |
| `ignoreCaseImplementation` | `fold_invariant` — not Unicode collation |

Values longer than 80 characters are still indexed. `UNICODE_CI` and culture tags are refused
(`collation_not_supported`). Unique CI treats `Abc@x.com` and `abc@x.com` as one identity.

This is also a layering rule (V35.3). `IndexInfo`/`IndexFieldInfo` are **engine** records behind
`IStowEngine`; they are mapped to `IndexWire`/`IndexFieldWire` in `Stow.Server/Protocol` before
they reach a response body. Serialising an engine record directly would make every engine-side
field addition a silent protocol change.

**Enum casing is PascalCase on responses** (`Ready`, `Equality`, `Ascending`) while requests accept
lowercase (`"kind": "equality"`, `"direction": "asc"`). That asymmetry is **known and deliberate
for now** — normalising it is a protocol change with its own decision, not a side effect of a bug
fix. `ProtocolShapeConformanceTests` pins the current casing so the change cannot happen by
accident.

### Unique indexes require a value — V48

A unique index — single-field or compound — refuses **duplicate real values** (`409 duplicate_value`)
and **requires a real value for every field of the index**. A document whose value for such a
field is missing, an explicit `null`, or `[]` for an array is refused at write time with
`422 unique_value_required`, `field` naming it; declaring a unique index over a stow_box that
holds such a document is refused, naming the document. Deleting the document, or changing the value,
frees the key.

Single-field and compound unique indexes follow the same rule: a compound is unique on the whole
tuple of real values. There are no partial indexes.

### Index paths — objects, arrays, and arrays of objects

An index field's `path` names where the value lives in the document.

| Path | Meaning | `isArray` |
|---|---|---|
| `status` | a top-level field | `false` |
| `address.city` | `.` walks into an **object** | `false` |
| `tags` | an array of values — one index entry per element | `true` |
| `meta.tags` | an array inside an object | `true` |
| `items[].sku` | `[]` marks the array; `sku` is read from **each element** | `true` |
| `items[].product.sku` | the part after `[]` is itself a dotted path inside each element | `true` |
| `order.items[].sku` | an array below an object | `true` |

Rules:

- **`.` only walks objects.** To reach into the elements of an array, put `[]` after the array.
  `items.sku` means "the field `sku` of the object `items`" — it does **not** fan out over an array.
- **At most one `[]` per path, and nothing after it may be another array** (V19). `items[].tags[]`
  is refused at declaration; `items[].variants.sku` where `variants` is an array is refused at the
  write.
- **`[]` requires `"isArray": true`.** Query the field with the same path:
  `{"where":{"field":"items[].sku","operator":"contains","value":"S1"}}`.
- An element that does not have the sub-path contributes nothing (absent within that element).

**When a document does not fit the path.** Declarations carry no schema, so `items.sku` is a valid
declaration: it works for `{"items":{"sku":"S1"}}`. Only a document can reveal that `items` is an
array. When it does, the **write is refused** — or, if the stow_box already holds such a
document, the **declaration** is refused, because declaring an index checks existing documents.
The refusal names where the array is and the path that works:

```jsonc
// index {"path":"items.sku"}   document {"items":[{"sku":"S1"}]}
422 { "code": "shape_refused", "field": "items.sku",
      "message": "Field path 'items.sku' reaches into 'items', which is an array in this document.",
      "remedy":  "Declare the index path as 'items[].sku' with \"isArray\": true." }

// index {"path":"items","isArray":true,"type":"string"}   document {"items":[{"sku":"S1"}]}
400 { "code": "invalid_parameter", "field": "items",
      "remedy": "The elements of 'items' are objects. Index a field inside them, for example 'items[].sku' with \"isArray\": true." }

// index {"path":"tags","type":"string"}   document {"tags":["a","b"]}
400 { "code": "invalid_parameter", "field": "tags",
      "remedy": "'tags' is an array in this document. Declare the index with \"isArray\": true." }
```

A document is never stored with an index entry that misdescribes it: recording a non-array path
that runs through an array as **absent** would make `eq` miss the document and `exists false`
return it.

---

### 5.11 Query Grammar

Queries against StowDB stow_boxes execute across `POST /v2/dbs/{db}/boxes/{box}/_query`, `_count`, and `_explain`. The query body is validated strictly at the HTTP boundary by an authoritative typed parser (`QueryParser`). Unknown keys, unrecognized operators, invalid types, or unsupported grammar shapes are refused immediately with actionable remedies.

#### Top-level keys per endpoint

| Key | Type | `_query` | `_count` | `_explain` | `_aggregate` | Notes |
|---|---|---|---|---|---|---|
| `where` | object / string | Optional | Optional | Optional | Optional | Single predicate, boolean tree, or text predicate (body only; never in a URL, V23) |
| `sort` | string / object / array | Optional | **Refused** (`400`) | Optional | **Refused** (`400`) | 5 wire spellings, single field |
| `take` | integer | Optional | **Refused** (`400`) | Optional | **Refused** (`400`) | Default 50, range 1..1000. $>1000$ refused |
| `after` | string | Optional | **Refused** (`400`) | Optional | **Refused** (`400`) | Paging cursor or raw ID. Incompatible with `?page=` |
| `select` | array of strings | Optional | **Refused** (`400`) | Optional | **Refused** (`400`) | Field projection paths |
| `ids` | array of strings/numbers | Optional | **Refused** (`400`) | Optional | **Refused** (`400`) | Point lookup; mutually exclusive with `where` |
| `explain` | object | **Refused** (`400`) | **Refused** (`400`) | Optional | **Refused** (`400`) | Execution plan options |
| `groupBy` / `distinct` / `min` / `max` | string (field path) | **Refused** (`400`) | **Refused** (`400`) | **Refused** (`400`) | **Exactly one** | § 5.13 |

Any unrecognized top-level key refuses with `400 invalid_parameter` suggesting the closest valid key via Levenshtein distance. Extra keys on `_count` refuse `400 invalid_parameter`.

#### Predicate forms (`where`)

1. **Shorthand equality**:
   ```json
   { "status": "paid" }
   ```
2. **Multi-field shorthand (evaluated as AND)**:
   ```json
   { "status": "paid", "tier": "gold" }
   ```
3. **Operator object**:
   ```json
   { "total": { "gte": 100 } }
   ```
4. **Long form**:
   ```json
   { "field": "status", "operator": "eq", "value": "paid" }
   ```
5. **Long-form range**:
   ```json
   { "field": "total", "range": { "gte": 50, "lt": 500 } }
   ```

#### Operators and value types

| Operator | Allowed Value Types | Error on Type Mismatch | Notes |
|---|---|---|---|
| `eq` | Scalar (string, number, boolean) | `400 invalid_parameter` | `eq null` **refuses** `400 invalid_parameter` with remedy `exists` |
| `gt`, `gte`, `lt`, `lte` | String or number | `400 invalid_parameter` | Range operators; can combine one lower + one upper bound |
| `prefix` | Non-empty string | `400 invalid_parameter` | Prefix match against string fields |
| `in` | Non-empty array of scalars | `400 invalid_parameter` | Set membership |
| `contains` | Scalar (string, number, boolean) | `400 invalid_parameter` | Array element containment on array index |
| `exists` | Boolean (`true` or `false`) | `400 invalid_parameter` | Existence of indexed field |

#### Unsupported operators & closed-set refusals

- **Recognized unsupported operators**: `not`, `ne`, `nin`, `regex`, and `$`-prefixed operator keys are refused with `422 shape_refused` and an actionable remedy (e.g. `Use 'exists false' to find documents missing a field`).
- **Unknown operators**: Refused with `400 invalid_parameter` and *did you mean* suggestion.

#### Recursive boolean composition (`all`, `any`, `and`, `or`)

Predicates can be composed arbitrarily using `all` (conjunction) and `any` (disjunction), as well as the synonyms `and` and `or`:

```json
{
  "where": {
    "all": [
      { "status": "paid" },
      { "any": [ { "tier": "gold" }, { "total": { "gte": 1000 } } ] }
    ]
  }
}
```

- **Synonyms**: `and` is normalized to `all`; `or` is normalized to `any`.
- **No mixing**: Mixing `all` with `and`, or `any` with `or`, or mixing composition keys with sibling field predicates in the same object is refused with `400 invalid_parameter`.
- **Composition Caps**:
  - `depth <= 8`: Nesting levels cannot exceed 8.
  - `fanout <= 32`: An `all`/`any` array cannot exceed 32 branches.
  - `leaves <= 64`: Total leaf predicates cannot exceed 64.

#### The text form of `where` (V79)

In `_query`, `_count`, `_explain`, and `_aggregate`, `where` may be a **string** parsed into the exact same filter tree as the JSON forms above. The text form is a spelling of body `where`; it appears in no URL (V23).

```
where     := expr End
expr      := term ( 'and' term )*  |  term ( 'or' term )*
term      := '(' expr ')'  |  predicate
predicate := field op value
           | field 'in' '[' value ( ',' value )* ']'
           | field 'exists' ( 'true' | 'false' )
op        := 'eq' | 'gt' | 'gte' | 'lt' | 'lte' | 'prefix' | 'contains'
value     := Numeral | 'true' | 'false' | Quoted | Word
```

Each text predicate has a canonical JSON twin producing the identical parsed tree:

```text
{ "status": "paid" }                                   status eq paid
{ "status": "paid", "tier": "gold" }                   status eq paid and tier eq gold
{ "total": { "gte": 100 } }                            total gte 100
{ "total": { "gte": 50, "lt": 500 } }                  total gte 50 and total lt 500
{ "status": { "in": ["paid", "shipped"] } }            status in [paid, shipped]
{ "email": { "exists": false } }                       email exists false
{ "tags[]": { "contains": "urgent" } }                 tags[] contains urgent
{ "all": [ {"status":"paid"},
           { "any": [ {"tier":"gold"}, {"total":{"gte":1000}} ] } ] }
                                                       status eq paid and (tier eq gold or total gte 1000)
```

- **Values by spelling:** A bare RFC 8259 JSON numeral (`-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?`) is a number (so leading-zero codes such as `00123` and UUIDv7 hex strings stay strings); unquoted `true`/`false` is a boolean; a double-quoted JSON string (`"…"`, supporting standard JSON escapes) is a string; any other bare word — characters with no whitespace and none of `( ) [ ] , "` (with adjacent `[]` preserved inside array field paths such as `tags[]` and `order.items[].sku`) — that is not a keyword is a string. Quote text that contains spaces, delimiters, or keywords (`"and"`, `"true"`), or digits meant as a string (`"42"`). There is no `null` literal: write `field exists false` to match absent fields.
- **Keywords vs field paths:** Keywords (`and`, `or`, `in`, `exists`, `prefix`, `contains`, `eq`, `gt`, `gte`, `lt`, `lte`, `true`, `false`) match regardless of case; field paths match `_queryable` case-sensitively. Unsupported operators (`not`, `ne`, `nin`, `regex`, `$…`) refuse `422 shape_refused`.
- **Connectives & fold:** Mixing `and` and `or` at one level without parentheses refuses `400 invalid_parameter` (*add parentheses*). Within one `and` group, one lower (`gt`/`gte`) and one upper (`lt`/`lte`) bound on the same field fold into a single range leaf (`total gte 50 and total lt 500`); duplicate same-side or third bounds refuse as in JSON. The depth (`<= 8`), fanout (`<= 32`), and leaf (`<= 64`) caps apply unchanged.
- **Positions & safety:** Syntax and shape refusals carry `field: "where"`, `position` (0-based UTF-16 offset into `where`), and `token` (truncated to 80 characters). Application code should build queries from JSON objects or the typed .NET client rather than concatenating untrusted user input into text `where` (or quote and JSON-escape every interpolated string).

#### Sort specifications

The `sort` property accepts exactly 1 field in any of 5 wire spellings:
1. String: `"sort": "createdAt"`
2. Dictionary: `"sort": { "createdAt": "desc" }`
3. Spec object: `"sort": { "field": "createdAt", "direction": "desc" }`
4. Array of string: `"sort": [ "createdAt" ]`
5. Array of spec object: `"sort": [ { "field": "createdAt", "direction": "desc" } ]`

Direction must be `"asc"` or `"desc"` (default is `"asc"`).

#### Pagination & Caps

- `take`: Integer between 1 and 1,000 (default 50). Values $> 1,000$ refuse `400 invalid_parameter` with remedy: `"Reduce 'take' to at most 1000. Use cursor-based paging with 'after' to fetch subsequent pages."`. Values $\le 0$ refuse `400 invalid_parameter`.
- `after`: Opaque token or raw document ID. Combining body `after` with URL `?page=` refuses `400 invalid_parameter`.

#### A page

A page holds at most `take` documents, and it stops before the document that would take the bytes of its `document`
values past the server's `maxPageBytes` (`_capabilities`, 10 MiB by default). So:

- **A page may hold fewer than `take` documents while more match.** Only an absent continuation ends a result;
  a short page does not.
- **A page is never empty while a document matches.** A document larger than `maxPageBytes` is returned alone.
- **Paging loses and repeats nothing.** The continuation is the position of the last document returned, in id order
  and under a sort.
- **A continuation is returned only when another matching document follows.** A full page that ends the result has
  none.
- **Each `document` is the stored document,** byte for byte, or its projection under `select`.

The `_query` reply:

```json
{
  "items": [ { "id": "0192…a1", "revision": 4, "document": { "id": "0192…a1", "status": "paid" } } ],
  "hasMore": true,
  "continuationToken": "eyJsYXN0SWQiOi…",
  "next": "eyJsYXN0SWQiOi…"
}
```

| Field | Value |
|---|---|
| `items` | the page, in the query's order; each item has `id`, `revision` (a number) and `document` |
| `hasMore` | `true` exactly when a continuation is returned |
| `continuationToken`, `next` | the same opaque token, to send as `after`; both `null` when no document follows |

### 5.12 `_batch` semantics

`POST /v2/dbs/{db}/boxes/{box}/documents/_batch` takes up to four arrays — `get`, `save`,
`insert`, `delete` — and returns a per-operation result for each, under the same names.

`save` writes each document whether or not its id exists. `insert` writes each document only if its
id does not exist; one that exists fails with `already_exists` in its own result and is not overwritten.
A document with no `id` is given a new UUIDv7, as on a single write.

**A batch is not a transaction.** StowDB guarantees per-document atomicity and nothing wider
(D10). Some operations in a batch may succeed while others fail, and that is the defined outcome,
not an error condition: the response carries an independent result for every operation, and a
caller must read them. There is no rollback of a batch, and no ordering guarantee that would make
one meaningful.

**Order.**

1. `get` operations are evaluated **first**, against the state *before* any of the batch's writes.
   A batch cannot read its own writes.
2. `save` operations.
3. `insert` operations.
4. `delete` operations.

Within a kind there is **no ordering guarantee** — operations are issued concurrently. This is why
the next rule exists.

**Duplicate ids are refused.** A batch carrying more than one *write* (`save`, `insert` or `delete`) for the
same id is refused whole with `409 duplicate_operation`, naming the id, **before any operation is
applied**. Reading the same id twice under `get` is permitted — it is order-independent.

**Caps.** At most **1 000** operations per batch, counted across all four arrays; beyond that the
request refuses `422 payload_too_large` without applying anything.

**Results.** Each result carries the operation's `id`. A write that succeeded has `success: true`,
its `revision`, and an `outcome` as a single write reports it: `created` or `updated` for `save`
and `insert`, `deleted` for `delete`. A write that failed has `success: false`, an `errorCode` from
§ 3 and an `errorMessage`, the same code the failure would have on a single request: a delete of a
missing document is `not_found`. A `get` reports `found: true` with `revision` and `document`, or
`found: false` with `errorCode` and `errorMessage`. Results are matched to requests by `id`.

```json
{
  "save":   [{ "id": "0192…a1", "success": true, "revision": 4, "outcome": "updated" }],
  "insert": [{ "id": "0192…b2", "success": false, "errorCode": "already_exists", "errorMessage": "…" }],
  "delete": [{ "id": "0192…c3", "success": false, "errorCode": "not_found", "errorMessage": "…" }]
}
```

**Backpressure.** When the write gate is saturated an individual operation fails with
`write_queue_full` in its own result; the rest of the batch still reports its own outcomes. A batch
is not rejected as a whole for load.

**Throughput.** Operations within a batch are issued concurrently, so a batch is the fastest write
path the server offers. Issuing the same documents as sequential single-document requests is
substantially slower and is not equivalent.

### 5.13 Aggregates — `_aggregate`

`POST /v2/dbs/{db}/boxes/{box}/_aggregate` answers one aggregate of one field over the documents
`where` selects. **Exact, or refused by name: never approximate, sampled or partial.** Computed when the request
runs; nothing is maintained (V43).

```jsonc
{ "where": { "site": 1 }, "groupBy": "status" }
// 200 { "aggregate": "groupBy", "field": "status",
//       "groups": [ { "key": null, "count": 3 }, { "key": "paid", "count": 120 } ] }

{ "distinct": "country" }        // 200 { "aggregate": "distinct", "field": "country", "values": ["DE", "SE"] }
{ "min": "total" }               // 200 { "aggregate": "min", "field": "total", "value": 4.5 }
{ "max": "total" }               // 200 { "aggregate": "max", "field": "total", "value": null }   (no value)
```

**Body.** `where` is § 5.11's grammar, unchanged, and optional. **Exactly one** of `groupBy`, `distinct`, `min`, `max`,
naming a field path. Anything else (`sort`, `take`, `after`, `select`, `ids`, `explain`, two operations, none, a
non-string path) is `400 invalid_parameter`, `field` naming the key.

**Meaning.**

| | |
|---|---|
| `groupBy f` | one group per value of `f`, counting the documents that hold it; the documents with **no value** (missing, `null`, or `[]` for an array) are one group with key `null` |
| `distinct f` | the keys of `groupBy f`, `null` included under the same rule |
| `min f` / `max f` | the least / greatest value of `f`; `null` when no selected document has one |

- **An array counts each distinct element once**: `tags: ["a","b","a"]` is counted once in `a` and once in `b`.
- **Keys are indexed values**: an `ignoreCase` field groups `"Paid"` and `"paid"` as `"paid"`; strings are compared on
  their first 255 UTF-8 bytes; `20` and `20.0` are one key.
- **Order**: ascending — strings by UTF-8 bytes, numbers numerically, `false` before `true`, timestamps by instant —
  with `null` first.
- **Values on the wire**: strings, numbers in their shortest exact form (`1500`, not `1500.00`), booleans,
  timestamps as ISO 8601 UTC (`2026-01-02T03:04:05.0000000Z`), guids as 32 lowercase hex.

**What can be aggregated.** One index serves both the filter and the field: `f` sits in an index after **exactly** the
fields the `where` fixes with equality, and no array field comes after it in that index. `where` may also restrict `f`
itself (`eq`, `in`, ranges, `prefix`, `exists`), except that an **array** `f` takes only `exists`: filtering on its
elements selects documents whose other elements are grouped too. `_queryable` publishes the rule:
`supportedAggregates` on a field that needs no filter, `aggregatePrefixes` on each index.

| Refused | Code | `remedy` |
|---|---|---|
| `f`, or a filtered field, is in no index | `422 index_required` | the index to declare |
| no single index serves the filter and `f` | `422 index_required` | the compound to declare, e.g. `(site, status)` |
| more than `maxGroups` groups, or more than `maxEntries` index entries read | `422 broad_aggregate` | the filter or index that narrows it |

The limits are published at `_capabilities.aggregates` and set in the server's options.

### 5.14 Declarations and answers (spec 011)

**An index declaration is one spelling** (`POST …/indexes`). Anything else is refused `400 invalid_parameter`,
naming the key or value and the closest valid one. `null` on an optional key means absent.

| Key | Where | Value |
|---|---|---|
| `name` | top | required string |
| `kind` | top | `equality`, `range`, `unique`, `compound`, `multikey` (any case); missing is `equality` |
| `direction` | top | `asc` or `desc` (`ascending`, `descending` as responses write them); missing is `asc` |
| `unique` | top | boolean |
| `ignoreCase` | top, field | boolean |
| `fields` | top | required, a non-empty array of **objects** |
| `path` | field | required string |
| `type` | field | `string`, `number`, `boolean`, `timestamp`, `guid`; missing is `string`. No aliases |
| `isArray` | field | boolean: an array is declared here, never as a type |
| `collation` | field | `BINARY` or `FOLD_INVARIANT` |

**A count states its relation** (V25). `_count` answers `{"count": n, "relation": "eq"}` when counting finished,
and `{"count": B, "relation": "gte"}` when it reached `countBound` *B* (`_capabilities`) and stopped reading.

**`_explain` holds the canonical `query` and the plan.** No index id (physical layout), no estimate the server cannot make; `query` echoes the parsed request in canonical JSON (`all`/`any`, shorthand, and operator objects):

```json
{ "query": { "where": { "total": { "gte": 3, "lt": 9 } }, "take": 50 },
  "index": "by_total", "strategy": "Range", "covered": false,
  "plan": "…", "keyRange": { "field": "total", "gte": 3, "lt": 9 } }
```

`keyRange` gives the leading index field's bounds as the query gave them (`eq` lists points); it is absent when the
plan is not one scan over one index.

**`_shape` is observed** (V10). It reads the newest `shapeSample` documents by id and reports every path they hold:
nested objects as dotted paths, array elements as `path[]`, fields of object elements as `path[].q`. `present`
counts the sampled documents holding the path; `types` counts each JSON type seen. A declared index path adds
`indexed` and `declaredType`. Past 1 000 paths, `truncated` is `true`.

```json
{ "box": "orders", "sampleSize": 1000, "truncated": false,
  "fields": { "status": { "present": 1000, "types": { "string": 1000 }, "indexed": true, "declaredType": "string" },
              "note":   { "present": 214,  "types": { "string": 201, "null": 13 } } } }
```

**The document list pages by id.** `GET …/documents?take=n&after={id}` answers up to *n* documents and `next`, the
id to pass as `after`, **only** when another document follows. A page is bounded by `maxPageBytes` as a `_query`
page is (§ 5.11, *A page*), so it may hold fewer than *n* documents while `next` is present. Each item has `id`,
`revision` (a number) and `document`:

```json
{ "items": [ { "id": "0192…a1", "revision": 4, "document": { "id": "0192…a1", "status": "paid" } } ],
  "next": "0192…a1" }
```

### 5.15 Backup and restore (spec 005)

Physical backup is **SystemD.Crystal's backup set**, kept in the **backup root** (`backup.root`, an absolute path
outside the data directory). A server with no root answers every route below `422 backup_not_configured`; logical
`_export` and `_import` work without one. Every route needs `admin` on `*`.

**What a set guarantees.** *Each database is captured at its own moment; every write acknowledged before a database's copy began is in the set.*
A set holds every live database, `-sys-` included.

| Endpoint | Body | Answer |
|---|---|---|
| `POST /v2/_backups[?wait=true]` | `{ "label"? }` | `202` with `Location: /v2/_backups/_running`, or with `wait=true` `200` and the set when it ends |
| `GET /v2/_backups/_running` | none | `200 { started, databasesDone, databasesTotal, bytesCopied }`, or `404 not_found` |
| `DELETE /v2/_backups/_running` | none | `204`, or `404 not_found`. A cancelled or failed backup leaves no set and earlier sets untouched |
| `GET /v2/_backups` | none | `200 { sets, damaged, stale? }`, newest first |
| `GET /v2/_backups/{set}` | none | `200` one set, or `404 not_found` |
| `POST /v2/_backups/{set}/_verify` | `{ "deep"?: false }` | `200 { setId, deep, ok, databases: [{ name, ok, problem }] }` |
| `POST /v2/_backups/_purge` | `{ "keepLast": n }` | `200 { kept, deleted, enginesDeleted }`; `n` below 1 is `400 invalid_parameter` |
| `POST /v2/_backups/{set}/_restore` | `{ "database", "as" }` | `201 { name, restoredFrom }` |
| `POST /v2/dbs/{db}/_swap` | `{ "with" }` | `200 { swapped: [db, with] }` |

A set is `{ id, label, node, started, completed, databases: [{ name, bytes, files, sequence }], omitted: [{ name, reason }] }`.
Its id is the start time in UTC and random hex, so ids sort by time and never begin with `_`.

- **One at a time.** A second backup while one runs is `409 backup_in_progress`, naming when the running one started.
  Verify, purge and restore need the root's lock too, and refuse the same way. **Listing never waits:** while a backup holds the
  root it answers the last listing, marked `"stale": true`; with no earlier listing it answers `409 backup_in_progress`.
- **`?wait=true`** waits for the backup; a client that disconnects stops waiting, never the backup. If the running backup is cancelled with
  `DELETE`, a waiting request answers `409 conflict` and says so.
- **Restore is a copy.** The copy has a new name and a new identity and sits beside the live database; `-sys-` is
  refused (`422 name_reserved`), and a taken name is `409 already_exists`. It carries its own grants (V52), so who may use it is who
  could use the original when the set was taken. Rolling a database back is: restore as a copy, swap, check, drop the old one.
- **A swap** exchanges two names atomically. A request already past its lookup finishes against the database it started on;
  requests after it see the swapped names. Each database's grants move with it.
- **A damaged set** is `422 backup_damaged` on restore, and a result (`ok: false`) on verify. A set written in a format this build does not read is `422 format_version`.
---

## 6 · Quickstart (`curl`)

Leading with `_batch`:

```bash
# 1. Inspect server capabilities
curl -s http://127.0.0.1:5000/v2/_capabilities

# 2. Batch insert documents into 'orders'
curl -s -X POST http://127.0.0.1:5000/v2/dbs/default/boxes/orders/documents/_batch \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{
    "save": [
      { "id": "01913f42-4f81-7290-a396-3c582098b6c0", "customer": "Alice", "status": "pending", "total": 149.50 },
      { "id": "01913f42-4f81-7290-a396-3c582098b6c1", "customer": "Bob", "status": "shipped", "total": 89.00 }
    ]
  }'

# 3. Point read a document
curl -s http://127.0.0.1:5000/v2/dbs/default/boxes/orders/documents/01913f42-4f81-7290-a396-3c582098b6c0 \
  -H "Authorization: Bearer <token>"

# 4. Check queryable capabilities
curl -s http://127.0.0.1:5000/v2/dbs/default/boxes/orders/_queryable \
  -H "Authorization: Bearer <token>"

# 5. Query matching documents with select projection
curl -s -X POST http://127.0.0.1:5000/v2/dbs/default/boxes/orders/_query \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{
    "where": { "field": "status", "operator": "eq", "value": "pending" },
    "select": ["customer", "total"],
    "take": 10
  }'

# 5b. Same query using text `where`
curl -s -X POST http://127.0.0.1:5000/v2/dbs/default/boxes/orders/_query \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{
    "where": "status eq pending",
    "select": ["customer", "total"],
    "take": 10
  }'

# 6. Point lookup via ids with projection
curl -s -X POST http://127.0.0.1:5000/v2/dbs/default/boxes/orders/_query \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{
    "ids": ["01913f424f817290a3963c582098b6c0"],
    "select": ["customer"]
  }'
```

---

## 7 · Clusters (spec 003)

A cluster is one **primary** and its **standbys**, each a whole StowDB server with the same roster of nodes, each node
with a **priority** (1 is first). The primary takes every request; a standby keeps a copy, replicated asynchronously by
SystemD.Crystal, and takes over when the primary is lost. A server with no cluster runs alone, and nothing in this
section applies to it.

### Roles and what each node serves

| Role | Is | Serves |
|---|---|---|
| `primary` | the one node that takes requests | everything |
| `standby` | a copy that has caught up with its primary at least once | `read` and `node` endpoints |
| `syncing` | a copy still bootstrapping, or re-bootstrapping; it is never elected | `node` endpoints |
| `fenced` | a node that has stopped taking writes | `node` endpoints |

**Every node serves** the `node` endpoints: `/health/*`, `/stats`, `/v2/_capabilities`, `/v2/_whoami` and `/v2/_cluster/…`.
**A `write` endpoint is the primary's**: any other node answers `503 not_primary`, before the request runs, with the
primary's URL and the epoch when it knows them. A `read` endpoint may be served by a standby (*Reads that scale out*,
below). `/health/ready` is `200` only on the primary, so a load balancer routes only
to it. Credentials and grants replicate: a change made on the primary takes effect on every node.

### Headers

| Header | On | Is |
|---|---|---|
| `Stow-Epoch` | every response; a client's requests | the node's epoch. A request carrying an epoch above the node's is refused with `not_primary`: that node is behind |
| `Stow-Primary` | every response, when known | the primary's API URL |
| `Stow-Cluster-Auth` | `cluster` routes | `{node}:{unix seconds}:{base64 HMAC-SHA256(secret, METHOD \n path \n time \n hex SHA-256(body))}`, refused when the time is more than 30 s off, the node is not in the roster, or the MAC does not match |

### Failover: the client's walk

**Clients make failover happen; no timer ever promotes.** A client that can write carries the whole roster, by
priority. It walks when its primary refuses its connection, does not accept it within the client's health timeout
(which must not exceed `willingAfterSeconds`, W), or answers `503` with no primary to follow. A `not_primary` that
names a primary at an epoch not below the client's is followed without a walk.

The walk sends `POST /v2/_cluster/_elect` `{ "lost": "<the lost node>", "epoch": <the highest epoch seen> }` to each node
in priority order. Every answer is `200`, with a body:

| `answer` | Means | The client |
|---|---|---|
| `primary` | this node is primary at `epoch` | uses it |
| `promoted` | this node was willing and has promoted, at `epoch` | uses it |
| `follow` | this node sees a primary: `primary` | uses that, if `epoch` is not below its own |
| `unwilling` | this node cannot take over: `reason` | asks the next |

When every node is unwilling or silent, the client backs off (0.25 s, doubling, at most 2 s) and walks again until the
request's deadline, then fails naming each node's last answer. **A node promotes only when all of these hold**: it is a
standby that has caught up; it has lost the primary for W, by its replication link or by its own contact with the
primary; the primary's API does not answer it as primary; no higher-priority node is alive; and the client's epoch is
not above its own. Its new epoch is above every epoch it has heard of, and it announces itself to every node.

### Writes during a failover

**Nothing is resent.** A node that is not the primary refuses a write before it runs. A client reports each write's
fate: refused before it ran (`not_primary`, a connection never made, or no primary found by the deadline) is *not
applied*, and safe to send again; cut off after it was sent is *of unknown outcome*, to be checked by id and revision.
Its next call goes to the new primary. A read is tried once more there.

### Safety nets

- **The epoch fences a returning primary.** A node that learns of a primary at a higher epoch stands down. Of two
  primaries at one epoch, the lower priority stands down.
- **An isolated primary fences itself**: with no client request and no contact from any other node for `fenceAfter`,
  it stops taking writes, and lifts the fence when contact returns, unless another node has been primary since.
- **A node that stands down keeps what it wrote alone.** Before it follows the new primary it takes a backup set of its
  store into its quarantine root, with SystemD.Crystal's report of what no standby acknowledged, by stow_box. Its
  writes are never merged; `GET /v2/_cluster/quarantine` lists the sets.
- **No automatic failback.** A returning higher-priority node stays a standby until a `goodbye` hands back.

### Reads that scale out (spec 004)

**A read from a node that is not the primary may miss writes the primary has already acknowledged, up to the lag it
reports. A caller that cannot accept that reads from the primary, which is the default.**

A `read` endpoint (the catalogue's `Class`) may be answered by a standby or a read-only node (priority 0), which hold
every replicated database within the replication lag. A `write` endpoint is the primary's alone, and a `node` endpoint
is served by every node.

| Header | On | Is |
|---|---|---|
| `Stow-Read-From` | a read | `primary`: only the primary answers (any other node refuses with `not_primary`). `any`: the node that receives it may answer, within the bound. Without it, a read sent to a node that is not the primary is answered there: the caller chose that node |
| `Stow-Max-Lag` | a read | the staleness the read accepts: milliseconds, or `500ms`, `2s`. Without it, an `any` read takes the cluster's bound, and a read with neither header is not bounded |
| `Stow-Lag` | every answer to a `read` or `write` endpoint | the answering node's lag for the database read, in milliseconds (`0` on the primary), or `unknown` |
| `Stow-Node` | the same | the answering node's name |
| `Stow-Read-Map` | every response | the read map's version; a client that has an older one fetches `GET /v2/_cluster/_read-map` |

- **A node past the bound refuses with `422 stale_read`**, with its `lag` and the `primary`; a client tries another node,
  and finally the primary. A node that is syncing or fenced serves no reads (`503 not_primary`).
- **A node's lag errs high.** It is `0` while it is connected to its primary and has applied all it was sent; otherwise
  the age of its last reply from the primary, plus what it has not applied turned into time by the primary's commit
  rate. A node that cannot tell refuses every bounded read.
- **A reader is current in what it describes.** Before a read it checks, by one point read each, that its catalogue and
  its users and grants are the ones replicated to it, and reads them again when they moved: a stow_box or an index made
  on the primary is queryable on a reader once replicated, and a revoked grant stops working there once replicated.
- **The read policy** (`PUT /v2/_cluster/_read-policy`): `mode` `any` (the default) or `primary`, and `maxLagMs`
  (default 5 000). It is kept in the cluster, so a new primary inherits it. **While no reader is within the bound the
  published mode is `primary`**, and reads go to the primary without anyone switching anything; an operator's
  `primary` is never overridden.
- **The read map** (`GET /v2/_cluster/_read-map`, any authenticated caller): its `version`, the published `mode`, the
  bound, the operator's mode and, from the primary, each node's role, priority, readability and lag per database, and
  its load (requests in flight). A node that is not primary answers with the version, mode and bound it last learned,
  `"from": "reader"` and no nodes.

