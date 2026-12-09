# 007 — Design

> Requirements: [`requirements.md`](requirements.md). The architecture is V22's and does not change: Razor Pages with
> htmx, in its own process, a pure client of the public API through `Stow.Client`. What changes is the interface, the
> script discipline, and the tests.

## 1. What stays, what goes

| Kept | Changed or removed |
|---|---|
| `Stow.Explorer` as a separate ASP.NET Core process (V22) | The page structure: one shell with tree and working pane replaces the separate full-page views |
| `ExplorerSession` (encrypted `HttpOnly` cookie session, 20-minute idle) | Inline scripts and inline event handlers: all removed (R2.1) |
| `StowApiClient` over `Stow.Client`, extended where a view needs an endpoint | Hard-coded operator lists, invented error messages, `"from"` in the query preview |
| `JsonTreeRenderer`, rewritten for encoding (§ 6) and delegated toggles | The three simultaneous result views (table, list, JSON): cards only (R4.1) |
| `DevAutoConnect` and `DevHandoff`, Development environment only | The separate Queries page (open question 3), the database-level Indexes page (indexes move under each stow_box), the absent-capability cards |
| `primer.css` and the theme tokens in `explorer.css` | `explorer.css` reorganised by region (shell, tree, pane, card, form) |

`DevHandoff`'s comment says it "does not sign anybody in". In Development, `DevAutoConnect` does sign in from it.
That behaviour is what makes F5 work and is kept; the comment is corrected to say so, and to say that outside
Development it is never used.

## 2. Routes

Every working-pane view is a Razor Page at a stable URL (R3.4). Each page renders in full on a normal request and as
its pane alone when htmx asks (`HX-Request` header, with `HX-Target: pane`).

| URL | Pane |
|---|---|
| `/connect` | Sign-in (outside the shell) |
| `/` | The server: databases (R8.1) |
| `/databases/{db}` | The database: stow_boxes (R8.2) |
| `/databases/{db}/boxes/{box}/documents` | Documents, query bar, explain, count (R4, R5) |
| `/databases/{db}/boxes/{box}/schema` | Schema (R6) |
| `/databases/{db}/boxes/{box}/indexes` | Indexes (R7) |
| `/principals` | Users and grants (R9) |
| `/operations` | Capabilities, health, stats (R10) |

The tree's fragments are handlers on one page, `Pages/Tree.cshtml`:
- `GET /tree?node=server` returns the database nodes;
- `GET /tree?node=db&db={db}` returns the stow_box nodes, each with its three leaves.

Old URLs (`/databases/{db}/boxes`, `…/queries`, `/databases/{db}/indexes`) redirect to their new homes.

## 3. The shell

```
┌ header: StowDB Explorer · server address · principal · theme · Sign out ─────────────┐
├ tree (#tree) ──────────────┬ pane (#pane) ──────────────────────────────────────────┤
│ ▾ 127.0.0.1:5500           │  products  ·  Guid                                      │
│   ▾ ecommerce              │  [field ▾] [op ▾] [value      ] [sort ▾] [25 ▾]          │
│     ▸ customers            │  [Run] [Explain] [Count]   Edit as JSON                 │
│     ▾ products             │  POST …/_query  {"where":{"category":{"eq":"shoes"}}…}  │
│        Documents  ●        │  ┌ 01a16d9bfa4b7aeca5068665570b8e2e ⧉ ─ ✎ ⧉ ⎘ 🗑 ┐        │
│        Schema              │  │ ▾ { sku: "DRS-DES-XS-0000", title: …, ▸ tags [3] } │        │
│        Indexes             │  └──────────────────────────────────────────────────┘     │
│     ▸ orders               │  …                                                        │
│   ▸ default                │  took 412 µs · answered by idx_product_category           │
│   Principals               │  [First page]                               [Next page]  │
│   Operations               │                                                           │
└────────────────────────────┴───────────────────────────────────────────────────────────┘
```

- **Tree nodes are links with a disclosure button.**
  - The button carries `hx-get="/tree?node=…"`, `hx-trigger="click once"` and `hx-target` set to the node's child
    list, so children load on first expand (R3.3).
  - The link carries `hx-get` of the pane URL, `hx-target="#pane"`, `hx-select="#pane"` and `hx-push-url="true"`.
  - Without script the link is an ordinary `href` and the disclosure is a `<details>` element whose children are
    rendered server-side for the current path (R3.5).
- **The current path is expanded server-side.** A page renders the tree expanded down to its own node, so a direct
  load or a reload shows the right state (R3.4). After an htmx navigation, the pane response carries an
  `HX-Trigger: tree-select` event with the node id, and `explorer.js` marks that node selected.
