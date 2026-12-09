# 018 — Documentation and examples

> **Status:** approved and implemented 2026-12-09 (all tasks; see `tasks.md` for what was done differently and what
> the examples found). **Decides from:** V3 (the wire is public; StowDB is usable from any language), V4
> (.NET clients are typed; other languages get the wire), V7 (what a stow_box can answer is published), V30 and V32
> (the closed query surface, refused by name), V53 (correctness is the algebra's), V79 (`where` has a text spelling),
> V80 (a page is bounded by bytes). **Depends on:** 002 (the server and the release archives an example starts from).
> **Followed by:** 019 (the TypeScript client), whose arrival switches the Node examples onto it.

## Introduction

StowDB 2.0-rc1 is for developers who have not used it before. They need to learn three things: how to create
databases, stow_boxes and indexes; how to write each query StowDB answers; and what each refusal means and how to
fix it. Today they have to assemble this from four places written for other readers:

- `engineering/STOW-PROTOCOL.md` defines the wire. It is a specification, not a guide.
- `engineering/client.md` describes the .NET client's design.
- `README.md` has one example of each kind.
- The shop sample tours fifteen steps. It is the best of the four, because each step checks its own answer.

**Examples that are not run go wrong.** `engineering/client.md` shows `[Indexed("range")]`, which does not compile:
the attribute takes `Kind = IndexKind.Range`. The same document connects to port `5080`, which no StowDB host serves.
Nothing fails when a document's example goes wrong, so nobody notices.

This spec writes a **developer guide**: task-oriented pages, each built on examples in **idiomatic C#** on the .NET
client and in **TypeScript on Node.js** over the HTTP API. **Every example is a program that runs in the test suite
against a real server and checks its own answer**, and the code shown in the guide is the code that runs.

Clusters are not part of rc1 (the maintainer's decision, 2026-12-09), so the guide does not cover them.

## Requirements

### R1 — The guide

- **R1.1** The guide is a set of Markdown pages under `docs/guide/`, one task each, read in order and each
  standing alone:

  | Page | What it teaches |
  |---|---|
  | `01-start.md` | Run a server (the release archive, or the development host), get a token, make the first call |
  | `02-databases-and-boxes.md` | Create, list and drop databases and stow_boxes; names and their rules |
  | `03-documents.md` | Insert, read, save, update with a revision, patch, delete; ids; the batch endpoint |
  | `04-indexes.md` | Declare indexes: single field, compound, descending, unique, case-insensitive, array and array-of-object paths; declaring from the C# model; `_queryable` |
  | `05-queries.md` | Every query shape (R2) |
  | `06-paging-and-projection.md` | `take`, continuation, the byte-bounded page, `select`, `ids` |
  | `07-counting-explaining-aggregating.md` | `_count` and its relation, `_explain`, `groupBy`, `distinct`, `min`, `max` |
  | `08-when-stowdb-says-no.md` | Each refusal an application meets (R3): what it looks like, why, and the fix |
  | `09-writes-that-are-safe.md` | Revisions and `If-Match`, idempotency keys, batch results by id, retries |
  | `10-users-and-tokens.md` | An application's own user with a role on one database, instead of the admin token |

- **R1.2** Each page opens with what the reader will be able to do, and each example shows its C# and its TypeScript
  one above the other, then the answer the server gives.
- **R1.3** A page links to the protocol section that defines what it shows. **It does not restate the protocol**
  (playbook § 3): a rule is stated once, in `engineering/STOW-PROTOCOL.md` or `engineering/algebra.md`, and the guide
  shows it working.
- **R1.4** `docs/guide/README.md` is the index: the pages, what each needs before it, and how to run the examples.
- **R1.5** The guide says plainly what StowDB will not do (queries on fields with no index, joins, transactions
  across documents) and, for each, what to do instead. It does not mention clusters; that is not an rc1 feature.

### R2 — The queries covered

- **R2.1** Every operator of `STOW-PROTOCOL.md` § 5.11 has at least one example: `eq` (shorthand and long form),
  `in`, `gt`/`gte`/`lt`/`lte` (one bound and two), `prefix`, `exists true`, `exists false`, `contains`.
- **R2.2** Composition: several fields at once (AND), `all`, `any`, and a nested mix of the two.
- **R2.3** The text form of `where` (V79), beside its JSON twin, with the rule for quoting values.
- **R2.4** Sorting: ascending and descending, by a field and by `id`, with the index each needs; filter plus sort with
  its compound index.
- **R2.5** Values by type: string, number, boolean, timestamp, Guid; a case-insensitive field; a nested path; an
  array path (`tags[]`, `items[].sku`).
- **R2.6** The C# examples use the typed query builder (`Where(o => …)`, `OrderBy`, `Select`) and declare indexes from
  the model (`[Indexed]`, `[Index]`). An example in one language only says why (design § 5).

### R3 — Refusals

- **R3.1** `08-when-stowdb-says-no.md` shows, for each code an application meets, a request that receives it and
  what fixes it: `index_required`, `wrong_direction`, `shape_refused`, `invalid_parameter` (with the text form's
  position), `conflict`, `already_exists`, `duplicate_value`, `duplicate_operation`, `not_found`, `unauthenticated`,
  `forbidden`, `payload_too_large`, `unique_value_required`, `broad_aggregate`.
- **R3.2** Each example shows the error as the client receives it: `StowResult.Error` in C#, the response body in
  TypeScript, including the `remedy` the server sends.

### R4 — The examples are programs

- **R4.1** The C# examples are one project, `examples/dotnet/Stow.Examples`, on `Stow.Client` only, as an
  application would be. Each example is a method that performs one task and checks its answer.
- **R4.2** The TypeScript examples are `examples/node/`, one file per example, using Node's built-in `fetch` and no
  runtime dependency. They are written in TypeScript and run on Node 22.6 or later with its built-in type stripping.
- **R4.3** Both read the server's address and token from `STOWDB_URL` and `STOWDB_TOKEN`, and each example makes its
  own database, so the examples run in any order and against any server.
- **R4.4** **Each example checks the server's answer** against what it wrote, as the shop tour does, and fails
  (C#: throws; TypeScript: exits non-zero) naming what it expected and what it got.
- **R4.5** The TypeScript examples state the traps of calling the wire by hand, each where it bites:
  - **numbers that a double cannot hold**, such as money amounts and large integers;
  - **paging that stops at a short page** instead of an absent `next` (V80);
  - **a retried write without an idempotency key**;
  - **an update without `If-Match`.**

### R5 — The guide shows the code that runs

- **R5.1** A code block in the guide is marked with the example it comes from. A test checks that **every marked
  block is identical to the region of the example file it names**, and that every example appears in the guide. A
  block that drifts from its example fails the build.
- **R5.2** A code block in the guide that is not marked is a shell command or a server answer, never C# or TypeScript.

### R6 — Run in the test suite

- **R6.1** A test project, `tests/Stow.Examples.Tests`, starts a real server (`StowLocal`) and runs every C# example
  against it, then every TypeScript example as a Node process with `STOWDB_URL` and `STOWDB_TOKEN` set.
- **R6.2** The TypeScript examples are type-checked in the same run (`tsc --noEmit`, strict).
- **R6.3** A machine without Node 22.6 or later fails the TypeScript part with a message naming the requirement,
  rather than skipping it silently (open question 2).
- **R6.4** **Mutation check** (playbook § 5): an example's check is broken on purpose (it expects a wrong answer),
  and its test fails; then restored.

### R7 — The existing documents

- **R7.1** The examples in `README.md` and `engineering/client.md` that do not compile or name a wrong port are
  corrected, or replaced with a link to the guide page that runs them.
- **R7.2** `README.md` and `product/intro.md` link to the guide. The shop sample stays as the end-to-end tour, and the
  guide links to it.

## Out of scope

- The TypeScript client (019). Until then the TypeScript examples call the wire directly; 019 switches them onto it.
- Other languages (Python, Go, Java). The guide's HTTP examples show the wire; another language is a spec of its own.
- Clusters, failover and reads from standbys: not in rc1.
- Operating the server (install, service, backup, upgrade): the server's operator guide is
  `engineering/distribution/server-README.md` (002). The guide links to it.
- A documentation website. The guide is Markdown in the repository; publishing it elsewhere is a later decision.

## Open questions

*Answered 2026-12-09, when the maintainer approved the spec: 1 to 3 as recommended. 4 stays open: the addendum to V34
is the maintainer's to write.*

1. **Where the guide lives.** *Recommended: `docs/guide/`.* It is a new kind of document: for users of StowDB, where
   `engineering/` is for those who build it, and `product/` for why. Playbook § 3's table gains one row: *How to use
   it: `docs/guide/`*.
2. **Node as a requirement of the test suite.** *Recommended: required, and the TypeScript part fails without it,
   naming Node 22.6.* A skipped test checks nothing, and the examples would rot on any machine without Node.
   `CONTRIBUTING.md` lists it beside the .NET SDK.
3. **TypeScript's compiler, the first npm package.** Type-checking needs `typescript`. *Recommended: one
   `devDependency`, pinned exactly in `examples/node/package.json` with its lockfile committed; the approved-package
   guard (`RepositoryGuardTests`) extended to `package.json` files, with `typescript` as the only approved npm
   package.*
4. **Recording rc1's scope.** The maintainer decided on 2026-12-09 that clusters are not in rc1, but no document says
   so. *Recommended: a dated addendum to V34 (the first public release is 2.0), which names what 2.0-rc1 holds and
   what it leaves out. It is the maintainer's to write.*
