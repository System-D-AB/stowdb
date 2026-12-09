# 007-0 — Tasks

> Requirements: [`requirements.md`](requirements.md). Design: [`design.md`](design.md). Open questions answered
> 2026-10-28: Vaxel from nuget.org, V22 addendum, **no automated tests for now** (B2, C8's tests, F1–F3 are withdrawn;
> every "done when" that named a test is a real-run check instead), Primer's class names, evergreen browsers. The
> maintainer chose all phases on 2026-10-28; they were built in one run, recorded below. Nothing is committed without
> the maintainer's go-ahead. Each phase ends with a real run recorded here.

## A — Decision and spike

- [x] **A0** Baseline. *2026-10-28, before any change: whole-solution build 0 errors; `dotnet test`: every project
  green, among them Server.IntegrationTests 300, Execution.Tests 254, Client.Tests 136, Http.Conformance 87,
  Storage.Kernel.Tests 58, Index.Conformance 39. The Explorer served
  `style-src 'self' 'unsafe-inline'`; 1 MB `primer.css`; 481 lines of `explorer.js`; `htmx.min.js` unused.*
- [x] **A1** Open questions answered and recorded in `requirements.md`. *Done 2026-10-28.*
- [x] **A2** Packages. *Done: `Vaxel.AspNetCore` and `Vaxel.Analyzers` `[1.0.0]` from nuget.org in
  `Directory.Packages.props` and the approved list; `Htmx` removed from both; `Stow.Architecture.Tests` 32/32.*
- [x] **A3** The spike. *Done, and not thrown away: the Documents pane rebuilt on Vaxel became the real one (E4).
  Checked in the browser on `shop/customers`: the pane as a page and as a patch render the same partial by
  construction (`ShellPage.PaneAsync`); a query `tier eq Gold` posted, patched, its address pushed; the CSP header
  read back is R2.1's; script off: every link and form is a plain navigation. Four Vaxel findings came out of it,
  below.*

## B — Tokens and stylesheets (R3)

- [x] **B1** `tokens.css` (light and dark sets, Primer values, Explorer names), `base.css`; `theme.js` kept and
  rewritten to read the agent's persisted `theme` signal. *Done. Dark applies by `prefers-color-scheme` when no
  choice is remembered and by `data-theme` on `<body>` when one is; no flash (the script runs first inside body).*
- [ ] **B2** Contrast table, size, colour-literal grep. *Size: `tokens.css` 5.6 KB, `base.css` 1.6 KB, `shell.css`
  6.4 KB, `components.css` 16 KB: 30 KB together, under 60 KB. Colour literals outside `tokens.css`: none (grep
  `#[0-9a-f]{3,6}` over the other three files). The contrast table is not yet made; the pairs are Primer's, which
  pass AA, but that is their claim, not a check. Open.*
- [x] **B3** `primer.css` and `explorer.css` removed; `shell.css` and `components.css` written; **no `style=`
  attribute remains in any view** (data widths are `data-pct` attributes mapped by the stylesheet); CSP tightened to
  `style-src 'self'`. *Checked: every page renders with no CSP violation in the console; header read back:
  `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'`.*

## C — The component catalogue and the gallery (R4, R5)

*Done differently: the catalogue is partials with record models plus Primer-named classes, not tag helpers. A tag
helper adds little over `<button class="btn btn-primary">`; the one compile-time check the design wanted (an
`aria-label` on every icon button) is a review rule instead. The components exist as design § 4 lists them, in
these units.*

- [x] **C1** The gallery `/_design` (Development only), inside the shell, one section per family with the Razor
  shown beside it. *Done; `DesignModel` returns 404 outside Development.*
- [x] **C2** Actions: `btn` (default, primary, danger, danger-solid, invisible, dashed, sm, disabled with reason,
  loading), `btn-icon`, `BtnGroup`, `Menu` (native `popover`, opened by `popovertarget` and by right-click),
  role-gating by `disabled` + `title`.
- [x] **C3** Forms: `Field` (label, hint, error), the inputs, `Check`, `Radio`, typed value input in the query bar,
  the JSON editor side panel with the 409 side-by-side view.
- [x] **C4** Data: `Table` (sticky header, hover row actions, overflow), `KeyValue`, `JsonTreeRenderer` rewritten
  to `<details>` (no script; open to a depth; long strings cut in display only), `DocCard`, `Id` (tail shown, copied
  whole), `Label`, `Counter`, `Chip`, state badge, `Progress`, `Bar` with `data-pct`.
- [x] **C5** Feedback: `_Notices` (info, success, attention, danger; the refusal with code, message, remedy, link;
  dismiss by form), `Flash`, `_Blankslate`, `Spinner`, `Skeleton`.
- [x] **C6** Overlays: `Dialog`, `_GuardedDelete` (typed name; island enables the button; the handler checks the
  name again), `SidePanel` (editor, create index), `popover` menus.
- [x] **C7** Navigation: `UnderlineNav`, `Pagination` (First / Next, keyset), `_WirePath`, `<details>`.
- [x] **C8** The hostile fixture (quotes, `</script>`, `<img onerror>`, a `</template>` breakout, markup in a field
  name, a 220-character string) rendered through the table cells, the key-value list and the JSON tree in the
  gallery: *inert everywhere, read as text, nothing ran (console clean). The keyboard walk: tab reaches every
  control; menus take arrow keys; dialogs close on Escape. An automated accessibility checker was not run.*

