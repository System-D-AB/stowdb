# 018 — Design

> Requirements: [`requirements.md`](requirements.md).

## 1. What is added, and where

```
docs/guide/                         the guide: README.md (the index) and the ten pages of R1.1
examples/dotnet/Stow.Examples/      the C# examples: one console project on Stow.Client
examples/node/                      the TypeScript examples: one .ts file each, package.json, tsconfig.json
tests/Stow.Examples.Tests/          runs both against a real server, and checks the guide against the examples
```

- `Stow.slnx` gains `examples/dotnet/Stow.Examples` and `tests/Stow.Examples.Tests`.
- `RepositoryGuardTests`:
  - `Every_project_and_namespace_starts_with_Stow` and the package checks walk `examples/` too.
  - `Samples_use_only_the_clients_typed_api` applies to `examples/dotnet` as it does to `samples/`.
- No product code changes. The server, the client and the wire are used as they are. A gap an example finds is a
  defect, recorded in `tasks.md`; it is fixed by a spec of its own, or here if it is small and the maintainer agrees.

## 2. An example

**One example, one task, one check.** The C# and the TypeScript of an example share its name, so the guide pairs them
and the test finds both.

### C#

```csharp
// examples/dotnet/Stow.Examples/Queries/RangeOnANumber.cs
[Example("queries/range-on-a-number")]
public sealed class RangeOnANumber : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var affordable = await products.Query()
            .Where(p => p.Price >= 10m && p.Price < 50m)
            .OrderBy(p => p.Price)
            .ToListAsync(ct);
        // #endregion

        scene.Expect(affordable.Select(p => p.Name), ["Mug", "Notebook", "Lamp"]);
    }
}
```

- **`Scene`** connects with `STOWDB_URL` and `STOWDB_TOKEN`, and makes the example's own database, named after the
  example with a random suffix. It declares the boxes and indexes the example needs, and seeds a few documents with
  fixed values, so the expected answer is written in the example, in plain sight. It drops the database at the end.
- **`Expect`** throws naming the expected and the actual answer. The example's whole point is visible in the check.
- **The region `show`** is what the guide prints. Setup and the check stay out of it; the guide's text says what is
  in the box.
- **`Program.cs`** runs one example by name or all of them, and prints what each shows. A reader can run any example
  on its own: `dotnet run --project examples/dotnet/Stow.Examples -- queries/range-on-a-number`.

### TypeScript

```ts
// examples/node/queries/range-on-a-number.ts
import { scene, expect } from "../scene.ts";

const { box } = await scene("queries/range-on-a-number");

// #region show
const response = await box.post("_query", {
  where: { price: { gte: 10, lt: 50 } },
  sort: { price: "asc" },
});
const { items } = await response.json() as Page<Product>;
// #endregion

expect(items.map(i => i.document.name), ["Mug", "Notebook", "Lamp"]);
```

- **`scene.ts`** is the TypeScript twin of `Scene`: plain `fetch`, the token in the `Authorization` header, a
  database of the example's own, the same documents, `expect`. It is about 150 lines, kept small on purpose: it is
  what a developer would write, and it shows the traps of R4.5 where it handles them.
- **Types** (`Product`, `Page<T>`, `StowError`) are declared in `examples/node/types.ts`, from the protocol's reply
  shapes. They are the examples' own and are not published. 019 replaces them.
- A file runs on its own: `node examples/node/queries/range-on-a-number.ts` (Node 23.6 and later strip types by
  default; 22.6 to 23.5 need `--experimental-strip-types`, which the test passes).

### The data

Both languages seed the same small shop from one file, `examples/data/shop.json`: about ten products, five customers
and twenty orders, with fixed ids and values chosen so each query has a short answer that can be read by eye. Both
`Scene`s read that file, so the two languages always run on the same data.

## 3. The guide

A page is prose with paired examples:

````markdown
Products between 10 and 50, cheapest first. A range needs an index on the field; the sort uses the same index.

<!-- example: queries/range-on-a-number -->
```csharp
var affordable = await products.Query()
    .Where(p => p.Price >= 10m && p.Price < 50m)
    ...
```
```ts
const response = await box.post("_query", { ... });
```
<!-- /example -->

The answer: `Mug`, `Notebook`, `Lamp`. See STOW-PROTOCOL.md § 5.11.
````

- The comment names the example. Inside it, the `csharp` block is the C# example's `show` region and the `ts` block
  the TypeScript's, both verbatim.
- **`GuideAgreesWithExamples`** (R5.1) reads every page, finds every marked pair, and compares each block with its
  region, ignoring only the leading indentation. It fails for:
  - a block that differs from its region;
  - an example that no page shows;
  - a marker that names no example;
  - an unmarked `csharp` or `ts` block (R5.2).
- **No generator writes the pages.** The prose is written by hand, and the test only keeps the code honest. A
  generated guide would read like a reference; the guide is for reading in order.

## 4. The test project

`tests/Stow.Examples.Tests` (xUnit):

