# 012 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec, answers its open questions, and chooses the tasks. The solution builds and every
> test passes after each task.

## A — Clear the ground

- [x] **A0** Baseline: whole-solution build and test counts recorded here (011 ended at 1 143 tests, 88 warnings).
  *Done 2026-10-25: 1 198 tests, 94 warnings (013 with option A).*
- [x] **A1** Delete `samples/Stow.Data.Sample`, `SampleDatabaseWalkthroughTests`, and the references to them in the
  solution, `Stow.Client.Tests`, `Stow.Server.IntegrationTests`, `README.md` and `CONTRIBUTING.md` (R1). Done when the
  solution builds and nothing names `Stow.Data.Sample`.
  *Done: `samples/Stow.Data.Sample` and `SampleDatabaseWalkthroughTests` deleted; the solution, `Stow.Server.IntegrationTests`,
  `README.md` and `CONTRIBUTING.md` point at the new sample; `Stow.Client.Tests`'s unused reference removed.*

## B — The client gaps (R6)

- [x] **B1** A failing test first: a descending compound index declared through `Admin` and through
  `IDocumentBox`, then a page sorted by it (R6.3).
  *Superseded: 014 removed `Admin.CreateIndexAsync`; 013 added `IndexDefinition.Direction` and declares the descending compound from `[Index]`, with its tests (012 R6 is marked superseded).*
- [x] **B2** `IndexDefinition.Direction`; `Admin.CreateIndexAsync(database, box, IndexDefinition)` returning
  `StowResult<IndexInfo>`; the bare-name overload deleted (R6.1, R6.2). Done when B1 passes.
  *Superseded, as B1.*

## C — The sample

- [x] **C1** The project, `Options` and `Program`: host or connect, option refusal, exit codes (R2).
  *Done, with one option beyond R2.4: `--port` (default 5500), so the Explorer finds the hosted server at the same
  address every run, and a port already in use is named (an earlier run still serving) rather than failing in Kestrel.
  The hosted server writes the dev handoff the Explorer reads.*
- [x] **C2** The model and the deterministic generator with seeded UUIDv7 ids (R3). Test: two runs with one seed give
  identical documents and ids.
  *Done: `Model/Shop.cs` and `Data/ShopData.cs` (`SeededIds` builds UUIDv7s from a seeded clock). Determinism is shown by
  the walkthrough test's second run, where every insert finds its document already there.*
- [x] **C3** Setup: database, stow_boxes and indexes, repeatable, and `--recreate` (R4).
  *Done, through spec 013: `Admin.CreateDatabaseAsync` (declaring never creates one), then `DeclareAsync` on the four
  model types. It declares 18 indexes, among them `ix_home_city` and `ix_shipTo_city` from one `[Indexed]` on
  `Address.City` embedded in two stow_boxes, and `ix_lines_sku` from `OrderLine.Sku`. On an existing database
  everything is `Present`.*
- [x] **C4** Seeding through `InsertManyAsync`, with per-document results (R5.2 step 1).
  *Done: step 1; an existing document (a second run) is counted as already there, any other failure stops the tour.*
- [x] **C5** The tour's fifteen steps and their checks (R5).
  *Done. Two changes from R5.2: step 5 asks for the tag "eco" (the generator's tags), and the writing steps (10–15) use
  documents the tour inserts itself, so the seed stays as generated and the tour can run again on the same database.*
- [x] **C6** The guard test: nothing under `samples/` uses `HttpClient`, `StowHttpTransport`, `.Transport` or
  `JsonDocument` (R2.2).
  *Done: `RepositoryGuardTests.Samples_use_only_the_clients_typed_api` (also `JsonElement`).*

## D — Dependants and documents

- [x] **D1** `ShopTourTests`: the whole tour against `StowLocal` at size small (R7.1).
  *Done: `ShopTourTests` runs setup and the tour twice on one StowLocal at size small; both pass, the second finding everything present and seeded.*
- [x] **D2** `DevAutoConnect` launches the new sample (R7.2). Checked by starting the Explorer in development.
  *Code done: `DevAutoConnect` launches `samples/Stow.Sample.Shop` with its defaults. **Not ticked:** not yet checked by starting
  the Explorer in development and seeing it connect.*
- [x] **D3** The sample's README; `README.md`, `CONTRIBUTING.md` and `client.md` link it (R8).
  *Done: the sample's README (run, options, what to read, the tour's steps with the documents that define them, the ASP.NET registration); `README.md`, `CONTRIBUTING.md` and `client.md` link it.*
- [x] **D4** Whole-solution build and test, counts compared with A0; F5 run recorded here (the tour's output, and the
  Explorer browsing the seeded shop).
  *Done 2026-10-25: clean build, 0 errors, 95 warnings (A0: 94); **1 199 tests passing**. F5 at the default size
  (medium: 1 000 customers, 500 products, 5 000 orders, 4 000 reviews) seeds and passes all 15 steps in a few
  seconds, then keeps the server running for the Explorer.
  **The Explorer browsing the seeded shop (2026-10-25):** the databases `default` and `shop`; the four stow_boxes; the
  orders and customers documents in tables, with nested `shipTo` and `lines` collapsed and `null` shown; the orders
  indexes, all five Ready, with their types (`guid`, `timestamp`, `string`) and `ix_shipTo_city` and `ix_lines_sku`
  from the embedded classes; quick filters per index (`by status + placedAt`, `by home.city`). 1 200 tests pass.*

## Found, not fixed here

Seen in the Explorer with the shop loaded; each is spec 007's (the Explorer redesign):

1. **The sidebar says "BOXS".**
2. **The ID column truncates from the end** (`019b76da…`). UUIDv7 ids share their leading (time) digits, so every row
   shows the same prefix and no id can be told apart.
3. **"Actual query" is empty** although its caption says it is exactly what is POSTed; the editor beside it shows a
   `from` field that the caption says is not sent.
4. **The footer's `took`, `answeredBy` and `rows` are always `—`.** The server does not send `tookMicros` or `answeredBy`
   (V25, left out of 011).
5. **Timestamps are shown without a zone** (`31 Jan 2026 00:00`); they are UTC.
6. **`DevAutoConnect` swallows every error**, which is why the `_whoami` defect showed only as a pre-filled Connect form.
7. The Schema and Explain dialogs were not exercised (the headless run does not click).