## D — The shell (R6)

- [x] **D1** `_Layout` rebuilt: header, the five regions, `ShellSignals` declared, the agent and the antiforgery
  meta; `Regions.cs`; **the address scheme fixed** in `Addresses.cs` and design § 5a (`/server`, `/db?db=`,
  `/documents?db=&box=…`, `/schema`, `/indexes`, `/principals`, `/operations`, `/_design`); the old addresses
  redirect. *Done; every page renders inside the shell as a page and as a patch.*
- [x] **D2** The tree: from `_whoami` and the API; the shown database expanded; the filter applied on the server;
  Refresh; `<details>`-free (every node is a link, so script off needs nothing). *Done; lazy expand is "open the
  database", which expands it; a separate expand-only request was not needed.*
- [x] **D3** Tabs as URLs: open here (replaces the selected tab), open in new tab and duplicate (`?newtab=1`),
  close, close others, close all (forms), the `tabs` and `selected` signals persisted, the strip restored after a
  full load by the `tabs-sync` island, the 20-tab cap. *Checked: open here replaced the Server tab with shop; a
  second customers tab opened as "customers 2"; close returned to the neighbour. Not built: the unsent-draft mark
  (the query bar posts and renders, so a draft is the address once run) and the 4 KB draft cap: no draft exists.*
- [x] **D4** Notices, status bar, `_WirePath` on every pane. *Checked: a refused query showed `invalid_parameter`
  with the server's message and remedy and a link to Indexes, in `#notices`, with the pane untouched and the
  patch status 400.*
- [x] **D5** The palette (`/shell?handler=Jump`, server-filtered) and the `shortcuts` island (Ctrl K, `/`).
- [x] **D6** Islands: `islands.js` 97 lines, `theme.js` 11: 108 lines of own script in all, under 400. A `grep`
  for `eval`, `Function(`, `innerHTML` over them returns nothing. *(With Vaxel 2.0.0-rc2, `tabs-sync`, `tree-toggle`,
  `match-name`, `dialog-open` and `dialog-close` moved to declarative `vx-on` / `vx-bind` / `vx-attr:disabled` /
  `vx-class:tree-open` bindings; with rc3, `shortcuts` became two `keydown window` chains on the Jump button.)*
- [x] **D7** The 1280 px layout: below it the tree is a drawer behind the header's toggle. *Checked at 1000 px.*
  The tree is resizable 200–480 px, remembered per browser.
- [x] **D8** `vx-sse` and `IPushChannel` for build progress. *Built on Vaxel 2.0.0-rc1: `IndexBuildWatcher`
  (`IBus<IndexWatchRequest>` + `IPushChannel.From` with `.DistinctUntilChanged` and `.Throttle`) watches any index
  not yet `Ready` and pushes `#ix-state-{name}` and `#ix-answers-{name}` patches over `/_vaxel/stream`; idle when
  no index is building.*

## E — Re-basing the existing pages

- [x] **E1** Connect (restyled on the tokens; outside the shell) and Sign out (a POST from the account menu).
- [x] **E2** Server pane with the guarded drop.
- [x] **E3** Database pane with the guarded drop. *The id-type choice is shown but not sent: `CreateBoxAsync` takes
  a name only (below, Defects found).*
- [x] **E4** Documents: the real pane on the catalogue. *Checked: list, query, paging, the three views, Insert, Edit
  (If-Match), Clone, Copy JSON from `…/raw`, Delete with a native confirm.*
- [x] **E5** Schema and Indexes as panes under `UnderlineNav`; the create-index side panel with Add field / Remove
  last as links (no script).
- [x] **E6** Principals, every action role-gated; delete by typed name.
- [x] **E7** Operations.
- [x] **E8** Old addresses redirect; `explorer.js`, `htmx.min.js`, `primer.css`, `explorer.css` and the old pages
  deleted.

## F — Verification and finish (R7, R8)

- [-] **F1** *Withdrawn (no tests yet).* Page-vs-patch by hand: `/server`, `/db?db=shop`,
  `/documents?db=shop&box=customers` (and with a query, `v=json`, `edit=`), `/schema`, `/indexes` (and
  `create=true`), `/principals`, `/operations`, `/_design`: each opened directly and reached by a patch from the
  tree or a tab; same content both ways. *2026-10-28.*
- [x] **F2** The seam and the markup scan by `grep` over `Pages/`: no `hx-`; raw `vx-` beyond the tag helpers':
  `vx-persist`, `vx-signals-if-missing`, `vx-confirm` only; no `style=`; no inline script or handler.
- [-] **F3** *Withdrawn.*
- [x] **F4** The real run (R7.9), 2026-10-28, headless browser against the seeded shop at 1440 px and 1000 px,
  light and dark (dark by the switch; the system preference is overridden once a choice is remembered, as R3.2
  says), script on; script off checked by reading the markup (every action is a link or a form). Outcome: the
  findings below; everything else as described in `engineering/explorer.md`.
