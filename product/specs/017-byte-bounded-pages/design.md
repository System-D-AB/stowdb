# 017 — Design

> Requirements: [`requirements.md`](requirements.md).

## 1. What changes, and where

| Place | Change |
|---|---|
| `src/Stow.Engine/Engine/IStowDatabase.cs` | `ExecuteQueryAsync` and `ScanDocumentsAsync` take `maxPageBytes`; `ScanDocumentsAsync` returns `QueryResult` |
| `src/Stow.Engine/Engine/DocumentDtos.cs` | `StoredDocument` stays for `GetDocumentAsync`; nothing else uses it for pages |
| `src/Stow.Storage.Crystal/CrystalDatabase.cs` | the look-ahead and the byte budget, in both page reads |
| `src/Stow.Server/Protocol/PageWriter.cs` (new) | writes a page to the response |
| `src/Stow.Server/Protocol/QueryEndpoints.cs` | `ExecuteQuery` and `ListDocuments` use `PageWriter` |
| `src/Stow.Server/Protocol/AdminEndpoints.cs` | the export pages to the end of each stow_box |
| `src/Stow.Server/Hosting/ServerOptions.cs`, `ConfigurationValidator.cs`, `CapabilitiesEndpoint.cs` | `MaxPageBytes` |
| `src/Stow.Client/Admin/AdminModels.cs` | `QueryCapabilitiesInfo.MaxPageBytes` |
| `engineering/STOW-PROTOCOL.md`, `engineering/algebra.md`, `engineering/query-operations.md`, `product/decisions.md` | § 6 |

`QueryParser`, the planner, the executor and the reference evaluator do not change.

## 2. The engine contract

```csharp
Task<QueryResult> ExecuteQueryAsync(
    string box, Query query, int maxPageBytes, CancellationToken cancellationToken = default);

Task<QueryResult> ScanDocumentsAsync(
    string box, int take, int maxPageBytes, string afterId = null, CancellationToken cancellationToken = default);
```

- `maxPageBytes` has no default (R4.1). A test that does not care passes `int.MaxValue` and says so by doing it.
- `QueryResult` is unchanged: `Items` and `ContinuationToken`. **A continuation is present exactly when another
  document follows** (R2.1), so no `HasMore` member is added; the token already says it.
- `ScanDocumentsAsync` returns `DocumentItem`s, whose `Body` is `byte[]` (R3.2, R4.2). Its continuation is the last
  returned document's id. The look-ahead moves from `ListDocuments` into the engine, so both page reads decide
  "more follows" in one place.
- Callers to change: `QueryEndpoints.ExecuteQuery`, `QueryEndpoints.ListDocuments`, the export in `AdminEndpoints`,
  and `DatabaseIsolationTests`.

## 3. Building a page

### 3.1 `ExecuteQueryAsync`

The query is translated and planned with `take + 1`, so the executor may yield one row past the page. Everything
else in the plan is as before. The loop over the executor's rows becomes:

```
for each row:
    stored = Documents.Get(key)
    if stored is missing: continue                      # as today

    if items.Count == query.Take:                       # this row is the look-ahead
        more = true; break                              # its body is not materialized

    document = Materialize(stored)
    body     = select ? ProjectFields(document.Body) : document.Body

    if items.Count > 0 and bytes + body.Length > maxPageBytes:
        more = true; break                              # held back for the next page

    bytes += body.Length
    items.Add(...); lastId = row.Id; lastBody = document.Body

continuation = more ? SortPosition.Token(sort, lastId, sort key of lastBody) : none
```

- **The order of the two checks matters.** The count check comes first, so the look-ahead row is never read in full.
- **`items.Count > 0`** is the "at least one document" rule (R1.3).
- **The continuation is the last returned document's position** (R1.4), built exactly as today. A document held back
  by bytes is strictly after that position, so the next page begins with it.
- **The bytes counted are the bytes written**: the projected body under `select`, the stored body otherwise (R1.2).
- Leaving the loop by `break` disposes the executor's enumerator and then the snapshot, as any early exit does (V47).
- A document held back by bytes has been read in full and is read again by the next request. It happens at most once
  a page. The stored length is not used to decide, because under `select` it is not the length written.

### 3.2 `ScanDocumentsAsync`

The same loop over `store.ScanAsync(...)`: the look-ahead check, then the byte check, then append. There is no
`select`, so `body` is the stored body. `ToStored` and its `Encoding.UTF8.GetString` are no longer on this path.

### 3.3 The export

`ExportDatabase` calls `ScanDocumentsAsync` in a loop, passing each result's continuation as `afterId`, until none is
returned, and writes each body's bytes into the archive entry. It passes `take: 1000` and the server's
`MaxPageBytes`. The archive is still built in memory; that is not changed here.

## 4. Writing a page

`PageWriter` is a static class with one method per endpoint. Each takes the `HttpContext` and the `QueryResult`,
and returns when the reply is written. The endpoint then returns `Results.Empty`.

- **Nothing is written until the engine has returned.** A refusal is thrown from `ExecuteQueryAsync` before
  `PageWriter` is called, so it still reaches the error handling with the response untouched (R3.4). `PageWriter`
  sets status 200 and `application/json; charset=utf-8`, then writes.
- It writes with a `Utf8JsonWriter` over `HttpResponse.BodyWriter`. For each item:
  `id` (string), `revision` (number), and `document` by
  `WriteRawValue(item.Body, skipInputValidation: true)`.
