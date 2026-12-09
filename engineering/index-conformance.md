# Index conformance suite (`tests/Stow.Index.Conformance`)

> Companion to [`http-conformance.md`](http-conformance.md): that suite generates over the **query** surface; this
> one generates over the **index** surface: the declaration input space, how many indexes name a field, document
> shape × index configuration, predicate pairs, and the lifecycle walk. The core assertion is **invariance**: what can
> be written and what every operator returns must not depend on how many indexes name a path.

## What the suite guarantees

- **Two buckets for declarations:** every generated declaration is accepted and observable, or refused by name with a
  remedy: never `5xx`, never accepted-then-unusable. Refusals that name a corrective action are retried with it
  applied. No refusal leaks storage internals.
- **Multiplicity invariance of writes:** write outcomes are compared across the `single`, `single+compound`,
  `single+2×compound` and `compound-only` configurations, for all **eight type forms** (`string`/`number`/`boolean`/
  `timestamp`, each scalar **and** array), against corpus boundary values.
- **Composition:** every field crossed with one other under `all`/`any`, including scalar × array and array × array,
  compared as id sets against the HTTP conformance oracle (reference, never copy); a composition that cannot be
  planned is refused by name.
- **Aggregate invariance:** an aggregate's answer is the definition's ([`algebra.md` § 7](algebra.md)), whichever
  index serves it: single ascending, single descending, leading a compound, second in a compound behind an equality
  every document satisfies, and unique.
- **Lifecycle:** overlapping declaration, drop → `index_required` (no scan fallback), redeclare, and a change of index (declare beside, drop the old)
  queryable throughout (V13; read by an explicit worker thread).
- **Direction and collation are behaviour:** whole-index direction (V33.1), equality follows the index's fold,
  `collation_mismatch` on fold cross-talk.
- **The answerability oracle** (Group G): a declaration-driven predictor of whether a shape answers at all, derived
  from the decision record (V30, V33.1), and `_queryable` is cross-checked against it rather than trusted.

## How to run it

```powershell
# Full run (part of the normal dotnet test run):
dotnet test tests\Stow.Index.Conformance

# By dimension (xUnit traits):
dotnet test tests\Stow.Index.Conformance --filter Dimension=Declaration
dotnet test tests\Stow.Index.Conformance --filter Dimension=Multiplicity
dotnet test tests\Stow.Index.Conformance --filter Dimension=Lifecycle
dotnet test tests\Stow.Index.Conformance --filter Dimension=Direction
dotnet test tests\Stow.Index.Conformance --filter Dimension=Oracle
dotnet test tests\Stow.Index.Conformance --filter Dimension=Coverage

# By type form (theory display names carry the form):
dotnet test tests\Stow.Index.Conformance --filter "DisplayName~timestamp[]"
dotnet test tests\Stow.Index.Conformance --filter "DisplayName~number"

# Against a server that is already running:
$env:STOW_CONFORMANCE_TARGET = "http://localhost:5500"
dotnet test tests\Stow.Index.Conformance
Remove-Item Env:STOW_CONFORMANCE_TARGET
```

Against an external target the fixture creates its own uniquely named database (`ixconf_<run-id>`), works only inside
it, drops it on completion, and refuses to start if the database cannot be created. The coverage report records the
run context, so a filtered or externally targeted run cannot be mistaken for a full one.

## How to add a dimension

1. Add the generator under `Generators/`: cases carry their **declared expected outcome** in the generator, never
   inferred from the run (that is the difference between a test and a recording).
2. Add the suite under `Suites/` with a `[Trait("Dimension", "…")]`.
3. Add a floor to `CoverageAndBaselineTests.Floors_PerDimension` so the dimension cannot silently shrink.
4. If the dimension has refusals, extend `Matrix/declaration-refusals-baseline.json`, deliberately: the set-equality
   assertion exists so that membership changes are a reviewed diff.

## What it does NOT cover

- **Performance.** No latency assertions; V32's 50 ms promise belongs to the load harness.
- **Auth.** The fixture supplies the credential (in-process) or the target's own auth applies (external); `401`/`403`
  behaviour belongs to the server's authorization tests.
- **The query surface itself:** `field × operator × argument` belongs to the HTTP conformance suite; this suite
  consumes its oracle and classifier, and its corpus boundary values.
- **Operator results across multiplicity configurations, and declaration on a populated stow_box.** Their cases seed
  `null` arrays, which StowDB refuses at write (V54), so they are not asserted here.
- **Unique-index semantics** (V48: a unique index requires a value) and **compound-prefix semantics**: StowDB answers
  a compound's non-leading member only together with an equality on its leading member, and `_queryable` does not
  advertise it alone ([`storage.md`](storage.md)). This suite asserts neither.
- **Per-type traits:** xUnit theory rows cannot carry traits, so per-form filtering uses display names
  (`DisplayName~timestamp[]`), not a `Type=` trait.

## Reading the report

The coverage report (`index-coverage.md`) is rewritten on every run: declaration cases generated / accepted /
refused, the multiplicity × shape combination count, lifecycle transitions, and the run context (in-process or
external target). The committed refusal baseline lives in `Matrix/declaration-refusals-baseline.json` and is
asserted by set equality.
