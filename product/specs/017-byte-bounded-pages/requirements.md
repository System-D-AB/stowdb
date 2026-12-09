# 017 — Byte-bounded pages, written as stored

> **Status:** implemented 2026-11-19. Drafted 2026-11-18, rewritten to a reduced scope and approved 2026-11-19
> ([`tasks.md`](tasks.md) § *History* says what was removed and why). **Decides from:** V5 (stateless protocol), V16 (fewer, larger requests), V32 (the
> surface answers fast), V37 (paging by id), V47 (snapshots are never held for a caller), V53 (the algebra defines
> correctness). **Decided:** V80 (§ *Decision*). **Depends on:** nothing.

## Introduction

A page of documents is read by `POST …/_query` or `GET …/documents`. Two things are wrong with how a page is built
today.

1. **A page has no size bound.** `take` is capped at 1,000 documents, and a document may be 16 MiB. One request can
   therefore ask the server to hold and send several gibibytes. The count cap alone does not protect the server.
2. **Every document is parsed and copied to be sent.** The stored body is already valid UTF-8 JSON. `_query` parses
   each body into a `JsonDocument`, clones it, and serializes it again. `GET …/documents` decodes each body to a
   `string` in storage, then parses and clones that. On a page of many documents this is most of the work the server
   does after the read.

This spec bounds a page by bytes as well as by count, and writes each stored body to the response as it is. It also
makes `_query` say that another page exists only when one does; today it says so whenever the page is full.

The `take` ceiling stays at 1,000, and its defaults stay as they are. Raising the ceiling is a separate question,
left until this spec's measurement is recorded (§ *Out of scope*).

## Requirements

### R1 — A page is bounded by bytes

- **R1.1** The server has one setting, `Query:MaxPageBytes`, default **10,485,760** (10 MiB), set at start. A value below
  1 is refused at start, naming the setting.
- **R1.2** `POST …/_query` and `GET …/documents` add up the bytes of each `document` value as it will be written
  (after `select`, when the query has one). The page stops before the document that would take the sum past
  `MaxPageBytes`.
- **R1.3** A page always holds at least one document when one matches. A document larger than `MaxPageBytes` is
  returned alone.
- **R1.4** A page stopped by bytes carries the continuation position of the **last document returned**. The next
  request begins at the document that was held back. No document is repeated and none is skipped, in id order and
  under a field sort.
- **R1.5** `_capabilities.query` publishes `maxPageBytes`.
- **R1.6** The `take` ceiling (1,000) and the `take` defaults (50 on `_query`, 100 on `GET …/documents`) do not change.

### R2 — `_query` promises another page only when one exists

- **R2.1** `_query` returns a continuation (`next`, `continuationToken`, `hasMore: true`) only when another matching
  document follows the page, as `GET …/documents` already does. A full page that ends the result has no continuation.
- **R2.2** A caller that follows `next` until it is absent reads every matching document once, whatever `take` it
  sends and whatever `MaxPageBytes` is.

### R3 — Documents are written as stored

- **R3.1** `_query` writes each document's stored bytes to the response. No document is parsed, cloned or
  re-serialized to be sent.
- **R3.2** `GET …/documents` reads bodies as bytes and writes them the same way. No body becomes a `string` on the
  way.
- **R3.3** The reply is the same JSON value as before: the same fields, in the same order, with the same values,
  including the fields that are `null`. Only the bytes inside each `document` may differ (white space and string
  escapes are now the stored ones).
- **R3.4** A refused query still answers with its status and error body. Nothing is written to the response before
  the page is complete.
- **R3.5** `revision` in a `GET …/documents` item is a JSON number, as it is in `_query` and `_batch`. Today it is
  the same digits as a string. This is a change to the wire (answered question 3).

### R4 — One engine contract

- **R4.1** The engine's two page reads take the byte budget as a **required** argument. No caller is unbounded by
  leaving it out.
- **R4.2** `ScanDocumentsAsync` has one signature, which returns bodies as bytes and says whether more follows. The
  signature that returns `string` bodies is removed, not kept beside it.
- **R4.3** The database export, the other caller of `ScanDocumentsAsync`, reads page after page to the end of each
  stow_box. Today it asks once for 100,000 documents and leaves out the rest: a limit that
  `engineering/backup-and-restore.md` states, and that the archive itself does not signal (answered question 2).

### R5 — Documents

