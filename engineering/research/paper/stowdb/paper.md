# The Index Is the Relation: StowDB, a Document Store on a Restricted Relational Algebra

> **Working draft, started 2026-10-09.** An industrial / systems-and-experience paper on StowDB (V59, V60, V61;
> spec `233` R13). Title not final; alternatives at the end.
>
> **Authoring notes**, in blocks like this one, are for us and are removed before submission. They may point to
> internal documents; **the paper text itself may not** (spec 233 R13.3): every claim in the submitted paper rests on
> verified literature or on numbers reproducible from the public repository.
>
> **Supersedes** `../2026-09-20-paper-plan.md` for this paper (by reference; that plan is kept for history). It
> predates the algebra's final form (V42–V58) and framed StowDB on an embedded SQL engine.
>
> **Scope decisions so far:**
> - StowDB's RocksDB engine only. No Firebird: it is a witness and will be retired.
> - Built on RocksDB. StowDB's relations are key ranges; the layout, catalogue, encoding, algebra and planner are
>   StowDB's own.
> - This is StowDB's paper (V61). The storage layer beneath it (boxes, batches, replication, backup on RocksDB) is
>   described as part of StowDB, not as a separate product.
> - Highway may appear as a second application, not a pillar.
> - Durable queues are not modelled by the algebra (`../../2026-10-09-durable-queues-on-a-relational-store.md` §§ 6,
>   9, 10).

## Abstract

Document databases typically define their query semantics by their implementation, and their planners grow until
they become unmaintainable. MongoDB built a cost-based optimizer over several years and then removed it. We report on
StowDB, a document database for .NET built on RocksDB, an ordered key-value store, whose query surface is a
deliberately **restricted relational algebra**. In StowDB, **the index is the relation**: each declared index is a
relation laid out as a range of ordered keys, the document body is opaque, and the set of declared indexes is the
schema of the algebra. The algebra admits exactly one join (equality on document id within a collection), which on
ordered keys is a streaming merge, so **every expressible query has one plan and a knowable cost class**. Meaning is
defined independently of storage: a reference evaluator answers every query from the definition alone, and every plan
must equal it. A formal write model states that each write leaves every index relation exact. StowDB's storage layer
carries replication and backup as library features. We describe the
algebra, its physical layout and its write model, report [N] on [workload] with durability on, and share lessons: four
silent defects with one root cause, the retirement of a borrowed planner, and what a closed query surface costs its
users.

> **Notes on the abstract.**
> - `[N]` and `[workload]` wait for the benchmark harness (spec 233 group H). No number goes in before it is
>   reproducible.
> - "Industrial" in the venue framing depends on StowDB's RocksDB engine being in real use; otherwise "systems and
>   experience".
> - "MongoDB ... removed it": the survey verified it at the source (`../2026-09-18-literature-survey.md` § 1: present
>   at `r8.1.0`, absent at `r8.2.0`). Cite the primary source.
> - The write model is specified (spec 233 R4) but **not yet written**. The abstract claims it, so it must exist before
>   submission.

## 1. Introduction

> **To write.**
> - **Hook:** a document database's queries usually mean whatever its code does, and its planner grows without bound;
>   the MongoDB optimizer story.
> - **The alternative:** close the surface, define its meaning first, choose the restriction so cost is knowable.
> - **Contributions:**
>   1. the algebra on ordered keys;
>   2. the layout that realises it;
>   3. the write model;
>   4. correctness by a reference evaluator;
>   5. an embedded library with replication and backup;
>   6. lessons.
> - **Who it is for:** small and mid-size .NET teams that need a document store with correctness first, not web scale.

## 2. The algebra

> **Source:** public `engineering/tech/algebra.md` §§ 1–5 (the authority since 2026-10-07);
> `../../2026-09-22-stowdb-relational-algebra.md` §§ 8–9 (derivations).
> - Relations: the document relation `D_b` (restricted only on id) and one relation `I_x` per declared index.
> - From a document to its tuples: absent, null, empty and values; arrays as sets; strings folded and cut.
> - The operators and their meaning: σ, ⋉, ▷, ⋈ on id, τ, limit, π.
> - What is outside it: ¬, joins across boxes, fields in no index.
> - **The index set is the schema of the algebra:** dropping an index makes a query unaskable, not slower.
> - **The base case carries time:** UUIDv7 ids make a time range a key range.
> - **Honest departures from Codd:** bag semantics for `take`, τ as an ordered-relation operator, three-valued nulls.

## 3. The index is the relation: the physical layout

> **Source:** the public RocksDB engine document in `engineering/tech/` §§ 2–4; research § 8.1, § 8.4, § 8.9.
> - Keys: `[0x01][box_id][enc(id)]` for documents; `[0x02][index_id][enc(k₁)…][enc(id)]` for indexes. A unique index
>   keeps the id in the value.
> - Order-preserving encoding, with markers for absent, null/empty and a value; descending as the byte complement.
> - **The box completes the address:** `index_id` determines its box, so the one join is well-defined.
> - On ordered keys the operators are properties of the layout: σ is a key range, τ is free when the range pins every
>   key field, ∧/∨ are merges of sorted streams.

