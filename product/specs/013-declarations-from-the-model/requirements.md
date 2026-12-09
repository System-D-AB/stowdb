# 013 — Declaring stow_boxes and indexes from the model

> **Status:** implemented 2026-10-25 (approved 2026-10-25, all tasks chosen; open questions answered; R6 amended the
> same day: no swap; see `tasks.md`). **Decides from:** V1 (the
> query surface is closed), V4 (.NET clients are typed), V12 (no migrations), V13 (index names are aliases; amended here: no swap), V33.1 (one direction per index), V71 (one
> way), V73 (the client series, item 3 in part), V75 (the client owns serialization), V76 (declared types are kept).
> **Proposes:** V77 (§ *Decisions*). **Depends on:** 010, 011, 014 (declaring is a method of a database handle).
> **Changes:** 012 (the sample declares through this), `engineering/STOW-PROTOCOL.md` § 3.

## Introduction

A StowDB application must declare indexes before it can query (V1). Today the .NET client gives it two
half-measures:

- **`[Indexed]` describes and does nothing.** The analyzers read it, so STOW001 warns on a filter over a field without
  `[Indexed]`, and STOW003 on a sort without a range index. But no call applies it. An application that marks a field
  `[Indexed]` and queries it is refused at runtime with `index_required`, while its build was clean.
- **Declaring by hand repeats the model.** `IndexDefinition` takes the field's wire path and declared type as strings,
  which the client already knows from the type (spec 010). A renamed property, or a changed naming convention, leaves
  the declaration naming a field no document has.

`[Indexed]` itself is thin. Its kind is a free string, documented as "equality, range, unique, multikey, spatial,
etc." (there is no spatial index). It cannot say `ignoreCase`, a name or a direction, and there is no way to declare
a compound index.

This spec makes **the C# model the one definition** of an application's stow_boxes and indexes, and gives the client
**one explicit call** that brings a database into agreement with that definition. The call adds what is missing,
leaves what agrees alone, and **reports and never touches** what differs or what the model does not mention.

An index is changed by declaring a new one beside it and dropping the old (R6). The `_swap` endpoint that V13 once
promised answered `200` and did nothing; it is deleted here, and so is the race it exposed: a query planned on an
index dropped before it read answered `500`.

Declaring safely needs the server to say "already exists" in its own words. Since 011, `conflict` means only a stale
revision (V76), yet an existing database, stow_box or index still answers `409 conflict`. 011 missed this; it is
fixed here (R8).

## Requirements

### R1 — The attributes are the definition

- **R1.1** `[Box("name")]` on a class makes it a document type that can be declared. A type without `[Box]` is not
  declared.
