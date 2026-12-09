# 007-0 — Design

> Requirements: [`requirements.md`](requirements.md). This document first settles the mechanism (§ 1), then the
> architecture built on it (§ 2–§ 9), then what it deliberately does not do (§ 10), risks (§ 11) and the documents it
> changes (§ 12).

## 1. The mechanism: an evaluation

### 1.1 What the Explorer needs from a mechanism

Derived from V18, V22 and spec 007, not from any framework's feature list:

| Need | Why |
|---|---|
| N1 Partial updates of named regions (pane, tree, tabs, notices, status) from one response | A click on the tree changes four regions; a full page per click is what 007 found "every click is a full page load" |
| N2 Every region reachable as a page, asserted by test | V18 (deep links, no-JS), 007 R3.4, R3.5 |
| N3 `script-src 'self'`, no `unsafe-eval`, and (new here) `style-src 'self'` | V18, V22, 007 R2 |
| N4 No per-user UI state on the server | V22 |
| N5 Morph, not replace: a re-rendered form keeps the user's typing, focus and scroll | The query bar re-renders on every run; the index form re-renders on every refused declaration |
| N6 A refusal rendered like a success, with the server's words | V53, 007 R5.5 |
| N7 A little ephemeral client state (open tabs, theme, tree width, a draft query) sent with requests as data | 007 R3.8 tabs, R11.1 theme |
| N8 Live updates: index build progress, cluster lag (003/004) | 007 R7.1; V22 "live data arrives by server-sent events" |
| N9 Testable over HTTP without a browser for everything but islands | Playbook § 5 |
| N10 Replaceable: views must not be married to the mechanism | V22's "vendored as one pinned file" spirit; a learning project must be able to change its mind |

### 1.2 The candidates

**(a) htmx, as V22 says.** 16.6 KB, pinned, vendored. Meets N1 (with `hx-swap-oob` for extra regions), N3 (without
`hx-on:` and `js:`), N4, N8 (SSE extension), N10 (attributes in views, but raw). Does not meet N2 (nothing asserts
it; 007 Part 1 shows how a page quietly becomes patch-only), N5 (replace by default; idiomorph is a separate
extension to vendor and wire), N6 (an error response is swapped nowhere unless configured per element), N7 (no
state model; the Explorer would write its own `localStorage` + header code), N9 (the page-or-patch helper, the
fragment renderer outside a view context, and the parity harness would all be written here). Every one of those
gaps is a few hundred lines of Explorer code that is not about StowDB.