- **R5.1** [`engineering/STOW-PROTOCOL.md`](../../../engineering/STOW-PROTOCOL.md): `maxPageBytes` in § 4
  (`_capabilities`); the page rule in § 5.11 and § 5.14; the `_query` reply's fields, which the protocol does not
  define today (answered question 4).
- **R5.2** [`engineering/algebra.md`](../../../engineering/algebra.md) § 3 and § 6 say what a page is: a non-empty
  prefix of `take n` (R6.1). Today § 6 reads "page for page", which a byte-bounded page no longer satisfies as
  written.
- **R5.3** [`product/decisions.md`](../../decisions.md) records V80 when the maintainer approves it.
  [`engineering/query-operations.md`](../../../engineering/query-operations.md) describes the page as it is built
  now.

### R6 — Proven

- **R6.1** **Pages equal the algebra.** For every query in `AlgebraConformanceTests`, run with a byte budget small
  enough to cut pages: each page is a non-empty prefix of what the reference evaluator answers from that position,
  and the pages joined together equal the evaluator's whole answer. In id order and under a field sort.
- **R6.2** **A document larger than the budget.** With `MaxPageBytes` of 1 MiB and a 1.5 MiB document in the result:
  that document arrives alone on its page, and the pages before and after it hold the documents around it in order.
- **R6.3** **The last page.** 50 matching documents read with `take: 50` return 50 items and no continuation. 51
  return a continuation, and the second page holds one item and no continuation.
- **R6.4** **The reply is the same value.** For a fixed corpus, the `_query` and `GET …/documents` replies before and
  after this spec are equal as JSON values, except R3.5.
- **R6.5** **Mutation checks** (playbook § 5). With the byte check removed, an R6.1 test fails. With the
  "at least one document" rule removed, R6.2 fails. With the look-ahead removed, R6.3 fails.
- **R6.6** **Measured.** The load harness, with verification on, reads 5,000 documents of 1 KiB through `_query` and
  through `GET …/documents`, before and after. Throughput and allocated bytes are recorded in
  [`tasks.md`](tasks.md) with the build, the host class, the durability mode and the data size.

## Out of scope

Each of these was in the first draft, or follows from it, and is left to a later spec:

- **Raising the `take` ceiling above 1,000, and making the default `take` a setting.** No measurement shows that
  round trips are the cost. R6.6 gives the number to decide from.
- **The .NET client's page size.** `Stow.Client` asks for 500 documents a page whatever the server allows. It changes
  with the ceiling, not before. The client needs no change here: it already follows the continuation, and
  `StowPage.HasMore` already exists.
- **`maxSortProbes`.** The protocol describes a per-page probe limit and the code `sort_probe_limit`; the planner and
  executor do not enforce one. That gap is a defect or a decision of its own (playbook § 4), and it must be settled
  before any larger `take`.
- **A field saying that a page was cut by bytes.** `next` already tells the caller to continue, and nothing would
  read the field.
- **How request bodies are read.** Query bodies are small.
- **The export's other limits.** It builds the whole archive in memory. R4.3 only makes it complete.
- Server-side cursors, snapshots held across requests (V5, V47), and a streamed reply format.

## Open questions

None. Answered by the maintainer on 2026-11-19:

1. **The default for `MaxPageBytes` is 10 MiB.** It is below the largest document (16 MiB), and about 10,000
   documents of 1 KiB fit, so the `take` ceiling, not the byte bound, ends a page of small documents.
2. **The export is fixed here (R4.3).** Removing the `string` signature forces the export to change anyway, and
   paging to the end is the smallest correct change.
3. **`revision` is a number in `GET …/documents` (R3.5).** One writer then serves both endpoints, and the Explorer
   already reads either form.
4. **This spec writes the `_query` reply into the protocol as it is (R5.1):** `items`, `hasMore`,
   `continuationToken` and `next`. Whether `continuationToken` and `next` both remain is not decided here.

## Decision

Approved by the maintainer on 2026-11-19 and recorded in [`decisions.md`](../../decisions.md).

**V80 — A page is bounded by bytes as well as by count, and documents are sent as stored.**

- A page stops at `take` documents or at `maxPageBytes` of document bytes, whichever comes first, and always holds at
  least one matching document.
- A page that stops early carries the position of its last document, so paging loses and repeats nothing. The byte
  bound never changes which documents a query selects or their order.
- A continuation is returned only when another document follows.
- The server sends each document's stored bytes. It does not parse a document to send it.