- **Filter and refresh** (R3.7). The filter is a text input that hides non-matching nodes client-side. Refresh
  re-requests a node's fragment.
- **Tabs** (R3.8, added 2026-10-28; *re-based the same day on spec 007-0*). Tabs are URLs plus one persisted
  signal, not one DOM section per tab: see 007-0 design § 5 and `engineering/explorer.md` § 3. The shell of this
  section (tree, pane, htmx fragments) is likewise superseded by 007-0's shell on Vaxel; Part 2's tasks C1–C6 are
  delivered by 007-0 (D1–D8) and are ticked there, not here.

## 4. Script discipline (R2)

- **One file per concern** under `wwwroot/js/`:
  - `explorer.js`: shell, tree, theme, copy, dialogs, anti-forgery;
  - `documents.js`: query bar, editor, cards;
  - `indexes.js`: the create-index form.
  - Each page includes only what it needs, with `<script src defer>`.
- **Behaviour attaches by delegation from `data-` attributes.** For example, `data-action="toggle"`,
  `data-action="copy" data-copy-url="…"`, `data-action="confirm" data-confirm-name="orders"`. One listener on
  `document` dispatches on `data-action`. No element carries an `on…` attribute.
- **CSP:** `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:;
  connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'`. The browser no longer talks to the
  StowDB server directly; every call goes through the Explorer's handlers, so `connect-src` drops `http: https:`.
  The Google Fonts allowance goes: fonts are self-hosted or system fonts.
- **Anti-forgery for htmx** (R2.4). The layout writes the token into `<meta name="csrf-token">`. `explorer.js`
  copies it into each request's headers in a `htmx:configRequest` listener. This is ordinary script in a file, not
  `hx-headers` or `js:`, so V22's ban holds.
- **Page data for script** (operators per field, types, the query path) is rendered into `data-` attributes as
  encoded JSON text and read with `JSON.parse(element.dataset.x)`, never interpolated into script.

## 5. Documents (R4, R5)

### Cards and paging

- **The handler.** `DocumentsModel.OnGetAsync` reads `_queryable`, then either lists (`GET …/documents?take&after`)
  or queries (`POST …/_query`) with the bar's body. It renders `_DocumentCard.cshtml` per item.
- **A card holds:** the full id with a copy button (`data-copy-text`), the revision (kept in `data-revision` for
  Edit and Delete), and the body through `JsonTreeRenderer`, expanded to depth 1.
- **Each body is rendered once** (R4.5). Copy JSON fetches `GET /databases/{db}/boxes/{box}/documents/{id}/raw`, an
  Explorer handler that proxies the protocol's `…/raw` and returns the stored bytes as `application/json` (R4.6).
- **Paging** (R4.4). The URL carries the query, `take` and `after`. **Next page** links to the same URL with the
  response's continuation token. **First page** drops `after`. Each page is its own history entry, so back works.

### Query bar

The bar is built from `_queryable` (R5.1).

- **Fields:** `id`, then each `fields[].path`.
- **Operators:** on field change, `documents.js` fills the operator list from that field's `supportedOperators`,
  read from the bar's `data-queryable` attribute.
- **Value input:**

  | Declared type | Input |
  |---|---|
  | `number` | `type="number"`, `step="any"` |
  | `boolean` | true/false select |
  | timestamp | `datetime-local`, sent as ISO-8601 UTC |
  | `Guid`, `string` | text |

  `in` takes one value per line. `exists` takes true/false.
- **Sort** (R5.2) lists `id` ascending and, from `_queryable.indexes`, each index's first field in its declared
  direction. When a filter is set, it lists only the orders a compound with that filter field first would serve.
