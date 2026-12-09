# Paper plan — the pragmatism of StowDB, and the improvements the paper carries

> **Status: research plan, not a decision.** Written 2026-09-20 from the 2026-09-19 discussion of
> the four surviving claims ([`2026-09-18-literature-survey.md`](2026-09-18-literature-survey.md) § 7
> plus the gradual-schema framing). Nothing here binds design; improvements proposed below become
> specs before they become code.

---

## 1. What kind of paper this is

**An industrial / experience systems paper, not a research-prototype paper.** The strength is a
shipping, measured, conformance-tested system with an opinionated contract and honest failure
stories — exactly the shape CIDR and the industrial tracks of VLDB/SIGMOD/ICDE/EDBT exist for. The
weakness is that every *individual* mechanism has prior art (survey § 7 "claims to drop"), so a
research-track framing invites a novelty rejection. The paper's novelty is the **contract as a
whole, enforced and measured**, plus one benchmark and one formalized discipline.

**Working title (revised 2026-09-20 after title discussion):**
*Store Anything, Query What You Declared: The Design and Implementation of a Document Database on
an Embedded SQL Engine.*

Alternates kept: *"StowDB: A Document Database Where Every Query Is a Contract"* (named-system
style, better for CIDR); *"The Gradual Schema: Declared Indexes as the Query Surface of a Document
Database"* (leads with claim 4; riskiest — sounds like a theory paper).
**Rejected: "A Theory and Implementation of a Mongo-like Document Store."** "Theory" promises
theorems the paper does not contain (the formal results are cited, not contributed — survey § 2.4);
"Mongo-like" defines the work by a competitor, invites "why not MongoDB?", and is wrong in the
load-bearing dimension (the data model is Mongo-like; the query surface is deliberately not).
"Mongo-like in structure, Firestore-like in discipline" goes in the abstract and the repo README
tagline — discovery for developers — never the title.

**Publication mechanics (2026-09-20):** the paper publishes alongside the GitHub release — arXiv
preprint first (citable, venue-independent; README links it), venue submission on its own clock.
The paper is **reference-self-contained**: zero `engineering/internal/` citations (public-repo
rule); every claim rests on `[V]`-verified literature and measurements reproducible from the
public tree — which makes the remaining `[U]` verification pass and the public benchmark harness
(I3) publish-blocking, not merely paper-blocking.

**Thesis (one sentence):** When the substrate physically cannot scan documents, the closed query
surface stops being a policy and becomes a contract — and that contract (gradual schema, refusal
with an executable remedy, published capabilities, per-query cost assertions) is enforceable,
testable, and cheap in exactly the way an open surface is not.

## 2. The four claims, mapped to sections

| # | Claim (from survey § 7 + discussion) | Prior art it must engage | Paper section |
|---|---|---|---|
| 1 | **Forced closed surface** — embedded SQL engine with no JSON type as system of record; projection is the *only* access path. PIQL/Firestore *chose* refusal; Firebird *imposes* it | Sinew (can still answer slowly), Oracle JSON (native type), SQLite/Postgres (JSONB) | § 3 Architecture |
| 2 | **Write-path index-maintenance benchmark** — no existing benchmark measures what V27 promises | NoBench (one insert query), YCSB (no structure), Kamsky TPC-C (transactions, not index cost) | § 5 Benchmark |
| 3 | **Per-query cost contract in CI** — plan class + latency budget asserted per published shape; build fails on regression | SQLite Query Planner Stability Guarantee (engine-wide, untested per query); Gu/Soliman/Waas DBTest 2012 | § 4 Enforcement |
| 4 | **Gradual schema with executable remedies** — the index set as a partial, type-checked, growable schema; every refusal names a remedy, and the conformance suite *executes the remedy and verifies it works* | Access schemas (Fan/Geerts/Libkin), Mior's thesis, dataspaces "pay-as-you-go", OData capabilities | § 2 The contract |