- **R1.2** `[Indexed]` on a property declares a single-field index on it. The property is of the `[Box]` type, or of a
  class embedded in it at any depth (*amended 2026-10-25, maintainer's option A*): `[Indexed]` on `Address.City`
  embedded as `ShipTo` declares an index on `shipTo.city`; on `OrderLine.Sku` embedded as the array `Lines`, on
  `lines[].sku`. A class embedded at two paths gives an index for each (`ix_shipTo_city`, `ix_billTo_city`); a class
  that contains itself is walked once. Its parameters are typed:
  - `Kind`: `IndexKind.Equality` (the default) or `IndexKind.Range`, and no other. The server's other kinds follow
    from the declaration: `unique` from `Unique`, `compound` from more than one field, `multikey` from an array
    member. `Compound`, `Unique` or `Multikey` given as `Kind` is refused by name, naming the parameter that
    expresses it;
  - `Unique`, `IgnoreCase` (string members only), `Direction` (`IndexDirection.Ascending` by default);
  - `Name`, optional (R1.5).

  The free-string constructor is removed.
- **R1.3** `[Index(name, members…)]` on a class declares a **compound** index, of two or more members, in order.
  Members are named with `nameof`, a dotted path for a nested member, and `[]` for an array's elements
  (`nameof(Order.Lines) + "[]." + nameof(OrderLine.Sku)`). It takes `Unique`, `IgnoreCase` and `Direction`.
  `AllowMultiple = true`. *Amended:* an `[Index]` of one member is refused by name (STOW008, `StowMappingException`). A
  single-field index is `[Indexed]` on its property (R1.2), so there is one way to declare each kind.
- **R1.4** There is no second way to define an index from C#: no fluent builder and no registration list.
  `IndexDefinition` remains for applications that declare by hand (R3.6).
- **R1.5** An index declared by `[Indexed]` without a `Name` is named `ix_` followed by its wire path, with each
  `.` and each `[]` written as `_`, and runs of `_` written once: `ix_customerId`, `ix_shipTo_city`,
  `ix_lines_sku`. The rule is stable: the same model always gives the same names. A compound `[Index]` always
  carries its name (R1.3). Two indexes of one stow_box that would get the same name are refused by name when the
  model is read, and by STOW008 at build time.

### R2 — An index field is derived from the member

- **R2.1** The field's **path** is the member's wire name as the client writes it (spec 010: `[StowField]`, then
  `[JsonPropertyName]`, then the naming convention). Nested members give dotted paths, and array elements give `[]`.
- **R2.2** The field's **declared type** follows from the member's CLR type:

  | CLR type | Declared type |
  |---|---|
  | `string`, `char` | `string` |
  | `byte` … `long`, their unsigned forms, `float`, `double`, `decimal` | `number` |
  | `bool` | `boolean` |
  | `DateTime`, `DateTimeOffset` | `timestamp` |
  | `Guid` | `guid` |
  | an enum | `string` under the by-name convention (the default), `number` under the numeric convention |
  | `T?` | as `T` |
  | `T[]`, `List<T>`, any `IEnumerable<T>` but `string` | as `T`, with `isArray: true` |

- **R2.3** A member whose type has no declared type (an object, a dictionary, an array of arrays, `object`) is refused
  by name before anything is sent (`StowMappingException`), and flagged at build time (R9).
- **R2.4** `IgnoreCase` on a member that is not a string is refused by name, as the server would refuse it.

### R3 — One explicit call brings a database into agreement

- **R3.1** `IStowDatabase.DeclareAsync(IEnumerable<Type> types, DeclareOptions? options = null, CancellationToken ct)`
  and `DeclareAsync(Assembly assembly, …)`, which declares every `[Box]` type in the assembly. Each returns a
  `DeclarationReport` (R5).
- **R3.2** The database is the handle's (014): every type passed is declared in that database. A type names its
  stow_box, never its database (014 R3), so the same types can be declared in several databases.
- **R3.3** Declaring happens only when asked: by this call, or by the opt-in startup step of a database registration
  (R12). Never on first use of a stow_box, and never by registering a database alone.
- **R3.4** It reads the server's state first (stow_boxes, then each stow_box's indexes) and then makes only the
  changes R4 allows.
- **R3.5** Several processes calling it at once reach the same state. A create that answers `already_exists` (R8) is
  read back, and counted as present when the definitions agree.
- **R3.6** `IDocumentBox<T>.CreateIndexAsync(IndexDefinition)` stays for hand declaration. It and `DeclareAsync` send
  the same request for the same index.

### R4 — It adds; it never removes or rewrites

| What the model says | What the server holds | What the call does | Reported as |
|---|---|---|---|
| a stow_box | none | creates it | `Created` |
| a stow_box | one | nothing | `Present` |
| an index | none of that name | declares it | `Created` |
| an index | one of that name, the same definition (R4.1) | nothing | `Present` |
| an index | one of that name, another definition | **nothing** | `Differs`, with both definitions |
| nothing | an index the model does not mention | **nothing** | `Extra` |
| a stow_box or index | — | the server refuses | `Refused`, with the server's error |

- **R4.1** Two definitions are the same when their kind, uniqueness, direction, and ordered fields (path, declared
  type, `isArray`, collation) are equal, after the server's spellings are read as the client's (`Ascending` is
  `asc`, `FOLD_INVARIANT` is `ignoreCase`).
- **R4.2** The call never drops an index or a stow_box, and never replaces an index.
- **R4.3** Declaring never creates a database, whatever the options or the environment. A database that does not
  exist is reported as one `Refused` item with the server's `not_found`, and nothing under it is attempted. A
  misspelt database name therefore fails rather than creating an empty database. Creating a database is an
  administrator's act, done explicitly with `Admin.CreateDatabaseAsync` (it needs `admin`, `STOW-PROTOCOL.md` § 1).
  Declaring needs only `owner` on a database that exists.