| Test | What it does |
|---|---|
| `Every_CSharp_example_answers_as_it_expects` | a theory over every `[Example]`: one `StowLocal` for the class, each example in its own database |
| `Every_TypeScript_example_answers_as_it_expects` | a theory over every `.ts` file under `examples/node` except the shared ones: `node [--experimental-strip-types] <file>`, exit 0 expected, its output printed on failure |
| `The_TypeScript_examples_type_check` | `npx tsc --noEmit -p examples/node` with strict settings; `npm ci` first if `node_modules` is absent |
| `Both_languages_cover_the_same_examples` | every C# example has a TypeScript twin, and the reverse, except the examples listed in the test as one language's alone, each with its reason |
| `GuideAgreesWithExamples` | § 3 |
| `Node_is_present` | fails naming Node 22.6 when `node --version` is missing or older (open question 2) |

- The server is the same `StowLocal` the integration tests use, at an ephemeral port. Both languages reach it through
  its URL and its token, as an application does.
- The examples run one after another. Each makes its own database, so they would not collide, but one at a time
  keeps a failure's output readable.

## 5. Coverage, by page

Each row names the examples a page holds; each example is one C# file and one TypeScript file.

| Page | Examples |
|---|---|
| 01 start | `start/capabilities`, `start/whoami` |
| 02 databases and boxes | `boxes/create-and-list`, `boxes/drop`, `boxes/names-that-are-refused` |
| 03 documents | `documents/insert-and-read`, `documents/save-with-your-own-id`, `documents/update-with-revision`, `documents/patch`, `documents/delete`, `documents/batch` |
| 04 indexes | `indexes/single-field`, `indexes/compound`, `indexes/descending`, `indexes/unique`, `indexes/ignore-case`, `indexes/array`, `indexes/array-of-objects`, `indexes/declare-from-model` (C# only), `indexes/queryable` |
| 05 queries | `queries/equality`, `queries/several-fields`, `queries/in`, `queries/range-on-a-number`, `queries/range-on-a-timestamp`, `queries/prefix`, `queries/exists`, `queries/missing`, `queries/contains`, `queries/any`, `queries/all-and-any`, `queries/text-where`, `queries/nested-path`, `queries/guid`, `queries/sort-descending`, `queries/filter-and-sort` |
| 06 paging | `paging/every-page`, `paging/short-page-is-not-the-end`, `paging/select`, `paging/by-ids` |
| 07 counting and aggregates | `answers/count`, `answers/count-that-stopped`, `answers/explain`, `answers/group-by`, `answers/distinct`, `answers/min-and-max` |
| 08 refusals | one example per code of R3.1, under `refusals/` |
| 09 safe writes | `writes/conflict-and-retry`, `writes/idempotency-key`, `writes/batch-results-by-id`, `writes/numbers-a-double-cannot-hold` (TypeScript) |
| 10 users | `users/an-application-user`, `users/reader-cannot-write` |

**One language's alone, and why.** `indexes/declare-from-model` is C# only: TypeScript types do not exist at run
time. `queries/text-where` is TypeScript only: the .NET client builds `where` from expressions and has no text form,
by design (V79: one parser, the server's). `writes/numbers-a-double-cannot-hold` is TypeScript only: C#'s `decimal`
does not have the trap. In C#, the idempotency key is the client's own, sent on every write it makes; the example
shows what the client reports when a write's outcome is unknown (`StowOutcomeUnknownException`).

**`paging/short-page-is-not-the-end`** starts the server with a small `Query:MaxPageBytes`, so the byte bound cuts a
page short while more documents follow. The example shows that only `next` ends the result. `Scene` takes a server
option for this; it is the one example with a server of its own.

## 6. Documents that change

- `README.md`: its examples link to the guide, and the API section to `docs/guide/05-queries.md`.
- `engineering/client.md`: the uncompiled `[Indexed("range")]` becomes `[Indexed(Kind = IndexKind.Range)]` and the
  port `5080` becomes `5500`, or the snippets become links to the guide where the guide shows the same.
- `product/intro.md`: the documents table gains the guide.
- `product/playbook.md` § 3: the row *How to use it* (open question 1).
- `CONTRIBUTING.md`: Node 22.6 as a requirement; how to run one example.

## 7. What this design deliberately does not do

- No library for Node. The TypeScript examples' `scene.ts` and `types.ts` are the examples' own; 019 is the library.
- No generated reference documentation. The protocol is the reference.
- No examples that need a cluster.
- No change to the server, the client or the wire.

## 8. Risks

| Risk | Answer |
|---|---|
| The examples slow the test suite | Each example is a few requests against one server; about a hundred examples in two languages should take under a minute. Measured in tasks |
| An example finds a defect in the client or the server | It is recorded in `tasks.md`, not worked around in the example. The guide never shows a workaround as the way |
| Node's type stripping is experimental on 22.x | It is stable from 23.6; the examples use only erasable syntax (no `enum`, no `namespace`, no parameter properties), which `tsc --erasableSyntaxOnly` checks |
| The guide and the protocol disagree | The guide does not restate a rule (R1.3); an example that shows a rule failing is a defect in one of them |
