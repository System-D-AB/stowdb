# 018 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). **Approved 2026-12-09, all
> tasks chosen; implemented 2026-12-09** on the branch `018-documentation-and-examples`. Nothing is committed: that
> needs the maintainer's go-ahead.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Release build, 0 errors. 14 test projects, 1,515 tests, 0 failed, with the 36 cluster tests set aside: they fail
  intermittently (found in spec 002, not yet root-caused) and clusters are not in rc1.*
- [x] **A1** Open questions 1–4 answered in `requirements.md`. *1–3 as recommended. 4 (rc1's scope in V34) stays open:
  it is the maintainer's to write.*
- [x] **A2** `examples/data/shop.json`; the C# `Scene`, `Expect`, `[Example]` and the runner; the TypeScript
  `scene.ts`, `types.ts`, `expect`, `package.json`, `tsconfig.json` (R4.1–R4.4; design § 2).
  *Done differently:*
  - *Both languages seed `shop.json` through the HTTP API as the file writes it, so they run on the same bytes: a C#
    object cannot say "absent" apart from "null". The C# `Scene` declares the boxes and indexes from the model; the
    TypeScript `scene.ts` from the file. `ShopModelTests` holds the two equal.*
  - *The examples project has implicit usings and nullable references on, and `using Stow.Client` global, as an
    application would; the repository's own projects keep them off (playbook § 9).*
  - *TypeScript is pinned at 5.9.3, not the newest (7.0.2): 7.0 is the compiler's native rewrite, and the flags the
    examples rely on (`erasableSyntaxOnly`, `allowImportingTsExtensions`) are settled in 5.9. `globals.d.ts` declares
    the two things used from Node (`process.env`, `process.exitCode`), so no `@types/node` package is needed.*
- [x] **A3** `tests/Stow.Examples.Tests` with the tests of design § 4, and the guard changes of design § 1 (R5.1, R6).
  *Done differently:*
  - *The type check runs the pinned compiler through `node` (`node node_modules/typescript/bin/tsc`), after `npm ci`
    when it is not installed: `npm.cmd` started as a process from the test failed to resolve itself.*
  - *Guards: `Npm_packages_are_the_approved_set_pinned_and_for_development_only` (no run-time dependency, exact
    versions, lockfile present; `typescript` the only approved package). `Samples_use_only_the_clients_typed_api` was
    **not** extended to `examples/dotnet`: its `Scene` seeds over HTTP. `GuideAgreesWithExamples` is what keeps the
    code a reader sees on the client's typed API.*
  - *The server for the examples is the development host as it ships, not one with a small page byte bound (design
    § 5): the paging example writes three 4 MB documents and meets the default bound, so it runs against any server.*

## B — The examples and their pages

- [x] **B1** Pages 01 and 02: start; databases and boxes.
- [x] **B2** Page 03: documents.
- [x] **B3** Page 04: indexes, with declaring from the model in C#.
  *Done differently: `indexes/descending` is not a page of its own (the compound index is descending, and the guide
  says so), and `indexes/array` is the queries page's `contains`.*
- [x] **B4** Page 05: queries.
  *Done differently: `queries/sort-descending` became `queries/sort-by-a-field` (ascending; a descending sort needs an
  index declared descending, which page 8 shows refused) and `queries/newest-first` (id descending, no index).
  `queries/filter-and-sort` is `indexes/compound`.*
- [x] **B5** Page 06: paging, the byte-bounded page, projection, ids.
- [x] **B6** Page 07: count, explain, aggregates.
  *Done differently: `answers/count-that-stopped` is not written: it needs more than 10,000 documents (the count
  bound). The page states the relation instead. `broad_aggregate` (R3.1) is not shown for the same reason: it needs
  more than 1,000 distinct values.*
- [x] **B7** Page 08: refusals. *Shown: `index_required`, `wrong_direction`, `shape_refused`, `invalid_parameter`,
  `already_exists`, `duplicate_operation`, `not_found`, `payload_too_large`, `unique_value_required`,
  `unauthenticated`. `conflict` is on page 9, `duplicate_value` on page 4, `forbidden` on page 10. `broad_aggregate`
  is not shown (B6).*
- [x] **B8** Page 09: safe writes, with the TypeScript traps.
  *Done differently: `writes/batch-results-by-id` is `documents/batch` on page 3.*
- [x] **B9** Page 10: users and tokens.
- [x] **B10** `docs/guide/README.md`, the index, with what StowDB will not do.

**The examples: 48 in C#, 57 in TypeScript, 47 of them in both.** Ten are in TypeScript only, each with its reason
in `ExamplesTests`:
- **three because the .NET client has a gap** (findings 2 and 3 below): `queries/exists`, `queries/missing`,
  `indexes/array-of-objects`;
- **four because the .NET client does it by design**: it sends an idempotency key with every write, splits a large
  batch, refuses a negation at build time, and builds `where` from expressions, with no text form (`text-where` and
  `refusals/invalid-parameter`, whose example is a text `where`);
- **two because C# does not have the trap**: `decimal` holds the numbers a double cannot, and a C# string always
  holds a value (`unique-value-required`).

One is in C# only: declaring from the model.

## C — The documents around it

- [x] **C1** `README.md`, `engineering/client.md`: `[Indexed("range")]`, which did not compile, is
  `[Indexed(Kind = IndexKind.Range)]`; the port `5080`, which no host serves, is `5500`. `client.md` says its snippets
  illustrate the design and the guide's are the checked ones.
- [x] **C2** `product/intro.md` (the documents table), `product/playbook.md` § 3 (*How to use it*), `CONTRIBUTING.md`
  (Node 22.6, running one example, the examples test), `README.md` (*Learn more*). `.gitignore` gains `node_modules/`.

## D — Verification

- [x] **D1** Mutation checks. *`queries/equality`'s expected answer changed in C#:
  `Every_CSharp_example_answers_as_it_expects` failed. The same in TypeScript:
  `Every_TypeScript_example_answers_as_it_expects` failed. One character changed in a guide block:
  `Every_marked_block_is_its_examples_code` failed. Each restored; all pass.*
- [x] **D2** The examples' run time: *the whole examples test project, 112 tests (105 examples, the type check, the
  coverage, the model agreement, Node, and three guide tests), 28 seconds in Release on the development machine.*