- [x] **F5** `engineering/explorer.md` rewritten with the "how to build a screen" guide; V22 addendum in
  `product/decisions.md`; 007's design § 3 and tasks C re-based.
- [x] **F6** Whole-solution build and test after the change. *2026-10-28: 0 errors, 14 warnings; every test project
  green, 1 245 tests in all, the same count as A0 (Server.IntegrationTests 300, Execution 254, Server.Tests 195,
  Client 136, Http.Conformance 87, Layout 84, Storage.Kernel 58, Planning 43, Index.Conformance 39, Architecture 32,
  Analyzers 16, Algebra 1). The Explorer has no tests of its own (open question 4).*

## Audit of Vaxel 1.1.0 (2026-10-28, later the same day)

The seven findings below were fixed in Vaxel (`specs/v1.0.1-stowdb-findings`, shipped as **1.1.0**, packed locally,
not yet on nuget.org). Audited here before publication: `Directory.Packages.props` bumped to `[1.1.0]`, the packages
restored from `C:\Software\ai\vaxel\artifacts\nupkgs` through a **temporary `NuGet.config`** at the repository root
(to be deleted when 1.1.0 is on nuget.org; R9.2 stands), and **every workaround removed**: `NoWarn VAXEL003` (1),
`AllowSynchronousIO` (2), the `address` island and `data-address`/`data-title` in `#status` (3; `.PushUrl` and
`.Title` are back), the POST query bar, tree filter, palette and tab sync are `vx-get` forms again and their POST
handlers are deleted (4), `#pane` morphs again with `Replace` (5), `vx-persist` / `vx-signals-if-missing` /
`vx-confirm` go through tag helpers (6), the antiforgery header is the Explorer's own `X-CSRF-TOKEN` (7).

Checked in the browser against the seeded shop, 1440 px: build clean with the analyser on (1); every patch 200 on
Kestrel defaults (2); title `customers · documents` and address `…?db=shop&box=customers&field=tier&op=eq&value=Gold`
after a patch, both exact (3); the query bar's GET sent every field and the tab sync sent its `url` (4); Documents
→ Schema left only the schema pane (5); the theme POST accepted with `X-CSRF-TOKEN` (7). `Stow.Architecture.Tests`
32/32. **All seven fixed; nothing new found.** Own script is now 140 lines.

*Later that day:* 1.1.0 published to nuget.org (indexed within ten minutes). The temporary `NuGet.config` is deleted,
the locally restored 1.1.0 purged from the package cache, and a forced restore brought all three packages from
`https://api.nuget.org/v3/index.json` (`.nupkg.metadata` says so); the Explorer builds with 0 errors. R9.2 holds
again: nuget.org only.

## Audit of Vaxel 2.0.0-rc1 (2026-10-29)

Updated `Directory.Packages.props` (`Vaxel.AspNetCore` and `Vaxel.Analyzers`) to `[2.0.0-rc1]` from
`C:\Software\ai\vaxel\artifacts\nupkgs` via a temporary root `NuGet.config` (to be removed once `2.0.0` is published
to nuget.org) and adopted the four Vaxel 2.0 packets (`v2.0-signals-core`, `v2.0-expressions`, `v2.0-triggers`,
`v2.0-push-pipelines`):

1. **Filter-as-you-type (`vx-on` trigger pipelines):**
   - Tree filter (`_Tree.cshtml`): `vx-on="input | debounce 150 | distinct"` on `#tree-filter` inside the `vx-get`
     form targeting `#tree`.
   - Command palette (`_Layout.cshtml`): `vx-on="input | debounce 100 | distinct"` on `input[name="q"]` inside the
     `vx-get` form targeting `#palette-results`.
2. **Three islands replaced with schema-checked expressions and triggers (`islands.js` 149 → 124 lines):**
   - `tabs-sync` → `vx-on="load | filter tabs.length > 1"` on `#tabs-sync` (`_Layout.cshtml`).
   - `tree-toggle` → `vx-on="click | set treeOpen = !treeOpen"` on `.TreeToggle` and `vx-class:tree-open="treeOpen"`
     on `.Shell` (`TreeOpen` added to `ShellSignals`).
   - `match-name` → `vx-bind="confirmText"` on the confirmation input and `vx-attr:disabled="confirmText != '@Model.Name'"`
     on the submit button in `_GuardedDelete.cshtml`, with `vx-on="click | set confirmText = ''"` on the open/close
     buttons (`ConfirmText` added to `ShellSignals`). With script off, the submit button has no static `disabled`
     attribute, improving R1.3 no-script parity while the server still checks the typed name.
3. **Server push pipeline for index build progress (task D8):**
   - Added `Services/IndexBuildWatcher.cs` (`BackgroundService` registered with `AddVaxelBus<IndexWatchRequest>()`),
     `_IndexStateBadge.cshtml` and `_IndexAnswers.cshtml`. When `IndexesModel` creates an index or sees an index not
     yet `Ready`, `IndexBuildWatcher` streams state transitions through `IPushChannel.From(...)` with
     `.DistinctUntilChanged(...)` and `.Throttle(500ms)` to `PushScope.Broadcast()` over `vx-sse="/_vaxel/stream"`.
   - Mapped `ExplorerSession` principal identity onto `HttpContext.User` after `UseSession()` so `/_vaxel/stream`
     authenticates signed-in Explorer sessions cleanly.