**Claims the paper explicitly does not make** (pre-empting the reviewer): refusal-as-interface is
PIQL's; index-declaration-as-legality is binding patterns (1995); publishing the surface is OData /
DataGuides; typed-column projection is Sinew. State each and cite it — the survey § 2 has the list.

## 3. Paper skeleton

1. **Introduction — the Bonsai hook.** MongoDB built a Cascades optimizer over ~5 years and deleted
   it between 8.1 and 8.2 (survey § 1, primary-source verified). The best-resourced document
   database could not sustain a hand-built planner. StowDB's answer: rent a 30-year-old one and
   close the surface so the rented planner is only ever asked questions it answers well. Target
   market: small/mid .NET teams, correctness first, 2 500–4 000 saves/s (V27), not web scale.
2. **The contract (claim 4).** Store anything; query what you declared. The index set as a gradual
   partial schema — typed and enforced exactly where you query, free elsewhere. Refusal by name
   with a remedy; `_queryable` publishes the answerable surface; every published shape carries a
   50 ms budget (V32). The key sentence: *production incidents come from the query nobody knew was
   slow, and this contract makes that query unrepresentable.*
3. **Architecture (claim 1).** Model S on Firebird embedded: opaque body + declared paths projected
   into typed slot columns (`_d`/`_s`/`_n`/`_a`); V24 three-state null; the write gate (4 workers,
   K=50) as the concurrency bound because embedded async yields no threads (measured — the
   026 async probe). Position against Sinew: they project automatically and can still answer
   unprojected paths slowly; we require declaration and *cannot* answer otherwise — the substrate
   has no JSON type. Include the 035 war story (provider default no-wait transactions; 308/400
   concurrent saves failing raw; CAS decided in C#) as evidence that correctness claims need
   adversarial measurement even on a mature engine.
4. **Enforcing the contract (claims 3 + 4).** Three layers, all in the repo today: (a) the SQL
   catalogue — one shape × index config → one template → one asserted plan class (030/031), build
   fails on plan regression; (b) the oracle conformance suite — 1 240 generated shapes, expected
   *full id sets* computed independently, zero wrong rows, and **every refusal's remedy executed
   and verified** (036); (c) the index conformance matrix, mutation-proven (038 failed 8/8 on the
   unfixed build). The "test agreed with the bug" story (sort silently ignored, count still right)
   motivates oracle-over-counts.
5. **The benchmark (claim 2).** Define the write-path index-maintenance benchmark: saves/s and
   per-document latency as a function of (index count × index kind [scalar/compound/unique/CI/array]
   × document size × array cardinality), durability on. Run it over **three shreddings, one API**:
   key-per-index-entry on an LSM store (v2/RocksDB, branch `rocksdb`), projected typed columns on
   embedded SQL with no JSON type (v3/Firebird, main), native binary JSON + expression indexes
   (SQLite — to be built, § 5 below). SQLite answers the reviewer's first question — "why not
   SQLite JSONB?" — with a number instead of an argument.
   **Canonical workload (added 2026-09-20, from the user's framing): the order aggregate** —
   header, N line items (variable cardinality), shipping, payment; one save = one business
   transaction. Report throughput in **business transactions/s, not rows/s**, and include a
   **normalized-PostgreSQL reference column** at equal durability (orders + order_lines +
   shipments in one transaction, equivalent indexes): 2 500–4 000 aggregate saves/s corresponds
   to ~40 000+ indexed relational row-writes/s, and the read-back is a point lookup vs a
   three-way join. The honest sentence the table supports: **our write amplification is
   proportional to the declared query surface; theirs is proportional to the schema.** This
   pre-answers "but Postgres would just be faster" and gives D10 (document = DDD aggregate =
   unit of atomicity) its quantitative form. Headline table: same order, four systems.
6. **Where the design breaks — measured honestly.** JSON Tiles names projection's failure mode
   (heterogeneous/evolving structure); we quantify ours: slot-pool exhaustion curve (32/16/8/8),
   `mixed_types` refusal behaviour under drift, reclaim-on-exhaustion (V33.2) cost. A paper that
   measures its own failure mode buys credibility for every other number.
7. **Related work.** Survey §§ 2–4 are this section, already verified. Note explicitly: no
   peer-reviewed literature on the Firebird optimizer exists (survey § 4) — we are publishing the
   first third-party measurements of it under a document workload.
8. **Lessons / conclusion.** Refusal is adoptable when the refusal hands you the fix (Firestore
   precedent); async on embedded buys composition, not threads; oracle beats expectation; measure
   the mechanism you're about to pay for (savepoint gate: shipped at a measured 106 %, would have
   been rejected at 200 %).

## 4. The improvements the paper introduces (each becomes a spec first)

The user asked for "a bit of improvements" — new content, not just description. Ranked by
paper-value per unit of work:

1. **I1 — Shape-driven index advisor.** The refusal already names the missing index; the advisor
   ranks *proactive* suggestions from observed document shapes + slot statistics (the v2
   observed-shape sampler idea, revived read-only). Turns the biggest adoption objection
   (declare-first friction) into a workflow: write documents → `GET _advisor` → declarations ranked
   by observed cardinality and shape frequency. Modest engineering; strong "pragmatism" story;
   ties to Mior's thesis (physical design *is* the query surface) as the manual-vs-recommended
   contrast.
2. **I2 — Refusal dry-run (`_explain` for illegal queries).** Today `_explain` refuses where
   `_query` refuses. The improvement: for a refused shape, return the full would-be contract —
   the declaration that legalises it, the plan class it would get, the budget it would carry —
   computed without executing. This makes the gradual schema *navigable* and is the formal
   completion of claim 4: the remedy stops being a string and becomes a typed object the client
   (or the .NET analyzer at build time) can apply.
3. **I3 — The benchmark harness as an artifact** (claim 2's deliverable): open, self-verifying
   (oracle-checked results, not just timings), with the three-engine matrix. Publishing the
   harness is the standard mitigation for self-defined-benchmark suspicion.
4. **I4 — CI that enforces the contract.** The paper says "asserted in CI"; the repo has **no CI
   workflow today**. Before submission this must exist — conformance suites + plan assertions +
   convention tests on every push. Without it, claim 3 is a claim about a discipline, not a system.

Deliberately *not* proposed: dev-mode body scans (reopens C1 and the substrate can't do it —
the forcedness of the surface is claim 1), aggregation, full text. The paper's § 6 owns those as
scope, not as future work hand-waving.

## 5. Work the paper requires before any number is publishable

| Item | Why it blocks | Size |
|---|---|---|
| **Forced writes ON** — [`FirebirdEngine.cs:246`](../../../../src/Stow.Storage.Firebird/FirebirdEngine.cs) still creates `forcedWrites: false` | Every published saves/s figure is otherwise a buffered-write number; V27/G2 explicitly say durable. This is the G2 debt, now paper-blocking | Small change + re-measure |
| **SQLite comparison implementation** | Claim 2's third column; the "why not SQLite?" answer | The big one — a bounded `IStowEngine` implementation, write path + the benchmark's query shapes only, not the full product |
| **RocksDB (v2) runnable for the benchmark** | Third shredding; exists on branch `rocksdb`, needs the harness pointed at it | Medium |
| **CI (I4)** | Claim 3 | Small |
| **Heterogeneity/drift measurement** (§ 3.6) | The honesty section | Medium |
| **Citation verification pass** | Survey marks `[U]` entries "do not cite without checking" | Small, mechanical |

## 6. Venue and framing choice

- **CIDR** — best fit for the opinionated-contract framing; design papers with measurements and
  lessons are the house style. Check the current cycle's deadline.
- **VLDB industrial track (PVLDB rolling)** — best fit if the benchmark (§ 5) becomes the paper's
  centre of gravity; monthly submission windows suit an uncertain finish date.
- **SIGMOD industrial / EDBT industrial** — fallbacks with the same shape.
- **VLDB Experiments & Analysis** — only if we invert the paper: three shreddings measured, system
  as vehicle. More work, cleaner novelty.

Recommendation: write for CIDR shape first (contract + enforcement + one strong benchmark section);
the same material re-cuts to VLDB industrial if the cycle misses.

## 7. Reviewer risks, stated now

1. **"Each piece exists."** Answer in § 2/§ 7 by citing the piece and claiming only the enforced
   synthesis + the benchmark + the measurements.
2. **"Self-defined benchmark."** Publish the harness (I3); include YCSB/NoBench runs where they
   apply so the new benchmark is an extension, not a replacement.
3. **"Why Firebird?"** Answer honestly: embedded, mature MGA engine, real planner, no JSON type —
   the *absence* is the experimental condition. The no-peer-reviewed-literature fact cuts both
   ways; own it.
4. **"Single node, modest throughput."** V27 is the stated envelope; the market section (§ 1) does
   the work. Do not defend scale we did not build.
5. **Anything measured with forced writes off.** Fix before submission (§ 5); state the durability
   configuration in every table.

---

## 8. Addendum 2026-09-23 — the algebra section, and a fifth claim

**This plan predates V42 by one day.** V42 (2026-09-21) made the query surface a **restricted
relational algebra** and declared that algebra the contract; § 3's eight-section skeleton has no
place for it, and `2026-09-22-stowdb-relational-algebra.md` was written marked *"source for the
paper's algebra section"* — a section that does not yet exist in the plan.

### 8.1 A new § 2.5, between the contract and the architecture

**§ 2 says *store anything, query what you declared*. § 2.5 says what a query *means*.**

The algebra is **single-relation, negation-free, aggregation-free**, with ordering and limit —
*restricted relational algebra*, not Codd's. § 3 of the algebra document states the three honest
departures (bag semantics for `take`, τ as an ordered-relation operator, three-valued nulls) and
the paper should carry them rather than let a reviewer find them.

**The load-bearing sentence:** the closed surface is not "MongoDB minus features" but **a restricted
algebra chosen so the cost class of every expressible query is knowable** — which is the only reason
V32's 50 ms budget can be stated at all. That converts § 2's contract from a policy into a formal
property, and it is what claim 3's per-query cost assertions actually rest on.

### 8.2 The fifth claim — and it is the defence of claim 1

| # | Claim | Prior art it must engage | Section |
|---|---|---|---|
| **5** | **The contract is a property of the algebra, not of the engine** — the same algebra was implemented on an LSM key-value store with no tables, no SQL and no planner, and needed no reformulation | Sinew and JSON Tiles are column-projection designs; binding patterns (1995) is a *logical* restriction with no substrate claim; no prior work implements one document-query contract over both a projected-column SQL substrate and an ordered-key LSM | **§ 2.5 + § 3** |

**Why this matters more than it sounds.** Claim 1 is *"the substrate physically cannot scan
documents, so refusal becomes a contract."* **The obvious reviewer objection is that the
contribution is an artifact of choosing Firebird.** Claim 5 answers it with a second substrate
rather than an argument.

**The mechanism to state in the paper:** a table was never the definition of a relation. Under
Model S the relation is materialised as typed slot columns; on ordered keys **the index entry *is*
the relation** — `[0x02][index_id][enc(k₁)…][enc(id)]` is a set of tuples over named attributes.
**One relation per declared index.** The document never enters the algebra; it is a value fetched by
id once the algebra has finished. **So C1/V30 is not a restriction on queries — it is the statement
of which relations exist**, and a field with no declared index cannot be named because it is in no
relation.

**Two useful consequences the paper can show rather than assert:**

- **The operators become properties of the layout.** σ is a key range; τ is free when the range
  pins every key field; ∧/∨ are merges of sorted streams. Measured on the same 1 746 080-document
  corpus, `categories contains 11468` is **31,9 s** on projected columns and **0,1 ms** on ordered
  keys.
- **The one surface divergence is explained by the formalism, not excused.** Firebird projects every
  declared path into a slot column, so `c_type eq 5` answers 322 618 documents even though no index
  leads with `c_type`. On ordered keys the entry *is* the projection, so the query is refused. **Same
  algebra, different relation sets, both correct** — and the difference is *derivable*, which is the
  sort of thing a formalism is for.

### 8.3 What claim 5 may not say, and the work that would change that

**Two implementations are not two verifications.** The ordered-key implementation has been compared
against Firebird on **seven shapes** — five as counts, one as an exact id set, one a declared
divergence — and **no composition but the production query has been compared at all.**

**So claim 5 is about expressiveness, not correctness**, and § 8.3 of the algebra document says so
in the same words. Phrased as *"implemented on a second substrate without reformulation"* it is
defensible today. Phrased as *"verified across two engines"* it is not.

**This makes the second implementation's correctness work publish-relevant**, alongside § 5's
existing `[U]` items and the public benchmark harness. **If the two-substrate comparison becomes
exact-id-set over the full surface, claim 5 strengthens from a formalism argument into a measured
one** — and the benchmark of § 3.5 already runs over three shreddings, so the corpus and harness
exist.

**One risk to state in § 7.** The second implementation is an internal experiment on a non-shipping
branch. A paper claiming substrate independence on the strength of unreleased code invites *"show
it"*. Either the artifact is public at publication, or claim 5 is stated as an internal replication
with its evidence bounded — **and § 1's reference-self-contained rule means it cannot be cited
from `engineering/internal/` either way.**

---

## 9. Addendum 2026-09-23 — claim 4 sharpened, and the title defended

**The user's formulation, which is better than the plan's:** *"keep throwing documents in the store,
there is no algebra if no index; then I create an index — that's the schema for the algebra."*

**§ 3.2 currently frames the gradual schema as a schema over *data*** — *"typed and enforced exactly
where you query, free elsewhere."* True, and it invites the one-line rejection: **"isn't that just
optional indexes?"** Every database has optional indexes.

**The answer is that it is a schema over the *algebra*, not over the data:**

| | drop the index |
|---|---|
| PostgreSQL, MongoDB | the query is **slower** — an index is a **performance** structure |
| StowDB | the query is **unaskable** — an index is an **existence** statement |

**A schema says what exists. Here an index says what exists.** That is the sentence claim 4 should
be built on, and the paper can put it in a table with two rows.

### 9.1 It unifies claims 1, 4 and 5

The plan currently carries these as three separate contributions. **They are one mechanism seen
three ways:**

| | |
|---|---|
| **claim 1** | the substrate **cannot** scan documents, so refusal is forced rather than chosen |
| **claim 4** | therefore the index set is a **schema**, not a tuning knob — it decides what exists |
| **claim 5** | and that is a property of the **algebra**, since a second substrate with no tables reaches the same place |

**Reviewers reward one idea with three consequences over three ideas.** The paper should say this
explicitly rather than let the connection be inferred.

### 9.2 It defends the title

§ 1 keeps *"The Gradual Schema: Declared Indexes as the Query Surface of a Document Database"* as
the **riskiest** alternate — *"sounds like a theory paper"*.

**Under § 9 that title is the most accurate of the three**, because the gradual schema is not a
framing of the work but a literal description of it: `…/indexes` is the schema declaration,
`_queryable` is the derived signature, and the algebra's expressible set is a function of the first.
**The risk was that the title promised theory the paper lacked.** With V42 the paper now has the
formalism the title implies — restricted relational algebra, stated with its three honest
departures from Codd.

**Not a recommendation to retitle.** A note that the objection recorded on 2026-09-20 was against a
paper that had no algebra section, and the paper acquired one the following day.

### 9.3 The base case is a result, not an edge case

*"No algebra if no index"* is nearly right, and the exception is worth a paragraph rather than a
footnote.

**With zero indexes the algebra has exactly one relation — `D` — and one usable attribute, the id.**
`ids`, `after`/`take` and `sort by id` all work. **And under V44 the id is UUIDv7, so that relation
carries time**: `created between T1 and T2` is a seek and a sequential read **with no index at
all**, because the boundary ids are synthesisable from the timestamps.

**So the gradual schema starts at one relation that is also a clock, and each declared index adds
one.** Worth saying because *"declare or you get nothing"* reads as a harsher bargain than the one
the system actually offers — and the free time-range query is the kind of concrete thing a reader
remembers.

### 9.4 And it disambiguates `_shape`

| endpoint | what it is |
|---|---|
| `…/indexes` | the **schema declaration** |
| `_queryable` | the **derived signature** — which σ, which ⋉ are well-typed |
| `_shape` | **observed structure of the stored data** |

**`_shape` is the odd one and the paper should say so.** The first two describe what can be said;
the third describes what happens to be stored. **Reading `_shape` as a schema would be inferring
structure from data, which is exactly what V10 refuses** — and a reviewer who sees three
introspection endpoints will ask which one is the schema.

---

## 10. Addendum 2026-09-23 — the algebra moves to the front, and claim 5 is rewritten

**Two things from the user, one of which corrects § 8 written earlier the same day.**

### 10.1 The algebra is a section, not a subsection

§ 8.1 proposed the algebra as a **§ 2.5**. **It should be § 3, before the architecture.** The
ordering carries the argument:

```
2. the contract        store anything, query what you declared
3. the algebra         what a query MEANS — a subset of SQL, stated
4. architecture        two substrates that implement it
```

**Put that way, Model S and the ordered-key layout are both *implementations of § 3*** rather than
the design with a formalism attached afterwards. V42 says exactly this — *"the SQL that Firebird
executes is an implementation of that algebra, not the definition of it"* — and the section order
should say it before the prose does.

**Write the algebra in SQL-like notation.** V42's own sentence is *"a document database on top of a
subset of SQL"*, the operators map one-to-one, and a reader who sees `σ`, `τ`, `⋉` without a
`WHERE`/`ORDER BY`/`EXISTS` column beside them will read it as decoration. **§ 6 of the algebra
document already has that mapping table.**

### 10.2 Claim 5, as drafted in § 8.2, is not novel

**§ 8.2 said the second implementation shows *"the contract is a property of the algebra, not of the
engine"*, evidenced by *"an LSM key-value store with no tables, no SQL and no planner"*.**

**Relational algebra over an ordered KV store is a crowded, well-published field**, and the survey
had **no entry for any of it** — now recorded as survey § 10. FoundationDB **Record Layer**
(SIGMOD 2019) is structured records with **declared secondary indexes** over an ordered KV store
**with a Cascades planner**; Phoenix, CockroachDB, TiDB and YugabyteDB are SQL over KV stores.
**Claim 5 as written would be desk-rejected against Record Layer alone.**

**The rewrite, and it is a better claim:**

| | |
|---|---|
| **not** | *"the algebra runs on a KV store"* — that is the field |
| **but** | **they reconstruct a general surface and then need a planner to bound its cost; StowDB restricts the algebra so the cost class is knowable without one, and publishes the restriction as the contract** |

**That points the same way as § 3.1's Bonsai hook** — MongoDB built a Cascades optimizer over five
years and deleted it; **Record Layer has one.** The claim is not the substrate. **It is the refusal
to need a planner**, and the second substrate is evidence the refusal is not a Firebird artifact.

**And the user's second half is the surface direction:** Phoenix, Cockroach and Yugabyte expose
**SQL**; Record Layer exposes a **record API** over **protobuf-typed** records. **StowDB exposes a
document database with an opaque, schemaless body (V10) and a declared query surface** — schemaless
body, schema'd surface. Whether that combination is unclaimed **is a hypothesis until Record Layer
is read**, per the survey's own § 7 discipline.

### 10.3 A SQL-subset query text — three questions, not one

The user's example is **`where Id eq '300f333'`** — note `eq`, not `=`. **That is a textual rendering
of the existing algebra, not SQL**, and the three readings have different answers:

| | |
|---|---|
| **SQL as the wire** | **decided against** — V3/V16 make the wire HTTP/JSON, OpenAPI-described so non-.NET clients are generated rather than written |
| **A query *text* syntax as an alternative encoding** | **open, and a real product question.** It needs a parser, which the protocol has never had; `QueryText.Render` already exists on the test side, so the rendering direction is solved and only parsing is new. **Would need its own spec and a V-decision** |
| **SQL-like notation in the paper** | **yes, and § 10.1 asks for it** — free, and it is how § 3 becomes readable |

**The middle row should not be smuggled in via the paper.** A paper that shows SQL-like query text
while the product speaks JSON has described a system that does not exist.

### 10.4 Consequence for § 5

**Survey § 10's reading list joins § 5's publish-blocking items.** Claim 5 cannot be written honestly
until Record Layer has been read, and it is the one piece of prior art that could take two of the
three surviving distinctions with it.

---

## 11. Addendum 2026-09-23 — § 3's content, and one correction the formalism forced

**The user's framing for the algebra section:** *state the algebra as a subset of SQL, lay out the
index key physical structure and make them relations — **an index is a relation by which you can see
a document***.

**That last clause is the section's thesis sentence.** It should appear in the paper in roughly those
words.

### 11.1 The shape of § 3

| | |
|---|---|
| **3.1** | The algebra, in SQL-like notation beside the operator symbols. Restricted: no ¬, no γ, no cross-collection ⋈. The three honest departures from Codd (bag semantics for `take`, τ, three-valued nulls) stated here, not discovered by a reviewer |
| **3.2** | **The physical key structure, both substrates, on the page.** `[0x02][index_id][enc(k₁)…][enc(id)]` beside `π_{s_a,s_b,doc_id}(S)`. **"The index is a relation" is hand-waving until the bytes are shown** |
| **3.3** | **An index is the relation through which a document is visible.** `I_x ⊆ dom(k₁)×…×dom(id)`; every query is `π_body( D ⋈_id σ_p(I_x) )`; **`D` is never restricted on anything but its own id** |
| **3.4** | The eight operators, mapped. Adding a row is a V-decision |

**§ 3.3 is where the gradual schema stops being a slogan.** A field in no `I_x` cannot be named;
declaring an index is how it enters one. **Claims 1, 4 and 5 all reduce to that line**, which is
§ 9.1's unification arriving with a formal statement behind it.

### 11.2 The correction: "single-relation" is imprecise, and the precise version is better

**V42.3 says the algebra is *single-relation*, and the paper should not repeat it.**

That is exact under Model S — `S` is one wide table 1:1 with `D`, so two predicates on different
slots are one σ over one relation. **It is not exact on ordered keys**, where they are two relations
combined by a **join on id**.

> **The algebra permits exactly one join predicate — equality on `id` — and only between relations
> derived from the same collection.**

**True of both substrates** (Model S is the degenerate case where the join collapses to ∧), and it
states what V14 actually forbids: **not joins, but joins across collections.**

### 11.3 Why the correction earns its place — it carries the cost argument

**An id-join between id-ordered streams is a merge: linear, streaming, no buffering.**

**That is the whole of why the cost class is knowable.** The algebra has *one* join and that join has
*one* plan. Remove the restriction to `id` and the join is general, the plan is not obvious, and a
cost-based optimizer becomes necessary — **which is § 1's Bonsai finding from the other end.**
MongoDB needed a Cascades optimizer because its surface admitted joins that had no obvious plan;
StowDB does not, because its one join always does.

**This is the sharpest available answer to § 10.2's Record Layer problem.** Record Layer has declared
indexes over ordered keys *and a Cascades planner* — because its surface is general enough to need
one. **The distinction is not the substrate, and not even the declaration. It is the arity of the
join.**

### 11.4 And the formalism predicts where the bugs were

**A merge join requires sorted inputs.** The ordering flag — true only when a range pins *every* key
field, since entries are ordered by (value, id) — **is the precondition of the algebra's only join**,
not an optimisation hint.

**The second implementation's correctness report records four defects, "all silent", with the single
root cause *"streams were assumed id-ordered and were not."*** In § 11.2's terms, every one of them
was a violation of that precondition.

**§ 6 of the skeleton is "where the design breaks — measured honestly", and this belongs there**:
a formalism that predicts the location of the bug class found by independent differential testing is
doing work a reviewer can check. It is also, honestly, an argument *for* the restriction — one join
means one precondition means one place for this class of defect to live.

### 11.5 Source consolidated, and one piece of evidence added

**§§ 8, 9 and 11 above were drafted against three separate addenda to the algebra document, written
across one day, which overlapped: two showed the key structure and two said the document is not in
the algebra.** They are now **one section — § 8, *The index is the relation*** — with § 9 (*the index
set is the schema*) kept separate because it is a different claim. **Cite § 8, not § 10.**

**One thing was missing from all three drafts and belongs in paper § 3.2**, because it converts an
assertion into evidence:

> **A thirty-year-old relational optimizer accepted the key space as a relation without
> modification.** Calcite planned against the ordered-key layout unchanged, because
> `TranslatableTable` requires **a row type and a way to scan** — it never required a table. The
> schema declares *"the box's declared indexed members plus `id`"*: **the relation, not the
> document.**

**That is the cheapest available demonstration that a table and a relation are not the same thing**,
and it costs one paragraph. It is also the only part of the two-substrate work that is a
*demonstration* rather than a claim — § 8.9's caveat still applies to everything else, since two
implementations are not two verifications.

---

## 12. Note 2026-09-23 — the portability question, answered generically

**A question § 2 should answer before a reviewer asks it:** *if the algebra is substrate-independent,
why not implement the same discipline as a layer over an existing general-purpose store?*

**The algebra is portable. The contract is not.** § 8 of the algebra document shows the operators
carrying across two substrates without reformulation — so the mechanism is not the obstacle. What
does not carry is the property claim 1 rests on:

> when the substrate **physically cannot** scan documents, the closed surface stops being a policy
> and becomes a contract.

**On any store with an unrestricted scan path, the restriction degrades from *cannot* to *will
not*.** Three consequences, none of which depend on which store it is:

| | |
|---|---|
| **The restriction moves into the layer** | it is a convention, and a convention holds only for callers who use that layer. Another writer against the same data is unconstrained |
| **Two planners, neither owned** | the layer declares what is answerable; the underlying engine independently chooses a plan. Forcing an access path narrows this and does not close it |
| **The latency promise becomes unsayable** | V32 asserts a cost class. A cost class cannot be asserted over execution that something else selects |

**The honest framing is *forced* versus *chosen*.** Prior systems that refuse (survey § 2) chose to;
this design has the choice made for it by the substrate, and that is the difference the paper
claims — not that refusal is novel, but that it is **structural rather than conventional**.

**Stated as a property, not as a comparison.** The argument is about what any substrate with an
open scan path can promise, and naming systems would turn a structural point into a competitive one
and invite a reviewer to defend them rather than assess the claim.

