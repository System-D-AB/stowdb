# 016 — The Explorer's query line

> **Status:** drafted 2026-11-01. **Decides from:** V7 (`_queryable` is the capability), V22 (the Explorer is a client
> of the public API), V25 (honesty), V79 (proposed by 015: `where` has a text spelling the server parses). **Depends
> on:** 015 (the text form), 007-0 (the base the Documents pane is built on), 007 (R5, which this spec amends).
> **Changes no wire.**

## Introduction

The Documents pane's query bar (007 R5.1) is one predicate behind three selects: a field, an operator, a value. It
offers only what `_queryable` publishes, which is right, but it cannot say `status eq paid and total gte 100`, and the
only way to anything more is *Edit as JSON* inside the wire-path panel.

With 015 the server reads a text `where`. The Explorer's part is therefore small: **one text box** that sends the
text as written, **completions** computed from `_queryable` so a user is offered only what the stow_box can answer,
the **server's refusal pointed at the character** before anything runs, and the **canonical body** shown as the user
types so the mapping between the text and the JSON is always in view. The Explorer parses nothing; it classifies where
the caret is, and asks the server.

## Requirements

### R1 — One box, the line

- **R1.1** The Documents pane's *Where* is one text input, the **query line**, holding a text `where` (015 R2) or a
  JSON `where` object. The field, operator and value selects are removed. Sort, Take and Count stay as they are (007
  R5.2 decides Sort).
- **R1.2** The line is part of the pane's address (`?where=…`), so a query is shareable, reloadable and a tab's own
  state (007-0 R1.7). The `field`, `op` and `value` parameters are removed; an old address with them is answered by
  the equivalent line, once, by redirect.
- **R1.3** An empty line lists the stow_box (`GET …/documents`), as the empty bar does today.
- **R1.4** Run posts `{ "where": <the line as written>, "sort": …, "take": …, "after": … }`. The Explorer never
  rewrites the text. A line beginning with `{` is sent as a JSON object (parsed strictly in the Explorer only to know
  it is JSON; refused before sending if it is not, naming the JSON error).

### R2 — Checked by the server as the user types

- **R2.1** After a pause in typing, the pane posts the line to `_explain` (which executes nothing) and shows the
  outcome under the box:
  - on success: the server's canonical `query` (015 R4.1) in the wire path, and the plan line as today;
  - on a refusal: the server's `code`, `message` and `remedy` as sent (007 R5.5), and when `position` is present, the
    offending token quoted and its position, with Run **disabled** until the line changes.
- **R2.2** A refusal that names a field no index serves (`index_required`, or `_queryable` not listing the field)
  links to the Indexes pane, as 007 R5.5 does.
- **R2.3** Run is never disabled for a reason of the Explorer's own. The only thing that disables it is a refusal the
  server just gave for this exact line (and a line that is not JSON when it begins with `{`, R1.4).
- **R2.4** A line that `_explain` accepted is the line Run sends, unchanged. What the wire path shows after the check
  is the canonical body the server will answer, byte for byte.

### R3 — Completions from `_queryable`

- **R3.1** As the user types, a list under the box offers what can come next at the caret, computed from the line, the
  caret and this stow_box's `_queryable` and nothing hard-coded:
  - at the start, after `and`, `or` or `(`: the queryable fields, each with its type and the index that serves it;
  - after a field: exactly that field's `supportedOperators`, each with a one-word gloss (`gte · at least`);
  - after an operator: a hint for the value by the field's type (*a number*, *true or false*,
    `2026-01-01T00:00:00Z`, *32 hex digits*, *text; quote it if it has spaces or is a number*), and for `in` the
    opening bracket;
  - after `exists`: `true`, `false`;
  - after a complete predicate: `and`, `or`, and `)` while a group is open.
- **R3.2** The classifier that decides which case applies is a scan of the tokens before the caret, not a parser: it
  knows the grammar's words and brackets and nothing of validity. Validity is the server's (R2).
- **R3.3** Arrow keys move in the list, Enter or Tab inserts the choice at the caret, Escape closes it; Enter with no
  list open runs the query. The list is a WAI-ARIA combobox (`role="combobox"`, `aria-expanded`,
  `aria-activedescendant`).
- **R3.4** A stow_box with no index beyond `id` offers `id` and its operators only. Declaring an index in another tab
  changes the completions on the next keystroke: `_queryable` is read on every completion request, never cached.
