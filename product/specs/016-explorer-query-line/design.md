# 016 — Design

> Requirements: [`requirements.md`](requirements.md). All changes are in `src/Stow.Explorer`. Built on 007-0: Razor
> renders everything, Vaxel patches regions, one island handles what HTML cannot. Nothing is parsed here; 015's server
> parses.

## 1. The shape

```
 ┌ Documents pane ─────────────────────────────────────────────────────────────────────────┐
 │ Where  [ status eq paid and total █                        ] ?    Sort Take Count ▶ Run │
 │        ┌ #line-completions ────────────────────────────┐                                │
 │        │ total · number · by_total                     │                                │
 │        │  eq        equals                             │                                │
 │        │  gte       at least                           │                                │
 │        │  …                                            │                                │
 │        └───────────────────────────────────────────────┘                                │
 │        #line-status: ✗ invalid_parameter at 24: expected a value after `eq`; found end  │
 │ POST …/_query  { "where": "status eq paid and total gte 100", "take": 25 }   [Edit as JSON] │
 │   understood as  { "where": { "all": [ {"status":"paid"}, {"total":{"gte":100}} ] }, … }    │
 └─────────────────────────────────────────────────────────────────────────────────────────┘

   keystroke ──120 ms──► GET /documents?handler=Complete  (line, caret)  ──► _queryable ──► patch #line-completions
   keystroke ──250 ms──► GET /documents?handler=Check     (line)         ──► _explain   ──► patch #line-status, #wire-path, lineBad
   ▶ Run     ──────────► GET /documents?where=…                         ──► _query     ──► the pane
```

Three pieces:

| Piece | Where | Does |
|---|---|---|
| `LineContext` | `src/Stow.Explorer/Query/LineContext.cs` | pure: `(line, caret, QueryableDocumentDto) → Completions`. A token scan, not a parser. |
| two handlers | `DocumentsModel.OnGetCompleteAsync`, `OnGetCheckAsync` | render the listbox from `LineContext`; post `_explain` and render status, wire path and the `lineBad` signal |
| `query-line` island | `wwwroot/js/islands.js` | caret into a signal, keys over the listbox, insertion at the caret, Enter to run. ~80 lines |

## 2. `LineContext`

```csharp
public static class LineContext
{
    public static IReadOnlyList<Completion> Complete(string line, int caret, QueryableDocumentDto queryable, string idType);
    public static string Describe(QueryableDocumentDto queryable);   // the `?` card's field table
}
public sealed record Completion(string Insert, int ReplaceFrom, string Label, string? Gloss, CompletionKind Kind);
public enum CompletionKind { Field, Operator, ValueHint, Keyword, Bracket }
```

`Complete` tokenises the line up to the caret with 015's token rule (words, quoted strings, `( ) [ ] ,`), takes the
last two or three tokens and classifies:

| Tokens before the caret end with | Offers |
|---|---|
| nothing · `and` · `or` · `(` | each field in `queryable.Fields`: `Insert = name`, `Label = "name · type"`, `Gloss = serving index` |
| a word that is a field | its `Operators`, each `Insert = op`, `Gloss` from one static table keyed by wire operator (`gte → at least`, `prefix → starts with`, `contains → has element`, `exists → has a value`, `in → one of`) |
| a field, then `in` | `[` |
| a field, then `exists` | `true`, `false` |
| a field, then a comparison operator | one hint by `Type` (not insertable): *a number* / *true or false* / `2026-01-01T00:00:00Z` / *32 hex digits* / *text; quote it if it has spaces or is a number* |
| a field, operator, value (or `]`) | `and`, `or`, and `)` when more `(` than `)` are open |
| inside a JSON line, after `{` or `,` | fields as `"name": `; after `"name":` the field's operators as `{ "op": ` |
| a partial word at the caret | the same list filtered by prefix (case-insensitive); `ReplaceFrom` is the word's start |

Anything it cannot classify offers nothing. It never says a line is wrong; that is `Check`'s.

The gloss table and the type hints are the only literals, in one file, keyed by the wire's names; a field, an operator
list or a type never appears in a view or a script (R3.1).

## 3. The pane and the requests

### 3.1 Markup (`_DocumentsPane.cshtml`)

