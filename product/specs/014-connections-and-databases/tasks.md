# 014 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec, answers its open questions, and chooses the tasks. The solution builds and every
> test passes after each task.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-10-25: 1 143 tests, 88 warnings (011).*
- [x] **A1** Failing tests first:
  - two databases from one client sharing one transport (no `GetDatabase` exists);
  - two `AddStowDatabase` with equal settings resolving one connection.
  *Done: `Connections/ConnectionAndDatabaseTests` (9) and `ConnectionStringTests` (11 cases). **Failing first:** neither
  compiled against the old client, because `GetDatabase`, `IStowDatabase`, `AddStowDatabase` and `StowConnectionString`
  did not exist (58 compile errors).*

## B — The two objects

- [x] **B1** `IStowDatabase` and `StowDatabase`; `StowClient.GetDatabase` with its cache (R2.1–R2.3).
  *Done, with one addition to the design: `IStowDatabase.Connection` returns the `StowClient` it is reached through.
  An application that injects only a database sometimes needs the server's calls (`Admin`), and the DI sharing test
  needs to see the connection.*
- [x] **B2** Remove from `StowClient`: `Box<T>`, `Query<T>`, the document shortcuts, `ForDatabase`,
  `CurrentDatabase`, `IStowClient`; and `StowClientOptions.Database` (R1, R2.4).
  *Done. `StowClient.Transport` stays public for now: the Explorer still sends raw requests for untyped documents.
  Removing it is the next client spec's (V73, "no public raw transport").*
- [x] **B3** Move stow_box administration onto `IStowDatabase`, and `_queryable` and `_shape` onto `IDocumentBox<T>`;
  remove the database-taking `Admin` overloads (R2.2, R2.4, R2.5).
  *Done, with one change beyond the design: `IDocumentBox<T>.ListIndexesAsync` now returns
  `StowResult<IReadOnlyList<IndexInfo>>` instead of throwing on a refusal. It is now the only way to list indexes, and
  every other stow_box call returns a `StowResult`. `Admin`'s broken `CreateIndexAsync` (bare field names, refused
  since 011) went with the database-taking overloads.*
- [x] **B4** Delete `[Database]` and its rule; amend 009's tasks (R3).
  *Done; 009's tasks carry the amendment line.*

## C — Connection strings and registration

- [x] **C1** `StowConnectionString`: parse, refuse, mask the token (R4). Tests: R7.2.
  *Done: `StowConnectionString`; `StowClient.FromConnectionString`.*
- [x] **C2** `AddStowDatabase` (keyed and unkeyed), `AddStowClient(connectionString)`, `StowDatabaseOptions`, the
  `ConnectionRegistry` and its sharing rule; the old registrations removed (R5). Tests: R7.3.
  *Done: `AddStowDatabase` (keyed, unkeyed) returning `StowDatabaseBuilder` (for 013), `AddStowClient(cs)`,
  `StowDatabaseOptions` (`Token`, `Conventions`, `HttpClientName`), and the internal `StowConnectionRegistry`. The registry
  sets the factory's `HttpClient.Timeout` to infinite, so the connection's own per-request timeout governs (009 R2.5).
  A disposed transport refuses every request with `ObjectDisposedException`, whether or not it owns its
  `HttpClient`.*

## D — Users and documents

- [x] **D1** Tests, the load harness and anything else that used the removed calls move to `GetDatabase` (R6.2).
  Each changed file is noted here.
  *Done:*
  - *`Stow.Client.Tests`: the conventions, correctness and integration tests open boxes through `GetDatabase(…)`; the
    fixtures' options lost `Database`; 009's two `ForDatabase` tests were removed (replaced by A1's tests);
    `ModelMappingTests` lost `[Database]`;*
  - *`Stow.Server.IntegrationTests`: `SelectAndIdsIntegrationTests`;*
  - *`Stow.Analyzers.Tests`: the metadata reference names `StowClient`;*
  - *the load harness speaks raw HTTP and needed nothing.*
- [x] **D2** The Explorer: one connection per server, handles per database (R6.1).
  *Done: `StowApiClient.Connection(url, token)` caches one `StowClient` per server and credential;
  `Database(name)` is a handle on it. Stow_box, index, `_queryable` and `_shape` calls go through
  `Database(db).Box<JsonElement>(box)`. That is a stopgap until the client reads untyped documents, and a client test
  covers it. Checked by the Explorer's integration tests; not clicked through in a browser.*
- [x] **D3** `client.md` and `README.md`; V78 in `decisions.md` once approved (R6.4).
  *Done: `client.md` gains *Connections and databases*, and its quick start uses `AddStowDatabase` and `IStowDatabase`
  (and an `[Indexed]` form that compiles); `README.md`'s example uses `FromConnectionString`, `GetDatabase` and
  `AddStowDatabase`; `explorer.md` names the new types; V78 in `decisions.md`.*
- [x] **D4** Whole-solution build and test, counts compared with A0; recorded here.
  *Done 2026-10-25: clean build, 0 errors, 88 warnings (A0: 88). **1 161 tests passing** (A0: 1 143; +20 connection
  tests, −2 superseded `ForDatabase` tests). No server change, so no load run.*