- **R3.5** Inside a JSON line (one beginning with `{`): after `{` or `,` the fields are offered; after a field's colon
  the operator keys the field supports, in the wire's spelling.

### R4 — The notation, where the user can see it

- **R4.1** A `?` beside the box opens one card: the text form's rules in six lines with an example each (predicate,
  `in`, `exists`, `and`/`or` with parentheses, quoting, the JSON twin of one example), and **this stow_box's** fields
  with their types, operators and serving index, computed from `_queryable`.
- **R4.2** The wire path (007-0 design § 5a) shows the request as sent (`where` as text) **and**, once `_explain` has
  answered, the canonical `query` the server understood, so the text and its JSON twin are side by side.
- **R4.3** *Edit as JSON* (007 R5.3) stays and now starts from the canonical `query`: the user can switch from the
  text to the JSON twin, edit it and send as written. An edited body is marked as such; the line is not changed by it.

### R5 — What is kept, and what is checked

- **R5.1** Everything else on the pane is unchanged: the three views, paging, Insert, Edit, Clone, Count, the footer,
  the role gates.
- **R5.2** The security invariants of 007-0 hold: no inline script, no `innerHTML`, no expression evaluated on the
  client, the CSP unchanged. Every list, hint, refusal and body is rendered by the server.
- **R5.3** Script added is one island within 007-0 R9.4's budget (one island under 100 lines; own script under 400
  lines in all).
- **R5.4** No automated Explorer tests (the maintainer's standing answer). The completion classifier, a pure function
  `(line, caret, queryable) → case`, may be unit-tested if the maintainer wants it (open question 2). The pane is
  checked by hand against the seeded shop and recorded in `tasks.md`.

## Out of scope

- Any parsing of the text form in the Explorer. 015 gives the server that; the Explorer asks it.
- Relaxed JSON (unquoted keys, single quotes). The text form is the friendly spelling now; a JSON line is strict JSON.
- A query history or saved queries per stow_box. Worth a spec of its own.
- Sort written in the line. The select shows the only orders an index serves.
- Syntax colouring inside the box. A plain `<input>` cannot underline a token; the refusal quotes the token and its
  position beneath the box instead.
- Aggregates, `select`, `ids` from the line.

## Open questions

1. **Check on every pause** (R2.1): one `_explain` per pause in typing (debounced ~250 ms) is one small request to
   StowDB per pause. The Explorer already does one request per pause for the tree filter and the palette, to itself.
   *Recommended: yes*, and a longer debounce than the completions (which cost only `_queryable`), so a half-typed line
   is not refused on every keystroke. Alternatively, check only on Run and on an explicit *Check* button.
2. **Unit tests for the classifier** (R5.4): a pure function, no browser. *Recommended: write them.*
3. **Completions server-rendered** (design § 3): the Explorer's own server renders the list from `_queryable` and the
   caret, patched by Vaxel; the island only moves the caret and inserts text. *Recommended*, as the base's "the server
   renders everything" says.

## Rejected alternative

The first draft of 015 built the notation and its compiler in the Explorer; see 015 § *Rejected alternative*. With the
server parsing text, the Explorer's part shrinks to this spec.

## Addendum 2026-11-28 — the minimal slice is chosen

The maintainer chose to build **only the minimal slice** of this spec now: task C1, plus the server's `position` and
`token` shown in the refusal notice. Everything else here stays drafted and unbuilt until it is asked for.

**In the slice:** R1.1 (one text input replaces the field, operator and value selects; Sort, Take and Count stay),
R1.2 (the line is the address's `where`; an old `field`/`op`/`value` address is redirected once), R1.3 (an empty line
lists the stow_box), R1.4 (Run sends the line as written; a line beginning with `{` is sent as a JSON object, and is
refused before sending if it is not JSON), R4.3 in part (*Edit as JSON* keeps working as 007 R5.3 has it), R5.1, R5.2.
The refusal notice also shows the `position` and `token` the server sends (015 R3.1), so a user sees where the text
went wrong.

**Deferred, not dropped:** R2 (the live check), R3 (completions), R4.1 (the `?` card), R4.2 (the canonical `query`
beside the request), R5.3 (the island), and tasks B1, B2, C0, C2 to C6. The hint under the box names the operators
and links to the Indexes pane in their place.
