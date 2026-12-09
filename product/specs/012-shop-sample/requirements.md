# 012 — The shop sample, on the .NET client

> **Status:** implemented 2026-10-25 (approved 2026-10-25, all tasks chosen; open questions answered with the
> recommendations; see `tasks.md` for what was done differently). **Decides from:** V3 (any language over the wire), V4 (.NET clients are typed),
> V68 (retired code is deleted), V73 (the client is brought to correctness), V74 (ids), V75 (the client owns
> serialization), V76 (declared types are kept). **Depends on:** 009, 010, 011, 014 (database handles), 013 (declaring
> from the model; R4 and R6 change when 013 lands). **Replaces:** `samples/Stow.Data.Sample`.

## Introduction

`samples/Stow.Data.Sample` was written before the client could be trusted, and it shows:

- **It does not use the client.** It speaks raw `HttpClient` with hand-built JSON, the shortcut the maintainer ruled
  out for the Explorer. So it teaches the wrong way, and it tests nothing about the client.
- **Its data is loose.** Dates are written with `ToString("O")` on dates of unspecified kind, with no offset. Since 011
  they cannot be `timestamp` fields, so they are indexed as text. Ids are made by hand.
- **Its README is wrong.** It describes `Multikey` indexes, which the protocol does not take as a declaration (V19
  arrays are `isArray`), and cites a "V19.8" that does not exist.
- **Two dependants hold it in place.** `SampleDatabaseWalkthroughTests` drives its seeder; the Explorer's
  `DevAutoConnect` launches it. `Stow.Client.Tests` references the project and uses none of it.

The maintainer decided on 2026-10-25:

- discard the sample and its data entirely;
- build an **application on the .NET client**, written idiomatically, in the same e-commerce domain;
- no separate HTTP sample;
- move the walkthrough test and the Explorer's auto-connect onto the new sample.

Writing the new sample exposes two gaps in the client. Both are fixed here, because the sample cannot be idiomatic
without them:

- **`Admin.CreateIndexAsync` is broken since 011.** It sends field names as bare strings, which the server now
  refuses. Nothing called it, so no test failed.
- **`IndexDefinition` has no direction.** A descending index, which a "newest first" list needs (V33.1), cannot be
  declared through the client.

## Requirements

### R1 — The old sample is gone

- **R1.1** `samples/Stow.Data.Sample` is deleted, with its models, generator, seeder, query gallery and README (V68).
- **R1.2** Every reference to it is removed or moved: the solution, `Stow.Client.Tests` (an unused reference),
  `Stow.Server.IntegrationTests`, the Explorer's `DevAutoConnect`, `README.md` and `CONTRIBUTING.md`.

### R2 — The new sample is an application on the client

- **R2.1** `samples/Stow.Sample.Shop` is a console application. It references `Stow.Client` for everything it asks of
  StowDB, and `Stow.Server.Local` only to host a server when none is given.
- **R2.2** It uses only the client's public, typed API: `StowClient`, `IDocumentBox<T>`, `Query()`, `Admin`. It does
  not use `HttpClient`, `StowHttpTransport`, `JsonDocument` or a hand-built JSON string to talk to StowDB. A
  repository guard test enforces this for everything under `samples/`.
- **R2.3** With no arguments (F5), it starts `StowLocal` on a fresh directory, sets the shop up, seeds it, runs the
  tour (R5), prints how to connect the Explorer, and keeps the server running until Ctrl+C.
- **R2.4** `--server <url> --token <token>` runs against an existing server instead. `--database <name>` (default
  `shop`), `--size small|medium|large` (default `medium`), `--seed <n>` (default 42) and `--recreate` (drop the
  database first) are the only other options. An unknown option is refused, listing the options.

### R3 — The model is written as an application would write it

- **R3.1** Four document types, each a C# class with `[Box]`: `Customer`, `Product`, `Order` and `Review`. Each has a
  `Guid Id` (V74). Names reach the wire by the client's convention (camelCase), and no type carries a JSON attribute
  it does not need.
- **R3.2** The fields cover what a reader needs to see once:
  - money is `decimal`, and instants are `DateTime` in UTC (`CreatedAt`, `PlacedAt`, `DeliveredAt?`);
  - an enum (`OrderStatus`, `CustomerTier`) is written by name;
  - an embedded object (`Address`) and an embedded array of objects (`Order.Lines`) appear;
  - an array of strings (`Product.Tags`) appears;
  - references are by id (`Order.CustomerId`, `Review.ProductId`);
  - a nullable field is present as `null` and differs from an absent one (V24).
- **R3.3** The data is deterministic for a seed. The same seed and size produce the same documents and the same ids
  (UUIDv7s made from a seeded clock and random source), so the tour's answers can be checked.

### R4 — Setup declares what the tour asks

