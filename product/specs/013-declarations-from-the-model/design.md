# 013 — Design

> Requirements: [`requirements.md`](requirements.md). Client work in `src/Stow.Client` and `src/Stow.Analyzers`;
> server work in `Stow.Server/Protocol` and `Stow.Storage.Crystal` (R8, R6.4, R6.5). Crystal is not touched.

## 1. Approach

The client already resolves every member's wire name and representation once, in `StowTypeMap` (spec 010). Declaring
is a second reader of that map. The attributes add what the map cannot know (which members are indexed, and how),
and a reconciler compares the resulting definitions with the server's. Nothing is derived twice: the analyzers read
the same attributes at build time, and the client reads them at run time through the same rules.

```
[Box] types ──► ModelDeclarations.For(type, database) ──► DesiredBox { box, IndexDefinition[] }   (database = the handle's, 014)
                                                        │
server ──► ListBoxes, ListIndexes ──► ActualBox ────────┤
                                                        ▼
                                              Reconciler.Plan  ──► DeclarationPlan (per item: Create | Present | Differs | Extra)
                                                        │
                                       PlanOnly? ───────┤──► DeclarationReport
                                                        ▼
                                             Apply (creates only) ──► WaitUntilReady? ──► DeclarationReport
```

## 2. Attributes (R1)

```csharp
public enum IndexDirection { Ascending, Descending }

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class IndexedAttribute : Attribute
{
    public IndexKind Kind { get; init; } = IndexKind.Equality;      // Equality or Range only (R1.2)
    public bool Unique { get; init; }
    public bool IgnoreCase { get; init; }
    public IndexDirection Direction { get; init; }
    public string? Name { get; init; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true)]
public sealed class IndexAttribute(string name, params string[] members) : Attribute
{
    public string Name { get; } = name;
    public IReadOnlyList<string> Members { get; } = members;
    public bool Unique { get; init; }
    public bool IgnoreCase { get; init; }
    public IndexDirection Direction { get; init; }
}
```

Usage:

```csharp
[Box("orders")]
[Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
public sealed class Order
{
    public Guid Id { get; set; }
    [Indexed] public Guid CustomerId { get; set; }
    [Indexed] public OrderStatus Status { get; set; }
    [Indexed(Kind = IndexKind.Range)] public DateTime PlacedAt { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
}
```

The client's `IndexKind` keeps its five wire names, because the server publishes them. The attribute accepts only
`Equality` and `Range`. `ModelDeclarations` refuses `Unique`, `Compound` or `Multikey` as `Kind` with
`StowMappingException`, naming `Unique = true`, `[Index]` or the array member as the way to say it. When it builds
the `IndexDefinition`, it sends `kind` as the server expects for what the declaration is (R1.2).

## 3. Derivation (R2)

`ModelDeclarations` (new, `Stow.Client/Mapping`) walks a `[Box]` type through `StowTypeMap`:

- **Paths.** `StowTypeMap.Path(memberChain)` already gives wire paths for queries (010). A dotted member string
  from `[Index]` is resolved member by member against the CLR type, and `[]` steps into an enumerable's element type.
  An unknown member raises `StowMappingException` naming the type and the member. STOW008 says the same at build time.
- **Types.** One table, `DeclaredTypes.Of(Type clr, StowConventions conventions)`, implements R2.2. It unwraps
  `Nullable<T>` and enumerables, gives `isArray` for the latter, and asks the conventions how an enum is written. It is
  also the source of R11.2's test table.
- **Names.** The default name rule (R1.5: `ix_` and the path, `.` and `[]` as `_`) lives in one function,
  `IndexNames.For(path)`, which the analyzers copy for STOW008 and a test holds equal.

The result per type is a `DesiredBox`: the stow_box name (`[Box]`) and an `IndexDefinition` per index, for the
handle's database (R3.2), built exactly as a hand declaration would be (R3.6). So both paths send identical requests.

## 4. Reconciling (R3, R4)

```csharp
internal static class Reconciler
{
    public static DeclarationPlan Plan(IReadOnlyList<DesiredBox> desired, IReadOnlyDictionary<(string Db, string Box), ActualBox> actual);
}
```

