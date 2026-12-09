# 007 — Explorer: the current layout made to work, then a tree

> **Status:** approved 2026-10-27, in two parts (the maintainer's direction): **Part 1** keeps today's layout and makes
> the Documents view and every dialog it opens work, safely; **Part 2** adds the tree on the left (R3). Open questions
> answered below. **Series:** the last of the client correctness specs (V73). It
> waits for 010, 009 and the client for applications that do not know their types. **Decides from:** V18 (the console is a pure client of the public API,
> strict CSP, no token where script can read it), V22 (server-rendered Razor Pages with htmx, in its own process, no
> `hx-on:`, anti-forgery on every mutating request, no page before its endpoint), V7 (what a stow_box can answer is
> published at `_queryable`), V23 (no offset paging; browsing is primary-key traversal), V25 (cost and honesty on every
> response; `_explain`), V37 (the revision is the ETag; `If-Match`), V53 (refusal by name), V17, V52 and V56 (roles,
> users and grants). **Depends on:** 001 (the Explorer at `/v2/`, boxes not collections), 008 (the
> Explorer references `Stow.Client` only).

## Introduction

The Explorer is how a new user meets StowDB (V18), and today it fails that job. A walk through every page on
2026-10-24, against a local server seeded by `samples/Stow.Data.Sample`, found:

- **The Documents page's script does not load.** Three lines left over from an earlier `copyQueryAsCurl` end in a
  stray `}`, so the browser discards the whole block. Schema, Explain, the Table/List/JSON switch, Copy as cURL and
  the "Actual query" panel do nothing. JSON nodes call `toggleJsonNode`, which is defined nowhere.
- **Stored script injection.** "Copy JSON" writes the document's JSON into an `onclick` string with HTML encoding
  only. The browser decodes the entities before running the handler, so an apostrophe in any document value ends the
  string. A `writer` on a database can save a document that runs script in the Explorer of whoever clicks "Copy JSON",
  including an admin. This was shown on a throwaway database: a document whose `note` was
  `x');console.log('ran');('` ran its `console.log`. The CSP allows `'unsafe-inline'`, so it does not stop this.
- **A save overwrites without checking.** Editing a document sends `PUT` with no `If-Match`, so a concurrent change is
  silently lost. `engineering/explorer.md` claims ETag conflict detection.
- **The query bar ignores `_queryable`.** Its operator list is hard-coded. It offers `contains` on the scalar `sku`,
  which is ill-typed (algebra § 5), and omits `in`, `gt` and `lt`. The query panel shows a `"from"` field next to a
  note saying the stow_box is the URL, not a `from` field.
- **Invented errors.** When the server returns no error body, the page shows its own "Rule C1: no matching index
  found" and a made-up remedy, whatever really happened.
- **Pages are far too large.** A page of orders is 770 KB of HTML, because each document is rendered three times
  (table, list and JSON views), with its full JSON copied into attributes besides.
- **Rough layout everywhere.** Counts run into titles ("Databases2"), the id type runs into names ("customersid:
  Guid"), the sidebar says "BOXS", the header shows "(Select Database)" on the database list, there are two "Create
  Index" buttons, an empty tab strip, and action buttons at the far edge from their rows. The id type is "UUIDv7" in
  one place and "Guid" in another. Truncated ids all read `01a16d9b…`, because UUIDv7 ids made together share a prefix.
- **Gaps and stale text.**
  - Indexes can be declared on one field only: no compound, no direction, no array path.
  - A grant cannot be revoked.
  - A database grant offers the `admin` role, which exists only on `*`.
  - The Operations page cites version 1's spec numbers and "postponed in v1".
  - The drawer links to a backups tab that does not exist.
  - htmx is loaded and never used: every click is a full page load.
  - No test covers the Explorer.

**Re-checked 2026-10-27** against the shop sample (spec 012): the pages still carry 86 inline event handlers, the CSP
still allows `'unsafe-inline'`, and spec 012 adds what its walkthrough found: the sidebar's "BOXS", ids truncated
from the end, an empty "Actual query", a footer of dashes, timestamps with no zone, and an auto-connect that swallows
its errors.

**Two parts, in order** (the maintainer, 2026-10-27):
- **Part 1, the current layout made to work:** R1, R2, R4–R11, in the pages as they are laid out today. Every button
  of the Documents view works (Schema, Indexes, Explain, the view switch, Copy JSON, Copy as cURL, the query panel,
  expand and collapse), safely; and the other pages lose their defects.
- **Part 2, the tree:** R3. Once each view works on its own, the tree only links to them.

The architecture stays as V22 decides it.

## Requirements

### R1 — Defects fixed first

- **R1.1** Every inline and external script on every Explorer page parses, and every event handler a page refers to
  is defined. Schema, Explain, the view switch, Copy as cURL and JSON expand/collapse work.
- **R1.2** No document value, field name, index name or other server-supplied text can run as script, whatever
  characters it holds. A document holding `'`, `"`, `</script>`, `<img onerror>` and `');alert(1);('` in values and
  field names renders as inert text everywhere it appears, and copying it copies those characters exactly.
- **R1.3** Saving an edited document sends `If-Match` with the revision the editor was opened with. A `409` is shown
  as a conflict (R5.6), never applied over.

### R2 — Security posture (V18, V22)

- **R2.1** No page contains an inline `<script>` with code or an inline event-handler attribute (`onclick`,
  `onchange`, …). All behaviour lives in files under `wwwroot/js/`.
- **R2.2** The Content Security Policy is `script-src 'self'`, with no `'unsafe-inline'` and no `'unsafe-eval'`.
  Styles may keep `'unsafe-inline'` only where R2.1 does not reach. The policy is asserted by test.
- **R2.3** Server-supplied text reaches a page only as HTML-encoded text content. It never appears inside a script,
  a URL scheme or an attribute that is interpreted as code.
- **R2.4** Every mutating request, including those htmx sends, carries the anti-forgery token, without `hx-on:`,
  `hx-vals` or `hx-headers` with the `js:` prefix (V22).
- **R2.5** The bearer token stays in the encrypted `HttpOnly`, `SameSite=Strict` session and is never written into a
  page, script, attribute or log.

### R3 — The shell: a tree and a working pane (Part 2)

- **R3.1** Every signed-in page has two regions: a **tree** on the left and a **working pane** on the right, under a
  header that names the server, the signed-in principal, and Sign out.
- **R3.2** The tree holds the server, then the databases the caller holds a grant on, then each database's stow_boxes,
  then under each stow_box three leaves: **Documents**, **Schema**, **Indexes**. Server-level entries (Principals,
  Operations) sit below the databases.
- **R3.3** A node's children load when it is first expanded, without reloading the page. Selecting a leaf replaces
  only the working pane and updates the address bar.
- **R3.4** Every working-pane view has its own URL. Opening that URL directly, reloading it, or going back and
  forward shows the same view with the tree expanded to it.
- **R3.5** With script disabled, every link still navigates and every form still submits, as full page loads.
- **R3.6** Each stow_box node shows its document id type in one spelling, the protocol's (`Guid`, `Long`, `String`).
- **R3.7** The tree filters by name as the user types, and has a Refresh action per node.
- **R3.8** **Tabs** (the maintainer, 2026-10-28). The working pane holds one or more tabs, one of them selected.
  Each tab is one stow_box (or one server-level view) and shows its own Documents, Schema and Indexes views. A tab
  keeps its own state while open: the query, the page, the chosen view, a half-filled index form.
  - Selecting a stow_box in the tree opens it **in the selected tab**, replacing what that tab showed; a stow_box
    already open in another tab is selected there instead.
  - The tree's context menu (right-click) offers **Open in new tab**: a new tab, selected. Ctrl+click does the same.
  - A tab's context menu offers **Duplicate** (a second tab on the same stow_box, numbered), **Close**, **Close
    others** and **Close all**. Middle-click closes a tab.
  - A tab is titled `database › box`. A tab holding an unsent edited query or an open editor shows a mark, and
    closing it asks first.
  - Each tab has its own URL (R3.4). The set of open tabs and the selected one are remembered per browser and
    restored on reload; the URL names the selected tab's view.

### R4 — Documents

- **R4.1** The Documents view lists documents as **cards**. Each card shows the full id (all 32 hex characters for a
  `Guid`) with a copy button, and the body as a collapsible JSON tree, expanded to depth 1 by default.
- **R4.2** Each card has actions, shown on hover and on keyboard focus: **Edit**, **Copy JSON**, **Clone** and
  **Delete**. Actions the protocol would refuse to the caller's role are **disabled, not hidden** (the maintainer's
  answer), with a tooltip naming the role needed. The Explorer reads the caller's grants from `_whoami` and the role
  each action needs from the protocol's role order (`reader` < `writer` < `owner` < `admin`); the server's refusal
  still decides, and is shown if it comes. The same holds on every page.
- **R4.3** The view's toolbar has **Insert Document**, **Refresh** and a page size (10, 25, 50 or 100; default 25).
- **R4.4** Paging is keyset (V23): **Next page** follows the continuation token, and **First page** returns to the
  start. No page number and no total are shown. Browser back returns to the previous page.
- **R4.5** Each document's body appears at most once in a page's HTML. One page of 25 sample orders (about
  23 KB of JSON) is under 250 KB of HTML, against 770 KB for 20 today.
- **R4.6** Copy JSON copies the document exactly as the server stored it (`…/raw`), not as the page rendered it.

### R5 — Query, explain and count

- **R5.0** **One query bar**, on the Documents view (the maintainer's answer). The separate Queries page is removed.
- **R5.1** A query bar above the cards offers exactly what the stow_box's `_queryable` publishes:
  - **fields:** `id` and the leading field of each ready index (V46);
  - **operators:** for the chosen field, exactly its `supportedOperators`, nothing hard-coded;
  - **value input:** typed by the field's declared type (number, boolean, timestamp, string, Guid), a list for `in`,
    and true/false for `exists`.
- **R5.2** Sort offers only orders an index serves (id, plus each index's leading field in its declared direction).
  Choosing an order no index serves for the current filter is not possible from the bar.
- **R5.3** The exact body that will be posted to `_query` is shown, in the protocol's grammar (no `from`). "Edit as
  JSON" lets the user change it; an edited body is sent as written and marked as edited.
- **R5.4** **Explain** posts the same body to `_explain` and shows the index, strategy, coverage and estimate in the
  working pane. **Count** posts it to `_count` and shows the count with its relation (`eq` or `gte`, V25).
- **R5.5** Every refusal shows the server's `code`, `message` and `remedy` as sent, and links to the Indexes view.
  When there is no server error body (transport failure, timeout), the view says that, with the status if any. It
  never writes a remedy of its own.
- **R5.6** Insert, Edit and Clone open one JSON editor. Saving shows the server's outcome. A `409` shows the current
  stored version beside the user's text and offers *reload into the editor* or *cancel*. An invalid body is refused
  before sending, naming the JSON error.
- **R5.7** A result's footer shows **only what the server sent** (the maintainer's answer): the rows returned, whether
  more follow, the count with its relation when asked, and, on a cluster, the node that answered (`Stow-Node`) and its
  lag (`Stow-Lag`). Nothing is shown as a dash for a value the server did not send. Server-side timing (`tookMicros`)
  is a later spec's.

### R6 — Schema

- **R6.1** The Schema view shows the stow_box's observed shape from `_shape`: each field path, its observed types, how
  often it is present, and how often it is `null`, with the sample size stated.
- **R6.2** Beside each field it marks whether the field is queryable (in `_queryable`) and through which index. The
  view says plainly that the shape is observed from a sample and is not enforced (V10).

### R7 — Indexes

- **R7.1** The Indexes view lists each index's definition from `…/indexes`:
  - name, state (with build progress while `Building`), direction, uniqueness and `ignoreCase`;
  - its fields in compound order, each with path, declared type and array flag;
  - the queries it serves, from `_queryable`.
- **R7.2** One **Create index** action per stow_box (no duplicates). Its form declares what the protocol's `POST
  …/indexes` accepts: one or more fields in order, each with path (including `[]` array paths) and type, one
  direction, unique and `ignoreCase`. A refused declaration shows the server's refusal (R5.5).
- **R7.3** Dropping an index asks for confirmation that names the queries the stow_box will no longer answer (V7).
  `_swap` is offered for an index that has a rebuilding replacement.

### R8 — Databases and stow_boxes

- **R8.1** The server node's pane lists databases, with internal ones marked. An admin can create and drop a database.
  A drop is confirmed by typing its name.
- **R8.2** A database's pane lists its stow_boxes with their id types. An owner can create a stow_box with a fixed id type and
  drop one, confirmed by typing its name. An admin can rename one.

### R9 — Principals and grants

- **R9.1** Admins see users with their grants, can create a user (the token is shown once, with a copy button, and
  never again), and can delete a user. The last server admin cannot be removed (the server refuses; the refusal is
  shown).
- **R9.2** A grant is given per database as `reader`, `writer` or `owner`. `admin` is offered only on `*`. Each grant
  can be revoked on its own.

### R10 — Operations

- **R10.1** The Operations pane shows `/v2/_capabilities`, the two health probes, and for an admin the `/stats`
  snapshot and the slow-operation ring from `/stats/slow`.
- **R10.2** It names no spec of version 1 and no feature as "planned". Physical backup is shown as the server
  reports it (`not_supported`, naming `_export`). The drawer has no link to a view that does not exist.

### R11 — Look and feel

- **R11.1** Light and dark themes, following the system by default, switchable and remembered.
- **R11.2** No text runs into adjacent text. Counts are badges, id types are labelled, and actions sit beside the
  item they act on. No label is misspelled. No empty containers (tab strips, panels) are shown.
- **R11.3** The layout works from 1280 px wide upward. Below that the tree collapses to a toggle.
- **R11.4** Every action is reachable by keyboard, with visible focus. Icon-only buttons have accessible names.

### R11a — Small defects found by spec 012

- **R11a.1** The sidebar says "Boxes". Ids are shown whole, or shortened from the front so the differing tail shows.
- **R11a.2** Timestamps state their zone (UTC).
- **R11a.3** The development auto-connect reports why it failed, on the Connect page, rather than leaving a pre-filled
  form.

### R12 — Verification

*Amended 2026-10-27: no automated Explorer tests for now (the maintainer). The checks below are made by a real run.*

- **R12.1** ~~A test project `tests/Stow.Explorer.Tests`~~ Not now. The existing `ExplorerIntegrationTests` keep passing.
- **R12.2** ~~Mutation checks~~ Not now.
- **R12.0** A browser run, headless and by hand, against the seeded shop: every page loads with no script error in the
  console; every button of R1.1 does what it says; a hostile document (R1.2) renders inert and copies exactly; a save
  over a concurrent change is refused (R1.3); the CSP header is `script-src 'self'` (R2.2).
- **R12.3** A real run: the seeded local server and the Explorer, every view and action exercised by hand in both
  themes. The walkthrough and its outcome are recorded in `tasks.md`.
- **R12.4** `engineering/explorer.md` describes the Explorer as built.

## Out of scope

- A VS Code extension or any client other than this web Explorer.
- Copying code from any other product. The tree-and-pane layout is a design idea; every line is written here.
- ~~Several stow_boxes open at once in tabs.~~ *In scope since 2026-10-28: R3.8.*
- Aggregates (`_aggregate`) in the Explorer.
- Import and export from the Explorer.
- Cluster views (they come with 003 and 004).
- Fixing the server defects found during the audit (see `tasks.md`, *Defects found, not fixed here*).

## Answered (maintainer, 2026-10-27)

1. **Two parts:** keep the layout and make it work first; the tree second.
2. **Role-aware actions:** disabled by role, from `_whoami` and the protocol's role order (open question 2, option a);
   `engineering/explorer.md` is amended.
3. **The separate Queries page:** folded into the Documents query bar, and removed.
4. **The footer:** only what the server sends.
5. **Tests:** no automated Explorer tests for now; verified by a real run (R12).

## Open questions (as drafted, answered above)

1. ~~**V22 says the console references `Stow.Abstractions` only.**~~ **Resolved 2026-10-24 by spec 008:** the
   Explorer references `Stow.Client` only and uses it idiomatically, as the first real application on the .NET
   client. V22 has an addendum saying so.
2. **Role-aware actions.** R4.2 disables actions the caller's role would be refused, which needs the protocol's role
   table in the Explorer. `engineering/explorer.md` forbids hard-coded role-to-action maps. Choose one: (a) derive it
   from `_whoami` plus the protocol's role order and amend `explorer.md`, or (b) show every action and display the
   server's `403`.
3. **The separate Queries page.** The design folds it into the Documents query bar (R5). Keep a separate page as
   well?
4. **New test packages.** R12.1 needs `Microsoft.AspNetCore.Mvc.Testing` to host the Explorer in-process, which is
   not on the approved package list. Approve it, or run the Explorer as a real process in tests?