- [x] **D3** The defects the examples found, below.
- [x] **D4** Whole-solution build and full test suite: *Release build, 0 errors. 15 test projects, 1,629 tests, 0 failed, the 36 cluster tests again set aside: A0's
  1,515, plus 112 in Stow.Examples.Tests (48 C# and 57 TypeScript examples, the type check, the cross-language and
  guide tests), 1 repository guard (npm packages) and 1 client test (finding 1's fix).*

## Found by the examples

Each was found by an example that was written the way the guide teaches and did not answer as the protocol says. None
is worked around in an example: an example that would show a workaround is in TypeScript only until the defect is
fixed, and the guide says so where it matters.

**The .NET client**

1. **`list.Contains(o.Status)`, the C# form of `in`, is refused by the server.** The client sends `"values"`; the
   protocol and the server take `"value"` for every operator. With an array (`string[]`) the client throws
   `NotSupportedException` before sending (C# 14 binds `array.Contains` to `MemoryExtensions`). The client's own tests
   run against a stub, so neither failure was caught. *Fixed under this spec, at the maintainer's request: the client
   sends `"value"`, and removes the span conversion so an array's `Contains` is an `in`. A client test for the array
   form; `queries/in` gained its C# twin and left the TypeScript-only list.*
2. **No expression for `exists`.** `c.Phone != null` is refused by the client (`NotEqual` is not translated), so a C#
   application cannot ask for a present or a missing field.
3. **No expression for a field inside a list of objects** (`lines[].sku`): `o.Lines.Select(l => l.Sku).Contains(…)` and
   the like are refused, though the server answers it.
4. **The analyzer warns (STOW001) on an indexed nested path:** `c.Home.City == "London"` is reported as a query on the
   unindexed `Home`, though `Address.City` carries `[Indexed]` and the query is answered.
5. **A refused token or role is thrown, every other refusal returned.** `GetWhoAmIAsync` with an unknown token throws
   `StowUnauthenticatedException`, and `InsertAsync` without the role throws `StowForbiddenException`, where every
   other refusal from those calls comes back in `StowResult.Error`. Not wrong, but the guide has to teach two ways to
   read a refusal from one call.

**The server**

6. **An idempotent replay answers in another shape.** A write retried with the same `Idempotency-Key` is applied once,
   as it should be, but the replayed reply's fields are `Id`, `Revision`, `Outcome` (the first reply's are `id`,
   `revision`, `outcome`), and its `Location` header is missing. A client that reads `id` from a retry gets nothing.
7. **A two-sided range on one field is planned as two open-ended scans.** `price >= 10 and price < 50` is explained as
   `intersect sigma ix_price gte | sigma ix_price lt`: each half reads to the end of the index, so the work grows with
   the box, not with the answer (V32). The answer is right.
8. **`_queryable` publishes `prefix` on a number field** (`price`), which the protocol allows on strings only, and does
   not publish `in` on equality fields, which answer it. A field's `type` is `Guid` for the id and lowercase for every
   other field.
9. **Wording:** a refused box name ends with `(Parameter 'name')`, a .NET argument message reaching the wire; and an
   explain's `plan` ends with "selection is arbitrary until cost (212)", an internal spec reference.

## Left for later

- **Fixing findings 2 to 5** (the .NET client) and **6 to 9** (the server): each a spec of its own. When finding 2 or
  3 is fixed, its example gains its C# twin and leaves the TypeScript-only list.
- **The addendum to V34** recording rc1's scope (open question 4).
- **The cluster tests** are still unstable (spec 002) and set aside from the counts above.