4. **1.0 `VAXEL003` workarounds cleaned up** in `Documents.cshtml.cs` (`q.Remove("edit")` etc.) and `Indexes.cshtml.cs`
   (`path.Replace(".", "_").Replace("[]", "")`).
5. **Verified in headless Chrome (1440×900) against `Stow.Sample.Shop`:**
   - `/server` auto-connects, 0 `style=` attributes across all panes, CSP header intact.
   - `.TreeToggle` toggles `treeOpen` signal (`false` ↔ `true`) and `.Shell.tree-open`.
   - `#tree-filter` and `#palette` filter as you type with debounce + distinct and keep input focus across morphs.
   - `_GuardedDelete` keeps submit `disabled` (`true`) on empty or `"wrong"`, enables (`false`) on `"shop"`, and
     resets `confirmText` to `""` (`disabled: true`) on Cancel.
   - Opening a second tab and reloading fires `vx-on="load | filter tabs.length > 1"` and restores both tabs in `#tabs`.
   - Declaring an index on `shop/customers` renders `#ix-state-ix_phone` (`Ready`) and `#ix-answers-ix_phone` (`eq, exists`).
   - `Stow.Architecture.Tests` 32/32 green.

### New findings in Vaxel 2.0.0-rc1 (all fixed in 2.0.0-rc2)

8. **`vx-persist` and `vx-signals-if-missing` on the same element clobber `localStorage` on page load.** In
   `vaxel.js` `bindTree(root)` (lines 913–935), `persistLocalKeys.add(k)` runs first, then `patchSignals(ifMissing, true)`
   runs *before* `loadPersisted()`. Because `init()` called `loadPersisted()` when `persistLocalKeys` was still empty,
   `store` has no persisted keys yet when `patchSignals(ifMissing, true)` runs — so `patchSignals` seeds the default
   value from `vx-signals-if-missing` and immediately calls `savePersisted()`, overwriting `localStorage` before
   `loadPersisted()` on line 934 can read it.
9. **`VxSignalsTagHelper` and `VxSignalsIfMissingTagHelper` read raw `output.Attributes` without binding a `string`
   property.** When a Razor expression `vx-signals-if-missing="@jsonString"` is used, Razor HTML-encodes `"` as
   `&quot;` inside `IHtmlContent` before `VxSignalJson.Validate` parses it, throwing `VaxelTagHelperException: '&' is
   an invalid start of a property name`.
10. **`initSse()` runs only once in `init()` and never closes `sseSource` on `pagehide` or morph removal.** Placing
    `vx-sse` inside a pane partial (`_IndexesPane`) did not open a connection when morphed into `#pane`, and rapid
    full-page reloads left old connections open until `MaxConnectionsPerIdentity` returned `429`.
11. **Delegated `submit` listener skips any `<form>` carrying `vx-on`, even when `vx-on` listens to `input`.**

## Audit of Vaxel 2.0.0-rc2 (2026-10-29, later the same evening)

All four bugs (`B1`–`B4`) and all four ergonomic shortcomings (`S1` `;`-separated multi-chain `vx-on`, `S2` `showModal #id` / `close` / `focus #id` sinks, `S3` `dataset.<ident>` in expressions, `S4` `VaxelPushOptions.ResolveIdentity`) from `v2.0-bugs` were fixed in **Vaxel 2.0.0-rc2**.

Updated `Directory.Packages.props` to `[2.0.0-rc2]`, removed every `rc1` workaround, and adopted the `rc2` additions:
- **B1 + B2:** `<body vx-persist="tabs theme" vx-signals-if-missing="@defaultSignals" vx-attr:data-theme="theme">` now sits on `<body>` with dynamic C# `JsonSerializer.Serialize(...)` and preserves persisted tabs across reloads (`tabsBeforeReload: 2 → tabCountInDom: 2, tabsInSignal: 2`).
- **B3 + S4:** `vx-sse="/_vaxel/stream"` moved from `.Shell` to `_IndexesPane.cshtml` (`<div class="Split" vx-sse="/_vaxel/stream">`), and `Program.cs` uses `options.Push.ResolveIdentity` instead of custom `ClaimsPrincipal` middleware or raised connection caps. Navigating to Indexes via `vx-get` morph dynamically opens `/_vaxel/stream` (`vx:sse-state: open`), and 6 rapid full-page reloads on `/indexes` complete with 0 errors (`pagehide` closes the previous `EventSource` immediately).
- **B4:** `vx-on="input | debounce 150 | distinct"` and `vx-on="input | debounce 100 | distinct"` now sit directly on the `<form vx-get>` elements in `_Tree.cshtml` and `_Layout.cshtml`, handling both debounced typing and Enter-key form submit as patches.
- **S1 + S2 + S3 (`dialog-open` and `dialog-close` islands eliminated; `islands.js` 124 → 111 lines):**
  - Jump button uses `vx-on="click | showModal #palette"`; palette Close uses `vx-on="click | close"`.
  - Guarded-delete open buttons use `vx-on="click | set confirmText = ''; click | showModal #@dialog"`; Cancel/Close buttons use `vx-on="click | set confirmText = ''; click | close"`.
  - Guarded-delete submit button uses `data-match="@Model.Name" vx-attr:disabled="confirmText != dataset.match"`, keeping the expected name in a data attribute rather than an interpolated expression literal.
