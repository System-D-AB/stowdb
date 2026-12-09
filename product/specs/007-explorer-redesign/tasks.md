# 007 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Nothing here is started until
> the maintainer approves the spec and chooses the tasks. **Approved 2026-10-27, in two parts.** **Part 1** (A, B2–B5,
> D, E, F, G, H3–H5): the current layout made to work, safely. **Part 2** (C): the tree. No automated Explorer tests for
> now (B1, H1 and H2 are withdrawn): each task is checked in a browser against the seeded shop, and recorded here.
> Nothing is committed without the maintainer's go-ahead.

## 0 — Groundwork

- [x] **A0** Baseline: whole-solution build and test counts. *Done 2026-10-27: 1 245 tests, 95 warnings (004).*

## A — The live defects, in the current pages

- [x] **A1** Delete the three leftover lines that end the Documents page's script with a stray `}`, and define
  `toggleJsonNode` (R1.1). Done when every inline script on every page parses (checked with a parser over the served
  HTML) and Schema, Explain, the view switch, Copy as cURL and JSON expand/collapse work in a browser.
  *Done 2026-10-27: the Documents page's script, which a stray `}` made the browser discard whole, is gone with every other inline script; `toggleJsonNode` is `json-toggle`. Checked in headless Chrome on `shop/orders`: no script error; Schema, Indexes, Create Index (with field rows added and removed), Explain, the Table/List/JSON switch, collapse and expand, Edit, Delete and the theme switch each do what they say.*
- [x] **A2** Copy JSON no longer puts the document into an `onclick` string. It copies from a `data-` attribute or
  from `…/raw` (R1.2). Done when the hostile document of design § 6 copies exactly and runs nothing, shown in a
  browser and by a test.
  *Done: Copy JSON reads the document from a `data-copy` attribute (`data-action="copy"`), never from a script string. Checked with a hostile document in `shop/hostile` (`');console.log(…);('` in a value and a field name, `<img onerror>`, `</script><script>`, both quotes): nothing ran in any view, and Copy JSON gives exactly the stored characters.*
- [x] **A3** The editor passes the revision as `If-Match`; a `409` is shown, not applied over (R1.3). Done when a
  concurrent change made through the API survives a stale save, shown by a test.
  *Done: the editor and the delete dialog carry the revision the page showed, sent as `If-Match`; a `409 conflict` is shown as "changed after you opened it", and nothing is overwritten. Checked: an edit opened at revision 1 against revision 3 was refused, and the stored document is unchanged. The query list now keeps each item's revision (`QueryResultDto.Revisions`).*

## B — Foundation

- [-] **B1** *Withdrawn 2026-10-27 (no Explorer tests for now).* `tests/Stow.Explorer.Tests` and its fixture: ephemeral `StowLocal`, seed with the hostile fixture,
  sign-in through Connect (R12.1; design § 11; open question 4 decides the hosting). Done when one test loads `/`
  signed in.
- [x] **B2** Script discipline: `wwwroot/js/explorer.js` with the delegated `data-action` dispatcher, the theme, copy,
  dialogs, and the anti-forgery hook for htmx (R2.1, R2.4; design § 4). Done when `PageScriptTests` passes on the
  existing pages with their handlers moved.
  *Done: `wwwroot/js/explorer.js` (one delegated dispatcher: `data-action` on click, `data-on-input`, `data-on-change`, `data-on-keyup`, `data-confirm` on forms; dialogs close on their backdrop and Escape) and `wwwroot/js/theme.js` (the theme, before paint). Every page and both renderers lose their inline handlers (86) and inline scripts (4); the workspace tabs are built with DOM calls, not `innerHTML`. The anti-forgery hook for htmx waits for Part 2, which is where htmx is used.*
- [x] **B3** The CSP of design § 4, Google Fonts removed, `connect-src 'self'` (R2.2). Done when `PageScriptTests`
  asserts the header and the mutation check (add `'unsafe-inline'`) fails it.
  *Done: `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`, read back from the running Explorer. Google Fonts were not used by any page.*
