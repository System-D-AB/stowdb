# 020 — The .NET client as a NuGet package

> **Status:** approved 2026-12-13, all tasks chosen (see `tasks.md`). **Decides from:** V3 (the wire is public), V4 (the .NET client is typed: the query
> builder, the analyzer and result semantics), V69 as amended (the release carries the server and tools archives),
> V73 (the client is brought to correctness first), V75 (the client owns serialization). **Proposes:** V81
> (§ *Decision proposed*). **Depends on:** 002 (the release and its version), 018 (the guide, which starts from the
> package once it is published).

## Introduction

An application uses StowDB from .NET by referencing `StowDB.Client`. Today there is no package to reference: the
client exists only as a project in this repository, and the guide's C# examples reach it through a project reference.

A trial `dotnet pack` for 2.0-rc1 (2026-12-13) shows the projects are not ready to be packed:

- **`StowDB.Client`** packs, but holds `Stow.Client.dll` alone. Its author is `Stow.Client` (the assembly name). It has
  no licence, readme, icon or project URL, no XML documentation (so no IntelliSense) and no symbols.
- **The analyzer is not in it.** An application that installs the client does not get the compile-time checks that
  V4 names as one of the three reasons the .NET client exists.
- **`StowDB.Analyzers`** does not pack at all: its output is never placed in `analyzers/`, so the package is empty and
  NuGet refuses it (NU5017).

The client is already independent of the server: `Stow.Client` and `Stow.Analyzers` reference no project, and their
only packages are four `Microsoft.Extensions.*` abstractions (and Roslyn, for the analyzer, privately). Nothing holds
that true: a later change could add a reference to a server project and the package would carry it. **This spec makes
the client one complete, independent package and adds the checks that keep it so.**

The ids `StowDB`, `StowDB.Client` and `StowDB.Analyzers` were free on nuget.org on 2026-12-13.

## Requirements

### R1 — One package

- **R1.1** The .NET client ships as **one package, `StowDB.Client`**. It carries `lib/net10.0/Stow.Client.dll`, its XML
  documentation, and the analyzer and code fixes at `analyzers/dotnet/cs/Stow.Analyzers.dll`. Installing it gives an
  application the client, IntelliSense and the build-time checks with one reference.
- **R1.2** `Stow.Analyzers` is **not packed on its own** (`IsPackable` false). No other project in the repository is
  packable.
- **R1.3** The package targets `net10.0` only.

### R2 — Independent of the server

- **R2.1** `Stow.Client` references **no project**, except `Stow.Analyzers` as an analyzer only (its output goes into
  the package's `analyzers/` folder; the client's assembly does not reference it). `Stow.Analyzers` references no
  project.
- **R2.2** The package's dependencies are **exactly** `Microsoft.Extensions.DependencyInjection.Abstractions`,
  `Microsoft.Extensions.Http`, `Microsoft.Extensions.Options` and `Microsoft.Extensions.Hosting.Abstractions`. Roslyn
  stays private to the analyzer and is not a dependency. Adding a dependency is a decision, made in this list.
- **R2.3** No type of the server, the storage layer or SystemD.Crystal appears in the package. The client declares its
  own types (V75 and spec 008).
- **R2.4** A repository guard holds R2.1 to R2.3 (`Stow.Architecture.Tests`): it reads the project files and the packed
  `.nuspec`, and fails when either names something outside the lists above.

### R3 — What the package says about itself

- **R3.1** Metadata: authors **System D AB**; licence expression `Apache-2.0`; project URL
  `https://github.com/System-D-AB/stowdb`; repository `https://github.com/System-D-AB/stowdb.git`, type `git`, with
  the commit; the icon `assets/logo/stowdb-mark-ink-128.png`; tags `stowdb document-database database client`; a one-sentence description.
- **R3.2** A **package readme**, `src/Stow.Client/README.md`, shown on nuget.org: what StowDB is in two sentences, the
  install line, one complete example (connect, declare, save, query), and links to the guide and the release. Its
  example is checked like the guide's: the code shown is the code an example runs (spec 018 R6).
- **R3.3** Deterministic, source-linked build (`ContinuousIntegrationBuild` when packing; the SDK's built-in Source
  Link for GitHub), and a **symbols package** (`.snupkg`) beside the `.nupkg`.
- **R3.4** The package's version is the release's version: `2.0.0-rc1` for 2.0-rc1, the same as the server and tools
  archives (V69). The assembly's informational version is the same string.

### R4 — Making it

- **R4.1** `scripts/pack.ps1 -Version <v>` writes `StowDB.Client.{v}.nupkg` and `StowDB.Client.{v}.snupkg` to
  `artifacts/nuget/`. `scripts/pack.bat` calls it.
- **R4.2** The script **does not publish.** Pushing to nuget.org is the maintainer's step, with the maintainer's API key,
  written in `CONTRIBUTING.md` (*Releasing*): `dotnet nuget push` of both files, and a reminder that a published
  version cannot be deleted, only unlisted.

### R5 — Proven as a user gets it

- **R5.1** A test packs the client into a temporary folder, creates a **new console project outside the repository**
  that references `StowDB.Client` from that folder (and nuget.org for its dependencies), builds it, and runs it against
  a real server: it connects, declares a type, saves a document and reads it back by a query.
- **R5.2** The same test builds a second program with a negated query (`!p.Active`) and expects the build to fail with
  **STOW002**: the analyzer arrived with the package.
- **R5.3** The test lists the package's files and expects exactly R1.1's set (plus the readme and icon).

### R6 — Documents

- **R6.1** `README.md` and `docs/guide/01-start.md` show the install line,
  `dotnet add package StowDB.Client --prerelease`, in place of building the client from the repository.
- **R6.2** `engineering/client.md` names the package, its one dependency list (R2.2) and that the analyzer is inside it.
- **R6.3** The guide's C# examples keep their project reference: they test the code in this repository, and R5 tests
  the package.

## Decision proposed

**V81 — The .NET client is one NuGet package, `StowDB.Client`, independent of the server.** It carries the client and
its analyzer; it references no StowDB server, storage or kernel code, and its dependencies are a named list of
`Microsoft.Extensions.*` abstractions; it is versioned with the release. Why: an application installs one thing to get
everything V4 promises, and the client's independence is what makes it a client of the public wire (V3) rather than a
piece of the server.

## Out of scope

- **Publishing** to nuget.org, and reserving the `StowDB.*` prefix there: the maintainer's steps, in the maintainer's
  account.
- A CI pipeline that packs and publishes on a tag.
- Other target frameworks (open question 1).
- The client's open defects from spec 018 (findings 2 to 5).

## Open questions

1. **`net10.0` only, or also `net8.0`?** *Answered 2026-12-13: `net10.0` only, as recommended.* Recommended: `net10.0` only. It is the current long-term release; the client
   and the analyzer are tested on it alone, and a second target doubles what must be proven.
2. **Undocumented public members.** *Answered 2026-12-13: counted and recorded, as recommended.* The package ships XML documentation, and members without a `<summary>` show no
   IntelliSense. Recommended: count them at the start (A0) and record the number; filling them in is not this spec's
   work, and the build does not fail on them.