- **Browser & test verification:** All 8 headless Chrome checks passed with `Console errors: []`; `Stow.Architecture.Tests` 32/32 green.

## The six Vaxel 2.0 offers, taken (2026-10-30, on 2.0.0-rc3)

All six from the second audit are in, verified in the browser at 1440 × 900 against `Stow.Sample.Shop`, no
`vx:error`, no window errors, no server errors; Architecture 32/32.

1. **Expanded JSON nodes survive a re-query:** `vx-preserve-attr="open"` on every `<details>` the
   `JsonTreeRenderer` writes. Checked: a node closed in the JSON view stays closed after Run.
2. **In-flight feedback:** `vx-indicator="#results"` on the query form dims the results (`#results.vx-loading`,
   `aria-busy`) while the query runs; `vx-indicator="#doc-save"` dims Save while it saves. Checked with a slowed
   `fetch`: both on during, off after. *Not as planned:* the signal form `vx-indicator="querying"` throws inside
   the agent and the request is never sent (Found in Vaxel 13), and `vx-disable="#id"` only disables the trigger
   (14) — so Run is not disabled during a query; the `Querying` signal was dropped. *Restored on 2.0.0-rc4 (below): the
   query form carries `vx-indicator="querying"` again, with `vx-attr:disabled="querying"` on Run and
   `vx-class:is-loading="querying"` on `#results`; the editor keeps `vx-indicator="#doc-save"` and adds
   `vx-disable="#doc-save"`.*
3. **The unsent-draft mark (D3):** `vx-on="input | once | set draftDirty = true"` on the editor's textarea,
   `vx-class:is-dirty="draftDirty"` on the selected tab (a `•` after its name), and `ShellBuilder.Signal(tabs,
   editorOpen)` clears `draftDirty` with every pane patch that has no open editor (`ShellPage.EditorStaysOpen`).
   Checked: first keystroke marks the tab; Save and Cancel clear it.
4. **Index pushes scoped to the user:** `IndexWatchRequest` carries the principal, `IndexBuildWatcher` runs one
   pipeline per principal to `PushScope.User(principal)`; `ExplorerSession.Principal` is the one name
   `ResolveIdentity` and both watchers use.
5. **Live health on Operations:** `HealthWatcher` (`IBus<HealthWatchRequest>`, `From(…).DistinctUntilChanged()`,
   a reading every 5 s for at most 30 min, `PushScope.User`) replaces `#health-live` / `#health-ready` through
   `_HealthLabel`; `_OperationsPane` carries `vx-sse`. Checked: the stream opens on entering the pane; the labels
   render. (A server going away was not simulated — the sample is the Explorer's child process.)
6. **The `shortcuts` island is gone** (`islands.js` 111 → 97 lines; four islands left: `clipboard`,
   `context-menu`, `menu-keys`, `tree-resize`): the Jump button carries
   `keydown window | key k | filter ctrlKey || metaKey | prevent | showModal #palette; keydown window | key / |
   filter !typing | prevent | focus #tree-filter`. Checked: Ctrl K opens the palette; `/` focuses the filter when
   the tree is shown and is ignored while typing. Below 1280 px the tree is a closed drawer, so `/` cannot land —
   acceptable; a `set treeOpen = true` chain could precede the focus if wanted.

Written for Vaxel as `C:\Software\ai\vaxel\specs\v2.0-rc3-bugs` (B6 indicator, S8 silent handler, S9 `vx-disable`).

## Vaxel 2.0.0-rc5 (2026-10-30, afternoon): evaluated, one Explorer defect found

`Directory.Packages.props` → `[2.0.0-rc5]`; the Explorer builds with 0 errors. Vaxel's suite is green (Client 24,
AspNetCore 246, Browser 9; regression corpus adds `us11-v2-rc5-shortcomings.mjs`), both bundle copies identical at
80 801 bytes / 19 942 gzip (smaller than rc4). rc5 is the layout-shell packet (`specs/v2.0-rc5-shortcomings`: B7–B9,
S12–S15). What each means for the Explorer, checked in the browser against `Stow.Sample.Shop`:

- **B9 (modifier clicks) — a fix the Explorer needed.** Ctrl-click and middle-click on a tree link are no longer
  intercepted (`defaultPrevented` false, no fetch), so "open in a new browser tab" works again on every `vx-get`
  link; a plain click still patches all five regions.
- **S15 (`Vary: VX-Request`, patch `Cache-Control`) — automatic.** The patch response carries `Vary: VX-Request`;
  the Explorer's own `no-cache, no-store` is left alone.
- **S14 (`vx:after-apply` targets)** — the event now says `targets: ["#pane","#tree","#tabs","#notices","#status"]`.
  `islands.js` remounts on every apply regardless; it could narrow to applies that touch `#pane`/`#tree` (not done).
- **B8 (view transitions)** — tried by putting `vx-transition` on `#pane` in the live DOM: one
  `startViewTransition` for the whole five-patch document, `.vx-settling` toggled, `finished` resolved, no errors.
  Not adopted: the pane swap is instant today and 007-0 asked for no motion; available if wanted (one attribute).
