# Literature survey — document databases, shredding, query surfaces, optimizers

> **Status: research notes, not a decision.** Nothing here binds design. Gathered 2026-09-18 by four
> parallel searches, for a possible paper on StowDB's architecture.
>
> **Verification.** `[V]` = title, authors and venue confirmed against a publisher record (Crossref,
> OpenAlex, arXiv, publisher page) or the paper PDF itself. `[U]` = seen in search results only —
> **do not cite without checking.** dblp was unreachable throughout (bot wall), so Crossref
> publisher-deposited records were used instead; those are authoritative for title/author/venue.
>
> Two citations supplied from memory when briefing the searches were **wrong** (a wrong volume and
> year, and two authors who are not on the paper). Treat every unverified citation as suspect.

---

## 1. The finding that matters most for StowDB

**MongoDB built a Cascades-style cost-based optimizer ("Bonsai" / CQF) over roughly five years and
then deleted it.** Primary evidence, verified 2026-09-18:

- The directory `src/mongo/db/query/optimizer` is **present** at tags `r7.0.0`, `r8.0.0`, `r8.1.0`
  and **absent** at `r8.2.0`, `r8.3.0` and `master` (GitHub API, HTTP 200 vs 404).
- The removal runs Aug–Nov 2024 in MongoDB's tracker: SERVER-93688 *Delete Bonsai Cost Model*,
  SERVER-95275 *Remove heuristic optimizer rewrites*, SERVER-96956 *Do final audit of remaining
  Bonsai code* (https://jira.mongodb.org/browse/SERVER-96956).
- What replaced it is not Cascades but a **cost-based ranker behind plan racing**: "Starting in
  MongoDB 8.3, multi-planning with a cost-based ranker backup is the default plan selection
  mechanism for eligible queries" (https://www.mongodb.com/docs/manual/core/query-plans/).
- Separately, the slot-based execution engine (SBE, shipped 5.1) still covers only "a subset of
  queries provided certain conditions are met"; the classic engine remains the fallback
  (https://www.mongodb.com/docs/manual/reference/sbe/).

The best-resourced document database in the world could not sustain a hand-built relational planner.
That is primary-source support for V26–V33 — the decision to stop hand-building one and adopt an
engine that has one.

---

## 2. Prior art on StowDB's design — honest assessment

**The architecture is published. The closed surface is published. Neither is novel.**

### 2.1 Declared JSON paths projected into typed relational columns

- **Sinew: a SQL system for multi-structured data** — Tahara, Diamond, Abadi — SIGMOD 2014,
  pp. 815–826 — https://doi.org/10.1145/2588555.2612183 — `[V, PDF read]`
  **This is Model S, published.** A logical universal relation over documents; frequent paths become
  real typed columns, the rest stay in a serialized "column reservoir". Their words:
  > "storing all attributes serialized within a single column degrades the ability of the RDBMS
  > optimizer to produce efficient query plans … As far as the optimizer is concerned, virtual
  > columns do not exist."

  Their Table 2 measures the plan changing (merge join → hash join) purely from materialising a path.
  **Differences from Stow:** Sinew picks paths automatically from statistics, we require declaration;
  Sinew can still answer unprojected paths slowly, **we cannot at all** — Firebird has no JSON type.
- **Snowflake VARIANT** — Dageville et al., SIGMOD 2016, §4.3 — https://doi.org/10.1145/2882903.2903741
  — `[V, PDF read]` — automatic type inference, frequent typed paths extracted into columnar storage.
- **JSON data management: supporting schema-less development in RDBMS** — Liu, Hammerschmidt, McMahon
  — SIGMOD 2014 — https://doi.org/10.1145/2588555.2595628 — `[V]` — Oracle: BLOB documents plus
  **declared-path functional indexes**. Architecturally the same bet as ours.
- **Native JSON datatype support** — Liu et al., PVLDB 13(12):3059–3071, 2020 —
  https://doi.org/10.14778/3415478.3415534 — `[V]`
- **JSON Tiles: Fast Analytics on Semi-Structured Data** — Durner, Leis, Neumann — SIGMOD 2021 —
  https://doi.org/10.1145/3448016.3452809 — `[V, PDF read]` — state of the art; automatic key
  extraction **plus statistics so the optimizer plans well**. Names Sinew's failure mode:
  heterogeneous or evolving structure. That is the standing risk in projection designs.
- **Enabling JSON Document Stores in Relational Systems (Argo, NoBench)** — Chasseur, Li, Patel —
  WebDB 2013 — https://pages.cs.wisc.edu/~jignesh/publ/argo-short.pdf — `[V, PDF read]` — EAV
  shredding, **not** typed columns. Cite for NoBench, not for the column architecture.
- **Relational Databases for Querying XML Documents** — Shanmugasundaram et al., VLDB 1999 —
  https://www.vldb.org/conf/1999/P31.pdf — `[V]` — the ancestor: shred, translate to SQL, rebuild.
- **Accelerating XPath evaluation in any RDBMS** — Grust, van Keulen, Teubner — TODS 29(1), 2004 —
  https://doi.org/10.1145/974750.974754 — `[V]` — "any RDBMS, no engine changes": the methodological
  precedent for a document layer built entirely on stock SQL.

### 2.2 The opposite design — index everything

- **Schema-Agnostic Indexing with Azure DocumentDB** — Shukla et al., PVLDB 8(12):1668–1679, 2015 —
  https://doi.org/10.14778/2824032.2824065 — `[V, PDF read]`
  **The foil.** Documents and the index are trees of labels; the index is the union of all document
  trees, physically an inverted index with 3-segment path encoding, partitioned bitmap postings, on a
  Bw-tree. Consistent/Lazy/None index modes; write cost is a function of the number of unique paths.
  Any closed-surface argument must engage this paper's numbers.
- Note: their promised follow-up paper on **online index-policy transformation** never appeared —
  relevant if we claim anything about V13's alias swap versus the state of the art.

### 2.3 Refusing queries as a design position

- **PIQL: Success-Tolerant Query Processing in the Cloud** — Armbrust, Curtis, Kraska, Fox, Franklin,
  Patterson — PVLDB 5(3):181–192, 2011 — https://doi.org/10.14778/2078331.2078334 — `[V, PDF read]`
  **Our position, published in 2011.** Verbatim from §2:
  > "the compiler will choose a potentially slower bounded plan over an unbounded plan that happens to
  > be faster given the current database statistics. If the PIQL compiler cannot create a bounded plan
  > for a query, it warns the developer and suggests possible ways to bound the computation."

  Bounds are counted in key/value operations, at compile time, over a KV store. Ours is milliseconds,
  at runtime, over SQL.
- **The Case for PIQL** — Armbrust, Lanham, Tu, Fox, Franklin, Patterson — SoCC 2010 —
  https://doi.org/10.1145/1807128.1807149 — `[V]` — "a restricted language is a feature".
- **Generalized Scale Independence Through Incremental Precomputation** — Armbrust et al., SIGMOD 2013
  — https://doi.org/10.1145/2463676.2465333 — `[V]` — declaring more capability widens the legal
  surface: structurally identical to adding an index in Stow.
- **Scale-Independent Relational Query Processing** — Armbrust — PhD, UC Berkeley, 2013 —
  https://doi.org/10.21236/ADA597352 — `[V]`
- **Google Cloud Firestore** — vendor docs, `[V, fetched]` — every query must be backed by an index;
  unbacked queries **fail rather than scan**; the error carries a link to create the index. Refusal by
  name, shipping. https://firebase.google.com/docs/firestore/query-data/indexing
- **Cassandra** rejects queries needing filtering, citing "unpredictable performance" `[V]`;
  **MongoDB** has `notablescan` `[V]`; **DynamoDB**'s key schema defines the legal query set `[V]`;
  **Cosmos DB** fails unindexed-path queries unless `EnableScanInQuery` `[V]`.

### 2.4 The formal theory of answerability (older than all of it)

- **Answering Queries Using Templates with Binding Patterns** — Rajaraman, Sagiv, Ullman — PODS 1995 —
  https://doi.org/10.1145/212433.220199 — `[V]` — sources expose only certain access patterns, so some
  queries are simply unanswerable. **An index declaration is a binding pattern.**
- **Query Optimization in the Presence of Limited Access Patterns** — Florescu, Levy, Manolescu, Suciu
  — SIGMOD 1999 — https://doi.org/10.1145/304181.304210 — `[V]`
- **Computing Complete Answers to Queries in the Presence of Limited Access Patterns** — Chen Li —
  VLDB Journal 12(3):211–227, 2003 — https://doi.org/10.1007/s00778-002-0085-6 — `[V]` — classifies
  queries as executable / feasible / stable: **a decision procedure for what our planner does by hand.**
- **On Scale Independence for Querying Big Data** — Fan, Geerts, Libkin — PODS 2014 —
  https://doi.org/10.1145/2594538.2594551 — `[V]` — **access schemas** (declared indexes plus
  cardinality bounds) and **bounded evaluability**: decidable in PTIME whether a query can be answered
  touching data independent of database size. Our claim, as a theorem.
- **Querying Big Data by Accessing Small Data** — Cao, Fan, Geerts, Deng, Lu — PODS 2015 —
  https://doi.org/10.1145/2745754.2745771 — `[V]`
- **Capabilities-Based Query Rewriting in Mediator Systems** — Papakonstantinou, Gupta, Haas — 1996 —
  https://doi.org/10.1023/A:1008646830769 — `[U]` — a source *publishes what it can answer*: V7's
  `_queryable`, thirty years early.
- **OData Capabilities Vocabulary** (OASIS) — `[V, fetched]` — `FilterRestrictions`,
  `SortRestrictions`: publishing machine-readably which properties are filterable and sortable.
  **Standardised since OData v4.** This weakens any claim that publishing the answerable surface is new.

### 2.5 Publishing structure — the `_queryable` ancestry

- **DataGuides: Enabling Query Formulation and Optimization in Semistructured Databases** — Goldman,
  Widom — VLDB 1997 — https://www.vldb.org/conf/1997/P436.PDF — `[V]` — structural summary derived
  from schemaless data, with statistics.
- **Closing the Functional and Performance Gap between SQL and NoSQL** — Liu et al., SIGMOD 2016 —
  https://doi.org/10.1145/2882903.2903731 — `[V]` — Oracle's JSON DataGuide, the industrial version.

---

## 3. Data models and algebras

- **Converting nested algebra expressions into flat algebra expressions** — Paredaens, Van Gucht —
  ACM TODS 17(1):65–93, 1992 — https://doi.org/10.1145/128765.128768 — `[V]`
  **The theorem that licenses Model S**: nested intermediate data buys no expressive power over flat
  inputs and outputs — and it marks exactly where that stops holding.
- **Expressivity and Complexity of MongoDB Queries** — Botoeva, Calvanese, Cogrel, Xiao — ICDT 2018 —
  https://doi.org/10.4230/LIPIcs.ICDT.2018.9 — `[V]` — formalises the aggregation framework as MQuery
  and proves its well-typed fragment **equivalent to nested relational algebra**. The formal bridge
  between "Mongo-like in structure" and "implemented on a relational engine".
- **JSON: Data model, Query languages and Schema specification** — Bourhis, Reutter, Suárez, Vrgoč —
  PODS 2017 — https://doi.org/10.1145/3034786.3056120 — `[V]` — the reference formal JSON data model.
- **The SQL++ Query Language: Configurable, Unifying and Semi-structured** — Ong, Papakonstantinou,
  Vernoux — arXiv:1405.3631 — https://arxiv.org/abs/1405.3631 — `[V]` — semantics parameterised by
  configuration, so Mongo/N1QL/PartiQL fall out as settings. **The yardstick for stating our semantics.**
  Never refereed; cite as arXiv, or cite the 2024 consolidation:
- **SQL++: We Can Finally Relax!** — Carey, Chamberlin, Goo, Ong, Papakonstantinou, Suver,
  Vemulapalli, Westmann — ICDE 2024 — https://doi.org/10.1109/ICDE60146.2024.00438 — `[V]`
- **Remarks on the Algebra of Non First Normal Form Relations** — Jaeschke, Schek — PODS 1982 —
  https://doi.org/10.1145/588111.588133 — `[V]` — nest/unnest; `_a` is the classical unnest.
- **The power of languages for the manipulation of complex values** — Abiteboul, Beeri — VLDB Journal
  4(4), 1995 — https://doi.org/10.1007/BF01354881 — `[V]`
- **Foundations of JSON Schema** — Pezoa, Reutter, Suárez, Ugarte, Vrgoč — WWW 2016 —
  https://doi.org/10.1145/2872427.2883029 — `[V]`
- **Multi-valued indexing in Apache AsterixDB** — Galvizo, Carey — Information Systems 113:102144,
  2023 — https://doi.org/10.1016/j.is.2022.102144 — `[V]` — the array index-path problem done
  rigorously; directly relevant to V40 and spec 039's path grammar.
- **The new and improved SQL:2016 standard** — Michels, Hare, Kulkarni, Zuzarte, Liu, Hammerschmidt,
  Zemke — **SIGMOD Record 47(2):51–60, 2018** — https://doi.org/10.1145/3299887.3299897 — `[V]`
  (note: 2018, volume 47 — my briefing said 45/2016 and was wrong.)

---

## 4. Optimizers — why not to build one

- **Extensible Query Optimizers in Practice** — Ding, Narasayya, Chaudhuri — Foundations and Trends in
  Databases 14(3–4):186–402, 2024 — https://doi.org/10.1561/1900000077 — `[V]` — 200 pages on what
  building and maintaining a Cascades optimizer actually costs. **The citation for V26–V33.**
- **How Good Are Query Optimizers, Really?** — Leis, Gubichev, Mirchev, Boncz, Kemper, Neumann —
  PVLDB 9(3), 2015 — https://doi.org/10.14778/2850583.2850594 — `[V]` — failure is in cardinality
  estimation, not search. Follow-up ten years on: PVLDB 18(12), 2025 —
  https://doi.org/10.14778/3750601.3760521 — `[V]` — the errors were not fixed by a decade of work.
- **Access Path Selection in a Relational Database Management System** — Selinger et al., SIGMOD 1979 —
  https://doi.org/10.1145/582095.582099 — `[V]`
- **Plan Bouquets** — Dutt, Haritsa — SIGMOD 2014 / TODS 41(2), 2016 —
  https://doi.org/10.1145/2588555.2588566 — `[V]` — guarantees without estimating selectivity at all.
- **Adaptive Query Processing** — Deshpande, Ives, Raman — FnT Databases 1(1), 2007 —
  https://doi.org/10.1561/1900000001 — `[V]` — the survey behind "race the plans instead of costing".
- **Bao: Making Learned Query Optimization Practical** — Marcus et al., SIGMOD 2021 —
  https://doi.org/10.1145/3448016.3452838 — `[V]` — the pragmatic retreat: steer an existing
  optimizer rather than replace it.
- **Robust Query Processing** — Dagstuhl Seminar 12321 report —
  https://doi.org/10.4230/DagRep.2.8.1 — `[V]` — plan regression as the dominant operational failure.
- **Testing the Accuracy of Query Optimizers** — Gu, Soliman, Waas — DBTest 2012 —
  https://doi.org/10.1145/2304510.2304525 — `[V]` — nearest published work to our plan assertions.

### Embedded engines

- **SQLite: Past, Present, and Future** — Gaffney, Prammer, Brasfield, Hipp, Kennedy, Patel —
  PVLDB 15(12):3535–3547, 2022 — https://doi.org/10.14778/3554821.3554842 — `[V]`
- **The Next-Generation Query Planner** — SQLite — https://www.sqlite.org/queryplanner-ng.html —
  `[V, fetched]` — **the most useful document here for us.** Defines the **Query Planner Stability
  Guarantee**: the same plan is chosen as long as schema, ANALYZE data and version are unchanged.
  A decade on billions of devices with no reported field regressions. This is the published concept
  nearest to our plan assertions — **adopt the term** — but theirs is an engine-wide promise, not a
  per-query tested contract.
- **DuckDB: An Embeddable Analytical Database** — Raasveldt, Mühleisen — SIGMOD 2019 demo —
  https://doi.org/10.1145/3299869.3320212 — `[V]`
- **Firebird/InterBase optimizer internals: no peer-reviewed literature exists.** Crossref and
  OpenAlex return nothing; only vendor and community material. **Worth stating explicitly in a paper.**

---

## 5. Theses

- **Querying heterogeneous data in NoSQL document stores** — Hamdi Ben Hamadou — PhD, Université
  Toulouse III, 2019 — https://theses.fr/2019TOU30146 — `[V]` — **closest thesis to our problem**:
  schema-independent querying over structurally heterogeneous collections.
- **Physical Design for Non-relational Data Systems** — Michael J. Mior — PhD, Waterloo, 2018 —
  http://hdl.handle.net/10012/13555 — `[V]` — cost-based index/schema recommendation from a declared
  workload; argues that in a document store, **physical design is the query surface**.
- **Physical database design in document stores** — Moditha Hewasinghage — PhD, UPC/ULB, 2022 —
  https://doi.org/10.5821/dissertation-2117-375590 — `[V]` — multi-criteria physical design;
  empirically compares representations of semi-structured data.
- **Towards Analytics-Optimized Document Stores** — Wail Y. Alkowaileet — PhD, UC Irvine —
  https://asterix.ics.uci.edu/thesis/Wail-thesis.pdf — `[U]` — schemaless → typed layout in an LSM store.
- **Querying Nested Collections** — Limsoon Wong — PhD, Penn, 1994 — the monad/comprehension
  foundation under every JSON algebra since — `[V, by proxy]`
- **Integrating Analytics with Relational Databases** — Mark Raasveldt — PhD, Leiden/CWI, 2020 —
  https://ir.cwi.nl/pub/29669 — `[V]` — the DuckDB thesis.
- **Machine Learning for Query Optimization** — Zongheng Yang — PhD, Berkeley, 2022 —
  https://www2.eecs.berkeley.edu/Pubs/TechRpts/2022/EECS-2022-194.pdf — `[U]`
- **Query Processing and Optimization in Modern Database Systems** — Viktor Leis — PhD, TUM, 2016 —
  https://mediatum.ub.tum.de/1306494 — `[U]`

---

## 6. Benchmarks — and the gap

- **NoBench** — in Chasseur/Li/Patel, WebDB 2013 — 12 queries over generated documents with sparse,
  nested and dynamically-typed attributes. Still the most reusable document benchmark. **Has exactly
  one insert query.**
- **YCSB** — Cooper et al., SoCC 2010 — https://doi.org/10.1145/1807128.1807152 — `[V]` — CRUD
  throughput, no structure.
- **Adapting TPC-C to measure multi-document transactions in MongoDB** — Kamsky — PVLDB 12(12), 2019 —
  https://doi.org/10.14778/3352063.3352140 — `[V]`
- **JSONBench** — ClickHouse, 2025 — https://github.com/ClickHouse/JSONBench — `[U]` — analytics only.

**The gap: no benchmark measures the write-path cost of secondary-index maintenance in a document
store.** V27's envelope (2 500–4 000 saves/s with indexes maintained) has nothing to cite. Defining
one is a contribution — and a reviewer risk, since a self-defined benchmark invites suspicion.

---

## 7. What is left unclaimed

After all four searches, three things survived:

1. **A document store on an *embedded* relational engine with no JSON type.** Sinew and Argo layer
   over a server RDBMS; Oracle, Snowflake and Redshift modify the engine from inside; SQLite and
   Postgres have native JSON types. Nobody has published "embedded SQL engine as document system of
   record, projection as the *only* access path". Because Firebird has no JSON type, our closed
   surface is **forced by the substrate, not chosen** — which is a sharper claim than the one PIQL
   and Firestore already own.
2. **A benchmark for write-path index maintenance** (§6).
3. **Plan assertions in CI as the enforcement of a cost contract.** SQLite's Query Planner Stability
   Guarantee is the nearest published concept, but it is an engine-wide promise, not a per-query
   asserted plan tied to a latency budget. Note this is a testing discipline, not a new capability:
   Firestore and Cassandra get the same effect because their engines have no unbounded plan to choose.

**Claims to drop:** refusal-as-interface (PIQL, Firestore), index-declaration-as-legality (binding
patterns, access schemas), publishing the answerable surface (OData Capabilities, DataGuides),
projecting declared paths into typed columns (Sinew, Oracle).

**Proposed thesis that survives the prior art:**

> One document API implemented over three shreddings, measured on the same workload: key-per-index-
> entry on an LSM store (v2/RocksDB), projected typed columns on an embedded SQL engine with no JSON
> type (v3/Firebird), and native binary JSON with expression indexes (SQLite). Including the
> write-path cost of index maintenance, which no existing benchmark measures.

Two of the three exist. The third answers the reviewer's first question — "why not SQLite JSONB?" —
which we should want answered regardless of any paper.

## 8. Read these five first

1. Sinew (SIGMOD 2014) — our architecture, published; state our contribution relative to it.
2. Shukla et al., Schema-Agnostic Indexing (PVLDB 2015) — the opposite choice, fully worked.
3. PIQL (PVLDB 2011) + Chen Li (VLDB J 2003) — refusal as a design principle, and its formal theory.
4. SQLite's Next-Generation Query Planner — the embedded-scale answer and the stability guarantee.
5. Ding, Narasayya, Chaudhuri (FnT 2024) — what an optimizer costs to build, from people who did.

---
---

## 9. Layout vs compute — added 2026-09-20

*From the 2026-09-19/20 discussion: can a physical layout derived from the declared query surface
replace query-time computation entirely? All citations below verified against publisher records
2026-09-20 unless marked.*

**Correction to a tempting premise first: Firebird does not lay data down so queries become good.**
Its table pages are unordered heaps; queries are good because of B-tree indexes plus a mature
query-time compute layer (optimizer + executor). v3 rents **compute**. v2 tried to make **layout**
do the whole job.

### 9.1 The positive result — layout replaces compute for one query family

If every exposed query is *one contiguous scan of one ordering* (point, prefix, range, sorted
output in that ordering), one materialized keyspace per query shape answers it with zero planning.
Published as:

- **The GMAP: A Versatile Tool for Physical Data Independence** — Tsatalos, Solomon, Ioannidis —
  VLDB 1994, pp. 367–378 (journal version: VLDB Journal 5(2), 1996, doi:10.1007/s007780050018) —
  https://www.vldb.org/conf/1994/P367.PDF — `[V]` — storage structures declared as functions of the
  logical schema; queries rewritten onto them.
- **Answering Queries Using Views: A Survey** — Halevy — VLDB Journal 10(4):270–294, 2001 —
  https://doi.org/10.1007/s007780100054 — `[V]` — the general theory a derived layout instantiates.
- **NoSE: Schema Design for NoSQL Applications** — Mior, Salem, Aboulnaga, Liu — ICDE 2016
  (extended in TKDE) — https://ashraf.aboulnaga.me/pubs/icde16nose.pdf — `[V]` — *exactly the
  question asked*: derive Cassandra column-family layouts from a declared workload, by binary
  integer programming. Complements Mior's thesis (§ 5).
- Industrial practice: Cassandra query-driven modeling, DynamoDB key schemas + GSIs (§ 2.3 already
  cites the refusal side of both).

**v2 is our evidence the positive half works**: key-per-index-entry on RocksDB, covering compounds,
112 676 indexed saves/s.

### 9.2 The lower bounds — why layout alone cannot cover a growing surface

- **On the Analysis of Indexing Schemes** — Hellerstein, Koutsoupias, Papadimitriou — PODS 1997,
  pp. 249–256 — https://doi.org/10.1145/263661.263688 — `[V]` — the indexability model: a provable
  trade-off between storage redundancy and access overhead. Multidimensional range queries cannot
  all be "one scan" without combinatorially many orderings.
- **Designing Access Methods: The RUM Conjecture** — Athanassoulis, Kester, Maas, Stoica, Idreos,
  Ailamaki, Callaghan — EDBT 2016 — https://openproceedings.org/2016/conf/edbt/paper-12.pdf —
  `[V]` — read, update and memory overheads trade against each other; optimizing two pays the
  third. Layout-per-shape is the read-optimal corner; the bill is the write path.
- **Our own numbers are the empirical form of both**: the 590 KB cross-collection cascade (V14) and
  the 143× nested-array amplification (V19) are RUM's update overhead, measured.

### 9.3 What v2 actually taught — composition re-imports the planner

Even inside the feasible family, the moment the surface includes composition (`all`/`any` across
fields, filter-on-A sort-by-B without a covering compound), the answer is an **algebra over scans**
— v2's `IntersectCursor`, `MergeCursor`, `SkipScanCursor` — plus logic to choose among them. That
is a query planner and executor, hand-built: the thing five specs (016, 022, V14, V19, C16) were
independently constructing and V26 refused to keep building. **Layout did not fail on RocksDB;
layout succeeded and dragged compute back in through composition.**

### 9.4 The synthesis — a paper section

The closed surface turns the global layout-vs-compute choice into a **per-shape** choice: either
materialize the shape (a covering compound index *is* layout-per-shape — v3 still does this) or
delegate the residual composition to rented compute (Firebird), with the plan assertion bounding
what the rented compute may do. v2 and v3 are then the two extreme points of one design space over
one API and one declared surface — layout-maximal vs compute-rented — and § 9.2's bounds explain
why the frontier exists. This reframes the three-shredding benchmark (§ 7 thesis) from "we tried
two engines" to *one declared surface, two provable strategies for honoring it, measured* — with
SQLite (native JSON + expression indexes) as the intermediate point.


# Appendix A — Document databases on SQLite (2026-09-18)

Added after a second research pass, prompted by the question: *if Firebird had a JSON type, what
would change?* Answer: **document storage gets cheaper; nothing else moves.**

## A.1 The consensus, and it is unanimous

Every serious system stores **one opaque blob per document and projects indexed paths out**. Nobody
shreds documents; nobody answers queries through the engine's JSON functions at scale. Model S is
the mature answer, not a Firebird workaround.

**SQLite's own documentation recommends projected columns over expression indexes**
(https://sqlite.org/staleexpridx.html § 5):

> "If you never want there to be any possibility of encountering a stale expression index, then
> don't use expression indexes. **A good alternative is to create STORED generated columns** for
> expressions that you want to compute automatically, and then create indexes on those STORED
> generated columns."

Its worked example is a JSON document store. A STORED generated column over a JSON path **is** a
Model S slot, computed by the engine instead of by `ModelSExtractor`.

## A.2 The three systems worth studying

- **Firestore's mobile SDK** — the only design that gets multikey, mixed-type ordering, DESC and
  ranges onto SQLite, and it does so by **ignoring SQLite's JSON entirely**. Documents are opaque
  protobuf BLOBs; every index lives in one generic table
  `index_entries(index_id, uid, array_value, directional_value, document_key)` with values encoded
  as **order-preserving bytes**, `array_value` as the equality prefix and `directional_value` as the
  range suffix; disjunctions go to DNF + UNION; index builds run as an async backfiller with a
  high-water mark. **This is v2's RocksDB layout, re-hosted on a SQL engine — and it ports to
  Firebird unchanged.** See § A.5.
- **Couchbase Lite / LiteCore** — the most complete: Fleece binary documents, a JSON-to-SQL compiler,
  `fl_value()` custom functions, trigger-maintained unnest tables for arrays, and **one query shape
  with two physical plans** (an array index substitutes a table name for the `fl_each` virtual
  table). Documented cost: the file stops being a usable SQLite file, because ordinary tools lack
  the custom functions its indexes and triggers call.
- **Marten** (.NET on PostgreSQL) — the mature .NET articulation of the same trade: computed
  expression indexes versus **duplicated fields** (real projected columns), with the note that
  `DateTime` *forces* the duplicated column. Independent confirmation of the type argument.

**FerretDB is the cautionary tale.** MongoDB-compatible, SQLite backend GA in v1.10, removed in v2.0.
It created expression indexes and pushed down **only `_id` equality** — everything else scanned and
filtered in Go. Maintainers: the multi-backend abstraction "proved incompatible with creating
performant solutions". **The planner is the product; index DDL is the easy half.**

**Category note:** the nearest .NET analogue (`Shiny.SqliteDocumentDb`) was archived 2026-03;
**LiteDB has shipped no stable release since 2024-07**. The category's problem is abandonment.

## A.3 Measured SQLite facts (e_sqlite3 3.50.3 / SQLite 3.49.1, Windows, NVMe)

> **Provenance note, 2026-09-20.** These numbers were produced in the 2026-09-18 agent research
> session (committed 0517c91) — but **no probe code, raw output, or timeline row was persisted**.
> That is the same evidence shape as the withdrawn v32-verification document. Treat every figure
> in this table as **[U-measured]: plausible, environment stated, not reproducible from the repo**.
>
> **Superseded 2026-09-20 (Spec 042):** Replaced by checked-in harness `tests/Stow.Sqlite.Probe` under the identical Model S write shape and order-aggregate workload. Authoritative reproducible numbers are recorded in [`../../specs/042-sqlite-write-probe-and-durable-baseline/artifacts/write-probe.md`](../../specs/042-sqlite-write-probe-and-durable-baseline/artifacts/write-probe.md).

| Question | Answer |
|---|---|
| Is JSONB random-access? | **No.** "JSONB has O(N) time complexity for most operations … just like text JSON" (sqlite.org). Extraction is linear in **document size**. Postgres claims O(1); SQLite explicitly does not. |
| Do indexed JSON paths get statistics? | **Yes** — `sqlite_stat1` is populated for expression, generated-column and partial indexes, and the planner picks the selective one. **But `SQLITE_ENABLE_STAT4` is absent from the .NET bundle**, so only *average* rows-per-key: `status='draft'` (0.1%) and `'active'` (60%) are estimated identically. |
| Can arrays be indexed? | **No native multikey.** `json_each` never uses an index — measured `SCAN doc` for both the `EXISTS` and join forms: **5.7 ms at 20 k docs, ~285 ms extrapolated at 1 M**. An element table gives **0.98 ms** and O(log n). Generated columns forbid table-valued functions, so the declarative version is impossible at the DDL level. D. Richard Hipp: "Indexes are one-to-one … I think the answer to your question is probably 'no'." |
| Absent vs JSON null? | `json_extract` returns SQL NULL for both. Only `json_type()` distinguishes — **a second indexed expression per field**, i.e. `_n` by another name. |
| Unicode case-insensitive? | `NOCASE` is **ASCII-only** (measured: accented characters do not fold). **ICU is not in the Microsoft.Data.Sqlite bundle.** Options: fold in .NET into a derived field, or a custom collation that makes the file unreadable by any tool that has not registered it. |
| Exact decimal? | **None.** `decimal.c` is not in the amalgamation, so not in the bundle. Worse: Microsoft.Data.Sqlite maps `Decimal` to TEXT that **does not sort numerically**, so ranges and ORDER BY on money are silently wrong unless we own the encoding (scaled integers). |
| Durable write throughput | WAL + `synchronous=FULL`, one doc per transaction: **656 docs/s**. Batch 100: **17 243/s**. `synchronous=NORMAL` single: 4 474/s — but NORMAL "does lose durability … might roll back following a power loss". Group commit is mandatory, exactly as on Firebird (spec 023 L1). |
| Multiple writers? | One, permanently. `BEGIN CONCURRENT` is **branch-only** and has been for years. |
| Index matching | **Textual, no algebra.** Measured: the `->>` operator does **not** use an index built on `json_extract`; a generated-column index is matched only by **column name**. Mismatch = correct results, silent full scan. |
| Online index add | **`ALTER TABLE ADD COLUMN` cannot add a STORED column** — VIRTUAL only, or rebuild the table. |
| Useful ceilings | 2000 columns per table (vs our 80 slots); 1 GB max row, so 1 GB max document; 32 766 SQL variables. |
| Footgun | `BEGIN DEFERRED` that later writes returns `SQLITE_BUSY` **without honouring `busy_timeout`** (the busy handler is skipped when it could deadlock). Every write path must `BEGIN IMMEDIATE`. |
| p99 | Auto-checkpoint every 1000 pages runs on the committing thread — one commit in N is much slower unless checkpointing moves to its own thread. |

## A.4 Verdict on a SQLite port

**It would not remove any structural work.** Slots reappear as STORED generated columns, `_n`
reappears as a `json_type` index, `_a` reappears as a trigger-maintained element table, and group
commit is required either way. What changes is the *bill*:

**Gained:** engine-computed projections (no extractor), no slot ceiling (2000 columns), real binary
JSON storage, one NuGet package instead of 23 MB of natives, documented limits.

**Lost:** exact decimals, a real timestamp type, Unicode collations, four writers, plan statistics on
skewed fields (no STAT4), and robustness — every index becomes a textual contract between DDL and
query generation, where a mismatch is silent.

For a product whose pitch is correctness, trading a real type system for cheaper deployment is the
wrong trade. **V33 is not exposed on this axis** — the constraint that costs us (projection required,
no multikey) is identical on both engines.

## A.5 The one idea worth taking: Firestore-style index entries

Not a reason to switch engines — a candidate evolution **on Firebird**. Replace typed slot columns
with one index-entry table per collection, values encoded as order-preserving bytes, split into an
equality prefix and a range suffix.

- **Removes the slot ceiling** (32 string / 16 numeric / 8 timestamp / 8 boolean / 16 array).
- **Folds `_s`, `_n` and `_a` into one mechanism**, with multikey falling out naturally.
- **Gives mixed-type ordering and DESC** without per-type columns.
- **Costs:** per-column statistics disappear, so plan quality must be re-measured; ordering
  semantics move from Firebird's collations into our encoder — which is where v2's `IndexKey` and
  `KeyWriter` already put them, and that code exists on branch `rocksdb`.

This is v2's layout with a SQL engine underneath. Worth a spike before it is worth a decision.

---

## 10. Gap found 2026-09-23 — the KV-substrate literature is absent, and it is crowded

**This survey has no entry for any system that builds a relational or structured surface over an
ordered key-value store.** Searched: *record layer, foundationdb, phoenix, cockroach, yugabyte,
spanner, megastore, key-value.* **Zero hits.**

**That is the field the paper's claim 5 sits in**, and it is well published. The claim as drafted on
2026-09-23 — *"the same algebra was implemented on an LSM key-value store"* — **is not novel and
must be rewritten before it is submitted.**

### 10.1 What has to be read and cited

| System | What it is | Why it matters here |
|---|---|---|
| **FoundationDB Record Layer** (SIGMOD 2019, Chrysafis et al.) | structured records with **declared secondary indexes** over an ordered KV store, plus a **Cascades-style planner** | **The nearest prior art by a distance.** Declared indexes, ordered keys, index-as-access-path, stateless layer over a transactional KV store. **Read this first** |
| **Apache Phoenix** | SQL over HBase | SQL-over-KV as a product; skip scans and salted keys |
| **CockroachDB**, **TiDB**, **YugabyteDB** | SQL over RocksDB | literally relational algebra over an LSM store, with cost-based planners |
| **Megastore**, **F1**, **Spanner** | relational surfaces over Bigtable | the lineage the above descend from |

**None of this is in § 2's honest assessment**, which covers projection (Sinew, JSON Tiles), refusal
(PIQL, Firestore), capability publication (OData, DataGuides) and binding patterns — all of which are
about the **surface**. **The substrate literature is a separate axis and it was missed.**

### 10.2 What plausibly survives it

**Not** *"relational algebra over a KV store"* — that is the field, not a contribution.

The distinction to test against Record Layer specifically:

- **They reconstruct a general surface and then need a planner to bound its cost.** Record Layer has
  a Cascades planner; Cockroach and Yugabyte have full cost-based optimizers. **StowDB restricts the
  algebra so the cost class of every expressible query is knowable** — which is § 1's Bonsai finding
  pointing the same way: MongoDB built a Cascades optimizer over five years and deleted it.
- **Their records are typed.** Record Layer's are protobuf-defined. **StowDB's body is opaque and
  schemaless (V10) while the *query surface* is declared** — schemaless body, schema'd surface.
- **The restriction is published and enforced** — `_queryable`, refusal with an executable remedy,
  a per-query latency budget asserted in CI. That is claims 3 and 4, and it is a *contract* claim
  rather than a mechanism claim.

**Each of those three is a hypothesis until Record Layer has actually been read.** It may already do
one or two of them, and the survey's own rule (§ 7, *"claims to drop"*) applies.

### 10.3 Status

**Publish-blocking, at the same level as § 5's `[U]` items.** A systems paper that claims anything
about a KV substrate without engaging Record Layer invites a desk reject, and the honest version of
claim 5 cannot be written until that reading is done.

