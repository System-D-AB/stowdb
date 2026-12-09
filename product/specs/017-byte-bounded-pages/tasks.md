# 017 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). **Approved 2026-11-19,** with
> V80, and all tasks chosen. **Implemented 2026-11-19.** Nothing is committed: that needs the maintainer's go-ahead.

## A — Groundwork

- [x] **A0** Baseline. Whole-solution build and test counts recorded here. The load harness, verification on, reads
  5,000 documents of 1 KiB through `_query` and through `GET …/documents`; throughput and allocated bytes recorded
  here with the build, host class, durability mode and data size (R6.6).
  *Baseline: Release build, 0 errors; 12 test projects, 1,348 tests, 0 failed. Numbers under § Measurement.*
  *Done differently: the harness had no such read, so a mode was added to it, `stow-load <baseUrl|local> <token>
  [report] --pages [docs]` (`PageSuite.cs`). With the address `local` it runs the server in its own process to report
  allocated bytes, so `Stow.LoadHarness` now references `Stow.Server.Local`.*
  *A mistake in the order of work: the engine was edited before the baseline was taken. The two files were put back
  to their original text, the baseline and the replies of A2 were taken on the unchanged server, and only then was
  the change applied again.*
- [x] **A1** Open questions 1–4 answered in `requirements.md`; V80 approved or amended. *The four questions were
  answered on 2026-11-19 (default 10 MiB; the export here; `revision` a number; the `_query` reply written into the
  protocol). V80 approved the same day and recorded in `decisions.md`.*
- [x] **A2** The replies of `_query` and `GET …/documents` for a fixed corpus captured, to compare against in D1
  (R6.4). *Ten replies, among them two refusals, in
  `tests/Stow.Server.IntegrationTests/Spec017/replies/`, captured by `ReplyEqualityTests` with `STOW017_CAPTURE=1`
  from the server as it was before this spec.*

## B — The engine builds a bounded page

- [x] **B1** Failing tests first: R6.1 (prefix and concatenation under a small budget, id order and field sort),
  R6.2 (a document larger than the budget), R6.3 (50 and 51 documents with `take: 50`).
  *Done differently: the tests were written after the engine change, not before it. D2's mutation checks show that
  each of them fails when its guard is removed.*
  *R6.1 done differently: `AlgebraConformanceTests` runs below the engine, where there is no byte budget, so its
  queries could not be reused as they are. `PagesEqualTheAlgebraTests` has ten queries (id order ascending and
  descending, `eq`, `in`, a two-sided range, `any`, a sort ascending and one descending, and two projections), each
  written as the wire grammar and as the algebra, read under five take-and-budget pairs and compared with the
  reference evaluator; and the same for the document list.*
- [x] **B2** `IStowDatabase.ExecuteQueryAsync` takes a required `maxPageBytes`; `CrystalDatabase` plans with
  `take + 1` and applies the look-ahead and the byte budget (R1.2–R1.4, R2.1, R4.1; design § 3.1).
- [x] **B3** `ScanDocumentsAsync` returns `QueryResult` with byte bodies, takes a required `maxPageBytes`, and does
  its own look-ahead; the `string` signature is removed (R3.2, R4.2; design § 3.2).
- [x] **B4** The export pages to the end of each stow_box (R4.3; design § 3.3). *Tested with 2,500 documents under a
  20,000-byte page bound. `engineering/backup-and-restore.md` stated the old cut at 100,000 documents; that line is
  replaced.*

## C — The server writes a page as stored

- [x] **C1** `QueryOptions.MaxPageBytes`, its validation, and `maxPageBytes` in `_capabilities` and in
  `QueryCapabilitiesInfo` (R1.1, R1.5).
  *Done differently: the value is refused by `QueryOptions.Validate()`, called from `StowServerApp.Build`, not by
  `ConfigurationValidator`, which checks only that keys are known. `StowLocalOptions` gained `Query`, so a local
  server and a test can be started with their own limits. The local console has no flag for it; none was added.*
- [x] **C2** `PageWriter`; `ExecuteQuery` and `ListDocuments` use it and pass `MaxPageBytes` to the engine
  (R3.1–R3.5; design § 4). No `JsonDocument.Parse` of a stored body remains on either path.

## D — Verification and documents

- [x] **D1** The replies captured in A2 equal the new replies as JSON values, except `revision` in
  `GET …/documents`, now a number (R6.4). *`ReplyEqualityTests`, 10 of 10: fields, their order, values, `null`s and
  the two refusals' status and body.*
