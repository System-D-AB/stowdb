# 008 — The client and the server own their types

> **Status:** implemented 2026-10-24 (approved the same day, all tasks chosen; see `tasks.md` for what was done
> differently). Open questions answered below. **Decides from:** V3 (the wire is public and versioned; StowDB is
> usable from any language), V4 (.NET clients are typed), V16 (the storage layer stays testable without a host), V18
> and V22 (the console is a pure client of the public API), V68 (one engine, one name; the engine interface is
> layering, not a portability seam), V71 (only what is true is carried). **Depends on:** 001. **Followed by:** 007
> (the Explorer on `Stow.Client` only), and a client spec for applications that do not know their types (to come).

## Introduction

`Stow.Abstractions` is one project that two different sides of StowDB both depend on:

- **The server side** puts its internal contract there:
  - the engine interfaces `IStowEngine`, `IStowDatabase`, `IStowSecurityStore` and `IStowEngineMetrics`;
  - the storage requests and results, the catalogue records and 32 storage exceptions;
  - the wire query AST and its 1 200-line `QueryParser`;
  - name and index-declaration rules, and `DurabilityMode`.
- **The client side** takes its public types from there: `StowId`, `IdType`, `IndexKind`, `IndexState`, the
  `[Box]`, `[Database]`, `[StowId]` and `[Indexed]` attributes, `WriteOutcome`, `SaveResult`, `DocumentResult` and
  the Guid JSON converter.

The consequences:

1. **Every application using the .NET client takes the server's engine contract into its dependency graph.**
   `StowDB.Client` references `Stow.Abstractions`, so the package depends on a project that holds the server's
   internals, and that is not published as a package of its own.
2. **A change to the server's internals is a change to the client's dependency.** An engine interface gaining a
   method rebuilds and re-versions every client.
3. **The Explorer cannot be an ordinary application.** It references `Stow.Abstractions` beside `Stow.Client` (for
   `DevHandoff` and `IdType`), so it is held to a boundary no application would have.
4. **Applications write `using Stow.Abstractions;`** to reach the client's own attributes and id type (README,
   `engineering/client.md`).

The contract between the client and the server is the wire, defined in
[`../../../engineering/STOW-PROTOCOL.md`](../../../engineering/STOW-PROTOCOL.md) (V3). A shared assembly is a
second, hidden contract beside it. This spec removes it:
- **the client side owns the types an application uses**, in `Stow.Client`;
- **the server side owns its engine contract**, in a server-side project;
- **nothing is shared between them but the wire**, which conformance tests already hold both sides to.

Nothing changes on the wire, in storage or in behaviour.

## Requirements

### R1 — `Stow.Abstractions` is gone

- **R1.1** No project, folder, solution entry, namespace, `using` directive or package named `Stow.Abstractions`
  exists in the repository.
