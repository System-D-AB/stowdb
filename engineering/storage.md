# StowDB storage on SystemD.Crystal

> How StowDB stores and answers what [`algebra.md`](algebra.md) defines, on the **SystemD.Crystal** storage kernel
> (V62). Rationale lives in the decision numbers cited ([`decisions.md`](../product/decisions.md)); this document does
> not re-argue them.

| | |
|---|---|
| Storage | **SystemD.Crystal 1.0.0** (NuGet `SystemD.Crystal`, pinned exactly): a storage kernel with databases, Crystal boxes, atomic batches, snapshots, bounded scans, durability, key locks, replication, backup and restore. It knows nothing of documents |
| Projects | `Stow.Engine` (the engine contract between the host and the adapter), `Stow.Algebra`, `Stow.Algebra.Reference`, `Stow.Planning`, `Stow.Execution`, `Stow.Layout` (StowDB's algebra, planner, executor and layout), `Stow.Storage.Kernel` (the leaf on SystemD.Crystal), `Stow.Storage.Crystal` (the `IStowEngine` adapter) |
| Status | **The engine.** StowDB has one storage engine ([`local.md`](local.md) for its settings) |

## 1. Projects and their boundaries

```
Stow.Engine             the engine contract: IStowEngine and what crosses it (storage requests and results, catalogue
                        records, storage exceptions, the wire query AST). References nothing. Server side only.
Stow.Algebra            the query vocabulary (AlgebraQuery, Predicate, SortKey). References nothing.
Stow.Algebra.Reference  the definition in code (algebra.md § 6). References only Stow.Algebra.
Stow.Layout             encoding, layout, catalogue, extractor, IOrderedStore. References no engine.
Stow.Storage.Kernel     the leaf on SystemD.Crystal: Crystal box stores, snapshots, the document writer, the sequence.
Stow.Planning           AlgebraPlanner: algebra → plan. No engine.
Stow.Execution          QueryExecutor: plan → documents, over IOrderedStore.
Stow.Storage.Crystal    the adapter: IStowEngine, IStowDatabase, IStowSecurityStore, IStowEngineMetrics.
```

`Stow.Architecture.Tests` enforces the arrows: the algebra, planning, execution and layout projects never reference the
server or the wire; only the adapter joins them to `IStowEngine`; only the composition root (`Stow.Server.Local`)
references the adapter; only the kernel leaf and the adapter reference `SystemD.Crystal`; no StowDB assembly
reaches past Crystal to the engine under it; and only the server side references `Stow.Engine`; the client never
does (spec 008).

## 2. Databases and Crystal boxes

> **Two boxes (V70).** A **stow_box** is StowDB's container of documents, the thing the API calls a box. A **Crystal
> box** is SystemD.Crystal's ordered key space, which knows nothing of documents. Every stow_box is stored in exactly
> one Crystal box. A bare "box" is never written in this document.

- **One StowDB database is one SystemD.Crystal database**: its own storage instance, write-ahead log and files, in Crystal's
  folder `db-{id}` under the data directory. Crystal's registry decides which databases exist; a database's name is an
  alias there.
- **One stow_box is one Crystal box**, named as the stow_box. A stow_box's code is its Crystal box id: unique within its
  database and never reused, so a stow_box dropped and created again is a new Crystal box, and nothing from before the
  drop is addressed.
- **Each database holds a Crystal box `-meta-`**: StowDB's catalogue (§ 4). The server database is **`-sys-`**, holding the
  users. Names beginning with `-` are StowDB's own storage and refused for user databases, stow_boxes and indexes;
  names beginning with `_` are the protocol's.

## 3. Keys

Inside a stow_box's Crystal box, keys are tagged by their first byte. SystemD.Crystal prefixes every key with the Crystal box id, so
no key names its stow_box itself.

| Tag | Key | Value |
|---|---|---|
| `0x01` | `[0x01][enc(id)]` | the stored value (§ 5) |
| `0x02` | `[0x02][index_id][enc(k₁)…enc(kₙ)][enc(id)]` | covered values, if any |
| `0x02` | `[0x02][index_id][enc(k₁)…enc(kₙ)]` (a unique index) | `enc(id)` |
| `0x03` | `[0x03][enc(id)]` | the body, when it is longer than 4 096 bytes |

Tags `0x04`–`0xFF` are reserved.

- **Every index entry is its own key**, so writes to different documents never contend on a shared object.
- **A unique index omits `enc(id)` from the key** and stores the id in the value: the key itself is the uniqueness
  check. A unique index requires a value (V48).
- **Encoding is order-preserving** per type. Each component starts with a marker: Absent `0x00`, Null or Empty
  `0x01`, a value `0x02`. A descending field is the byte complement of the ascending encoding. Strings are UTF-8,
  folded first for an `ignoreCase` field and cut to 255 bytes (algebra § 2). A key longer than 1 024 bytes is refused
  at write time.
- **An array field** writes one entry per distinct element value, or one marker entry for Absent or Empty (V40, V45,
  V54). At most one field of an index may be an array.
- **Dropping an index is one range delete** of `[0x02][index_id]` in the stow_box's Crystal box, in the same batch as its
  catalogue records. **Dropping a stow_box is one SystemD.Crystal box drop**: its documents, entries and bodies go
  together.

## 4. The catalogue in `-meta-`

One key per record, written by the change that makes it; nothing rewrites the whole catalogue. (`\0` is a zero byte.)

| Key | Value |
|---|---|
| `layout` | the layout version (5: index entries hold values exactly of their declared type, with `guid` a type, spec 011; 4 added UUIDv7 keys, spec 010); another is refused by name |
| `version` | the catalogue version, bumped by every change |
| `next\0index` | the next index id; ids are never reused |
| `seq` | the end of the reserved document-sequence block |
| `col\0{Crystal box id}` | a stow_box: its id key spec (a UUID for every stow_box the API creates; the layout's encoder is generic, and only the server's internal `-users-` and `-auth-` keep other specs), created, state (`live` or `dropping`) |
| `idx\0{index id}` | an index: its stow_box's Crystal box id, its name, fields, uniqueness, state |
| `alias\0{Crystal box id}\0{name}` | the index id a name resolves to (V13) |
| `stat\0width\0{index id}`, `stat\0count\0{Crystal box id}` | statistics for the planner |

- **A stow_box's name is the Crystal box's**, never stored here, so a rename is one SystemD.Crystal box rename and carries
  the stow_box's documents and indexes with it.
- **Create and drop are two commits**: the Crystal box and its record. Create makes the Crystal box, then commits the record; drop
  marks the record `dropping`, drops the Crystal box, then removes the records. **Opening a database finishes what a crash
  interrupted**: a Crystal box with no record is dropped; a `dropping` record is finished; a live record whose Crystal box is gone is
  refused as damage, by name.

**Two more keys (spec 004).** `security`: a stamp written in the batch of every write to the database's `-users-`
(in `-sys-`) or `-auth-`, so a node that is not primary knows by one point read whether its users and grants are the
ones replicated to it. `read-policy` (in `-sys-` only): the cluster's read policy as JSON, kept so a new primary
inherits it. A reader also compares `version` with the catalogue it loaded, and reads the catalogue again when it moved.


## 5. The stored value

```
[0x03][rev 8][seq 8][created ticks 8][updated ticks 8][storage 1][body or nothing]
```

- `rev` is the document revision (the ETag); `seq` is unique, never an ordering, and comes from StowDB's own sequence:
  numbers come from memory, and each block of 1 024 is reserved by a synced write to `-meta-` before any number in it
  is handed out, so a crash can skip numbers but never repeat one.
- `created`/`updated` are UTC ticks.
- `storage` says whether the body is inline or under `0x03`. A read pays the second lookup only when the body
  overflowed.

## 6. The data directory

```
{dataDir}/
  crystal.format  crystal.lock  node.id  node.epoch      SystemD.Crystal's own files
  _crystal/                                              SystemD.Crystal's registry of databases
  db-{id}/                                               one per database, -sys- and default included
  replication/                                           SystemD.Crystal's node-local replication files (a cluster node)
  .stow_admin_token
  cluster-node.json                                      a cluster node's own state: whether it has caught up (spec 003)
```

- **The data directory is a SystemD.Crystal store.** StowDB writes nothing else at its root but the admin token and, on
  a cluster node, `cluster-node.json`, which is node-local and never replicated. A
  directory written in another storage format is refused by name, never adopted. `_export`/`_import` move a database
  between servers ([`backup-and-restore.md`](backup-and-restore.md)).
- **Users are server-wide** (`-sys-`'s stow_box `-users-`), **grants are per database** (each database's
  stow_box `-auth-`, keyed by user id), V52.
- **Replication** (spec 003, V64): every database is created replicated, `-sys-` included; without a cluster that is
  inert. On a node that is not primary the engine makes nothing and repairs nothing: what it holds is what replication
  brought. A new node of priority other than 1 is demoted before it makes `-sys-` or `default`, which would clash by
  name with the primary's ([`high-availability.md`](high-availability.md)).
- **Resources**: every database shares one block cache, one write-buffer budget and one pool of background threads;
  each has its own WAL. The sizes are server settings ([`local.md`](local.md)).

## 7. Writes

- **One document, one SystemD.Crystal batch** in its stow_box's Crystal box: the stored value and every index entry that
  changed, under the document's key lock from the read to the commit (D10). **The lock keys are the storage keys**:
  the document's key, and the key of every unique entry the save adds or removes, taken together in Crystal's order.
  The extractor (`DocumentExtractor`) is the only code that turns a body into index entries; it refuses, by name and
  before anything is written, a value of the wrong type, a path that crosses an array, a nested array, a `null` array
  or element (V54) and a missing unique value (V48).
- **Durability** follows `DurabilityMode`, as SystemD.Crystal's store default: `Buffered` (the default) writes to the
  WAL and leaves syncing it to later, `Interval` syncs every database's WAL on a timer, `Strict` syncs every
  acknowledged write. Concurrent synced writes share one WAL sync. Catalogue changes and sequence reservations are
  always synced.
- **A database whose write or WAL sync failed** refuses writes until the server restarts (`503 storage_failed`);
  reads go on.
- **Declaring an index on a populated stow_box** puts it in the catalogue as `Building`, so live saves maintain it,
  then backfills every document under that document's lock. A document that cannot enter the index refuses the
  declaration, naming the document; the half-built index is removed.
- **Async is for composition and cancellation only.** Every SystemD.Crystal call is synchronous native work; the async
  methods complete inline and buy no threads.

## 8. Queries

1. **Translate.** `Stow.Storage.Crystal.QueryTranslator` turns the protocol's query into an `AlgebraQuery`, or
   refuses it as ill-typed (algebra § 5) with the remedy that would give it a meaning.
2. **Plan.** `AlgebraPlanner` chooses index ranges and how to combine them: a range scan per predicate, intersection
   and union merged by id, drive-from-smaller using SystemD.Crystal's size estimates, a compound index matched as
   equality prefix then range, and sort served by an index whose order matches. Each rule is written beside its
   equivalence to algebra § 3. A query without a plan is refused by name (algebra § 5).
3. **Execute.** `QueryExecutor` walks the plan over one SystemD.Crystal snapshot. Unsorted results are in id order; a
   sorted result orders by the document's own value with the sort ranks and id tiebreak of algebra § 3. The
   continuation token is the last id, or `v1.{sort key}.{id}` under a field sort.

`_queryable` publishes `id` and the leading field of each ready index: exactly what StowDB can answer alone. A field
that is only a non-leading member of a compound index is neither advertised nor answered alone; it is answered with
the leading equality.

### Aggregates

`POST …/_aggregate` ([`algebra.md` § 7](algebra.md#7-aggregation--γ)) is planned by `AggregatePlanner` over **one**
index and executed by `AggregateExecutor` under one snapshot, reading index keys only, never a document:

| Rule | Filter | Walk |
|---|---|---|
| A1 | none | the whole index *f* leads |
| A1′ | predicates on *f* | their ranges inside it (an array *f* takes only `exists`) |
| A2 | `eq` on the fields before *f* in a compound | that prefix |
| A3 | A2 plus predicates on *f* | the prefix, then *f*'s ranges |

The index may hold no array field after *f*: one document would have several entries per key. `groupBy` counts
entries between changes of *f*'s value (Absent, Null and Empty are one run, the `null` group); `distinct` seeks once per
key past every entry that carries it; `min` and `max` seek to the first or last entry of *f*'s values region (past the
markers; a descending component is read from the other end). Before a `groupBy`, SystemD.Crystal's size estimate of the
ranges is compared with `maxEntries`; during any walk, crossing `maxEntries` or `maxGroups` stops it. Either way the
aggregate is refused as `broad_aggregate` and nothing read is returned.