- **B7, S12 `FullPagePaths`** — not needed. The Explorer never patches toward `/connect`; an expired session on a
  patch request answers a redirect to a `text/html` page, and the agent already navigates to the request URL in
  that case (checked: a patch fetch without the cookie is an opaque redirect; `/connect` answers `text/html`).
- **S13 (`vx-boost`)** — not adopted. The Explorer's 71 links carry `vx-get vx-target="#pane"` on purpose (the
  design pane documents them); `<body vx-boost vx-target="#pane">` could remove most of that markup, but the
  context-menu entries (`&newtab=1`) and forms would still need their own attributes. A tidy-up, not a need.
- Unchanged: query (signal indicator, Run disabled, results dim, progress bar), Operations SSE, no console errors.

**Defect found (Explorer, not Vaxel): Back clobbers the forward entry.** `ShellPage.PaneAsync` always adds
`.PushUrl(address)`. On Back the agent re-requests the page with `VX-History: restore` and the Explorer's patch
pushes the restored URL again, so `history.forward()` has nowhere to go (checked: `/server` → `/db?db=default` →
Back → Forward stays on `/server`, history length 13 → 13). rc5's scoped `IVaxelRequest.IsHistoryRestore` is the
fix: omit `PushUrl` (and keep `Title`) when it is true. *Applied the same day: `ShellPage.PaneAsync` reads
`IVaxelRequest.IsHistoryRestore` from the request's services and pushes the address only on a navigation the user
made. Checked: `/server` → `/db?db=default` → Back shows the server pane → Forward shows the database pane again,
title and pane in step, history length unchanged by the restore, no console errors.*

## Vaxel 2.0.0-rc4 (2026-10-30): the GA-gate packet verified

`Directory.Packages.props` → `[2.0.0-rc4]` from the local feed; the solution builds with 0 errors. Vaxel's own suite
on the rc4 tree is green (Client 24, AspNetCore 243, Browser 9; the jsdom regression corpus now has
`us10-v2-rc3-bugs.mjs`), both bundle copies are identical at 85 550 bytes / 20 245 gzip — under docs/08's 20 KB cap
again, and `AgentBundleTests.Bundle_Exists_AndUnder20kGzip` plus
`VocabularyHonestyTests.EveryDocumentedValueForm_HasARegressionCase` are the two gate tests the rc3 packet asked
for. In the browser against `Stow.Sample.Shop`, with a `fetch` slowed to 1.5 s:

- **B6 fixed:** `vx-indicator="querying"` on the query form sets the signal — during a query `querying` is `true`,
  Run is `disabled` through `vx-attr:disabled`, `#results` carries `is-loading`; after it all three are back and
  the 25 rows are patched in. No `vx:error`, no window error.
- **S9 fixed:** `vx-disable="#doc-save"` on the editor form disables Save while the save runs (together with
  `.vx-loading` / `aria-busy` from `vx-indicator="#doc-save"`); the save lands ("Document … saved", editor closes).
  Restoring a server-rendered `disabled` (the reader case) rests on Vaxel's S9 regression case, not checked here.
- **S8** (a throw inside a trigger handler reports and falls back to native navigation) cannot be provoked from the
  Explorer; Vaxel's regression case covers it.
- **New in rc4, not asked for:** `vx-progress`, a top-of-viewport loading bar, is on for every request by default.
  It appears after 100 ms (`25 %` during the slowed query, `0 %` / hidden after) and is styled through CSSOM
  properties, so the Explorer's `style-src 'self'` CSP raises nothing. It is kept: it is exactly the
  "slow page" feedback 007-0 § 5 wanted and costs no markup. `vx-transition` is not used.
- Unchanged and re-checked: Ctrl K opens the palette, `/` focuses the tree filter at 1440 px, the Operations pane
  opens `/_vaxel/stream` and renders live / ready; no console errors anywhere.

Found in Vaxel 13 and 14 are closed. Nothing is committed.

## Vaxel 2.0.0-rc3 (2026-10-29, late): the Documents pane works again

`Directory.Packages.props` → `[2.0.0-rc3]` from the local feed; Explorer builds with 0 errors; Architecture 32/32.
In the browser: query, open editor, Insert document, Cancel and Principals all patch (same document, no `vx:error`)
— Found in Vaxel 12 is fixed. The agent is now 88 KB / 20.4 KB gzip, 0.4 KB over the 20 KB budget noted for Vaxel.

While re-checking the editor, Save answered 409 on an unchanged document: the Explorer sent `If-Match: 0`
because the wire carries a document's revision in the ETag, not in the body, and `GetDocumentAsync` never read
it. Fixed here (one line in `StowApiClient.GetDocumentAsync`: the revision is taken from the transport result).
Two successive saves on `shop/customers` now go through, revision 1 → 2, with the editor closing and the notice
shown; this also corrects defect 2 below — the body is the document itself, which is why `Document` was undefined.

## Second audit of Vaxel 2.0.0-rc2 (2026-10-29, evening): what holds, what blocks, what 2.0 still offers