### R5 — The report says everything, and can be a plan

- **R5.1** `DeclarationReport` lists every stow_box and index the model names, and every `Extra` one, each with its
  outcome (R4), its database and stow_box, and for `Differs` the model's and the server's definitions.
  `InAgreement` is true when nothing is `Differs` or `Refused`.
- **R5.2** `DeclareOptions.PlanOnly` reads and reports what the call would do, and writes nothing. It needs only the
  `reader` role.
- **R5.3** `DeclareOptions.WaitUntilReady` (with a timeout) waits for every `Created` index to be `Ready`, so a caller
  does not serve queries an index still building would refuse. An index that is `Failed` is reported with the server's
  reason.
- **R5.4** `report.ThrowIfNotInAgreement()` raises `StowDeclarationException`, listing each `Differs` and `Refused`,
  for applications that must not start against a database that disagrees with them.

### R6 — An index is changed by declaring a new one, never in place

*Amended 2026-10-25 by the maintainer: the swap of the first draft is withdrawn (V13 addendum). Queries choose an
index by its field, never by its name, so keeping a name on a new definition buys nothing. The cost of a change is
building the new index, which is the same either way.*

- **R6.1** There is no swap and no replace call. An application changes an index by giving the new definition a new
  name (`[Indexed(Unique = true, Name = "ix_email_unique")]`). The next `DeclareAsync` creates it beside the old
  one, and reports the old one `Extra`. The old index is dropped, by an operator or with
  `IDocumentBox.DropIndexAsync`, when the new one is ready. While both exist, writes keep both current and queries
  are answered; nothing is ever without an index.
- **R6.2** A new definition under an existing name is `Differs` (R4): the server holds one definition per name, so it
  is never declared in place. The report's message for `Differs` names the way out: a new name, then a drop.
- **R6.3** A change of `IgnoreCase` or of a field's type cannot be declared beside the old index. The server refuses a
  second index on a path with another fold (`collation_mismatch`) or another type (`mixed_types`). Such a change is
  reported `Refused` with the server's error, whose remedy says to drop the old index first. Between that drop and
  the new declaration, queries on the field are refused with `index_required`, and the documentation says so.
- **R6.4** The `_swap` endpoint, which answered `200` and did nothing, is deleted with the client's `SwapIndexAsync`
  and the unused `Retired` and `Swapping` index states (V68).
- **R6.5** A query planned on an index that is dropped before it reads is planned again on the current catalogue and
  answered, never failed. (A drop during a query used to answer `500`; the change path above makes that race
  common.)

### R7 — Roles are the server's

- **R7.1** Creating stow_boxes and indexes needs `owner` on the database. The client does not check roles. A
  `forbidden` from the server is reported as `Refused` with the server's error, which names the role needed.
- **R7.2** The documentation says where the call belongs: at startup in development, and as a deploy step with an
  owner credential in production, where the application itself usually runs as `writer`.

### R8 — The server says "already exists"

- **R8.1** Creating a database, a stow_box or an index whose name exists answers `409 already_exists`, not
  `conflict`. The message names the existing one. `conflict` keeps its single meaning (V76).
- **R8.2** `STOW-PROTOCOL.md` § 3 widens `already_exists` to databases, stow_boxes and indexes.

### R9 — The analyzers read the same definition

- **R9.1** STOW001 (filter on an unindexed member) and STOW003 (sort without a fitting index) count compound
  `[Index]` declarations: a member is indexed when it leads a compound index, and a sort is covered when the compound
  index fits the filter and sort as the server's rule says.
- **R9.2** A new STOW007 reports, at build time, an `[Indexed]` member whose type has no declared type (R2.3), and
  `IgnoreCase` on a member that is not a string (R2.4).
- **R9.3** A new STOW008 reports an `[Index]` naming a member that does not exist, or an index name used twice in one
  stow_box.

### R10 — Its users follow

- **R10.1** The shop sample (012) creates its database explicitly with `Admin.CreateDatabaseAsync` (R4.3), then
  declares its stow_boxes and indexes with `DeclareAsync` on its database handle, and prints the report. 012's R4 changes to say so.