**(b) Vaxel.** [github.com/System-D-AB/vaxel](https://github.com/System-D-AB/vaxel), 1.0.0 (2026-08-24) on
nuget.org, MIT, same company; evaluated on a local checkout. Its four rules are N1–N4 verbatim:
server renders everything; attribute values are data, never code; every fragment target is also a page, enforced by
a harness; no per-user server state. It ships `PageOrPatch` (N2, N9), `Patch` with multi-region replace (N1),
idiomorph with dirty-input and focus preservation (N5), `Patch.Refused` into `#notices` (N6), signals with
`vx-persist` and `vx-url-sync` (N7), one SSE channel (N8), `Vaxel.Testing` with `VaxelParity.AssertAsync` and patch
assertions (N9), tag helpers as the seam so views never write a raw attribute (N10), and Roslyn analysers for the
three mistakes that matter (authorising from a signal, a trigger on a non-degradable element, a non-id target).
Agent: 30.5 KB unminified, **7.6 KB gzip** (measured 2026-10-28), no expression language.

**What it is honestly, today (checked 2026-10-28):**
- Three commits. 53 C# files, ~3 200 lines; one client file. One consumer: its own Workbench sample.
- `dotnet test` on the whole solution: **174 passed, 0 failed** (151 AspNetCore, 15 client, 8 Playwright browser
  tests), run here today. Its Datastar conformance suite: 16 pass, 4 declined by design.
- Its own audit (`specs/v1.0-workbench-audit.md`, "Remaining 2026-08-24") lists sample screens that still violate
  its rule R3 (the contact form's page and patch differ; an edit view is agent-only). Those are defects in the
  **sample**, and they are exactly the class of defect the Explorer would catch by being a second, stricter
  consumer: every Explorer route runs under the parity harness from day one.
- All four packages are published on nuget.org at 1.0.0 (checked against the registry 2026-10-28).
- "Deliberately unscheduled" in its roadmap: *multi-document tab state* and client routing. The Explorer's tabs
  (R6.3) are therefore designed as URLs plus one persisted signal, which is inside Vaxel's model, not a request for
  that feature.

**(c) A JavaScript framework.** Evaluated against N3 first, because it is binding:

| Framework | Under `script-src 'self'`? | Verdict |
|---|---|---|
| Alpine.js | Only its CSP build, which removes most of what makes Alpine convenient (no inline expressions) | Fails N3 in the useful form; the CSP build is a worse Vaxel |
| Datastar | No (`unsafe-eval`) | Fails N3 outright |
| Stimulus (Hotwire) | Yes | Meets N3; but it is a JS controller model: the Explorer would write JavaScript classes per behaviour, and it brings no page-or-patch, no parity harness, no .NET composition (N2, N9). Turbo adds frames/streams but is Rails-shaped |
| Lit, Preact, Svelte, SolidJS as islands | Yes | Client rendering of components contradicts R1.1 and V22; as islands only they are a build step and an npm toolchain for what `vx-preserve` plus 100 lines of plain script does |
| Blazor (interactive) | Server: a circuit per user (fails N4); WASM: multi-MB runtime (fails the spirit of V18) | Out, and V22 already says so |

No JavaScript framework meets N1–N4 and N9 together. The only one that is not ruled out by the CSP, Stimulus, solves
a different problem (organising client behaviour) from the one the Explorer has (organising server-rendered
regions).

### 1.3 Verdict

**Adopt Vaxel.** It is the only candidate that meets all ten needs, and it does so because it was designed from the
same four rules the Explorer already lives by. Choosing htmx means writing a smaller Vaxel inside the Explorer;
choosing a JavaScript framework means breaking the CSP or the rendering model.

*Decided 2026-10-28: Vaxel, all the way; shortcomings are fixed in Vaxel.*

The risk is not technical fit but maturity: a 1.0 with one sample and three commits. Three things make that
acceptable for a learning project, and they are requirements, not hopes:

1. **The spike (R9.6):** the Documents pane is rebuilt on Vaxel first, checked by hand as page and as patch and
   under the CSP, before anything else is migrated. What it finds goes to Vaxel.
2. **The seam (R9.5, R7.7):** views use tag helpers only; a test fails on a raw `vx-` attribute the tag helpers do
   not emit. If Vaxel has to go, htmx with a morph extension drives the same tag helpers (Vaxel's own roadmap
   describes this as its v0.1 mode), and no `.cshtml` changes.
3. **The feedback loop (R8.3):** what breaks is recorded, and the maintainer fixes it in Vaxel, which is the point
   of making the Explorer Vaxel's first real application.

What the Explorer gives up by choosing Vaxel over htmx: a larger, better-known community to search when something is
odd. What it gains: the page-or-patch invariant as a test, a refusal path, morph with dirty-input rules, signals with
persistence, a parity harness and analysers, all of which it would otherwise write and none of which is about StowDB.

### 1.4 The pattern the maintainer already uses, and Vaxel's form of it

The maintainer's earlier application (BridgeBot.Web, Razor Pages + the `Htmx` package, 251 `hx-` attributes over
~30 pages and partials) uses one pattern throughout: **the same Razor page answers a full page or a partial, decided
per request.** Checked 2026-10-28 so the comparison is on real code, not on claims:

```csharp
// BridgeBot.Web, Pages/Documents/Index.cshtml.cs
if (Request.IsHtmx() && !Request.Headers.ContainsKey("HX-History-Restore-Request"))
    return Tab == "letters" ? Partial("_LettersTab", this) : Partial("_InboxTab", this);
return Page();
```
```html
<a hx-get="/Documents?tab=@tabKey" hx-target="#tab-content" hx-swap="innerHTML" hx-push-url="true">…</a>
```

Vaxel has the same thing, and nothing in it changes how pages and partials are written. The page is a Razor Page,
the fragment is the same partial, and the handler decides:

```csharp
// the same handler on Vaxel
return Vaxel.PageOrPatch(HttpContext,
    page:  () => Page(),
    patch: async () => Patch.Ok()
        .Replace("#tab-content", await _fragments.PartialAsync(Tab == "letters" ? "_LettersTab" : "_InboxTab", this))
        .PushUrl($"/Documents?tab={Tab}"));
```
```html
<a asp-page="/Documents" asp-route-tab="@tabKey" vx-get vx-target="#tab-content">…</a>
```

So the answer to "does Vaxel do what BridgeBot does" is yes, line for line. What differs is what BridgeBot had to
hand-write or go without, measured on its own source:

| In BridgeBot | In Vaxel | Why it matters for the Explorer |
|---|---|---|
| `Request.IsHtmx()` plus a manual check of `HX-History-Restore-Request` (easy to forget: a back-button restore then gets a bare partial) | `PageOrPatch` branches on `VX-Request`; history restore is in the protocol (`VX-History: restore` re-renders the page branch) | 007 R3.4: back and forward must show the view |
| `Partial("_Tab", this)`: one fragment per response; a second region needs `hx-swap-oob` markup inside the partial | `Patch.Replace(...)` as many regions as the response changes (`#pane`, `#tree`, `#tabs`, `#status`) from one handler | a tree click changes four regions (§ 2) |
| `hx-swap="innerHTML"`: replaces; a re-rendered form loses the user's typing and focus | morph by default; dirty input, caret and scroll survive | the query bar re-renders on every run |
| `HX-Redirect` header set by hand in six places and in a middleware | `.Redirect(url)` directive; same-origin enforced by the agent | sign-in expiry, post-save navigation |
| Toasts: `ToastService` accumulates messages in `HttpContext.Items`, emits `HX-Trigger-After-Swap`, and script in `_Layout` **builds the toast DOM on the client** | `.Append("#notices", _Notice)` renders the notice in Razor; `.Announce(text)` for assistive technology; no client DOM building | R1.1 (server renders everything); R2 (no script building HTML) |
| An error is a thrown exception or a redirect; htmx swaps nothing on a 4xx unless configured | `Patch.Refused(status).Replace("#notices", _Refusal)`: the server's code, message and remedy, rendered like a success | V53, 007 R5.5 |
| Raw `hx-` attributes in views (251), so swapping the library touches every view | tag helpers only; the seam test (R7.7) keeps views free of the mechanism | R9.5: replaceable |
| Nothing asserts a partial is also reachable as a page; the pattern is a convention per handler | `VaxelParity.AssertAsync` over every route | R1.2 |
| Fragments rendered only from a page handler (`Partial(...)` needs the page) | `IFragmentComposer` renders a partial or view component from a handler, a minimal API or a background service (for SSE pushes) | index build progress pushed to a badge (§ 5) |

The conclusion holds: Vaxel is the BridgeBot pattern with the parts BridgeBot wrote by hand (history, redirects,
toasts, multi-region) provided and tested, and the parts it lacked (morph, refusals, parity) added. A developer who
knows the BridgeBot way writes the Explorer the same way: pages, partials, one handler deciding page or fragment.

## 2. Architecture

```
┌ Stow.Explorer (ASP.NET Core, Razor Pages) ───────────────────────────────────────────┐
│ Pages/            page models: route, read the API, choose a fragment, PageOrPatch    │
│ Fragments/        partials and view components: every region and every component     │
│ Components/       C# models for components (ButtonModel, NoticeModel, TableModel …)   │
│ Rendering/        JsonTreeRenderer, ValueRenderer, Octicons, DocumentIdentity (kept)  │
│ Services/         ExplorerSession, StowApiClient, Roles, DevAutoConnect (kept)        │
│ Shell/            TreeModel, TabsModel (from signals), Regions (ids), ShellSignals    │
│ wwwroot/css/      tokens.css · base.css · shell.css · components/*.css                │
│ wwwroot/js/       islands/*.js (clipboard, context-menu, shortcuts, resize, theme)    │
│ Vaxel.AspNetCore  PageOrPatch · Patch · IFragmentComposer · [FromSignals] · tag helpers│
│ Vaxel.Client      /_vaxel/vaxel.js (agent + morph + signals), served by the package  │
└──────────────────────────────┬────────────────────────────────────────────────────────┘
                               │ Stow.Client (typed .NET client, spec 008)
                               ▼
                          StowDB server
```

**Request lifecycle for a click in the tree** (`shop › orders`):

1. The link is `<a asp-page="/Boxes/Documents" asp-route-db="shop" asp-route-box="orders" vx-get vx-target="#pane">`.
   Without the agent it navigates. With it, the agent sends `GET` with `VX-Request: 1` and the signal bag
   (`VX-Signals: {"tabs":[…],"theme":"dark","treeWidth":280}`).
2. `DocumentsModel.OnGetAsync` reads `_queryable`, lists or queries, and builds its models. It reads
   `[FromSignals] ShellSignals ui` to know the open tabs; it decides nothing from them except what to draw in the
   strip (R2.6).
3. It returns `Vaxel.PageOrPatch(page: Page(), patch: Patch.Ok()
   .Replace("#pane", _DocumentsPane).Replace("#tabs", _TabStrip).Replace("#tree", _Tree)
   .Replace("#status", _Status).Title(…).PushUrl(…).Announce(…))`. The page branch renders the same partials inside
   `_Layout`.
4. The agent morphs each region; focus, the query input's dirty text and the tree's scroll survive; the URL changes.
5. On a refusal from the API, the handler returns `Patch.Refused(status).Replace("#notices", _Refusal)`; the pane is
   untouched; the notice is announced.

## 3. Tokens and stylesheets (R3)

```
wwwroot/css/
  tokens.css        :root light set; [data-theme=dark] and prefers-color-scheme dark set
  base.css          reset, typography, focus ring, .mono, .vh (visually hidden), reduced motion
  shell.css         header, tree, tab strip, pane, notices, status bar, 1280 px breakpoint
  components/
    button.css  form.css  table.css  json.css  badge.css  notice.css  dialog.css  menu.css  tabs.css  misc.css
```

- **Token names** follow Primer's vocabulary so the maintainer's GitHub habit transfers:
  `--color-fg-default/muted/subtle`, `--color-canvas-default/subtle/inset`, `--color-border-default/muted`,
  `--color-accent-fg/emphasis/muted`, `--color-success-*`, `--color-attention-*`, `--color-danger-*`,
  `--color-done-*`; `--space-1..8` (4 px base); `--radius-1/2/3`; `--shadow-1/2/3`; `--font-sans/mono`;
  `--text-xs/sm/md/lg/xl`; `--z-menu/dialog/toast`; `--motion-fast/slow`. Values are Primer's light and dark
  palettes as already in `explorer.css`, with the invalid `--color-border-muted: #hsla(...)` fixed.
- **Theme before paint:** `theme.js` stays (12 lines, reads `localStorage`, sets `data-theme` on `<html>`); the
  switch is a form post that returns a patch setting the `theme` signal, bound with `vx-attr:data-theme` on
  `<html>`, and `vx-persist="theme"`. No flash either way.
- **No inline styles.** Variation that today is `style="width: 280px"` becomes a class or a CSS custom property set
  by the server in a stylesheet rule, never an attribute. The tree width (user-resizable) is the one exception that
  needs a runtime value: the resize island sets `--tree-width` through `element.style.setProperty`, which is CSSOM,
  not an attribute, and allowed under `style-src 'self'`.
- **Contrast test:** a unit test parses `tokens.css`, computes the contrast of every (fg, canvas) pair the components
  use, and fails below 4.5:1. The pairs are listed in the test, so adding a colour means adding its pair.

## 4. The component catalogue (R4)

The unit per component: a **tag helper** when the component wraps one element and has few inputs (button, label,
counter, icon); a **partial** when it is a block with a model (notice, table, card, dialog); a **view component**
when it needs the API or services (tree, tab strip, status bar, role-aware action). Every unit has a model record
in `Components/`.

| Group | Component | Unit | Model / inputs | States | Notes |
|---|---|---|---|---|---|
| Shell | `AppHeader` | partial | brand, breadcrumb crumbs, principal, role | — | static; not a region |
| | `Breadcrumb` | tag helper | crumbs (text, href) | — | last crumb is `aria-current` |
| | `AccountMenu` | partial | principal, role label, theme, sign-out form | open/closed | `popover`; Sign out is a POST form |
| | `Tree` | view component | `TreeModel` (nodes, expanded path, selected, filter) | loading, filtered, empty | `#tree`; `<details>` without script; context menu (island) |
| | `TabStrip` | view component | `TabsModel` from `ShellSignals.Tabs` + current URL | selected, dirty, overflow | `#tabs`; each tab a link; Close is a form post that patches the `tabs` signal |
| | `Pane` | region | — | loading (`aria-busy`) | `#pane`; skeleton while in flight |
| | `Notices` | partial | list of `NoticeModel` | — | `#notices`; `aria-live="polite"` |
| | `StatusBar` | view component | server, connection, last response facts | — | `#status`; shows only what was sent |
| | `WirePath` | partial | method, wire path, body (optional), Copy as cURL | collapsed/expanded | the request a pane sends, as sent (§ 5a); never a link |
| | `CommandPalette` | partial + island | results (server-filtered) | open/closed | `<dialog>`; `vx-get` on input with debounce; island only for Ctrl K and arrow keys |
| Actions | `Button` | tag helper | variant (default, primary, danger, invisible), size, icon, loading, disabled reason | hover, focus, active, loading, disabled | `vx-disable` while in flight; disabled reason as `title` and `aria-describedby` |
| | `IconButton` | tag helper | icon, label | same | `aria-label` required: a compile-time error without one |
| | `ButtonGroup` / `Segmented` | tag helper | items | selected | `role="group"`; segmented items are links (view switch is a URL) |
| | `ActionMenu` | partial | items (label, href or form, danger, disabled reason) | open/closed | `popover`; arrow keys (island) |
| | `ContextMenu` | partial + island | same as ActionMenu | — | opened on `contextmenu` and on the "⋯" button; same items either way (R4.3) |
| | `RoleGate` | view component | needed role, db, inner action | enabled, disabled with tooltip | wraps any action; reads `Roles` (R4.4) |
| Forms | `Field` | tag helper | label, hint, error, required | valid, invalid | wraps any input; error from `ModelState` |
| | `TextInput`, `SearchInput`, `NumberInput`, `Select`, `Checkbox`, `RadioGroup`, `Textarea` | tag helpers | standard | focus, invalid, disabled | plain HTML elements with classes |
| | `TypedValueInput` | partial | `_queryable` type, operator | per type | number / boolean / datetime-local / text / list for `in` |
| | `JsonEditor` | partial | text, error (line, column), revision | invalid, conflict | textarea; validated server-side; 409 view shows stored beside yours |
| | `FormActions` | tag helper | primary, secondary | — | right-aligned row |
| Data | `DataTable` | partial | columns, rows, row actions, empty state | hover, empty, overflow | sticky header; actions column; keyset paging below |
| | `KeyValueList` | partial | pairs | — | `<dl>` |
| | `JsonTree` | partial | element, depth, cut length | collapsed, expanded, cut | `<details>` per node, no script; `JsonTreeRenderer` rewritten to emit it |
| | `DocumentCard` | partial | id, revision, body, actions | hover | 007 R4.1 |
| | `Id` | tag helper | full id, shown tail | — | tail shown, full on hover, copy (island) |
| | `Timestamp` | tag helper | instant | — | UTC with zone |
| | `Label`, `Counter`, `TypeBadge`, `StateBadge` | tag helpers | text, tone; progress for Building | — | |
| | `PresenceBar` | partial | present %, null % | — | |
| Feedback | `Notice` | partial | tone, title, body, dismissible | — | |
| | `Refusal` | partial | code, message, remedy, link | — | 007 `_Refusal`; never invents a remedy |
| | `EmptyState` | partial | icon, title, body, action | — | |
| | `Progress`, `Spinner`, `Skeleton` | tag helpers | value / label | — | `vx-indicator` drives Spinner |
| Overlays | `Dialog` | partial | title, body, actions | open | `<dialog>`; focus trap by the element; Escape closes |
| | `ConfirmDialog` | partial | consequence text, confirm label, danger | — | |
| | `GuardedDeleteDialog` | partial | name to type, consequence | armed/unarmed | enabling the button on exact match is a `vx-bind` + server-checked post; the server re-checks the name |
| | `SidePanel` | partial | title, body, footer | open | the create-index panel |
| | `Popover`, `Tooltip` | tag helpers | content | — | `popover` attribute; tooltip by `title` + `aria-describedby` |
| Navigation | `UnderlineTabs` | tag helper | items (href, selected, counter) | selected | the Documents · Schema · Indexes switch; links |
| | `Pagination` | partial | first href, next href, shown, more | — | keyset only |
| | `Disclosure` | tag helper | summary, open | open/closed | `<details>` |

Each row becomes one gallery section (R5) and one entry in `engineering/explorer.md`.

## 5. The shell (R6)

**Regions** (`Shell/Regions.cs` holds the ids as constants, used by every `Patch`): `#tree`, `#tabs`, `#pane`,
`#notices`, `#status`. Each is a `vx-region`. The header has no id on purpose: it never patches.

**Signals** (`Shell/ShellSignals.cs`, registered with `AddSignalSchema<ShellSignals>()` so bindings are checked):

```csharp
public sealed record ShellSignals(
    IReadOnlyList<OpenTab> Tabs,     // persisted per browser: vx-persist="tabs"
    string Theme = "auto",           // vx-persist="theme"
    int TreeWidth = 280,             // vx-persist="treeWidth"
    bool TreeOpen = true,            // below 1280 px
    string? TreeFilter = null);      // vx-url-sync is wrong here (it is not shareable); plain signal
public sealed record OpenTab(string Db, string? Box, string Url, int Order);
```

Nothing in them is authority: the database and stow_box of a request come from the route; a tab whose database the
caller no longer holds a grant on is drawn, and the server refuses when it is opened, with the refusal shown.

**Tabs are URLs (R6.3).**
- The strip is rendered by `TabStrip` from `ShellSignals.Tabs` plus the current URL. The selected tab is the one
  whose `(Db, Box)` matches the route; its stored `Url` is updated by the response (`.Signals(new { tabs = … })`)
  so returning to the tab returns to its last query and page.
- *Open here* (a tree click): the handler replaces the selected tab's `(Db, Box, Url)` in the signal, or selects an
  existing tab with that `(Db, Box)`. *Open in new tab* and *Duplicate* post to `?handler=OpenTab`, which appends
  and selects. *Close*, *Close others*, *Close all* post to `?handler=CloseTab`. All are forms, so they work without
  script; with it they are patches of `#tabs` and `#pane`.
- A draft (an edited, unsent query body) is a signal `draft:<db>/<box>` with `vx-persist-session`, bound to the
  query textarea with `vx-bind`; the dirty mark on the tab is `vx-show` on that signal. Switching tabs navigates;
  coming back restores the draft from the signal. This keeps per-tab state without per-tab DOM, which is why 007
  design § 3's "one section per tab" is withdrawn (§ 12).

**Tree.** `TreeModel` is built on the server from `_whoami` and the databases and stow_boxes the caller may open.
The filter is `vx-get vx-target="#tree" vx-on="input" vx-debounce="150"`, applied in C# over the same model
(Vaxel cookbook 03 B). Expansion: a node's children are a `<details>` whose `<summary>` link has
`vx-get vx-target="#node-<id>" vx-once`; server-side the current path is rendered expanded. Right-click opens
`ContextMenu` (island); the same items sit behind a "⋯" `IconButton` for keyboard users.

**5a. Addresses (R1.7).** Two kinds of path, never confused:

| | Example | Who reads it |
|---|---|---|
| **Explorer address** (browser bar, history, links, tabs) | `/x?db=shop&box=customers&v=docs&q=…&after=…` | the Explorer's routing; the user only to share or reload |
| **Wire path** (what the pane sends to StowDB) | `POST /v2/dbs/shop/boxes/customers/_query` | the user, shown in the pane |

- The scheme is chosen for the Explorer's convenience: one route per pane kind, the rest as query string, so a
  page model binds `db`, `box`, `v` (view), `q` (the query body, URL-safe), `after` (the continuation token) and
  `take` as ordinary parameters, and adding a parameter never adds a route. The paths written elsewhere in this
  spec (`/databases/{db}/boxes/{box}/documents`) are placeholders for "that view's address"; the scheme is fixed in
  task D1 and recorded here.
- Every pane shows its wire path through a `WirePath` component (§ 4): method, path, and for a query the body, as
  sent. This is the "Actual query" panel of 007 R5.3 generalised: the Schema pane shows `GET …/_shape`, the Indexes
  pane `GET …/indexes`, a refusal names the request it came from. Copy as cURL copies it.
- `PushUrl` always pushes an Explorer address; the wire path is never pushed, never in `href`, and the Explorer
  never lets a browser request reach `/v2/…` directly (the server is behind `StowApiClient`, V18).
- A tab's stored `Url` (§ 5) is an Explorer address.

**Navigation inside the shell** is always `vx-get vx-target="#pane"`; the handler patches `#tree`, `#tabs` and
`#status` in the same response (§ 2). `PushUrl` and `Title` on every pane patch.

**Notices.** `Patch.Refused(status).Replace("#notices", …)` for API refusals; `.Append("#notices", …)` for outcomes.
Dismiss is a `<form>` posting `?handler=Dismiss` with `vx-target="#notices"`, or the `<details>`-free CSS
`:has(:checked)` trick; the form is chosen for parity.

**Live data (N8).** `vx-sse` on the shell to `/_vaxel/stream`; the Explorer's own `IPushChannel` use is limited to
index build progress (`StateBadge` patched by id) now, and cluster lag later. Without SSE, `vx-poll="2000"` on a
`Building` badge is the fallback, as 007 design § 8 has it.

**Command palette.** A `<dialog>` holding a `SearchInput` with `vx-get vx-target="#palette-results"
vx-debounce="100"` to `?handler=Jump&q=`, which returns a server-filtered list of links. The island opens it on
Ctrl K and moves focus with arrow keys; Enter follows the focused link; nothing else is script.

## 6. Script discipline and islands (R2, R9.4)

`wwwroot/js/islands/` — each file one island, mounted on `[data-island="name"]` inside a `vx-preserve` element
where it holds state, by one loader (`islands.js`, ~30 lines) that runs on load and on `vx:after-apply`:

| Island | Lines (budget) | Does | Why script |
|---|---|---|---|
| `clipboard` | 30 | `navigator.clipboard.writeText` from `data-copy-text`, or from a fetch of `…/raw` | no HTML equivalent |
| `context-menu` | 60 | opens the matching `popover` on `contextmenu`, positions it, closes on outside click and Escape | `contextmenu` has no declarative form |
| `shortcuts` | 40 | Ctrl K opens the palette; `/` focuses the tree filter; Escape closes popovers | keyboard affordances |
| `menu-keys` | 40 | arrow keys within an open `popover` menu | WAI-ARIA menu pattern |
| `tree-resize` | 50 | drag handle sets `--tree-width` via CSSOM and writes the `treeWidth` signal through the agent's public store API | runtime value |
| `theme` | 12 | existing: applies the remembered theme before first paint | no flash |

Total under 250 lines against the 400-line cap. No island touches the agent's internals; an island that needs the
server sends a request through a real form. No `innerHTML`, no `eval`, no `Function`: the CSP test greps the files.

## 7. Security (R2)

- **CSP** as R2.1, set in `Program.cs`; `style-src 'self'` becomes possible once no view carries `style=`. The
  architecture scan (R7.3) runs over served HTML as well as sources, because tag helpers could emit what sources do
  not show.
- **Antiforgery:** Vaxel's tag helper writes the token `<meta>` in `_Layout`; the agent sends it on every non-GET; the
  existing `@Html.AntiForgeryToken()` in forms stays for the no-script path.
- **Signals:** `VAXEL001` is on (warns on authorisation-shaped signal names); `ShellSignals` has none. `Roles.cs`
  reads `_whoami` only.
- **Token:** unchanged; `ExplorerSession` as today.
- **Encoding:** unchanged in principle; `JsonTreeRenderer` is rewritten to emit `<details>` and encoded text only
  (007 design § 6), and the hostile fixture runs through every data component in the gallery.

## 8. Testing (R7)

*Withdrawn for now (2026-10-28): no automated Explorer tests; each row below is a real-run check recorded in
`tasks.md`. The table stays as the design of the tests when they are allowed, so nothing here is designed twice.*

`tests/Stow.Explorer.Tests` (xUnit, FluentAssertions 7.x, `Microsoft.AspNetCore.Mvc.Testing`, `Vaxel.Testing`;
accessibility by `Deque.AxeCore.Playwright` or by a static check over the gallery HTML if a browser dependency is
refused):

| Class | Covers |
|---|---|
| `ParityTests` | every route of the Explorer, page vs patch per region, with declared allowances (R7.2) |
| `CspTests` | the header exact; served HTML has no inline script, handler, `javascript:`, `style=`; the agent and islands have no `eval`/`Function`/`innerHTML` (R7.3) |
| `EncodingTests` | hostile fixture through the gallery's data components; `…/raw` byte-exact (R7.4) |
| `GalleryA11yTests` | axe over `/_design` in both themes; keyboard reach by Playwright (R7.5) |
| `TokenTests` | contrast pairs; stylesheet size; no colour literal outside `tokens.css` (R7.6) |
| `ArchitectureTests` (in `Stow.Architecture.Tests`) | packages approved; no raw `hx-`/non-tag-helper `vx-` in `.cshtml`; `Stow.Client` only (R7.7) |
| `AntiforgeryTests` | a mutating request without the token is refused (R2.4) |
| `TabsTests` | open here / new tab / duplicate / close against the `tabs` signal; a tab on a revoked database refuses on open |

Mutation checks (R7.8) are run once each and recorded in `tasks.md`.

## 9. Adopting Vaxel (R9)

- **Packages:** `Vaxel.AspNetCore` `[1.0.0]` and `Vaxel.Analyzers` `[1.0.0]` (`PrivateAssets="all"`) added to
  `Directory.Packages.props` (`Vaxel.Testing` when tests are allowed), pinned exactly like `SystemD.Crystal`, restored from
  nuget.org like every other package; `Vaxel.Client` arrives transitively and is never referenced directly. `Htmx`
  is removed from the list and `htmx.min.js` from `wwwroot`. Upgrading is a one-line version change, reviewed
  against Vaxel's changelog; a needed fix that is not yet released stays under *Found in Vaxel* with its workaround.
- **Registration:** `AddVaxel().AddSignalSchema<ShellSignals>()`, `UseVaxel()`, `MapVaxelStream()`; the agent at
  `/_vaxel/vaxel.js` from the package's static web assets, `<script src defer>` in `_Layout`.
- **What the Explorer uses:** tag helpers (`vx-get`, `vx-post`, `vx-target`, `vx-region`, `vx-bind`, `vx-show`,
  `vx-attr:*`, `vx-persist`, `vx-indicator`, `vx-disable`, `vx-debounce`, `vx-once`, `vx-preserve`, `vx-sse`,
  `vx-poll`), `PageOrPatch`, `Patch` (`Replace`, `Append`, `Signals`, `Title`, `PushUrl`, `Announce`, `Focus`,
  `Refused`), `IFragmentComposer`, `[FromSignals]`, `IPushChannel`, `VaxelParity`, patch assertions.
- **What it does not use:** `vx-style:*` (no inline style under `style-src 'self'`), `vx-encoding="json"` (forms
  bind as forms), `vx-url-sync` for anything not shareable, anything marked internal.
- **The seam test:** the set of `vx-` attributes a view may carry is exactly the set Vaxel's tag helpers emit;
  `ArchitectureTests` lists it, so a new attribute is a reviewed addition.
- **Feedback:** `tasks.md` § *Found in Vaxel* records each defect with a reproduction; the maintainer takes it to
  Vaxel. The Explorer works around nothing silently; a workaround is recorded beside the finding and removed when
  Vaxel fixes it.

## 10. What this design deliberately does not do

- It builds no 007 view. The spike (A3) rebuilds one pane to prove the base, and is then replaced by 007 Part 2's
  real Documents view on the same base.
- It adds no endpoint to the server. The tree's "what may I open" comes from `_whoami` plus the lists the API
  already serves.
- It keeps no client-side copy of any list: the tree filter and the palette are server-filtered.
- It adds no build step, no npm, no bundler, no CSS preprocessor, no component framework.
- It does not change Vaxel. Findings are recorded; the maintainer carries them over.

## 11. Risks

- **Vaxel's maturity.** One sample, three commits, an open audit on that sample. Mitigated by the spike before
  commitment, the parity harness over every Explorer route from the first screen, the seam test, and the feedback
  loop. The learning value is the point: the Explorer is where Vaxel meets a second author.
- **`style-src 'self'` is stricter than any page today.** Every `style=` goes, including those Razor helpers might
  emit. Mitigated by the served-HTML scan; the one runtime value (tree width) uses CSSOM.
- **Tabs as a persisted signal** can hold stale entries (a dropped database). Mitigated: a stale tab is drawn and
  refuses on open with the server's refusal, and Close is always available; the server never trusts the list.
- **Signal size.** The bag is capped at 8 KB by Vaxel; forty open tabs with drafts could exceed it. Mitigated: the
  strip caps open tabs at 20 and a draft at 4 KB, with a notice when either is hit.
- **No-script parity of the tab strip.** Close and Open-in-new-tab must be forms, not only context-menu items.
  Mitigated by R1.3 and the "⋯" button carrying the same forms.
- **Accessibility tooling** may need a browser in tests (Playwright). If refused, the static check is weaker;
  recorded as such.

## 12. Documents changed

- `product/decisions.md`: V22 addendum (R8.2), if open question 1 is answered Vaxel.
- `engineering/explorer.md`: rewritten (R8.1).
- `product/specs/007-explorer-redesign/design.md` § 3: the tabs paragraph ("one `<section>` per open tab") is
  replaced by a pointer to this spec's § 5; Part 2's tasks C1–C6 and G1–G3 are re-based on this spec and say so in
  007's `tasks.md`.
- `Directory.Packages.props`: Vaxel packages in, `Htmx` out; test packages per open question 4.
- `tests/Stow.Architecture.Tests`: the seam test and the markup scan.
- No change to `STOW-PROTOCOL.md`.
