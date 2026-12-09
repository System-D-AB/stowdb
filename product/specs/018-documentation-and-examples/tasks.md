# 018 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). **Not approved.** Nothing here
> is started until the maintainer approves the spec, answers the open questions and chooses the tasks. Nothing is
> committed without the maintainer's go-ahead.

## A — Groundwork

- [ ] **A0** Baseline: whole-solution build and test counts recorded here.
- [ ] **A1** Open questions 1–4 answered in `requirements.md`.
- [ ] **A2** `examples/data/shop.json`; the C# `Scene`, `Expect`, `[Example]` and the runner; the TypeScript
  `scene.ts`, `types.ts`, `expect`, `package.json` (TypeScript pinned, lockfile), `tsconfig.json` (strict, erasable
  syntax only) (R4.1–R4.4; design § 2). Done when one example, `start/capabilities`, runs in both languages by hand.
- [ ] **A3** `tests/Stow.Examples.Tests` with the six tests of design § 4, and the guard changes of design § 1
  (R5.1, R6). Done when the one example of A2 passes in both languages, `GuideAgreesWithExamples` passes on a
  one-page guide, and each test is shown failing on purpose (R6.4).

## B — The examples and their pages

Each task writes its page's examples in both languages, then the page. Done when the examples pass and the page
agrees with them.

- [ ] **B1** Pages 01 and 02: start; databases and stow_boxes (R1.1).
- [ ] **B2** Page 03: documents (R1.1).
- [ ] **B3** Page 04: indexes, with declaring from the model in C# (R1.1, R2.5).
- [ ] **B4** Page 05: queries, every operator, composition, the text form, values by type, sorting (R2).
- [ ] **B5** Page 06: paging, the byte-bounded page, projection, ids (R1.1).
- [ ] **B6** Page 07: count, explain, aggregates (R1.1).
- [ ] **B7** Page 08: refusals, one example per code (R3).
- [ ] **B8** Page 09: safe writes, with the TypeScript traps of R4.5 (R4.5).
- [ ] **B9** Page 10: users and tokens (R1.1).
- [ ] **B10** `docs/guide/README.md`, the index; the guide read through once for order and for what it says StowDB
  will not do (R1.4, R1.5).

## C — The documents around it

- [ ] **C1** `README.md`, `engineering/client.md`: the examples that do not compile or name a wrong port, corrected
  or replaced by links (R7.1).
- [ ] **C2** `product/intro.md`, `product/playbook.md` § 3, `CONTRIBUTING.md` (R7.2; design § 6).

## D — Verification

- [ ] **D1** Mutation checks (R6.4): an example's expected answer changed in each language, and a guide block changed
  by one character; each test named that fails; each restored.
- [ ] **D2** The examples' run time recorded here (design § 8).
- [ ] **D3** Every defect the examples found, listed here with what was done about it.
- [ ] **D4** Whole-solution build and full test suite; counts recorded here against A0.
