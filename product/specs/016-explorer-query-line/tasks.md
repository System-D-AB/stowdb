# 016 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> 015 is implemented and the maintainer approves this spec, answers its open questions, and chooses the tasks. The
> solution builds after each task; every existing test passes. No browser tests (the maintainer's standing answer for
> the Explorer): each pane task is checked by hand against the seeded shop and recorded beside it. Nothing is
> committed without the maintainer's go-ahead.

> **2026-11-28: the maintainer chose the minimal slice only** (see the addendum in `requirements.md`): C1, with the
> server's `position` and `token` in the refusal notice, and the engineering document. Every other task below stays
> unticked and unbuilt.

## A — Groundwork

- [ ] **A0** Baseline: whole-solution build and test counts recorded here; 015's tasks ticked through C3.
- [ ] **A1** Open questions answered and recorded in `requirements.md`.

## B — The classifier

- [ ] **B1** `Query/LineContext.cs`: the token scan, the eight cases of design § 2, the gloss and hint tables,
  `Describe` (R3.1, R3.2, R3.5, R4.1). Done when each row of the table is returned for a caret placed there, filtered
  by a partial word, against a fixture `_queryable`.
- [ ] **B2** `LineContextTests` in a new `tests/Stow.Explorer.Tests` (R5.4). *Chosen only if open question 2 is yes.*
  Done when every row of the table has a test and the architecture test still holds.

## C — The pane

- [ ] **C0** Confirm against Vaxel 2.0.0-rc5 that one input can send two named debounced requests (`vx-get` and
  `vx-get:check`), or choose the fallback of design § 3.1; record which here. Done when a scratch pane shows both
  patches arriving.
- [x] **C1** `ShellSignals`: `caret`, `lineBad`. `DocumentsModel`: `Where` bound from the address; `Address()` carries
  `where`; an address with `field`/`op`/`value` is rewritten and redirected once (R1.2). `TypedValue` and the
  three-select branch of `RunAsync` removed; the body is `where` as written (R1.4); `RawEdited` keeps precedence
  (R4.3). Done when `/documents?db=shop&box=orders&where=status%20eq%20paid` runs the query and the wire path shows
  the request.
  *Done 2026-11-28, done differently: `ShellSignals` `caret` and `lineBad` are not added (they belong to the deferred
  live check). Also changed: `_DocumentsPane.cshtml` (one text input; the hint names the operators and the stow_box's
  fields), `Notice.Refusal` and `ErrorEnvelope` (the server's `position` and `token` shown beside the message),
  `StowApiClient` (carries both), and `engineering/explorer.md` (D1, in brief). `OperatorsOf` is removed with the
  selects. Verified by a real run: `Stow.Server.Local` on port 5500 seeded with four orders and two indexes, and the
  real `Stow.Explorer` on 53014 signed in with the dev token. Results: empty line 4 rows; `status eq paid` 2 rows;
  `status eq paid and total gte 100` 1 row; `{"status":"open"}` 1 row (sent as JSON); `status eq paid and total gte`
  refused `400 invalid_parameter` with "(character 28)"; `{status: paid}` refused as not JSON, nothing sent;
  `nickname eq bob` refused `422 index_required`; `?field=status&op=eq&value=paid` redirected to
  `?where=status%20eq%20paid` and `?field=total&op=in&value=20,300` to `where=total in [20, 300]`, 2 rows each. Not
  checked: a browser's rendering, and the Edit-as-JSON round trip by hand.*
- [ ] **C2** `OnGetCompleteAsync` and `_LineCompletions` (R3.1, design § 3.2). Done when a `GET …?handler=Complete`
  with a caret returns the listbox for each case.
- [ ] **C3** `OnGetCheckAsync` and `_LineStatus`; the wire path showing the request and the canonical `query` (R2,
  R4.2, design § 3.3). Done when a refused line disables Run with the server's words and position, an accepted line
  shows its twin, and an empty line shows `GET …/documents`.
- [ ] **C4** The markup (design § 3.1): the input as a combobox, the `?` popover with `Describe`, Run on `lineBad`;
  the selects removed; `components.css` for the listbox, the status line and the muted end-of-line refusal, on the
  tokens, no colour literal (R1.1, R3.3, R4.1). Done when the pane renders with no script and Run works by plain form
  submission (the no-agent path of 007-0 R7.2).
- [ ] **C5** The `query-line` island (design § 3.5, R3.3, R5.3). Done when it is under 100 lines, own script under
  400 in all, and the CSP grep passes.
- [ ] **C6** Hand check against the seeded shop, recorded here with what was typed and what was shown:
  - `status eq paid` → results; wire path shows the text request and `understood as {"where":{"status":"paid"},…}`;
  - `status eq paid and (tier eq gold or total gte 1000)` → results; twin shows nested `all`/`any`;
  - `total gte 50 and total lt 500` → twin shows one range leaf;
  - `status in [paid, shipped]`, `tags contains sale`, `createdAt gte 2026-10-01T00:00:00Z`, `email exists false`;
  - `status eq paid and total gte` → refused at the end, muted while typing, Run disabled; `100` typed → enabled;
  - `sku eq 1001` → `index_required` with the Indexes link; declare an index on `sku` in another tab; the next
    keystroke offers `sku` and `Check` accepts;
  - `status gt 1` → the server's refusal; `a and b or c` → *add parentheses* at the position of `or`;
  - `{"status":"paid","total":{"gte":1000}}` → sent as JSON; `{status: paid}` → *not JSON* before sending;
  - completions: at the start the fields with types and indexes; after `total` its operators with glosses; after
    `gte` the number hint; after `exists` true/false; Arrow, Enter, Tab, Escape as R3.3; the OS narrator reads the
    options;
  - an old address `?field=status&op=eq&value=paid` → redirected to `?where=status%20eq%20paid`;
  - *Edit as JSON* opens on the canonical twin, sends as written and is marked;
  - reload, back, forward and a shared address show the same pane; a tab holding an unsent line shows its mark;
  - the hostile stow_box: a line of quotes, braces and `</script>` is refused with the token shown inert.

## D — Documents

- [ ] **D1** `engineering/explorer.md`: *The query line* and the new invariant (design § 7).
- [ ] **D2** 007 `requirements.md`: R5.1 and R5.3 marked *superseded by 016*.
- [ ] **D3** Whole-solution build and test after the change, counts recorded here against A0.