Whole solution builds with 0 errors; 1 245 tests green (Architecture 32, Analyzers 16, Server 195, Integration 300,
Client 136, Execution 254, Storage 58, Http 87, Index 39, Layout 84, Planning 43, Algebra 1). The agent is 79 KB /
18.5 KB gzip, under the 20 KB budget. `NuGet.config` still points at `C:\Software\ai\vaxel\artifacts\nupkgs`;
nuget.org has 1.1.0 only — the local feed stays until 2.0.0 ships (R9.2 then applies).
*2026-12-09: done.* Vaxel 2.0.0 is on nuget.org, and `NuGet.config` names nuget.org alone, after `<clear />`. The
published `Vaxel.Analyzers` 2.0.0 differs from the copy built locally under the same version, so the local copy was
removed from this machine's package cache and the solution rebuilt on the published one: 0 errors, the Explorer, server
and architecture tests pass. `Packages_come_from_nuget_org_only` keeps a local feed from coming back.

**Verified in the browser (1440 × 900 and 900 × 700, Development, `Stow.Sample.Shop`):** persisted tabs restored
after a cold start (two tabs, `vx:tabs` in `localStorage`); tab click and tree click are patches (same document,
address and title pushed); tree filter and palette debounce + distinct, focus kept across the morph, Enter submits
as a patch (B4); guarded delete enables the button only on the exact name from `dataset.match` and Cancel resets
`confirmText`; tree toggle below 1280 px; theme cycles light → dark → auto through `vx-attr:data-theme`; Indexes
pane opens `/_vaxel/stream` when morphed in (`vx:sse-state: open`); creating and dropping an index renders the
state and answers cells; CSP unchanged, 0 `style=` attributes, 0 console errors, 0 server errors.

**Blocks the Documents pane (Found in Vaxel 12, written as `C:\Software\ai\vaxel\specs\v2.0-rc2-bugs`):** on
`/documents` every patch whose old and new panes both hold a form with `<input name="id">` — running a query,
opening the editor, Insert document — throws inside the morph (`form.id` is the control, not the attribute;
`querySelector('#[object HTMLInputElement]')`), the apply is abandoned, the address does not move and the user sees
nothing. Principals (also `name="id"`) escaped only because the pane before it had a different shape. No workaround
applied here; renaming the field in six pages would spread the defect. Rows render on first entry to the pane.

**What Vaxel 2.0 offers the Explorer that is not yet taken** (each a small change, all after rc3; none needs a
new island):

1. **`vx-preserve-attr="open"` on the JSON tree's `<details>`** so the nodes a user expanded survive a re-query or
   a page of the same documents (ids match, the morph keeps the element but drops `open` today).
2. **In-flight feedback with `vx-indicator`**: `vx-indicator="querying"` on the query form and the editor's Save,
   `vx-attr:disabled="querying"` on Run / Save, `vx-class:is-loading="querying"` on the results card (`Querying`
   added to `ShellSignals`). Today a slow query gives no sign the click was taken.
3. **The unsent-draft mark on the tab (D3's gap)**: `vx-on="input | once | set draftDirty = true"` on the editor's
   textarea and `vx-class:is-dirty="draftDirty"` on the selected tab; Save and Cancel clear it with
   `.Signals(new { draftDirty = false })`. Close-tab can read it with `vx-confirm` only when dirty is server-known,
   so the mark stays visual.
4. **`PushScope.User(principal)` in `IndexBuildWatcher`** now that `ResolveIdentity` names the principal: index
   state for one user's database is broadcast to every connected Explorer today (ids of another user's indexes
   leak in the patch targets even when nothing matches).
5. **Live health on Operations**: `push.From(ticker).Sample(5 s)` rendering the two health labels, so the pane
   shows the server going away without a refresh.
6. **Escape closes the palette declaratively** (`keydown window | key Escape | close #palette`); Ctrl K and `/`
   stay in the `shortcuts` island until `filter` can read modifiers and `typing` (S7 in the packet).

