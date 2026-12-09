# 007-0 — Explorer: the application base and design system

> **Status:** drafted 2026-10-28; open questions answered 2026-10-28 (below), awaiting the maintainer's task
> selection. **Decides from:** V18 (the console is a pure client of the public API, strict CSP),
> V22 (server-rendered, in its own process, no per-user UI state on the server; htmx named as the mechanism: this
> spec proposes an addendum), V53 (refusal by name). **Depends on:** 008 (the Explorer references `Stow.Client`
> only). **Blocks:** 007 Part 2 (the tree, tabs and the look-and-feel tasks G1–G3 are built on this base, not on
> today's pages).

## Introduction

Spec 007 makes today's Explorer pages work and then redesigns them. Before that redesign is built, the Explorer
needs a **base**: a way of rendering screens, a set of components, a stylesheet of its own, and a script discipline,
so that every 007 view is assembled from parts that already exist and already have tests, rather than hand-written
page by page as the current ones were.

Today's base is what spec 007's audit found: Razor Pages, htmx loaded and unused, 1 MB of vendored Primer CSS of
which a few hundred lines are used, a 356-line layout with the navigation written three times, inline `style=`
attributes on most elements, and one 481-line `explorer.js` that dispatches twenty `data-action` names. It works
after 007 Part 1, but nothing in it is reusable, and nothing in it is tested.

This spec delivers three things, in order:

1. **A decision on the rendering mechanism.** The candidates are: htmx as V22 names it; **Vaxel**, a
   hypermedia framework for .NET built by the same company ([github.com/System-D-AB/vaxel](https://github.com/System-D-AB/vaxel),
   1.0.0 on nuget.org, MIT); or a small JavaScript framework. The evaluation is in `design.md` § 1. **The recommendation is Vaxel,** adopted as a pinned
   package with the gates of R9, so that the Explorer becomes Vaxel's first real application and the way to build
   hypermedia web apps on .NET is Vaxel's concern, not StowDB's.
2. **A design system:** tokens, a stylesheet the Explorer owns, and a catalogue of components, each a Razor unit with
   a documented contract, shown together on one gallery page.
3. **A shell** built from those components: header, tree, tab strip, working pane, notices and status bar, with its
   mechanics (regions, page-or-patch, tabs as URLs) settled once so 007's views only fill the pane.

StowDB is a learning project, not a product; the base may take as long as it needs to be right. "Right" here means:
every screen reachable as a page, every component shown in the gallery, every guarantee held by a test rather than
by discipline.

## Requirements

### R1 — Rendering model

- **R1.1** Every byte of HTML comes from Razor on the server: Pages, partials, view components and tag helpers. No
  client template, no client render tree, no JSON rendered by script into HTML.
- **R1.2** Every screen and every patch target is reachable as a full page at its own URL: opened directly, reloaded,
  and reached by back and forward, it shows the same content. A patch is an optimisation of a page, never a
  capability the page lacks. This is asserted by a parity test over every route (R7.2), not by convention.
- **R1.3** With script disabled, every link navigates and every form submits as a full page load, and every action
  of the Explorer is still possible.
- **R1.4** The server holds no per-user UI state between requests. State lives in the URL (what is shareable), in
  StowDB (data), or in the client's signal bag (ephemeral UI state the server may read as advisory input but never
  as authority).
- **R1.5** A handler that answers a page and a patch writes the content once: the page's region and the patch's
  fragment are the same Razor unit.
- **R1.6** A refusal (the server's `code`, `message`, `remedy`, V53) is rendered through the same path as a success,
  as a notice in a known region, with the status the API returned. It is never a thrown exception reaching the user
  and never a message the Explorer wrote itself.
- **R1.7** **The browser's address is the Explorer's, not the wire's** (the maintainer, 2026-10-28). The Explorer
  chooses its own URL scheme for the address bar, any pattern and query string it finds easiest, and never has to
  mirror `/v2/dbs/{db}/boxes/{box}/…`. A URL must still identify a view well enough for R1.2 (open it directly,
  reload, back and forward), nothing more. The wire path the view talks to (`POST /v2/dbs/shop/boxes/customers/_query`)
  is **shown in the pane**, under the tab, exactly as the request is sent; it is information for the user, not
  navigation. There can be many databases; their names belong in the pane and the tree, not in a scheme the address
  bar has to carry.

### R2 — Security posture

- **R2.1** The Content Security Policy is `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'
  data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self';
  frame-ancestors 'none'`. **No `'unsafe-inline'` for styles either:** every `style=` attribute in the pages goes.
  The policy is read back from the running Explorer by a test.
- **R2.2** No page holds an inline `<script>` with code, an inline event handler, a `javascript:` URL, or a `style`
  attribute. An architecture test scans every `.cshtml` and fails on any of them.
- **R2.3** No attribute value is ever evaluated as code on the client: the mechanism chosen in R9 has no expression
  language, and the Explorer's own script contains no `eval`, `new Function` or `innerHTML` from a string.
- **R2.4** Every mutating request carries the anti-forgery token, whether sent by a form or by the agent, read from one
  `<meta>` in the layout. A mutating request without it is refused (tested).
- **R2.5** The bearer token stays in the encrypted `HttpOnly`, `SameSite=Strict` session and is never in a page,
  attribute, signal or log.
- **R2.6** Signals (client UI state sent with requests) are user input. The Explorer never decides a permission, a
  database, a stow_box name or a document id from a signal; those come from the URL, the form and `_whoami`. The
  rule is stated in `engineering/explorer.md` and, where the mechanism provides an analyser for it, the analyser is
  on.
- **R2.7** Server-supplied text (document values, field names, index names, database names) reaches a page only as
  Razor-encoded text or attribute values; the hostile fixture of 007 design § 6 renders inert through every
  component of R4.

### R3 — Tokens and theme

- **R3.1** The Explorer owns its stylesheet: a tokens file (colour, type, spacing, radius, shadow, z-index, motion),
  a base file (reset, typography, focus ring), and one file per component family. The vendored `primer.css` (1 MB)
  is removed. The Primer palette values stay, because the maintainer follows GitHub's style; the names are the
  Explorer's.
- **R3.2** Light and dark themes are two token sets. Dark follows `prefers-color-scheme` by default; a switch sets it
  explicitly and remembers it per browser; the choice is applied before first paint (no flash).
- **R3.3** Every colour pair used for text on a surface meets WCAG AA (4.5:1 for text under 24 px, 3:1 above), in
  both themes, checked by a test over the tokens file.
- **R3.4** Monospace for ids, JSON, paths, headers and anything the user may copy; the system UI font for the rest.
  Fonts are system fonts; nothing is fetched.
- **R3.5** The total stylesheet is under 60 KB uncompressed. No CSS build step: files are served as written.

### R4 — The component catalogue

- **R4.1** Each component below is one Razor unit (partial, view component or tag helper, chosen per `design.md`
  § 4), with a model type that names its inputs, its states, and its accessible name. No page writes a component's
  markup by hand.
- **R4.2** The catalogue (the full list is `design.md` § 4):
  - **Shell:** app header, breadcrumb, account menu, theme switch, navigation tree with filter and context menu,
    tab strip, working pane, notices region, status bar, command palette (jump to).
  - **Actions:** button (default, primary, danger, invisible; sizes; loading; disabled with reason), icon button,
    button group, segmented control, action menu, context menu, link.
  - **Forms:** text input, search input, number input, select, checkbox, radio group, textarea, JSON editor
    (textarea with validation feedback), field with label, hint and error, form actions row, inline validation
    message, typed value input (by `_queryable` type).
  - **Data display:** data table (sticky header, row hover actions, empty state, overflow), key-value list, JSON tree
    (collapsible, depth-limited, long strings cut with show-all), document card, id with copy, timestamp (UTC),
    label, counter, state badge (Ready / Building with progress), type badge, presence bar.
  - **Feedback:** notice (info, success, attention, danger; dismissible), refusal (code, message, remedy, link),
    empty state, loading indicator, progress bar, skeleton for a pane while a patch is in flight.
  - **Overlays:** dialog (confirm, form, guarded delete by typed name), side panel, popover, tooltip.
  - **Navigation:** underline tabs (view switch within a pane), pagination (First / Next, keyset), disclosure.
- **R4.3** Every component has keyboard reach and visible focus; icon-only controls have accessible names; dialogs
  trap focus and close on Escape; menus are arrow-key navigable. Checked by an accessibility pass over the gallery
  (R7.5).
- **R4.4** An action the caller's role cannot perform is rendered **disabled with a tooltip naming the role**, from one
  helper that reads `_whoami` and the protocol's role order (`Services/Roles.cs`, 007 R4.2). No component decides a
  permission on its own.
- **R4.5** Icons are the Octicons already in `Rendering/Octicons.cs`, inline SVG, `aria-hidden` unless they carry
  meaning. No icon font, no emoji.

### R5 — The gallery

- **R5.1** A page at `/_design`, served in Development only, shows every component of R4 in every state and both
  themes, with the Razor that produces it beside it. It is the living style guide and the place a new component is
  built first.
- **R5.2** The gallery is itself built from the shell, so the shell is shown too.
- **R5.3** The gallery is what the accessibility and CSP checks (R7) run against, so a component cannot ship a state
  that was never looked at.

### R6 — The shell

- **R6.1** The layout has these regions, each with an id, each a patch target and each present on every signed-in
  page: `#tree`, `#tabs`, `#pane`, `#notices`, `#status`. The header is static.
- **R6.2** The tree holds the server, its databases (as `_whoami` grants them), each database's stow_boxes with their
  id type, then Principals and Operations. Children load on first expand without a page load; the current path is
  expanded server-side on a direct load; with script off, the tree is `<details>` and plain links. It filters as the
  user types (the filtering is done on the server over the same model, so what is shown is what the caller may
  open), and each node has Refresh.
- **R6.3** **Tabs are URLs.** The tab strip lists open tabs; the selected tab is the one whose URL the pane is
  showing. The list of open tabs (database, stow_box, last URL, order) is client state, remembered per browser, sent
  with requests as advisory input and rendered by the server; the server never stores it. Selecting a stow_box in the
  tree opens it in the selected tab (or selects the tab that already holds it); *Open in new tab* and *Duplicate*
  add a tab; Close, Close others and Close all remove. A tab's own state (its query, page, view) is in its URL, so
  switching tabs is navigating. A tab with an unsent edited query shows a mark; that draft is kept per tab in the
  browser session and restored when the tab is selected again. *(This replaces 007 design § 3's "one DOM section per
  tab"; see `design.md` § 12.)*
- **R6.4** The pane is replaced by patch on navigation within the shell and the address bar follows; the tree's
  selected node and the tab strip update in the same response, so the DOM cannot disagree with the URL.
- **R6.5** The notices region shows refusals and outcomes; a notice is announced to assistive technology; it is
  dismissible and never covers content.
- **R6.6** The status bar shows the server address and connection state, and whatever the last response said (rows,
  more follow, the index that answered, the node and its lag on a cluster). Nothing is shown for a value the server
  did not send.
- **R6.7** The command palette (Ctrl K) lists databases, stow_boxes and views the caller may open, filtered on the
  server as the user types; Enter navigates; Escape closes.
- **R6.8** The layout works from 1280 px; below that the tree collapses behind a toggle. The tree is resizable between
  200 and 480 px, remembered per browser.

### R7 — Verification

*Amended 2026-10-28: no automated Explorer tests for now (the maintainer, open question 4). R7.1–R7.8 below are
kept as the list of what must hold; each is checked by a real run and recorded in `tasks.md`, as 007 does. When
tests are allowed, they are these, unchanged.*

- **R7.0** Each guarantee below is verified by hand in a browser against the seeded shop, both themes, script on
  and off, and the outcome written beside the task that claims it. A claim without a recorded run is not done.
- **R7.1** `tests/Stow.Explorer.Tests` hosts the Explorer in-process against an ephemeral seeded server and signs in
  through the real Connect form.
- **R7.2** **Parity:** for every route of the Explorer, the page's region equals the patch's fragment, structurally,
  with legitimate differences declared by name. A route reachable only as a patch fails.
- **R7.3** **CSP and markup:** the header of R2.1 exact; no inline script, handler, `javascript:` URL or `style`
  attribute in any served page (R2.2); the agent bundle contains no `eval`, `new Function` or `innerHTML` assignment
  (R2.3).
- **R7.4** **Encoding:** the hostile fixture renders inert through every data-display component, and the raw document
  copies byte-exact.
- **R7.5** **Accessibility:** an automated pass (axe or equivalent) over the gallery in both themes reports no
  violations; keyboard reach of every control is checked by a browser test over the gallery.
- **R7.6** **Tokens:** the contrast check of R3.3; a size check of R3.5; a check that no component stylesheet uses a
  colour literal instead of a token.
- **R7.7** **Architecture:** `Stow.Explorer` references `Stow.Client` only (exists); the Explorer's packages are only
  those approved in `Directory.Packages.props` (exists); no `.cshtml` carries a raw `hx-` attribute or any attribute
  of the mechanism that its tag helpers do not emit (so the mechanism stays replaceable behind the tag helpers).
  *Amended 2026-10-28:* Vaxel 1.0.0 has tag helpers for only part of its vocabulary; the raw attributes a view may
  carry are listed in `engineering/explorer.md` § 6 (`vx-persist`, `vx-signals-if-missing`, `vx-confirm`) and
  nothing else.
- **R7.8** **Mutation checks**, each shown failing once: drop the encoder → R7.4 fails; add `'unsafe-inline'` → R7.3
  fails; make a region patch-only → R7.2 fails; put a colour literal in a component stylesheet → R7.6 fails.
- **R7.9** **A real run** of the gallery and the shell in a browser, both themes, script on and off, recorded in
  `tasks.md`.

### R8 — Documentation

- **R8.1** `engineering/explorer.md` is rewritten: the rendering model, the regions, the signal rules, the component
  catalogue (a table pointing at the gallery), the script discipline, the CSP, the tests, and **how to build a new
  screen** step by step (page model, fragment, page-or-patch, regions it patches, the parity route to add).
- **R8.2** `product/decisions.md` gains an addendum to V22 recording the mechanism decided in R9 (htmx → Vaxel if so
  decided), what stays (server-rendered, own process, no per-user state, strict CSP, SSE for live data) and what the
  Explorer must do if the mechanism has to be replaced (the tag-helper seam of R7.7).
- **R8.3** Every defect or gap found in the mechanism while building the Explorer is recorded in `tasks.md` under
  *Found in Vaxel*, with what the Explorer did meanwhile. Nothing in Vaxel's repository is changed from this
  repository (commit scope); the maintainer carries findings over.

### R9 — The mechanism, and the gates on adopting it

- **R9.1** The mechanism is one of: (a) htmx, pinned and vendored as V22 says, with an own morph extension and own
  page-or-patch helper; (b) **Vaxel** (`Vaxel.AspNetCore`, `Vaxel.Testing`, `Vaxel.Analyzers`), pinned to an exact
  version in `Directory.Packages.props`; (c) a JavaScript framework. `design.md` § 1 evaluates all three; the
  recommendation is (b). The maintainer decides (open question 1).
- **R9.2** If Vaxel: the Explorer uses only its public API (tag helpers, `PageOrPatch`, `Patch`, `IFragmentComposer`,
  `[FromSignals]`, `Vaxel.Testing`) and never its internals. The packages are the published ones on **nuget.org**
  (`Vaxel.AspNetCore`, `Vaxel.Testing`, `Vaxel.Analyzers`; `Vaxel.Client` comes transitively), pinned to an exact
  version, like every other package in `Directory.Packages.props`. No local feed, no project reference to a sibling
  checkout, no `NuGet.config` of its own. A fix the Explorer needs waits for a Vaxel release; until then it is
  recorded under *Found in Vaxel* (R8.3).
- **R9.3** If Vaxel: it is adopted whole, including its testing harness and analysers; the Explorer does not keep a
  second mechanism beside it. htmx and the `Htmx` package are removed.
- **R9.4** If Vaxel: the Explorer's own script is **islands only** (`design.md` § 6), each under 100 lines, mounted on
  elements the agent preserves; the Explorer never calls the agent's internals. Total own script under 400 lines.
- **R9.5** Whatever is chosen, a test proves the seam: no `.cshtml` writes the mechanism's raw attributes (R7.7), so
  replacing it touches no view.
- **R9.6** Before anything else is migrated, a **spike** builds the Documents view's pane (query bar, result table,
  paging, one refusal) on Vaxel and shows R7.2 and R7.3 holding for it by a real run (page and patch compared by
  hand; the CSP header read back). Its outcome is recorded in `tasks.md` (task A3). The mechanism is decided; the
  spike is where the first *Found in Vaxel* entries are expected.

## Answered (maintainer, 2026-10-28)

- **Addresses:** the Explorer's URL scheme is its own; the wire path is displayed in the pane, not carried in the
  address bar (R1.7, design § 5a).
- **The mechanism (1):** **Vaxel, all the way.** A shortcoming found while building the Explorer is fixed in Vaxel,
  not worked around here; until a release carries the fix it is recorded under *Found in Vaxel* (R8.3).
- **V22 (3):** amended by a dated addendum naming Vaxel (R8.2); V22's constraints (server-rendered, own process, no
  per-user UI state, strict CSP, SSE for live data) stand.
- **Tests (4):** **none for now; postponed as far as possible.** R7's automated tests are withdrawn; each guarantee
  is checked by a real run in a browser and recorded in `tasks.md` (R7 as amended below). `Vaxel.Testing` and the
  test packages are not added. The parity invariant (R1.2) is therefore held by the `PageOrPatch` discipline and by
  hand-checking each route as page and as patch, not by a harness; the spec says so plainly rather than pretending.
- **Class names (5):** Primer's names (`Button`, `Label`, `Counter`, …) on the Explorer's own tokens.
- **Browser baseline (6):** evergreen browsers of the last year, whatever the operating system. Native `<dialog>`,
  `popover`, `:has()` and view transitions are features of the browser, not of Windows, Linux or macOS: Chrome, Edge,
  Firefox and Safari ship them on every desktop they run on (dialog since 2022 everywhere; `popover` and `:has()`
  since 2024 in all four; view transitions last in Firefox, 2025). Anything older gets the no-script page path,
  which is complete.
- **Package source (open question 2):** nuget.org. `Vaxel.AspNetCore`, `Vaxel.Testing`, `Vaxel.Analyzers` and
  `Vaxel.Client` 1.0.0 are published there (checked 2026-10-28); the source is
  [github.com/System-D-AB/vaxel](https://github.com/System-D-AB/vaxel) (R9.2).

## Out of scope

- The 007 views themselves (Documents, Schema, Indexes, Principals, Operations): they are built on this base by 007
  Part 2, which is amended to say so.
- Any change to the wire or the server. If the shell needs an endpoint (for example a filtered list of what a caller
  may open), the gap goes to the protocol by its own spec (V18).
- Interactive Blazor, a client router, offline, a component model on the client.
- A CSS or JavaScript build step; a package manager for the front end.
- Changing Vaxel from this repository (R8.3).
- Mobile layouts below 1280 px beyond the collapsed tree.

## Open questions (for the maintainer)

*All answered 2026-10-28; see **Answered** above. Kept as asked for the record.*

1. ~~The mechanism (R9.1): Vaxel, htmx with own helpers, or a JavaScript framework?~~ Vaxel.
2. ~~Where Vaxel's packages come from.~~ nuget.org.
3. ~~V22's wording: addendum naming Vaxel, or leave as "htmx plus a morph extension"?~~ Addendum.
4. ~~Tests: approve `tests/Stow.Explorer.Tests` and its packages?~~ Not yet; real runs.
5. ~~Primer's class names or prefixed?~~ Primer's names, Explorer's tokens.
6. ~~Browser baseline: evergreen, native `<dialog>`, `popover`, `:has()`, view transitions?~~ Yes.