- **R4.1** *Amended by spec 013:* setup creates the database explicitly (`Admin.CreateDatabaseAsync`; declaring never
  creates one) and declares the stow_boxes and indexes from the model with `DeclareAsync`, printing the report. The
  model's attributes declare, each with its declared type (011):
  - `customers`: `email` (string, unique, `ignoreCase`) and `tier` (string);
  - `products`: `sku` (string, unique), `category` (string), `price` (number) and `tags` (string, array);
  - `orders`: `customerId` (guid), `status` (string), `placedAt` (timestamp), and the compound
    `(status, placedAt)` descending, for "a status's newest orders first";
  - `reviews`: `productId` (guid) and `rating` (number).
- **R4.2** Setup is repeatable: on an existing database it declares only what is missing, and reports the rest as
  present; `--recreate` drops the database first.

### R5 — The tour shows the client, and checks itself

- **R5.1** After seeding, the sample runs a tour: numbered steps, each printing one line of intent, the C# it runs
  (the source line, not a paraphrase), and the result.
- **R5.2** The steps, in order:
  1. seed with `InsertManyAsync`, reporting per-document results;
  2. read one customer by id;
  3. find a customer by email in another case (`ignoreCase`);
  4. products in a category under a price (equality and range);
  5. products tagged `"outdoor"` (array `contains`);
  6. a status's newest orders, one page at a time with the continuation;
  7. count a customer's orders, printing whether the count is exact (`StowCount`);
  8. explain the step 6 query (index, key range);
  9. orders by status with `GroupByAsync`, and the price range with `MinAsync`/`MaxAsync`;
  10. patch an order's status;
  11. a stale update refused: two copies, one saved, the other's `expectedRevision` refused with `conflict`;
  12. a second customer with the same email refused with `duplicate_value`;
  13. inserting an existing id refused with `already_exists`;
  14. a query on an unindexed field refused with `index_required`, printing the server's remedy;
  15. delete a review, and read it back as not found.
- **R5.3** Every step checks its own result against what the seed implies: a count, an order, a code. A step that
  does not get what it expects stops the tour with a non-zero exit code, naming the step. The tour is the sample's
  test.

### R6 — The client gaps the sample needs

*Superseded 2026-10-25: 014 removed `Admin.CreateIndexAsync` (indexes are declared on a stow_box or from the model),
and 013 added `IndexDefinition.Direction` and the descending compound index through `[Index(…, Direction = …)]`, with
its tests. Nothing of R6 is left to build here.*

- **R6.1** `Admin.CreateIndexAsync` takes an `IndexDefinition` (fields with types, `isArray`, direction), the same one
  `IDocumentBox.CreateIndexAsync` takes. The bare-name overload is removed (V71: one way).
- **R6.2** `IndexDefinition` gains `Direction` (`asc` or `desc`, default `asc`), sent as the protocol's `direction`.
- **R6.3** A client test declares a descending compound index through each of the two calls and sorts by it.

### R7 — Its dependants follow

- **R7.1** `SampleDatabaseWalkthroughTests` is replaced by a test that runs the whole tour (R5) against `StowLocal`
  at `--size small` and requires every step to pass.
- **R7.2** The Explorer's `DevAutoConnect` launches `Stow.Sample.Shop`, with its default arguments.

### R8 — It is documented for a reader new to StowDB

- **R8.1** `samples/Stow.Sample.Shop/README.md` says what the sample shows, how to run it in each mode, and, for each
  tour step, the StowDB idea it shows and the document that defines it (`client.md`, `STOW-PROTOCOL.md` sections,
  `algebra.md`).
- **R8.2** `README.md` and `CONTRIBUTING.md` link the new sample. Nothing in the repository names the old one.

## Out of scope

- **Declaring indexes from `[Indexed]` attributes.** The attribute exists and the analyzers read it, but the client
  has no call that applies it. That belongs to the next client spec (V73, item 3); the sample declares its indexes
  explicitly, which is also the clearer thing to show.
- **An HTTP or other-language sample.** The protocol's quickstart covers the wire (§ 6).
- **The Explorer's redesign** (007). Only its auto-connect target changes.
- **Load or benchmark use of the sample.** The load harness stays the load tool.

## Open questions

1. **The project name.** Recommended: `Stow.Sample.Shop` (namespace `Stow.Sample.Shop`), database `shop`.
2. **Sizes.** Recommended:

   | Size | Customers | Products | Orders | Reviews |
   |---|---|---|---|---|
   | small | 50 | 40 | 200 | 150 |
   | medium | 1 000 | 500 | 5 000 | 4 000 |
   | large | 20 000 | 5 000 | 100 000 | 80 000 |

   `small` is what the walkthrough test runs.
3. **After the tour (F5).** Recommended: keep the server running for the Explorer until Ctrl+C, as today; with
   `--server`, exit when the tour ends.