Not worth taking: `vx-url-sync` (the Explorer's addresses are its own, R1.7, and tabs live in signals);
`interval` (SSE covers it); `visible | once` (keyset paging is explicit by design).

## Found in Vaxel

*Recorded here, never fixed from this repository (R8.3). Each entry: what, a reproduction, what the Explorer did
meanwhile. Vaxel's own suite was green (174 passed) on 2026-10-28; none of these was covered by it. **All seven
fixed in Vaxel 1.1.0 and verified above; the workarounds are gone.***

1. **`VAXEL003` fires on any `Append`/`Replace`/`Remove` with a string literal, whatever the receiver.**
   `StringBuilder.Append("<div>")`, `Response.Headers.Append("X-Frame-Options", …)` and `string.Replace(".", "_")`
   are all reported as "target selector is invalid" and fail the build. Reproduce: any of those lines in a project
   with `Vaxel.Analyzers`. Meanwhile: `<NoWarn>VAXEL003</NoWarn>` in `Stow.Explorer.csproj`, so the one real check
   it offers is off.
2. **`PatchResult` writes synchronously to the response.** `PatchDocumentWriter.WriteAsync` calls
   `IHtmlContent.WriteTo(writer)` on a `ViewBuffer`, which writes to the response stream synchronously; Kestrel
   refuses with "Synchronous operations are disallowed", so every patch is a 500 and the agent falls back to a full
   navigation. Reproduce: any `Patch.Ok().Replace(…, await composer.PartialAsync(…))` on Kestrel defaults.
   Meanwhile: `KestrelServerOptions.AllowSynchronousIO = true` in `Program.cs`.
3. **Directive attributes are HTML-encoded by the server and not decoded by the agent.** `PushUrl("/documents?db=shop&box=customers")`
   put `…&amp;box=…` in the address bar; `Title("customers · documents")` put `&#xB7;` in the tab. The agent reads
   `<vx-directive>` with a regex over the raw text. Meanwhile: the Explorer sends neither directive; `#status`
   carries `data-address` and `data-title` and the `address` island pushes them.
4. **A `vx-get` form sends none of its fields.** `executeRequest` builds a body only for non-GET methods, so a GET
   form's inputs are dropped and the request goes to the bare action. Reproduce: `<form method="get" vx-get
   vx-target="#x"><input name="q"></form>`. Meanwhile: the query bar, the tree filter, the palette and the tab
   sync are POSTs; the query handler redirects a browser to the query's own address.
5. **Morphing one pane into another kept the old pane's sections beside the new ones.** With `Replace` (morph) on
   `#pane`, switching the Documents pane to the Schema pane left the query bar and results in place and appended the
   schema below them (idiomorph kept the unmatched old children). Meanwhile: `#pane` is replaced with `Inner`; the
   four shell regions morph.
6. **The documented vocabulary is larger than the 1.0.0 agent.** `vx-on`, `vx-debounce`, `vx-throttle`, `vx-once`,
   `vx-poll`, `vx-trigger-load`, `vx-trigger-visible`, `vx-signal-set`, `vx-match-media`, `vx-outside`, `vx-window`
   are in README and docs/04 and absent from `vaxel.js` (grep). Tag helpers exist for `vx-get/post/put/patch/delete`,
   `vx-target`, `vx-region`, `vx-indicator`, `vx-disable`, `vx-show`, `vx-text`, `vx-attr:*`, `vx-class:*`,
   `vx-vals-*`, `vx-bind` and `vaxel-antiforgery` only. Meanwhile: no filter-as-you-type (the filter and the palette
   submit on Enter); no polling for build progress (D8 open); `vx-persist`, `vx-signals-if-missing` and
   `vx-confirm` written raw and listed as the allowed exceptions.
7. **The agent's antiforgery header name is fixed at `X-CSRF`** whatever `VaxelOptions.AntiforgeryHeaderName`
   says. Meanwhile: the Explorer's antiforgery header is `X-CSRF`.

*Found in 2.0.0-rc2 (2026-10-29, second audit); written for Vaxel as `specs/v2.0-rc2-bugs` (B5, S5–S7):*

12. **The morph decides node identity by the `id` property, which `<input name="id">` shadows on its form.**
    `form.id` is the control, so two per-row delete forms (or the editor form) never compare equal and the
    look-ahead builds `querySelector('#[object HTMLInputElement]')`, which throws; the whole patch is dropped with
    `vx:error { error }` and no `reason`, the address stays, the pane does not change. Reproduce: on
    `/documents?db=shop&box=customers` run a query, open `&edit=…` or `&new=true`. Meanwhile: nothing — the
    Documents pane's query, editor and insert wait for rc3; the morph exception should also degrade to a plain
    replace (S5), and `filter` should see `ctrlKey`/`typing` so the `shortcuts` island can go (S7). *Fixed in
    2.0.0-rc3, all four verified.*

*Found in 2.0.0-rc3 (2026-10-30, taking the six offers); written for Vaxel as `specs/v2.0-rc3-bugs` (B6, S8, S9); all fixed in 2.0.0-rc4, verified the same day:*

13. **`vx-indicator="<signal>"` throws `ReferenceError: signalCells is not defined` and the request is never sent.**
    The 1.x store's name survives at one call site in `executeRequest`; the delegated `submit` has already prevented
    the native submit, no `vx:error` fires, and the click is lost. Reproduce: `<form vx-get vx-indicator="querying">`.
    Meanwhile: the `#id` form (`vx-indicator="#results"`), which toggles `.vx-loading` and `aria-busy`.
14. **`vx-disable="#id"` is documented but the agent disables only the trigger element** (`el.disabled = true` —
    a no-op on a `<form>`). Meanwhile: no `vx-disable`; Run stays enabled during a query, the results dim instead.

## Defects found, not fixed here

1. **`StowApiClient.CreateBoxAsync` takes a name only;** the id type cannot be chosen from the Explorer (007 R8.2),
   so the database pane's id-type select is shown and ignored. The client call, or `IStowDatabase`, needs the
   parameter.
2. **`DocumentResponseDto.Document` arrives as an undefined `JsonElement`** from `GetDocumentAsync`, so serialising
   it throws; the editor reads `…/raw` instead. *Explained 2026-10-29 (rc3 check): the wire's GET returns the
   document body itself, with the revision in the ETag; the DTO expects an envelope. The revision is now read from
   the ETag so Save's `If-Match` is right; the DTO's shape still wants tidying.*
3. The two from 007 stand: `_queryable` and the server disagree on some operators; `DELETE …/documents/{id}` honours
   `If-Match` without the protocol saying so.