- **R10.2** `engineering/client.md` documents the attributes, the derivation table, the call, the report, the plan,
  waiting, changing an index (a new name, then a drop), and where to call it.

### R11 — Verification

- **R11.1** Tests against `StowLocal`:
  - the first call creates every stow_box and index, and a second call reports all as `Present`;
  - an index changed on the server by hand is reported `Differs` and left alone;
  - an extra index is reported and not dropped;
  - a database that does not exist is reported `Refused` (`not_found`) and is not created;
  - two concurrent calls both end in agreement;
  - `PlanOnly` writes nothing;
  - `WaitUntilReady` returns with every index `Ready`;
  - a changed definition under a new name is created beside the old, the old reported `Extra`, and queries and writes
    are answered while the old is dropped (R6.1, R6.5);
  - a change of `IgnoreCase` beside the old index is reported `Refused` with `collation_mismatch` (R6.3).
- **R11.2** A test that every row of R2.2 produces the declared type the server publishes for it, and one that each
  R2.3 type is refused.
- **R11.3** Analyzer tests for R9.
- **R11.4** Startup tests (R12), in a test host:
  - a registration with `.Declare` creates what is missing before the host reports started;
  - a `Differs` stops the start under `Stop`, and logs and continues under `Warn`;
  - a `forbidden` stops the start, naming the role.

### R12 — The opt-in startup step

- **R12.1** `AddStowDatabase(…)` (014 R5) returns a builder with `.Declare(params Type[] types)` and
  `.Declare(Assembly assembly)`, each callable more than once. A registration with no `.Declare` declares nothing.
- **R12.2** When the host starts, before it reports started and before it serves requests, the step runs
  `DeclareAsync` once for each registration that asked, with that registration's connection and credential.
  Registrations run one after another, in registration order.
- **R12.3** `DeclareOptions` for the step are set on the builder (`.Declare(…, o => { … })`). `WaitUntilReady` is on
  by default, so the application does not serve queries an index still building would refuse.
- **R12.4** What a `Differs` does is the registration's choice: `OnDiffers = Stop` fails the start, listing every
  `Differs`; `Warn` logs each one and continues. The default is `Stop` in the `Production` environment and `Warn`
  in any other, read from the host's environment.
- **R12.5** `Refused` (including `forbidden`, and a database that does not exist, R4.3) and `NotReady` always fail the
  start, with the server's error and the
  role it names. An application that must start without declaring does not ask for the step.
- **R12.6** The report is written to the host's log at `Information`: one line per item.

## Decisions

**V77 (proposed) — The model is the definition; declaring adds and reports, never removes.** A .NET application
defines its stow_boxes and indexes once, on its types, with attributes the analyzers and the client both read. One
call on a database handle declares what is missing and reports everything else. An opt-in startup step runs the
same call per registered database. It never drops an index, never replaces one, and never runs unless asked. A
definition that differs stops a production start, or warns elsewhere. An index is changed by declaring a new one under
a new name and dropping the old (V13 addendum); there is no swap.

## Out of scope

- **Dropping indexes the model no longer names.** Another application may use them. They are reported as `Extra`, and
  dropping is the operator's call.
- **Declaring without being asked** (on first use, or merely by registering a database). R3.3 rules it out; the
  startup step is opt-in (R12).
- **Migrations of documents** (V12). Declaring an index never rewrites a document.
- **Other languages.** The wire already takes declarations; generated clients (V4) are a separate question.
- **Database-level settings and principals.** Only stow_boxes and indexes are declared.

## Open questions

All answered by the maintainer on 2026-10-25:

1. **The default index name:** `ix_` and the wire path (R1.5).
2. **Creating the database:** never. Declaring does not create a database, in any environment; a missing database is
   refused (R4.3). The recommendation (create in development) was not taken.
3. **The swap and `ReplaceIndexAsync`:** first answered "in this spec"; then **withdrawn** by the maintainer the same
   day. There is no swap; an index changes by a new name and a drop (R6).
4. **An opt-in startup step:** yes, per database registration, on top of 014 (R12).
5. **The attribute's kinds:** `Equality` and `Range` only; the rest follow from the declaration (R1.2). Whether the
   server keeps `unique`, `compound` and `multikey` as kinds stays the open kinds question from 011.
