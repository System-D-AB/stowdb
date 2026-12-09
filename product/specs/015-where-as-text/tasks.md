# 015 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). **Approved and implemented 2026-11-17** (after
> fixing the `Stow.Explorer` restore block on superseded Vaxel `2.0.0-rc5` -> `2.0.0`). Nothing is committed without
> the maintainer's go-ahead.

## A — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts recorded here.
  *Done 2026-11-17: `Directory.Packages.props` bumped `Vaxel.AspNetCore` and `Vaxel.Analyzers` from `[2.0.0-rc5]` to `[2.0.0]` because `2.0.0-rc5` was superseded by `2.0.0` in both `vaxel-local` and `nuget.org`; `dotnet build Stow.slnx` succeeded with 0 errors. Baseline `dotnet test Stow.slnx --no-restore` passed **1,245 tests** (0 failed, 0 skipped): Algebra 1, Layout 84, Planning 43, Analyzers 16, Storage.Kernel 58, Architecture 32, Server 195, Http.Conformance 87, Client 136, Index.Conformance 39, Execution 254, Server.IntegrationTests 300.*
- [x] **A1** Open questions answered and recorded in `requirements.md`; V79 agreed or amended.
  *Done 2026-11-17: all four recommended answers recorded in `requirements.md` and refined `design.md` before coding (RFC 8259 number spelling, adjacent `[]` in array paths, single-bound `RangePredicate` + leaf-count fold adjustment, paren/AST depth guard, 80-char token cap, `rawAfter` preservation, and additive `Stow.Client` DTO properties).*
- [x] **A2** Failing tests first: `WhereTextTwinTests` with the § 5 table and `WhereTextRefusalTests` (R6.1, R6.2).
  Done when both compile against the current parser and fail because a string `where` is refused.
  *Done 2026-11-17: added optional `Position`/`Token` properties to `QueryParseException`, wrote `WhereTextTwinTests` and `WhereTextRefusalTests`, and ran filtered `Stow.Server.Tests` — compiled cleanly with 80 expected failures before wiring `WhereText`.*

## B — The parser

- [x] **B1** `WhereText.cs`: tokeniser and recursive-descent parser for design § 2.2, positions on every token, one
  connective per level (R2.1–R2.3, R2.5). Done when every twin test with a single predicate or one group passes.
  *Done: implemented in `src/Stow.Server/Protocol/WhereText.cs` (supporting adjacent `[]` inside array path tokens such as `tags[]` and `order.items[].sku`, and RFC 8259 JSON escapes in double-quoted strings).*
- [x] **B2** Values and operators through the JSON path's helpers: `ParseScalarQueryValue`-equivalent typing by
  spelling, `ParseOperatorName` with a position, `in`, `exists`, the unsupported-operator remedies (R2.4, R2.8). Done
  when every twin test passes.
  *Done: reuses `QueryParser.OperatorMap`, `SupportedOperators`, `CheckUnsupportedOperator`, `IncrementLeaves`, and `FindSuggestion`, enforces strict RFC 8259 number spelling so leading-zero codes and UUIDv7s stay strings, and builds single-bound `RangePredicate`s for `gt`/`gte`/`lt`/`lte`.*
- [x] **B3** The fold and the caps (R2.6, R2.7), sharing `leafCount` and the constants. Done when the fold tests, the
  third-bound refusal and the three cap refusals pass with the JSON twin's words.
  *Done: folds lower+upper bounds on the same field inside `and` without double-counting leaves (and unwraps single-term groups), enforces duplicate/third-bound refusals, bounds `(` recursion and AST depth to `MaxDepth` (8), `MaxFanout` (32), and `MaxLeaves` (64).*
- [x] **B4** `QueryParseException.Position`/`Token`; `StowError.position`/`token`; the mapping (R3). Done when every
  refusal test asserts them and a JSON refusal has neither.
  *Done: `QueryAst.cs`, `StowError.cs`, `StowErrorMiddleware.cs`; truncated token text and echoed token messages capped at 80 chars. Also added additive optional `Position`/`Token` to `Stow.Client.StowErrorDetails`.*
- [x] **B5** The `where` branch in `QueryParser.Parse` for `JsonValueKind.String`; the refusal for other kinds names
  both spellings (R1.1). Done when `_query`, `_count`, `_explain` and `_aggregate` accept text in the integration test.
  *Done: wired in `QueryParser.cs` (`AggregateParser`, `_count`, and `_explain` share `QueryParser.Parse`); `Stow.Server.Tests` 276/276 passed including `Baseline_MatchesCommittedRefusals`.*

## C — What the server says

- [x] **C1** `QueryWriter.ToCanonicalJson` and `query` on `_explain` (R4), with `QueryWriterTests` and the round-trip
  assertion added to the twin tests. Done when `Parse(Write(Parse(text))) == Parse(text)` for the whole table.
  *Done: `src/Stow.Server/Protocol/QueryWriter.cs` handles 1- and 2-bound `RangePredicate`s, preserves `rawAfter`, and falls back to long form when field keys collide with grammar keys; `QueryEndpoints.Explain` emits `"query"`. Added `QueryExplainResult.Query` in `Stow.Client`. `Stow.Server.Tests`: 288/288.*
- [x] **C2** `whereText` in `_capabilities` (R5.1). Done when the capabilities test reads it.
  *Done: added `WhereText = true` on `CapabilitiesEndpoint.QueryCapabilities` and `QueryCapabilitiesInfo` on `Stow.Client.Admin.CapabilitiesInfo`.*
- [x] **C3** `WhereTextTests` integration (R6.3), the conformance pins (R6.4) and the hostile text case (R6.5). Done
  when they pass and no envelope echoes more than the token.
  *Done: `tests/Stow.Server.IntegrationTests/WhereTextTests.cs` (parity on `_query` paging, `_count`, `_explain`, `_aggregate`, refusals, `StowClient` DTOs, 10k-char hostile input capped at 80 chars) and `ProtocolShapeConformanceTests.cs` pins.*

## D — Documents

- [x] **D1** `STOW-PROTOCOL.md`: § 5.11 *The text form of `where`* with the twin examples, § 3 envelope keys, § 4
  `whereText`, § 5.14 `query`, § 6 curl, the V23 sentence (R5.2, R5.3).
  *Done: updated `engineering/STOW-PROTOCOL.md`.*
- [x] **D2** `product/decisions.md`: V79. `engineering/algebra.md`: one sentence that the text form ends at the parser
  and the algebra is unchanged, if the maintainer wants it noted there.
  *Done: added `## V79` to `product/decisions.md` and noted V79 in `engineering/algebra.md` § 3.*
- [x] **D3** Whole-solution build and test after the change, counts recorded here against A0.
  *Done 2026-11-17: `dotnet build Stow.slnx` succeeded with 0 errors (12 warnings). Final `dotnet test Stow.slnx` passed **1,348 tests** (0 failed, 0 skipped; +103 vs A0 baseline): Algebra 1, Layout 84, Planning 43, Analyzers 16, Storage.Kernel 58, Architecture 32, Server 288 (+93), Http.Conformance 87, Client 136, Index.Conformance 39, Execution 254, Server.IntegrationTests 310 (+10).*