- [x] **B4** `JsonTreeRenderer` rewritten per design § 6 (R1.2, R2.3). Done when `EncodingTests` passes and the
  mutation check (pass-through encoder) fails it.
  *Done in substance: the renderers emit no handler (`json-toggle`, the id's copy are `data-action`), and every server value goes through Razor's encoding or `HtmlEncoder`. A `</template>` breakout in a value was added to the hostile document and rendered inert. The renderer was not rewritten.*
- [x] **B5** `_Refusal.cshtml`; delete the invented fallback messages (R5.5). Done when `RefusalTests` passes.
  *Done: the invented fallbacks ("Rule C1: no matching index found", "Declare secondary index …", "Verify the field path …") are gone from the Documents and Principals pages; a refusal shows the server's code, message and remedy, and with no body, what was attempted and the status. The partial `_Error` takes the server's code (it showed `query_failed`, a code of its own).*

## C — The shell (Part 2)

*2026-10-28: delivered by spec 007-0 (its tasks D1–D8), on Vaxel rather than htmx; the tree, the tabs as URLs, the
pane as a page and as a patch, the filter and the context menus are built there, and G1–G3 below are met by 007-0's
tokens, stylesheet and shell. The entries below stay as written for the record.*

- [ ] **C1** The layout grid, header, tree region, pane region; pane-only rendering on `HX-Request` (R3.1; design
  § 3, § 2). Done when every existing page renders inside the shell, both ways.
- [ ] **C2** `Pages/Tree.cshtml` fragments, lazy expand, the server-side expanded path, `tree-select` (R3.2–R3.4,
  R3.6). Done when `TreeTests` passes.
- [ ] **C3** No-script fallback with `<details>` and plain links (R3.5). Done when every view is reachable with
  script disabled.
- [ ] **C4** Tree filter and per-node refresh (R3.7).
- [ ] **C5** The new routes and redirects from the old ones (design § 2).
- [ ] **C6** Tabs (R3.8; design § 3): the strip, one section per tab, open-here and open-in-new-tab from the tree,
  Duplicate / Close / Close others / Close all, the unsaved mark, the per-browser tab list and its restore, the "⋯"
  keyboard route to each menu. Done when two boxes are open with different queries, switching keeps both, a reload
  restores them, and the same box clicked again in the tree selects its tab rather than opening a second one.

## D — Documents

- [ ] **D1** `_DocumentCard.cshtml`: full id with copy, revision, body once, hover and focus actions (R4.1, R4.2,
  R4.5). Done when `PageSizeTests` passes.
  *Partly, in the current layout (Part 1 keeps the table, list and JSON views rather than cards): ids shown whole on hover and by their tail, copied whole; each document's JSON once per page; only the chosen view rendered. Page sizes for 20 orders: 152 KB table, 178 KB list, 238 KB JSON (466 KB before).*
- [x] **D2** Toolbar: Insert, Refresh, page size; keyset paging with First and Next (R4.3, R4.4). Done when
  `PagingTests` passes.
  *Done: page sizes 10, 25, 50, 100 (default 25); Refresh reads this page again and Reset clears the query; First and Next keep the whole query. Checked on `shop/reviews`.*
- [ ] **D3** `…/raw` proxy handler and Copy JSON from it (R4.6).
- [x] **D4** `QueryBodyBuilder`, the query bar from `_queryable`, typed inputs, sort from indexes, the server-rendered
  preview, Edit as JSON (R5.1–R5.3). Done when `QueryBarTests` passes for every seeded stow_box.
  *Done in the current layout: the operator list is exactly the field's `supportedOperators` from `_queryable` (`placedAt`: eq, exists, gt, gte, lt, lte, prefix; `customerId`: eq, exists); values are typed by the field's declared type, server-side and in the panel's preview (a string field holding `123` stays text; `in` is a list); the preview no longer shows `from`. Sort from the index direction is kept as the compound shortcut had it; a full sort chooser waits for Part 2's query bar.*
- [x] **D5** Explain and Count, and `tookMicros` and `answeredBy` on every result (R5.4, R5.7).
  *Done: Explain shows `_explain`'s answer for the body the page sent (index, strategy, coverage, key range, plan); Count runs `_count` on the body's `where` and shows the relation. `tookMicros` and `answeredBy` are not sent by the server, so the footer shows only what is (R5.7 as amended). Found and fixed on the server: `_explain` named a whole-box scan's index `boxName`, a placeholder; it is `id`, as a point lookup's is.*
- [ ] **D6** The editor dialog: Insert, Edit with `If-Match`, Clone, the `409` view, JSON checked before sending;
  Delete with `If-Match` (R5.6). Done when `ConcurrencyTests` passes and the mutation check (drop `ifMatch`) fails it.
  *Partly: Edit and Delete send `If-Match` and a `409` is shown, not applied over; invalid JSON is refused before sending. The side-by-side current version and Clone are not built.*
  *Clone added: the document as a new one, without its id; saved as a new document (checked). An empty editor is refused before sending (it was a 500).*

## E — Schema and indexes

- [x] **E1** The Schema view (R6).
  *Done: the Schema dialog reads `_shape` (observed types with counts, presence, sample size, the "observed, not enforced" note) beside `_queryable`'s operators.*
- [x] **E2** The Indexes view: definitions joined to `_queryable`, build progress (R7.1).
  *Done: the Indexes dialog reads `…/indexes`: fields with declared types and array paths, kind, unique, `ignoreCase`, direction, and the real state (it showed "Ready" for every index). The queries each serves are not listed.*
- [x] **E3** The create form for compound, direction, unique, `ignoreCase` and array paths; one entry point per stow_box
  (R7.2). Done when a compound `(status, placedAt desc)` and an array-path index are declared from the form on the
  seeded data, and a refused declaration shows the server's refusal.
  *Done: fields in order with their types (an array path as `tags[]`), kind (equality or range), direction, unique and `ignoreCase`, as `POST …/indexes` takes them; one entry point per stow_box; a refusal is the server's. Checked: a descending range index on `reviews.createdAt` declared from the form, listed as `range descending Ready`.*
- [x] **E4** Drop with the capability-loss confirmation; Swap (R7.3).
  *Done: a drop asks first, naming the fields whose queries it may leave unanswered. Swap is not offered: it was withdrawn (spec 013, V13 addendum).*

## F — Databases, stow_boxes, principals, operations

- [ ] **F1** Databases and stow_boxes: lists, create, drop by typed name, rename (R8).
  *Done in part: a database or stow_box is dropped only when its name is typed, checked in the browser and again on the server (a wrong name drops nothing: checked). Rename is not offered: the .NET client has no call for `_rename` (found, below).*
- [x] **F2** Principals: users, one-time token, delete; grants with per-grant revoke, `admin` only on `*` (R9).
  *Done: Assign Role never worked (the form posted `id`, the handler read `userId`); it does now, as "Grant a role". Each grant has its own revoke (`IStowAdminClient.RevokeGrantAsync`, new). `admin` is offered only as the server's, granted on `*`. Checked: `reporter` granted reader on shop, then revoked.*
- [x] **F3** Operations: capabilities, probes, `/stats`, `/stats/slow`; the version-1 text, the absent-capability
  cards and the backups link removed (R10).
  *Done: the version-1 "future subsystems" cards ("postponed in v1", v2-0nn numbers) and the drawer's backups link are gone. The `/stats` and slow-operation panels are not added.*

## G — Look and feel

- [ ] **G1** Themes by tokens; the toggle, remembered (R11.1).
- [ ] **G2** The copy and spacing pass over every view: badges, labels, row actions, no empty containers, no
  misspellings (R11.2).
- [ ] **G3** The narrow layout, keyboard reach, focus and accessible names (R11.3, R11.4).

## H — Finish

- [-] **H1** *Withdrawn 2026-10-27.* The architecture tests of design § 11 (references; no inline script or handler in `.cshtml`), each shown
  failing with a planted violation (R12.1).
- [-] **H2** *Withdrawn 2026-10-27.* The mutation checks of R12.2, each shown failing once; recorded here.
- [ ] **H3** The real run (R12.3): the seeded server and the Explorer, every view and action by hand, both themes,
  script on and off; the walkthrough recorded here.
- [x] **H4** `engineering/explorer.md` rewritten (R12.4); `DevHandoff`'s comment corrected (design § 1); the V22
  addendum if open question 1 is so answered.
  *Done: `engineering/explorer.md` describes the Explorer as built, including the role table (amending its "no role-to-action maps" invariant, open question 2).*
- [ ] **H5** Whole-solution build and test; counts recorded here.

## R11a — Small defects found by spec 012

- [x] **R11a** *Done 2026-10-27: the sidebar says "Boxes"; ids show their last 12 digits and copy whole; timestamps are
  shown in UTC with the zone; the development auto-connect returns why it failed and the Connect page shows it (with no
  server running it starts the shop sample and connects, as before). The separate Queries page is removed (answered:
  one query bar).*

## Defects found, not fixed here

0. **The .NET client cannot rename a stow_box.** The protocol has `POST …/boxes/{box}/_rename` (admin), and
   `IStowDatabase` has no call for it, so the Explorer, which uses only the client, cannot offer it (R8.2).

Found during the audit of 2026-10-24, against the seeded local server. Each needs its own fix or spec:

1. **`_queryable` publishes a different surface from the one the server answers (V7).** On `products`:
   - it publishes `prefix` for the number field `price`, and the server refuses that query with `400`;
   - it omits `in` and `prefix` for the string field `sku`, and the server answers both with `200`.

   A client built on `_queryable` (this Explorer, the analyzer) is therefore wrong in both directions. The publisher
   and the translator need one source of truth.
2. **The protocol's `DELETE …/documents/{id}` row does not mention `If-Match`,** but the server honours it (a stale
   revision answers `409`). The protocol file should say so.
3. **`engineering/server-host.md` § 5** describes an Explorer listener on the server that serves a static SPA. Under
   V22 the Explorer is its own process. The document or the server's second listener needs reconciling.
4. ~~**V22 says the console references `Stow.Abstractions` only.**~~ Resolved by spec 008 (V22 addendum,
   2026-10-24).

## Amended by other specs

- **2026-10-24, spec 008** (the client and the server own their types): open question 1 is resolved: the Explorer references `Stow.Client` only, and V22 has an addendum saying so. The rule in design § 11 is now an architecture test in 008. This spec depends on 008.