- **Reading.** For the handle's database: `ListBoxesAsync` (014), then for each desired stow_box that exists,
  `ListIndexesAsync` (009's typed reader).
- **Comparing (R4.1).** `IndexDefinition` and the server's `IndexInfo` are normalised into one record,
  `IndexShape(kind, unique, direction, fields: [(path, declaredType, isArray, foldInvariant)])`, and compared by value.
  The server's spellings (`Ascending`, `FOLD_INVARIANT`, `Unique` as a kind when `unique` is true) map onto the
  client's in one place, `IndexShape.From(IndexInfo)`. A field the server publishes and the client does not set
  (`position`) is not compared.
- **Applying.** The database must exist: a missing one is one `Refused` item (`not_found`), and nothing under it
  is attempted (R4.3). Then, in order, stow_boxes and indexes. Each create that answers
  `409 already_exists` (R8) re-reads that one item and compares again (R3.5). Any other refusal is recorded as
  `Refused` with the server's `StowErrorDetails`. The call goes on to the next item: one forbidden stow_box does not
  hide the state of the others.
- **Waiting (R5.3).** Created indexes on non-empty stow_boxes are built in the background (`202 Accepted`). The
  reconciler polls `ListIndexesAsync` with backoff until each is `Ready` or `Failed`, or until the timeout passes, which
  is reported, not thrown.

## 5. The report (R5)

```csharp
public sealed record DeclarationReport(IReadOnlyList<DeclarationItem> Items)
{
    public bool InAgreement => Items.All(i => i.Outcome is DeclarationOutcome.Created or DeclarationOutcome.Present or DeclarationOutcome.Extra);
    public void ThrowIfNotInAgreement();
    public override string ToString();   // one line per item, for logs
}

public enum DeclarationOutcome { Created, Present, Differs, Extra, Refused, NotReady }

public sealed record DeclarationItem(
    string Database, string Box, string? Index,
    DeclarationOutcome Outcome,
    IndexDefinition? Model, IndexInfo? Server, StowErrorDetails? Error);
```

`Extra` is in agreement: the model does not object to indexes other applications declared.

## 6. Changing an index (R6)

There is no swap (amended 2026-10-25). The server's `_swap` endpoint and `CrystalDatabase`'s swap are deleted, along
with the client's `SwapIndexAsync` and the `Retired` and `Swapping` states. `Differs` items carry a message naming the
change path: give the new definition a new name, declare, then drop the old.

**Re-planning (R6.5).** The executor already refuses to read an index dropped after its plan was built
(`StalePlanException`), because the index's entries are gone. Each query path in `CrystalDatabase` now takes one
catalogue snapshot for translating, planning and executing. `ExceptionMap.GuardQuery` runs a query again on a fresh
snapshot when it meets `StalePlanException`, up to three attempts. That covers query, count and aggregate; explain
does not execute.

## 6a. The startup step (R12)

`StowDatabaseBuilder` (014) gains `Declare(params Type[])`, `Declare(Assembly)` and an optional
`Action<StartupDeclareOptions>` (`OnDiffers`, `WaitUntilReady` with its timeout). `OnDiffers` defaults from the
environment when unset (R12.4). Each call
appends to a `StowDeclarationRegistration` held in the container: the database key and the types.

`StowDeclarationService` (internal) implements `IHostedLifecycleService`. Its `StartingAsync` runs before any
hosted service's `StartAsync`, so before the web server listens. For each registration, in order, it resolves the
keyed `IStowDatabase` and calls `DeclareAsync`. Then it applies R12.4–R12.5: it throws
`StowDeclarationException` to fail the start, or logs and continues. The service is added to the container only when
some registration asked, so an application that never calls `.Declare` has no hosted service from StowDB.

The default for `OnDiffers` is read from `IHostEnvironment.IsProduction()` when the service starts, not when it is
registered. The client package gains a dependency on `Microsoft.Extensions.Hosting.Abstractions` for these two
interfaces only.

## 7. "Already exists" (R8)

`StowErrorMiddleware.Map` maps `DatabaseAlreadyExistsException`, `BoxAlreadyExistsException` and
`IndexAlreadyExistsException` to `409 already_exists`, as 011 mapped `DocumentExistsException`. The protocol's
`already_exists` row widens to "a database, stow_box, index or document". The tests that expect `conflict` for these
change; the error-contract test keeps the table honest.

## 8. Analyzers (R9)

- **STOW001** treats a member as indexed when it has `[Indexed]` or leads an `[Index]` on its type.
- **STOW003** treats a sort as covered when the member has `[Indexed(Kind = Range)]` with a matching direction, or when
  an `[Index]` has the filtered member first and the sorted member second, in the sort's direction. That is the
  server's covering rule (V32, V33.1).
- **STOW007** (new): an `[Indexed]` member whose type is not in R2.2's table, or `IgnoreCase` on a member that is not a
  string.
- **STOW008** (new): an `[Index]` member name that resolves to nothing, or an index name used twice on one type.

The analyzers keep their own copy of R2.2's table. They are a build-time tool and cannot call the client. A test feeds
both copies the same CLR types and requires the same answers.

## 9. Documents

- `engineering/client.md`: a section, *Declaring from the model*, covering the attributes, the derivation table, the
  call and its report, plan-only, waiting, changing an index (a new name, then a drop), and where to call it (R7.2).
- `engineering/STOW-PROTOCOL.md`: § 3's `already_exists` widened; the `_swap` row deleted.
- `product/decisions.md`: V77, and a dated addendum to V13 withdrawing the swap.
- Spec 012: R4 amended to declare through `DeclareAsync`.

## 10. What this design deliberately does not do

- It does not drop or rename anything.
- It does not infer an index from a query or from usage. An index is declared because the model says so.
- It does not keep a second definition anywhere (a fluent builder, a list of registered types, a JSON file).
- It does not check roles in the client. The server's `forbidden` is reported as sent.

## 11. Risks

- **Comparing definitions.** A difference in how the server spells a definition, and the client reads it, would
  report a true match as `Differs`. Mitigated by one normalisation function and a round-trip test: declare every kind
  of index from attributes, read it back, and require `Present`.
- **Background builds.** On a large stow_box, `WaitUntilReady` can take long. The timeout is the caller's, and a
  timeout is reported as `NotReady`, not thrown.
- **Changing an index on a large stow_box** builds the new index in full while the old one serves; the build's cost is
  the change's cost, and both indexes are maintained by writes until the old one is dropped.