- **The body is built in one place, `QueryBodyBuilder` (C#).** It renders the preview server-side, and the same
  builder produces what is posted. The preview is never a client-side guess. The protocol's operator-object form is
  used: `{"where":{"price":{"gte":100}},"sort":[{"price":"desc"}],"take":25}`.
- **Edit as JSON** (R5.3) swaps the preview for a textarea. An edited body is posted as written, with a visible
  "edited" mark. Reset returns to the bar.
- **Explain and Count** (R5.4) post the same body through `StowApiClient.ExecuteExplainAsync` and
  `ExecuteCountAsync`. Each renders into a result strip above the cards.

### Errors (R5.5)

One partial, `_Refusal.cshtml`, renders an `ApiResponse` error:
- the server's `code`, `message` and `remedy` verbatim, and a link to the Indexes view when the code is
  `index_required`, `wrong_direction` or `shape_refused`;
- with no error body, "No answer from the server", the status if any, and the exception type. No remedy is written.

The fallback strings in `DocumentsModel` today ("Rule C1: no matching index found", "Declare secondary index on
field …") are deleted.

### Editor (R1.3, R5.6)

- **One dialog** (`<dialog>`) with a textarea, loaded by `hx-get` of `…/documents/{id}/edit`, or `…/documents/new`,
  or `…/documents/{id}/clone`. The fragment carries the body and, for Edit, the revision in a hidden field.
- **Saving:** Insert posts to `POST …/documents`. Edit sends `PUT …/documents/{id}` with `If-Match: {revision}`
  through `SaveDocumentAsync(…, ifMatch)`. The parameter exists today and is not passed.
- **On `409`,** the dialog re-renders with the current stored document (read fresh) beside the user's text, and two
  actions: *Reload into editor* (replaces the text and revision) and *Cancel*.
- JSON is parsed before sending. A parse error names the line and column and sends nothing.
- **Clone** opens Insert with the body minus `Id`.
- **Delete** confirms with the id and sends `If-Match` with the card's revision. The server honours it (a stale
  revision answers `409`, observed 2026-10-24), though the protocol's `DELETE` row does not say so; that gap is
  recorded in `tasks.md`. A `409` on delete shows that the document changed and offers a refresh.

## 6. Encoding (R1.2, R2.3)

- **`JsonTreeRenderer`** writes every key and value through `HtmlEncoder.Default`, as element text only. Toggles are
  `<button type="button" data-action="toggle" aria-expanded="false">` with no handler attribute. Strings longer than
  200 characters are cut in the display with a "show all" toggle, never in what is copied.
- **No server-supplied text goes into an attribute that is code.** Text that must go into an attribute (ids for
  `data-copy-text`, names for `data-confirm-name`) goes into `data-` attributes through Razor's attribute encoding;
  script reads it from `dataset`.
- **Copying** uses `navigator.clipboard.writeText` with text from `dataset` or from the `…/raw` fetch, so the
  characters copied are the characters stored.
- **The hostile fixture** (R12.1) puts `'`, `"`, `<`, `>`, `&`, `</script>`, `<img src=x onerror=…>`,
  `');alert(1);('`, `${}` and a U+2028 into values **and** field names. The test asserts:
  - the HTML contains no inline script and no `on…` attribute;
  - every fixture string appears only as encoded text;
  - `…/raw` returns the stored bytes.

## 7. Schema (R6)

`SchemaModel` reads `_shape` and `_queryable`. One table lists path, observed types (with counts), present %, null %
and queryable. Queryable shows the index name and the operators, or "—". A header line states "Observed from
{sampleCount} documents. Not enforced: only indexed fields are typed (V10)."

## 8. Indexes (R7)

- **The list** reads `GET …/indexes` (definitions) and `_queryable` (what each serves), joined by name. A `Building`
  index shows its progress and refreshes every 2 s with `hx-trigger="every 2s"` until `Ready`.
- **The create form** sends the body the protocol's `POST …/indexes` defines (STOW-PROTOCOL § 5, *Index shapes*): a
  list of fields, each with path and type, plus `direction`, `unique` and `ignoreCase`. Rows are added and removed
  for a compound. An array path is written with `[]`. The form does not repeat the server's rules (V19's one array
  field, V48's unique value); the server's refusal is shown (R5.5). A `202 Accepted` shows the new index as
  `Building`.
- **Drop** opens a confirmation listing the `_queryable` fields and operators that only this index serves (R7.3).
  **Swap** appears on an index whose replacement is rebuilding.

## 9. Databases, stow_boxes, principals, operations (R8–R10)

- **Databases and stow_boxes:** a list with actions on each row. Creating opens a small dialog. Drop confirms by typing
  the name (`data-action="confirm"` enables the button only on an exact match).
- **Principals:**
  - Users come from `GET /v2/_users`.
  - Create shows the token once in a dialog with copy, then discards it.
  - Grants: a per-user list of (database, role) with **Revoke** each (`DELETE /v2/_grants/{id}/{db}`). The grant form
    offers `reader`, `writer` and `owner` for a named database, and `admin` only when the database is `*` (R9.2).
- **Operations:** cards for `_capabilities`, `/health/live` and `/health/ready`, and, for an admin, `/stats` (uptime,
  data directory, engine metrics) and `/stats/slow` as a table. No feature roadmap. Backup shows the server's answer
  to `POST /v2/_backup` only when the user asks for one. The drawer's `?tab=backups` link is removed.

## 10. Look and feel (R11)

- **Theme:** CSS custom properties on `:root`, with a dark set under `prefers-color-scheme: dark` and under
  `[data-theme=dark]`. The toggle writes `data-theme` on `<html>` and remembers it in `localStorage`, guarded by
  try/catch.
- **Layout:** the shell is a CSS grid. The tree is 280 px, resizable by drag between 200 and 480 px (remembered). The
  pane scrolls on its own, so the tree stays in place. Below 1280 px the tree becomes a drawer behind a toggle (R11.3).
- **Components:** counts are `.Counter` badges, id types `.Label`, actions an inline button group at the row's end,
  next to its content. Monospace for ids and JSON. Every icon-only button has `aria-label` and a `title`.
- **A copy pass of every visible label,** fixing "BOXS" and the run-together titles, with the protocol's spellings
  (`Guid`, `Long`, `String`; box and database as the user-facing nouns).

## 11. Tests (R12)

`tests/Stow.Explorer.Tests` (xUnit, FluentAssertions 7.x). A fixture starts an ephemeral `StowLocal`, seeds it with
a small dataset including the hostile fixture, and hosts the Explorer in-process, signed in through the real Connect
form (open question 4 decides how it is hosted).

| Test class | Requirements |
|---|---|
| `PageScriptTests`: every route, as a full page and as a pane; no inline script, no `on…` attribute, the CSP header exact | R1.1, R2.1, R2.2 |
| `EncodingTests`: the hostile fixture on Documents, Schema and Indexes, and `…/raw` | R1.2, R2.3, R4.6 |
| `ConcurrencyTests`: open the editor, change the document through the API, save; `409` shown, stored document unchanged | R1.3, R5.6 |
| `QueryBarTests`: for each stow_box, the offered fields, operators and sorts equal `_queryable`'s | R5.1, R5.2 |
| `RefusalTests`: an unindexed field and a wrong direction show the server's code, message and remedy verbatim; a stopped server shows "No answer" with no remedy | R5.5 |
| `PagingTests`: Next page follows the token, First returns, no duplicates or gaps over the whole stow_box | R4.4 |
| `PageSizeTests`: 25 seeded orders render under 250 KB | R4.5 |
| `AntiforgeryTests`: a mutating request without the token is refused | R2.4 |
| `TreeTests`: fragments for server and database, and the expanded path on a direct load | R3.2–R3.4 |

**Mutation checks (R12.2):**
- replace the encoder in `JsonTreeRenderer` with a pass-through, and `EncodingTests` fails;
- drop `ifMatch`, and `ConcurrencyTests` fails;
- add `'unsafe-inline'` to the CSP, and `PageScriptTests` fails.

Each is shown failing once and recorded in `tasks.md`.

`Stow.Architecture.Tests` gains:
- `Stow.Explorer` references only `Stow.Client` (already asserted by spec 008's `Explorer_references_the_client_only`);
- no `.cshtml` under `Stow.Explorer` contains `on[a-z]+="` or an inline `<script>` with code.

## 12. Documents changed

- `engineering/explorer.md`: rewritten for the shell, the views, the script discipline and the CSP, the tests, and
  the role answer from open question 2.
- `product/decisions.md`: an addendum to V22 if open question 1 is answered "allow `Stow.Client`".
- No change to `STOW-PROTOCOL.md`: the Explorer uses the wire as it is. A gap the Explorer meets is recorded in
  `tasks.md` and fixed in the protocol by its own spec (V18: "fixed there, never worked around in the console").

## 13. What this design deliberately does not do

- It adds no endpoint to the server and no privileged path. Everything the Explorer shows, any client could fetch.
- It does not validate index declarations or documents in the browser beyond JSON syntax. The server's refusal is
  the answer, shown as sent.
- It does not cache server data across requests beyond the session's token and `_whoami`.
- It adds no JavaScript framework and no front-end build step. htmx stays the only library.
- It copies no code from any other product.

## 14. Risks

- **htmx partial navigation and history** can drift from full-page rendering. Mitigation: each page has one Razor
  view, and the pane is that view with `Layout = null`. `PageScriptTests` runs every route both ways.
- **Large documents** (bodies up to the protocol's cap) make heavy cards. Depth-1 expansion and string cutting keep
  the first paint small. A body over 64 KB renders collapsed with its size shown.
- **Removing `'unsafe-inline'`** breaks anything still inline. `PageScriptTests` and the architecture scan find it
  before review does.
