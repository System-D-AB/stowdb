# Stow.Explorer: architecture and operating model

**Brand:** StowDB Explorer  
**Assembly:** `Stow.Explorer.dll`  
**Target:** .NET 10.0, ASP.NET Core Razor Pages, Vaxel 2.0.0-rc5  
**Built by:** spec 007-0 (the base), spec 007 (the views)

---

## 1. Architectural boundary (V18, V22)

`Stow.Explorer` runs as an independent web application for database administrators and developers. It is a pure
client of the public API through `Stow.Client`, and a hypermedia application on Vaxel: Razor renders everything,
a small agent patches regions of the page, and the server keeps no UI state between requests.

```
┌ Stow.Explorer ───────────────────────────────────────────────────────────────────────┐
│ Pages/            page models: bind the address, read the API, choose a pane partial │
│ Pages/Shared/     the shell's regions and every component partial                    │
│ Shell/            Regions, ShellSignals, Addresses, ShellModel, ShellBuilder, ShellPage│
│ Components/       models for components (Notice, WirePath, GuardedDelete, …)         │
│ Rendering/        JsonTreeRenderer, ValueRenderer, Octicons, DocumentIdentity        │
│ Services/         ExplorerSession, StowApiClient, Roles, DevAutoConnect, IndexBuildWatcher │
│ wwwroot/css/      tokens.css · base.css · shell.css · components.css                 │
│ wwwroot/js/       theme.js · islands.js                                              │
│ Vaxel.AspNetCore  PageOrPatch · Patch · IFragmentComposer · IPushChannel · IBus<T> · tag helpers│
└──────────────────────────────┬───────────────────────────────────────────────────────┘
                               │ Stow.Client
                               ▼
                          StowDB server
```

### Invariants

1. **Reference isolation:** `Stow.Explorer` references **`Stow.Client` only** (spec 008; `Stow.Architecture.Tests`).
   Its packages are `Vaxel.AspNetCore` and `Vaxel.Analyzers`, pinned; `Vaxel.Client` arrives transitively.
2. **Client fidelity:** every read and write goes through `StowApiClient` over `Stow.Client`. The browser never
   talks to the StowDB server.
3. **Introspection, not copies:** the Explorer holds no copy of a stow_box's schema or indexes; it reads
   `_queryable`, `_shape` and `…/indexes` on every request that needs them.
4. **One role table** (`Services/Roles.cs`): the protocol's order `reader` < `writer` < `owner` < `admin`, and the
   caller's role on a database from `_whoami`. A disallowed action is **disabled with a tooltip naming the role**,
   never hidden; the server's refusal still decides.
5. **The server's words:** a refusal shows the API's `code`, `message` and `remedy` as sent, as a notice; with no
   error body, what was attempted and the status. The Explorer never writes a remedy of its own.
6. **The server renders everything; attribute values are data.** No inline script, no inline handler, no `style=`
   attribute, no expression on the client. The CSP is `script-src 'self'; style-src 'self'`.
7. **Every pane is a page.** Each view has an Explorer address; opened directly, reloaded or reached by back and
   forward it shows the same content as the patch does, because both render the same partial.
8. **No per-user UI state on the server.** State lives in the address (what is shareable), in StowDB (data) and in
   the client's signals (ephemeral UI state the server reads as advisory input, never as authority).

---

## 2. Addresses and the wire (spec 007-0 R1.7)

Two kinds of path, never confused:

| | Example | Who reads it |
|---|---|---|
| **Explorer address** (browser bar, history, tabs) | `/documents?db=shop&box=customers&where=tier%20eq%20Gold` | the Explorer's routing |
| **Wire path** (what the pane sends to StowDB) | `POST /v2/dbs/shop/boxes/customers/_query` | the user, shown in the pane by `_WirePath` |

Addresses are built by `Shell/Addresses.cs`: one route per pane kind (`/server`, `/db`, `/documents`, `/schema`,
`/indexes`, `/principals`, `/operations`, `/_design`), everything else as query string. A pane page binds those
parameters as ordinary properties. The old addresses (`/databases/…`) redirect.

Booleans in addresses are written `true` (the model binder does not read `1`). `?newtab=1` on any pane address opens
it in another tab and is never pushed.

---

## 3. The shell

**Regions** (`Shell/Regions.cs`): `#tree`, `#tabs`, `#pane`, `#notices`, `#status`. Each is a `vx-region` and is
present on every signed-in page. The header is static. Every pane patch replaces `#pane` whole (`Inner`) and morphs
the other four from the same models.

