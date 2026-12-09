# 019 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). **Not approved; planned for a
> release after 2.0-rc1.** Nothing here is started until the maintainer approves the spec, answers the open questions
> and chooses the tasks. 018 comes first. Nothing is committed or published without the maintainer's go-ahead.

## A — Groundwork

- [ ] **A0** Baseline: whole-solution build and test counts recorded here.
- [ ] **A1** Open questions 1–5 answered in `requirements.md`; the addendum to V4 approved or amended.
- [ ] **A2** `clients/typescript/` with `package.json`, `tsconfig.json`, an empty surface, and
  `tests/Stow.Client.TypeScript.Tests` running its three tests against a real server (design § 1, § 6). Done when a
  test that calls `capabilities()` passes in the repository's test run.

## B — Failing tests first

- [ ] **B1** The trap tests of R8.2 and the type tests of R8.3, each failing for the right reason.

## C — The client

- [ ] **C1** Transport and errors: `fetch`, the token, timeouts, `AbortSignal`; `StowError` with the code union,
  `StowConnectionError`, `StowOutcomeUnknownError` (R2, R7).
- [ ] **C2** Exact numbers: read and write (R6; design § 4).
- [ ] **C3** Documents: single and batch, revisions, idempotency keys, no resend (R3; design § 5).
- [ ] **C4** Paths and filters: the types (R4.2; design § 3).
- [ ] **C5** Queries: the builder, iteration to the true end, pages, `count`, `explain`, aggregates (R4.1, R4.3–R4.5).
- [ ] **C6** Indexes, `queryable`, `declare` (R5).
- [ ] **C7** Admin: databases, users, grants, capabilities, whoami, health (R2.3).

## D — Proof and documents

- [ ] **D1** Mutation checks for each guard of R8.2 (R8.4): the test that fails named here.
- [ ] **D2** 018's TypeScript examples on the client (R8.5; design § 7).
- [ ] **D3** `engineering/client-typescript.md`, the package's `README.md`, the guide (R9).
- [ ] **D4** The addendum to V4 in `product/decisions.md`.
- [ ] **D5** `npm pack` produces the package; its contents listed here. **Publishing to npm is not a task of this
  spec**: it is done by the maintainer, or with the maintainer's go-ahead for that release.
- [ ] **D6** Whole-solution build and full test suite; counts recorded here against A0.
