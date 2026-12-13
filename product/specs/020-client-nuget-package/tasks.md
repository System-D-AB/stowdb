# 020 — Tasks

> Requirements: [`requirements.md`](requirements.md). **Approved 2026-12-13, all tasks chosen; implemented 2026-12-13**
> on the branch `020-client-nuget-package`. Nothing is committed: that needs the maintainer's go-ahead.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts; the number of public members of `Stow.Client` without a
  `<summary>` (open question 2). *Tests: 1,629, from 018's close (D4 and the `in` fix), on the same tree. Undocumented:
  30 of 108 public types and 265 of 321 public properties have no `<summary>` (counted by reflection against the
  generated XML; the build does not report them, because `.editorconfig` sets CS1591 to a suggestion).*
- [x] **A1** Open questions 1 and 2 answered in `requirements.md`. *Both as recommended.*

## B — The package

- [x] **B1** `Stow.Client.csproj`: metadata (R3.1), XML documentation, readme and icon packed, deterministic build and
  symbols package (R3.3). *Source Link is the SDK's own; `scripts/pack.ps1` sets `ContinuousIntegrationBuild`.*
- [x] **B2** The analyzer inside the client's package (R1.1): `Stow.Analyzers` referenced as an analyzer only, its
  output packed at `analyzers/dotnet/cs/`. *A `ProjectReference` with `ReferenceOutputAssembly=false` and
  `PrivateAssets=all` builds it first and keeps it out of the dependencies; the client's own build does not run it.*
- [x] **B3** `Stow.Analyzers` and every other project not packable (R1.2). *`IsPackable` false in
  `Directory.Build.props`; `Stow.Client` alone sets it true. The `StowDB.Analyzers` id is removed.*
- [x] **B4** `src/Stow.Client/README.md`, the package readme, with its example checked (R3.2). *The example is
  `examples/dotnet/Stow.Examples/Package/FirstSteps.cs` (`package/first-steps`, C#-only, with its reason). Its model
  and its calls are two `show` regions; `GuideTests` now joins an example's regions in order and reads the readme as
  a guide page. Links are absolute, since nuget.org shows the readme outside the repository.*
- [x] **B5** `scripts/pack.ps1` and `scripts/pack.bat` (R4.1); the version flows to the package and the informational
  version (R3.4).

## C — Proof

- [x] **C1** The repository guard for independence (R2.4), including the packed `.nuspec`'s dependency list.
  *`The_client_package_stands_alone` reads the project files: the client's one project reference (the analyzer, as
  above), its four packages, Roslyn private to the analyzer, and `Stow.Client` the one packable project. The packed
  `.nuspec` is read by the package test, which has the package: an architecture test would have to pack.*
- [x] **C2** The package test (R5): a fresh project outside the repository installs the packed package, runs against a
  real server, and a second build fails with STOW002. *`PackageTests` in `Stow.Examples.Tests`, on the examples'
  server. Each run packs at a version of its own (`2.0.0-test.{time}`) and restores into a folder of its own, so no
  cached package of the same version is ever used and the user's package cache is not written.*
- [x] **C3** Mutation checks: a project reference added to `Stow.Client` fails C1; the analyzer left out of the package
  fails C2; an extra dependency fails C1. *All three failed as expected (a reference to `Stow.Server`; the analyzer's
  pack line removed, which fails both the file list and STOW002; `Serilog.Sinks.File` added). Restored; all pass.*

## D — Documents and close

- [x] **D1** `README.md`, `docs/guide/01-start.md` and `engineering/client.md` (R6); `CONTRIBUTING.md` *Releasing*
  (R4.2). *`CONTRIBUTING.md` *Releasing* covers the whole release: the tag, the eight archives, the package and the
  push.*
- [x] **D2** V81 recorded in `product/decisions.md` if approved.
- [x] **D3** Whole-solution build and full test suite; counts compared with A0. *Release build, 0 errors. 15 test
  projects, 1,634 tests, 0 failed, the 36 cluster tests set aside as before: A0's 1,629, plus 3 package tests, 1
  example (`package/first-steps`) and 1 repository guard. The first run failed one existing guard,
  `Client_references_no_StowDB_project` (spec 008 R2.1), on the analyzer reference; it now sets that build-only
  reference aside, whose form the new guard holds.*
- [ ] **D4** `StowDB.Client.2.0.0-rc1.nupkg` and `.snupkg` written to `artifacts/nuget/` for the maintainer to publish.
  *Built from the tagged commit, with the archives, once the commit and the tag are made.*