**Signals** (`Shell/ShellSignals.cs`, declared with `AddSignalSchema`): `tabs` (the open tabs: database, stow_box,
last address), `selected` (which tab), `theme`, `treeOpen` (drawer state below 1280 px), `confirmText` (the text typed
in a guarded-delete dialog). `tabs` and `theme` are persisted by the agent (`vx-persist` on `<body>`) and sent
with every agent request. Nothing in them is authority: the database and stow_box of a request come from the address.

**Tabs are URLs.** The strip (`_TabStrip`) is rendered from the signal's tabs plus the address shown. Clicking a
node in the tree opens it **in the selected tab**; a stow_box already open is selected instead; *Open in new tab*
and *Duplicate* (the context menu, or `?newtab=1`) add a tab; Close, Close others and Close all are forms posting to
`/shell`. On a full page load the server knows only the current tab; `#tabs-sync` (`vx-on="load | filter tabs.length > 1"`)
then asks for the strip with the persisted tabs. A tab's own state (query, page, view, open editor) is in its address.

**The tree** (`_Tree`, `ShellBuilder.TreeAsync`) is built on the server from what the caller may open; a database's
children are rendered when it is the one shown or when the filter is on; the filter input (`#tree-filter`) carries
`vx-on="input | debounce 150 | distinct"` and is applied in C#. Every node is
a link; the context menu is a native `popover` opened by the ⋯ button and by right-click (an island).

**Notices** (`_Notices`) render the page model's `Notices` list; `ShellPage.Refused` adds the server's refusal with
its status, which becomes the patch's status.

**The status bar** (`_Status`) shows the server and the connection, then only the facts the last response gave
(rows, more follow, count, the index that answered, sample size).

**The palette** (Ctrl K) is a `<dialog>` whose form sends `GET /shell?handler=Jump` (`vx-on="input | debounce 100 | distinct"`);
the results are server-filtered.

---

## 4. How to build a screen

1. **Decide its address** in `Shell/Addresses.cs` (a route and its query parameters).
2. **Write the page model** as a `ShellPage`: bind the parameters, read the API through `Client`, fill properties,
   collect refusals with `Refused(...)`, and end with
   `return await PaneAsync("_XPane", address, title, signals, db, box, statusFacts);`.
   `PaneAsync` renders the whole page on a browser navigation and the five regions as a patch when the agent asked.
3. **Write the pane partial** `Pages/Shared/_XPane.cshtml` with `@model` the page model. The page file is one line:
   `<partial name="_XPane" model="Model" />`. Page and patch therefore cannot differ.
4. **Links inside the shell** are `<a href="…" vx-get vx-target="#pane">`; forms are
   `<form method="post" … vx-post vx-target="#pane">` with `@Html.AntiForgeryToken()` for the no-script path.
   A POST handler ends with `return await OnGetAsync(signals)` so the pane re-renders with its notices. A form that
   only changes the address (the query bar, the tree filter) is a `GET` form with `vx-get`: its fields become the
   query string and bind to the page's properties like the address does.
5. **Show the wire path** the pane talks to with `<partial name="_WirePath" model='new WirePath(...)' />`.
6. **Role-aware actions**: `disabled="@(!Model.CanWrite)" title="Needs the writer role on …"`.
7. **Add the component to the gallery** (`_DesignPane`) if it is new, in every state.
8. **Check it by hand** as a page and as a patch, script on and off, both themes; record the run in the spec's
   `tasks.md`.

---

## 5. Components

The catalogue is spec 007-0 design § 4; the gallery at `/_design` (Development only) shows each in every state.
Primer's class names (`btn`, `Label`, `Counter`, `Table`, `Dialog`, `UnderlineNav`, …) on the Explorer's own tokens
(`tokens.css`, light and dark sets). Partials with models: `_Notices` (`Notice`), `_WirePath` (`WirePath`),
`_GuardedDelete` (`GuardedDelete`), `_Blankslate` (`Blankslate`), `_BoxHeader` (`BoxHeader`), `_DocActions`.
Renderers: `JsonTreeRenderer` (a `<details>` tree, open to a depth, long strings cut in display only),
`ValueRenderer` (typed cells; `null` and absent never look the same).

Widths that are data (a presence bar) are written as `data-pct` attributes and mapped to widths by the stylesheet,
never as `style=`.

---

## 6. Script discipline and islands