```html
<span class="QueryRow-key">Where</span>
<div class="QueryLine" data-island="query-line" vx-preserve>
  <input type="text" name="where" value="@m.Where" class="form-control input-sm mono QueryLine-input"
         role="combobox" aria-expanded="@m.HasCompletions" aria-controls="line-completions" aria-autocomplete="list"
         autocomplete="off" spellcheck="false" placeholder="status eq paid and total gte 100"
         vx-get="@Addresses.Documents(m.Db, m.Box, handler: "Complete")" vx-target="#line-completions"
         vx-on="input | debounce 120 | distinct"
         vx-get:check="@Addresses.Documents(m.Db, m.Box, handler: "Check")" vx-target:check="#line-status"
         vx-on:check="input | debounce 250 | distinct" />
  <button type="button" class="btn-icon" vx-on="click | showPopover #line-help" aria-label="Notation">?</button>
  <div id="line-completions" role="listbox"><partial name="_LineCompletions" model="m.Completions" /></div>
  <div id="line-status"><partial name="_LineStatus" model="m.LineCheck" /></div>
</div>
…
<button type="submit" id="query-run" class="btn btn-sm btn-primary" vx-attr:disabled="querying || lineBad">▶ Run</button>
```

Two debounced requests from one input: if Vaxel's tag helpers cannot express two named `vx-get`s on one element, the
`Check` request moves to a hidden `vx-on="input | debounce 250"` element that reads the input through a signal
(`vx-bind="where"`). This is the one thing to confirm against Vaxel 2.0.0-rc5 first (task C0); if neither works it is a
*Found in Vaxel* entry (007-0 R8.3) and `Check` runs on blur and on Run until it does.

`caret` and `lineBad` are declared in `ShellSignals`. The island writes `caret` through the agent's public store on
`input`, `click` and `keyup`; the `Complete` request carries it in the signal bag. `lineBad` is set by the `Check`
patch (`Patch.Signal("lineBad", …)`), so the Run button needs no region of its own.

### 3.2 `OnGetCompleteAsync(db, box, where, [FromSignals] ui)`

Reads `_queryable` (never cached: explorer.md invariant 3), calls `LineContext.Complete(where, ui.Caret, …)`, returns
`Patch.Ok().Replace("#line-completions", _LineCompletions)`. Each option is
`<li role="option" id="opt-N" data-insert="…" data-replace-from="N">label <span class="muted">gloss</span></li>`.

### 3.3 `OnGetCheckAsync(db, box, where, sort, take)`

Builds the body as Run would (`where` as written, text or JSON object; `sort`; `take`), posts it to `_explain`, and:

- on success: `Patch.Ok().Replace("#line-status", empty).Replace("#wire-path", _WirePath with the request and the
  server's canonical query).Signal("lineBad", false)`;
- on a refusal: `.Replace("#line-status", _LineStatus(code, message, remedy, position, token, link))
  .Replace("#wire-path", request only).Signal("lineBad", true)`. The Indexes link is added for `index_required` and
  for a `position` whose token is not in `_queryable.Fields` (R2.2).
- an empty line: status empty, `lineBad` false, wire path `GET …/documents`.
- a line beginning with `{` that is not JSON: status *not JSON: <the parser's message>*, `lineBad` true, no request to
  StowDB (R1.4).

Nothing is executed: `_explain` plans only (protocol § 5.14).

### 3.4 `OnGetAsync` (Run, reload, share)

`RunAsync` loses the three-select branch and `TypedValue`. The body is `{ where: Where (text, or the JSON object),
sort, take, after }`. The server's refusal renders as today (007 R5.5), now with `position` and `token` in the notice
when present. `Address()` carries `where` in place of `field`, `op`, `value`; an incoming address with those three is
rewritten to `where = "{field} {op} {value}"` (quoting the value when it has spaces or is numeric on a string field)
and redirected once. `RawEdited` keeps precedence (007 R5.3) and its textarea is seeded from the canonical `query` of
the last `Check` (R4.3), or from the request body when none.

### 3.5 The island

```js
islands['query-line'] = function (el) { /* ~80 lines */ };
```

- on `input`, `click`, `keyup`: write `caret = input.selectionStart` to the store;
- `ArrowDown`/`ArrowUp`: move `aria-activedescendant` over `#line-completions [role=option]`;
- `Enter`/`Tab` with an active option: splice `data-insert` into the value from `data-replace-from` to the caret, set
  the caret after it, dispatch `input` (the next completions arrive); `Enter` with none: submit the form; `Escape`:
  clear the active option and empty the listbox;
- a click on an option does the same insertion.

No HTML is built; the options are the server's. `vx-preserve` keeps the input's text, focus and caret across a pane
morph (007-0 design § 2 step 4).

### 3.6 The `?` card