- **R1.2** Every type it held is moved to the client side, moved to the server side, copied to both, or deleted, as
  [`design.md` § 2](design.md#2-every-type-marked) marks it. No type is left unaccounted for.

### R2 — The client owns its types

- **R2.1** `Stow.Client` references no other StowDB project. The packed `StowDB.Client` package depends on no StowDB
  package.
- **R2.2** Every type an application needs to use the .NET client is declared in `Stow.Client`. These are the ids,
  the id type, the document attributes, the write outcomes and results, the index kinds and states, and the Guid
  converter.
- **R2.3** Those types keep their names and members. Application code changes only its `using` directive, from
  `Stow.Abstractions` to `Stow.Client`.
- **R2.4** The Roslyn analyzers still recognise the attributes. `Stow.Analyzers` matches them by name and needs no
  change. Its tests compile sample code against `Stow.Client` instead.

### R3 — The server owns its engine contract

- **R3.1** A server-side project, **`Stow.Engine`**, holds the contract between the HTTP host and the storage
  adapter: the engine interfaces, the storage requests, results and catalogue records, the storage exceptions, the
  wire query AST, and the name and index-declaration rules. It references nothing but the framework.
- **R3.2** `Stow.Engine` is referenced only by the server side: `Stow.Server`, `Stow.Storage.Crystal`,
  `Stow.Server.Local`, and the server's test projects. It is never referenced by `Stow.Client`, `Stow.Explorer`,
  `Stow.Analyzers` or anything they reference.
- **R3.3** The wire parsers (`QueryParser`, `AggregateParser`) move into `Stow.Server`, their only production user.
  The AST they produce stays in `Stow.Engine`, because the storage adapter consumes it.
- **R3.4** The layering in `engineering/storage.md` § 1 is unchanged. The storage projects do not reference ASP.NET
  Core (V16), and `Stow.Server` does not reference the adapter. Only the composition root joins them.

### R4 — Nothing retired is carried

- **R4.1** Types nothing uses are deleted, not moved (V68). Design § 2 lists the candidates. The compiler decides:
  a candidate the build still needs is moved, and this file records that.

### R5 — Development discovery belongs to the client

- **R5.1** `DevHandoff`, the note a development server leaves so tools can find it, moves to `Stow.Client`, beside
  the client options. Writing it (the sample host) and reading it (the Explorer) both go through the client.
- **R5.2** It keeps its behaviour. The file sits under the user profile, never in the working tree. Failure to write
  is swallowed, and a stale note is ignored.

### R6 — The wire replaces the shared assembly

- **R6.1** Where both sides declare a type that crosses the wire (`StowId`, `IdType`, `IndexKind`, `IndexState`,
  `SortDirection`), each side's declaration is checked against the protocol. A conformance test covers every value:
  - each id type creates a stow_box and reads back as the same `IdType`;
  - every index kind and state the server emits parses into the client's enum;
  - every id spelling the protocol accepts round-trips through the client's `StowId`.
- **R6.2** A value one side has and the other lacks fails R6.1's test, naming the value and the side.

### R7 — The boundary is enforced

- **R7.1** `Stow.Architecture.Tests` asserts:
  - no project is named `Stow.Abstractions`, and no source file uses that namespace;
  - `Stow.Client` references no StowDB project;
  - `Stow.Engine` references nothing but the framework;
  - `Stow.Engine` is referenced only by the allowlist of R3.2;
  - `Stow.Explorer` references `Stow.Client` only;
  - no source file in `Stow.Client`, `Stow.Explorer` or `samples/` uses the namespace `Stow.Engine`.
- **R7.2** Each assertion is shown failing once with a planted violation (playbook § 5), and the plant is recorded
  in `tasks.md`.

### R8 — Documents follow

- **R8.1** `README.md` and `engineering/client.md` show `using Stow.Client;`.
- **R8.2** `engineering/storage.md`, `engineering/server-host.md` and `engineering/explorer.md` name `Stow.Engine`
  and the client boundary as built.
- **R8.3** `product/decisions.md` gains dated addenda:
  - **V68:** the project list gains `Stow.Engine`; there is no shared contract assembly.
  - **V22:** the console is an application on the .NET client and references `Stow.Client` only.
- **R8.4** The drafted specs 002, 003, 005 and 006 that place new types in `Stow.Abstractions` are amended to name
  `Stow.Engine` (server-side types) or `Stow.Client` (client-side types). Each amendment is noted in its own
  `tasks.md`. Spec 007's open question 1 is marked resolved by this spec.

### R9 — Behaviour is unchanged

- **R9.1** The whole solution builds and every test passes. The count equals the count before, plus R6's and R7's
  new tests, minus none.
- **R9.2** HTTP and index conformance pass in both directions, and `STOW-PROTOCOL.md` is unchanged.
- **R9.3** A real run (playbook § 5): the sample seeds a local server through the client, and the Explorer connects
  through the client's `DevHandoff`.

## Out of scope

- New client capabilities: untyped documents, runtime-built queries, revision naming, missing admin calls. These are
  a client spec of their own, which 007 depends on.
- The Explorer's raw `Transport` calls and its rewrite (007).
- Any change to the wire, the storage layout, an endpoint or an error code.
- Renaming any public type other than its namespace.
- Native AOT or trimming claims for `Stow.Client` (design § 7).

## Open questions

> **Answered 2026-10-24.**
> 1. `Stow.Engine` (maintainer).
> 2. The root namespace `Stow.Client` (maintainer).
> 3. Not answered explicitly. The spec proceeds with the proposal, `DevHandoff` in `Stow.Client`. It is a move in
>    one place, if the maintainer decides otherwise.

1. **The server-side project's name.** The proposal is `Stow.Engine`: it holds `IStowEngine` and everything that
   crosses it, and V68 already calls that interface "the engine interface". The alternative is
   `Stow.Server.Contracts`, which describes the role but suggests a public contract, which it is not.
2. **The namespace of the moved client types.** The proposal is the root `Stow.Client`, so that one `using` serves
   an application. The alternative is a sub-namespace such as `Stow.Client.Model`.
3. **`DevHandoff` in the published client.** Shipping it in `StowDB.Client` lets any application find a local
   development server; it does nothing unless called. The alternative is keeping it out of the package and
   duplicating the ten-line reader in the Explorer.