- It flushes the JSON writer and the pipe whenever `BytesPending` passes 64 KiB, and at the end, so a page is never
  held as one serialized copy.
- **The envelope keeps its shape** (R3.3):

  | Endpoint | Fields, in order |
  |---|---|
  | `_query` | `items`, `hasMore`, `continuationToken`, `next`. The last two are the same base64 token, or `null` |
  | `GET …/documents` | `items`, then `next` (the last id) only when more follows |

  The `_query` token is built as today: base64 of `{"lastId": …}`.
- **Why skipping validation is safe.** A body reaches storage only through the write path, which parses it as JSON
  and refuses what is not; `ProjectFields` writes its output with a `Utf8JsonWriter`. `GET …/documents/{id}/raw`
  already sends stored bytes unparsed.
- The cluster's response headers are set in an `OnStarting` callback, which runs for a direct write as it does for
  an `IResult`.

## 5. Configuration and capabilities

```csharp
// QueryOptions
/// <summary>Spec 017 R1: a page stops before the document that would take it past this many document bytes.</summary>
public int MaxPageBytes { get; set; } = 10 * 1024 * 1024;
```

- `QueryOptions.Validate()`, called by `StowServerApp.Build` before the server serves, refuses a value below 1 with a
  `ConfigurationValidationException` naming `Query:MaxPageBytes`. (`ConfigurationValidator` checks only that keys are
  known; values are validated by the options themselves, as `ClusterOptions.Validate()` does.)
- `StowLocalOptions` gains `Query`, so a local server, and a test, can be started with its own limits.
- `QueryCapabilities` gains `MaxPageBytes`, written as `maxPageBytes`. `QueryCapabilitiesInfo` in `Stow.Client`
  gains the same member, so the client's reading of `_capabilities` stays complete.
- Both endpoints read the value from `StowServerOptions.Query` and pass it to the engine.

## 6. Documents

**`engineering/STOW-PROTOCOL.md`**

- § 4: `"maxPageBytes": 10485760` in `query`, with its meaning in the comment.
- § 5.11, *Pagination & Caps*: a page holds at most `take` documents and stops before the document that would take
  its `document` bytes past `maxPageBytes`; it always holds at least one; `next` is present only when another
  document follows, so a page shorter than `take` is not the end unless `next` is absent. The `_query` reply's
  fields are listed as the server sends them.
- § 2 and § 5.14, `GET …/documents`: the same page rule; `revision` is a number.

**`engineering/algebra.md`**

- § 3, after `take n`: *a page is a non-empty prefix of the first n; the byte bound may shorten a page and never
  changes which documents are selected or their order; the continuation position is that of the last document in
  the page.*
- § 6: "page for page" becomes *every page is a non-empty prefix of the evaluator's answer from the same position,
  and the pages together are the evaluator's answer*.

The reference evaluator is not given a byte budget. It would have to compute the written length of a projected
body, which is the executor's business; the prefix property states the same thing without it.

**`engineering/query-operations.md`**: how a page is built and written. **`product/decisions.md`**: V80.

## 7. Tests

| Requirement | Test | Project |
|---|---|---|
| R6.1 | `PagesEqualTheAlgebraTests`: ten queries, each written as the wire grammar and as the algebra, paged under five take-and-budget pairs against the reference evaluator: prefix, and concatenation. `AlgebraConformanceTests` runs below the engine, where there is no byte budget, so its queries could not be reused as they are | `Stow.Server.IntegrationTests` |
| R6.2, R6.3 | over HTTP against a real server | `Stow.Server.IntegrationTests` |
| R6.4 | replies captured before the change, compared as JSON values after | `Stow.Server.IntegrationTests` |
| R1.1, R1.5 | the refused setting; `maxPageBytes` in `_capabilities` | `Stow.Server.IntegrationTests` (`BoundedPageWireTests`) |
| R6.6 | `stow-load local x report.md --pages 5000` | `Stow.LoadHarness` (`PageSuite`) |
| R4.3 | an export of a stow_box larger than one page holds every document | `Stow.Server.IntegrationTests` |
| R6.5 | each guard removed in turn, the named test fails, the guard restored | recorded in `tasks.md` |

`Stow.LoadHarness`'s verification pages with `take=1000` and follows the continuation; it is checked not to treat a
short page as the end.

## 8. What this design deliberately does not do

- It does not raise `take`, add a setting for the default `take`, or change the client's page size.
- It does not add a reply field for a page cut by bytes.
- It does not change how request bodies are read.
- It does not keep the old `ScanDocumentsAsync` beside the new one, or give `maxPageBytes` a default.
- It does not touch `maxSortProbes`.
- It does not hold a cursor or a snapshot between requests, and it asks nothing new of SystemD.Crystal.

## 9. Risks

| Risk | Answer |
|---|---|
| The reply's bytes change inside `document`: stored white space and escapes instead of re-serialized ones | Stated in R3.3. A caller that parses JSON sees the same value; R6.4 proves it. No test or client may compare `document` as text |
| `take + 1` changes the plan chosen | `take` only sets the `TakeNode` limit. R6.1 runs every conformance query through the changed path |
| A stored body that is not valid JSON would be sent as it is | The write path refuses such a body; `…/raw` already relies on the same fact |
| An existing caller reads a short page as the last page | The protocol now says that only an absent `next` ends the result. `Stow.Client` and the Explorer already follow `next`; the load harness is checked (§ 7) |
| A failure while writing leaves a truncated 200 | Only a broken connection or a cancelled request can fail there, since the page is complete before the first byte. The client sees a failed transfer, as with any reply |