- [x] **D2** Mutation checks (R6.5). Each guard was removed in `CrystalDatabase`, the spec's 32 tests run, and the
  guard restored (the file's hash compared with the copy taken before):
  - *the byte check removed:* 13 tests fail (all of `PagesEqualTheAlgebraTests`, and
    `A_document_larger_than_the_budget_arrives_alone…` on both endpoints);
  - *the "at least one document" rule removed:* the same 13 fail;
  - *the look-ahead removed (a continuation whenever the page is full):* `A_full_page_that_ends_the_result_has_no_continuation`
    fails on both endpoints, and two `PagesEqualTheAlgebraTests` cases.
- [x] **D3** `Stow.LoadHarness` verification checked. *No change needed: its scan of a stow_box ends on an empty page
  and its index check on an absent `continuationToken`; neither reads a short page as the end.*
- [x] **D4** Documents: `STOW-PROTOCOL.md` § 2, § 4, § 5.11 (*A page*, and the `_query` reply), § 5.14;
  `algebra.md` § 3 and § 6; `query-operations.md` § 3; `backup-and-restore.md` § 2; V80 in `decisions.md` (R5).
  `product/intro.md` does not describe paging and is unchanged.
- [x] **D5** A real run. *The Release `Stow.Server.Local` executable, started on loopback with an empty data
  directory and the default bound. `_capabilities` answered `maxPageBytes` 10485760. Thirty documents of 1 MiB were
  written and read with `take` 1000: `_query` and the document list each answered pages of 9, 9, 9 and 3 documents,
  30 in all and 30 distinct; `revision` arrived as a number on both; an unindexed filter still answered
  `422 index_required` with its body.*
- [x] **D6** The A0 measurement repeated; before and after under § Measurement (R6.6).
- [x] **D7** Whole-solution build and the full test suite. *Release build, 0 errors; 12 test projects, 1,380 tests,
  0 failed: the baseline's 1,348 and this spec's 32, all in `Stow.Server.IntegrationTests` (310 → 342). After the
  documents were edited, the tests that read them were run again and pass (`Stow.Http.Conformance` 87,
  `Stow.Architecture.Tests` 32, and the protocol, backup and spec 017 tests of the integration project, 55).*

## Measurement (R6.6)

Conditions: Release build; the server in the measuring process on loopback (`stow-load local x report.md --pages 5000`);
durability `buffered`; .NET 10.0.7 on Windows 11, 22 logical processors; 5,000 documents of 1,024 bytes as sent,
read 1,000 at a time; 5 warm-up traversals, then 40 measured one after another; every traversal verified (each
document once, with the body written).

| Read | | Requests | Allocated bytes per traversal | Median ms per traversal |
|---|---|---:|---:|---:|
| `POST _query` | before | 6 | 75,336,470 | 68.9 |
| `POST _query` | after | 5 | 59,827,839 | 80.1 – 120.9 over three runs |
| `GET …/documents` | before | 5 | 53,527,876 | 28.7 |
| `GET …/documents` | after | 5 | 35,663,945 | 36.3 – 50.6 over three runs |

- **Allocated bytes fell by 21% through `_query` and by 33% through the document list.** The figure is the same to
  within 0.01% on every run. It includes the harness's own reading of the replies, which is the same code before and
  after, so the difference is the server's.
- **`_query` needs one request fewer**: the sixth was the empty page a full last page used to promise (R2.1).
- **No change in time is shown.** The "before" time is one run; later runs on the same host were slower for old and
  new alike. To tell the writer from the host, the old reply code was put back behind a switch for one build and the
  two were run in turn, three times each: old 91.9, 99.2 and 74.6 ms; new 81.2, 81.5 and 99.1 ms. They overlap. The
  switch was removed afterwards. The time of a traversal is not made of the work this spec removed.

## Left for later specs

Recorded so they are not lost; none is started by this spec.

1. **The `take` ceiling and the client's page size.** The measurement shows no time to be gained from the reply
   path at this size, so the case for fewer, larger pages has to be made by measuring round trips themselves.
   `Stow.Client` asks for 500 a page today, so a higher ceiling alone changes nothing for it.
2. **`maxSortProbes` is described and not enforced.** The protocol (§ 5.11, `sort_probe_limit`) and
   `_capabilities` describe a per-page probe limit; no code in the planner or executor applies it. To be settled as
   a defect or a decision before any larger `take`.
3. **The export builds its archive in memory** and has no bound of its own.
4. **`_query` sends both `continuationToken` and `next`** with the same value. Whether both remain is a wire
   decision.
5. **The local console cannot set `Query:MaxPageBytes`.** Only a host that builds `StowLocalOptions` or
   `StowServerOptions` itself can.
6. **`_capabilities` has no test that reads its fields from the protocol's § 4.** `maxPageBytes` is tested from the
   server's side only.

## History

**2026-11-19 — rewritten to a reduced scope after review.** The first draft (2026-11-18) also raised the `take`
ceiling to 5,000, made the default `take` a setting, added a `truncatedByBytes` reply field, changed how request
bodies are read, and added `HasMore` and `TruncatedByBytes` to the client's `QueryResponse`. They were removed
because:

- no measurement showed that round trips are the cost, and the .NET client pages at 500 whatever the server allows;
- one default-`take` setting cannot hold the two defaults the endpoints have;
- nothing would read `truncatedByBytes`, and `StowPage.HasMore` already exists;
- query bodies are small, so reading them differently gains nothing measurable;
- the draft relied on `maxSortProbes` to bound sorted queries at a larger `take`, and that limit is not enforced.

Added in the rewrite: the amendment to `algebra.md` (a byte-bounded page is a prefix, not a full `take n`); a
required byte budget and a single `ScanDocumentsAsync` signature; the export reading to the end; mutation checks.