`wwwroot/js/islands.js`: one loader and four islands, each mounted on `[data-island]` after load and after every
patch: `clipboard`, `context-menu`, `menu-keys`, `tree-resize` (sets `--tree-width` through CSSOM).
`theme.js` applies the remembered theme before first paint. Six earlier islands are now declarative Vaxel 2.0
bindings checked at render time against `ShellSignals`:
- Keyboard shortcuts: `keydown window | key k | filter ctrlKey || metaKey | prevent | showModal #palette; keydown window | key / | filter !typing | prevent | focus #tree-filter` on the Jump button.
- The unsent-draft mark: `vx-on="input | once | set draftDirty = true"` on the editor, `vx-class:is-dirty="draftDirty"` on the selected tab; a pane patch without an open editor clears it.
- In-flight feedback: `vx-indicator="querying"` on the query form (Run reads it through `vx-attr:disabled`, the results through `vx-class:is-loading`); `vx-indicator="#doc-save"` with `vx-disable="#doc-save"` on the editor. Every request also drives Vaxel's built-in top progress bar (`vx-progress`, on by default, CSSOM-styled so the CSP stays inline-free).
- Expanded JSON nodes: `vx-preserve-attr="open"` on every `<details>` the tree renderer writes.
- Tab strip restore on full-page reload: `vx-on="load | filter tabs.length > 1"` on `#tabs-sync`.
- Tree drawer below 1280 px: `vx-on="click | set treeOpen = !treeOpen"` on `.TreeToggle` and `vx-class:tree-open="treeOpen"` on `.Shell`.
- Dialog open and close (`<dialog>`): `vx-on="click | showModal #palette"`, `vx-on="click | set confirmText = ''; click | showModal #..."`, and `vx-on="click | set confirmText = ''; click | close"`.
- Guarded delete confirmation: `vx-bind="confirmText"` on the confirmation input and `vx-attr:disabled="confirmText != dataset.match"` (`data-match="@Model.Name"`) on the submit button, with the server checking the typed name again on submit.
- Index build progress (007-0 D8): `vx-sse="/_vaxel/stream"` on `_IndexesPane`, fed by `IndexBuildWatcher` (`IBus<IndexWatchRequest>` + `IPushChannel.From` with `.DistinctUntilChanged` and `.Throttle`) when an index is building, and authenticated via `VaxelPushOptions.ResolveIdentity`.

No island builds HTML, evaluates a string or touches the agent's internals; one that needs the server submits a real
form. The address and title of a view are pushed by Vaxel's own `PushUrl` and `Title` directives.

Every `vx-` attribute a view carries goes through a Vaxel tag helper (`vx-get`, `vx-post`, `vx-target`, `vx-region`,
`vx-on`, `vx-bind`, `vx-attr:*`, `vx-class:*`, `vx-show`, `vx-text`, `vx-persist`, `vx-signals-if-missing`,
`vx-confirm`, `vx-sse`). No raw exception remains.

---

## 7. Security and session

- **Session:** encrypted `HttpOnly`, `SameSite=Strict` cookie session holding the server address and bearer token;
  20-minute sliding idle timeout. The token is never in a page, attribute, signal or log.
- **CSP:** `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self';
  connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'`.
- **Antiforgery:** the `<vaxel-antiforgery />` meta in the layout names the header (`X-CSRF-TOKEN`); the agent sends
  the token under it on every POST; forms carry `@Html.AntiForgeryToken()` for the no-script path.
- **Server text is data:** every value reaches a page as Razor-encoded text; `JsonTreeRenderer` and `ValueRenderer`
  encode through `HtmlEncoder`. Copy JSON fetches the stored bytes (`/documents?handler=Raw`).
- **Concurrent edits:** Edit and Delete send the revision shown as `If-Match`; a `409` shows the stored version
  beside the user's text and never overwrites.

---

## 8. Views

1. **Connect (`/connect`)**: server address and token or credential; in Development the local server is found or
   started, and a failure is explained above the form.
2. **Server (`/server`)**: databases; create; drop by typed name (admin).
3. **Database (`/db?db=`)**: its stow_boxes; create; drop by typed name (owner).
4. **Documents (`/documents?db=&box=`)**: the query line (one text input holding a text `where` or, when it begins
   with `{`, a JSON object, sent as written; the server parses it and the Explorer parses nothing; a refusal shows the
   server's `position` and `token`; sort from the indexes, take, count; an old `?field=&op=&value=` address is
   redirected to the equivalent line), the body as sent with Edit as JSON and Copy as cURL, the plan from `_explain`, keyset
   paging, Table / List / JSON views, Insert / Edit / Clone in a side panel at `?new=true`, `?edit=`, `?clone=`,
   Copy JSON from the stored bytes, Delete with `If-Match`.
5. **Schema (`/schema?db=&box=`)**: `_shape` beside `_queryable`, presence bars, a link to the index per field.
6. **Indexes (`/indexes?db=&box=`)**: definitions joined to what each answers, state; Create in a side panel
   (`?create=true&fields=n`), Drop naming the queries it may leave unanswered.
7. **Principals (`/principals`)**: users and grants; create (token shown once); grant per database, admin only on
   `*`; revoke per grant; delete by typed name.
8. **Operations (`/operations`)**: capabilities and the two probes.
9. **Gallery (`/_design`)**: Development only.