## 4. One join, one plan: knowable cost

> **Source:** research §§ 4.1, 8.5–8.7.
> - Exactly one join predicate (id equality, same box), a streaming merge of id-ordered inputs.
> - So every expressible query has one plan class.
> - The ordering flag (true only when a range pins every key field) is the precondition of that join.
> - The planner: range scans, intersection and union by id-merge, drive from the smaller, compound prefix, sort elision.
>   Each rule written beside its equivalence to the algebra.
> - Refusal has two kinds (ill-typed; no plan), and neither changes meaning.

## 5. Meaning before code: correctness

> **Source:** `algebra.md` § 6; V53; V58.
> - The reference evaluator implements the definition directly, with no index, key, plan or statistics, and shares no
>   code with the extractor.
> - Every plan equals it, page for page; the extractor equals the derivation; each planner rule is an equivalence.
> - The conformance suites (algebra, index, HTTP) and what they caught.

## 6. The write model

> **To write; spec 233 R4 and design § 4.**
> - State, the derivation `tuples_x(d)`, consistency `I_x = ⋃ tuples_x(d)`.
> - Writes as state functions: insert, insert-if-absent, conditional update and delete, refusal.
> - **The lemma:** every write preserves consistency, atomically (one `WriteBatch` under the document's lock stripe;
>   snapshot reads).
> - Unique indexes, and what a reader sees between two writes.
> - Checked by property tests against the reference evaluator's derivation, and by a process-kill test (spec 233 D2,
>   E2).

## 7. The library: durability, replication, backup

> **Source:** spec 233 R5–R8, design §§ 3, 5, 6. System sections, measured; **not claims of novelty**.
> - The embedded API; one RocksDB instance per database; durability modes and what each survives.
> - Replication of committed batches: snapshot bootstrap, gap refusal, epochs, format checks both ways. The mechanism
>   is the storage layer's; cluster policy is the consumer's.
> - Backup with a manifest; restore starts a new epoch.
> - **Depends on spec 233 groups E, F, G being built.**

## 8. StowDB in use

> - StowDB in production: a MongoDB-like HTTP/JSON database over the algebra.
> - What the closed surface means for its users: refusal by name with the remedy, the published queryable surface.
> - **Optional:** Highway as a second application (durable message delivery built on StowDB's storage layer). Only if
>   Highway has adopted it by then.

## 9. Evaluation

> **Everything here waits for the harness** (spec 233 group H): every result checked against the reference evaluator,
> durability stated in every row, hardware and settings named.
> - Write path: saves per second against the number and kinds of declared indexes, and document size.
> - Read path: each shape class (range, intersection, union, sort elision, `contains`, keyset paging); cost against
>   data size, to show the cost classes hold.
> - Covering and body fetch: the share of a query that is body fetch.
> - Replication: lag and failover time; nothing acknowledged lost.
> - **No number from before the harness is used** (the measurement ban after V50).

## 10. Lessons

> - **Four silent defects, one root cause** (spec 210): streams assumed id-ordered when they were not. Each violated
>   the precondition of the algebra's one join.
> - **Retiring a borrowed planner (V58):** Calcite brought a Java bridge, an 831 ms cold start and an open planning
>   surface the closed algebra refuses. Correctness by the reference evaluator made it unnecessary.
> - **What a closed surface costs:** queries users cannot ask until they declare an index; how refusal-with-remedy
>   makes that adoptable.
> - **Async on native storage:** buys composition, not threads.

## 11. Related work

> **Source:** `../2026-09-18-literature-survey.md` (re-cut for this framing; `[U]` entries verified before citing).
> - Restricted and access-pattern-limited query languages (binding patterns, access schemas, PIQL).
> - Document stores and their optimizers (MongoDB; Firestore's index-required queries).
> - Layered stores over ordered key-value stores (FoundationDB Record Layer).
> - JSON in relational engines (Sinew, JSON tiles, SQL/JSON).
> - Gradual and partial schemas.

## 12. Conclusion

> To write last.

---

> **Title alternatives** (2026-10-09 discussion):
> - *StowDB: A Document Store on a Restricted Relational Algebra*: plain, a classic industrial-paper title.
> - *Store Anything, Query What You Declared: A Document Store with an Algebraic Foundation*: the developer contract.
> - *One Join, One Plan: Knowable Query Cost for a Document Store on Ordered Keys*: the cost argument.
> - *StowDB: Building a Document Store on an Algebraic Foundation over an Ordered Key-Value Store*: the engineering story.
>
> **Venue:** CIDR (design papers with measurements and lessons), VLDB industrial (PVLDB, rolling), or SIGMOD industry.
> Decide when the evaluation exists.
>
> **Before submission:**
> - the write model written and checked;
> - the harness numbers;
> - the library features in § 7 built;
> - every `[U]` citation read;
> - no internal path in the paper text;
> - "industrial" versus "experience" decided by StowDB's real use.