A `popover` (`#line-help`) rendered in the pane: six static lines with an example each —

```
field eq value              status eq paid              {"status":"paid"}
field in [a, b]             status in [paid, shipped]
field exists true|false     email exists false
and · or · ( )              status eq paid and (tier eq gold or total gte 1000)
quote text with spaces, or a number meant as text:   note eq "late payment"   sku eq "1001"
operators: eq gt gte lt lte prefix contains exists in
```

— and `LineContext.Describe(queryable)`: this stow_box's fields, types, operators and serving index.

## 4. Flows

**Typing `status eq pa`.** input → island writes `caret=12` → 120 ms → `Complete` → the value hint for a string →
listbox shows *text; quote it if it has spaces or is a number* → 250 ms → `Check` posts
`{ "where": "status eq pa", "take": 25 }` to `_explain` → accepted → wire path shows the request and
`understood as { "where": { "status": "pa" }, "take": 25 }`; `lineBad` false.

**`status eq paid and total gte`** (caret at end) → `Complete`: the number hint → `Check`: the server refuses
`400 invalid_parameter`, `position: 24`, `token: ""` (end of input), *expected a value after `gte`* → status shows it;
Run disabled → the user types `100` → `Check` accepts → Run enabled.

**`sku eq 1001`** → `Check`: `422 index_required`, remedy *Create an index on 'sku'* → status with the Indexes link →
the user declares one in another tab → next keystroke: `Complete` offers `sku`; `Check` accepts.

**Run.** Enter → `GET /documents?db=shop&box=orders&where=status%20eq%20paid…` → `OnGetAsync` → `POST _query` with
the text → pane, tab title, URL pushed. Reload gives the same. The address is readable: the query is in it, in words.

**A JSON line.** `{"status":"paid","total":{"gte":1000}}` → sent as an object; `Complete` offers fields after `,`;
`Check` shows the canonical twin, which here equals the input.

## 5. Error handling

| Case | Caught by | Shown |
|---|---|---|
| Text the server refuses | `Check` (before Run) and `RunAsync` (on Run) | the server's `code`, `message`, `remedy`, `position`, `token`; Run disabled after `Check` |
| A JSON line that is not JSON | `Check`, `RunAsync` | *not JSON:* the parser's message; nothing sent |
| `_queryable` refused (role, outage) | `Complete` | empty list; the refusal as a notice once, not per keystroke |
| `_explain` unreachable | `Check` | status *could not check: <status>*; `lineBad` false (the server decides on Run) |
| `Complete`/`Check` request fails in transit | the agent | the last patch stands; Run still works |

## 6. Hand checks (R5.4)

Recorded in `tasks.md` C5. No browser tests. `LineContextTests` only if open question 2 is yes.

## 7. Documents changed

- `engineering/explorer.md`: a section *The query line* (the three pieces, the two debounced requests, "the Explorer
  parses nothing"), and the invariants list gains *a query is text or JSON as the user wrote it; the server parses*.
- `product/specs/007-explorer-redesign/requirements.md`: R5.1 and R5.3 gain *superseded by 016*.

## 8. What this design deliberately does not do

- **No grammar in the Explorer.** `LineContext` recognises words and brackets to pick a completion case; it cannot say
  a line is valid or invalid, and never tries.
- **No cache of `_queryable` or of a check result.** Each request reads afresh; a declared index shows on the next
  keystroke.
- **No disabling of Run on the Explorer's own judgement** (R2.3).
- **No editor component**, no colouring, no relaxed JSON.
- **No change to Sort, Take, Count, paging, views, the editor, Explain's plan line or Count.**

## 9. Risks

| Risk | Answer |
|---|---|
| Two debounced requests per pause (to the Explorer; one of them on to StowDB) | `Complete` costs one `_queryable` GET; `Check` one `_explain` POST, both small and local in the common case. If it shows, the `Check` debounce is a number in one attribute, or `Check` moves to blur and Run (open question 1). |
| Vaxel cannot express two named requests on one element | task C0 confirms first; the fallback in § 3.1; a *Found in Vaxel* entry if needed. |
| A half-typed line is "refused" on every pause and the status flickers | `Check` runs at 250 ms after the last keystroke, and `_LineStatus` is morphed in place, not replaced; a refusal whose `position` is the end of the line while the input has focus is rendered muted (the user is still typing), but `lineBad` is still set. |
| The island grows past 100 lines | the listbox is the server's and insertion is a string splice; `menu-keys` already handles arrows in a list and may be reused for the listbox. |
