# 015 — `where` as text on the wire

> **Status:** implemented (2026-11-17) (second draft; the first, an Explorer-only notation with its own compiler, is recorded
> under *Rejected alternative*). **Decides from:** V7 (what a stow_box can answer is published), V23 (no filter
> mini-language in the query string), V25 (honesty on every answer), V32 (the surface answers fast and refuses what it
> cannot), V53 (correctness is the algebra's), V71 (one way, refined by use). **Proposes:** V79 (§ *Decision
> proposed*). **Depends on:** nothing. **Comes before:** 016 (the Explorer's query line, which is written on this).

## Introduction

The protocol's `where` is a JSON object in five predicate forms, composed with `all`/`any`, parsed at the HTTP
boundary by one parser (`QueryParser`) into one typed tree, which the planner and the algebra answer. That is right
for programs: in JavaScript the body is a literal, in .NET it is typed, in every language it is a map.

It is wrong for **people**. A developer at a terminal, a tester in a browser tool, an operator reading a log, a bug
report, a chat message: each has to write `{"where":{"all":[{"status":"paid"},{"any":[{"tier":"gold"},{"total":{"gte":1000}}]}]}}`
for what they mean, which is

```
status eq paid and (tier eq gold or total gte 1000)
```

The maintainer's idea (2026-11-01): **let `where` be that string**, parsed by the server into the same tree. Then every
client in every language has the text form with no parser of its own; every tool (the Explorer, a CLI, a shell) offers
it by passing the string through; and nothing below the boundary changes. The text uses the grammar's own words
(`eq`, `gte`, `in`, `exists`, `and`, `or`), so there is one vocabulary: someone who knows the JSON knows the text.

The protocol already normalises several spellings (five of `sort`, five predicate forms, `and`/`or` for `all`/`any`).
The text form is one more spelling of `where`, not a second grammar: it can say exactly what the JSON says, and
nothing more.

## Requirements

### R1 — `where` accepts a string

- **R1.1** In every body that takes `where` (`_query`, `_count`, `_explain`, `_aggregate`), `where` may be a **string**
  in the text form below, as well as the JSON object it is today. The parsed result is a tree of the same types
  (`Filter`: `AllOf`, `AnyOf`, `Predicate`, `RangePredicate`) that the JSON forms produce; the planner, executor and
  algebra see no difference and are not changed.
- **R1.2** The text form is **closed**: every text `where` has a JSON twin that parses to the identical tree, and a tree
  no JSON spelling can produce is not producible from text. Asserted by test (R6.1).
- **R1.3** The other top-level keys (`sort`, `take`, `after`, `select`, `ids`, `explain`, the aggregate keys) are
  unchanged and stay JSON. `ids` and `where` still exclude each other.
- **R1.4** `GET` with a filter in the query string stays refused (V23). The text form is a value of the body's `where`
  and nothing else. (A URL that is a query is a separate decision; § *Open questions*.)

### R2 — The text form

- **R2.1** A predicate is `field operator value`. The operators are the grammar's own names: `eq`, `gt`, `gte`, `lt`,
  `lte`, `prefix`, `contains`, `exists`, `in`. There is no symbol spelling (`=`, `>=`) and no alias (V71).
- **R2.2** `in` takes a bracketed list of one or more values: `status in [paid, shipped]`. `exists` takes `true` or
  `false`. `prefix` takes a string. `contains` takes one scalar.
- **R2.3** Predicates combine with `and` and `or` and group with parentheses. `and` compiles to `all`, `or` to `any`.
  **Mixing `and` and `or` at one level without parentheses is refused** with the remedy *add parentheses*; the text form
  has no precedence, as the JSON has none.
- **R2.4** Values are typed as JSON literals are, by their spelling and nothing else: a bare JSON numeral (`0`, `1000`,
  `-3.5`, `1.5e3`, RFC 8259 — no leading zeros on multi-digit integers) is a number, `true`/`false` a boolean, a
  double-quoted JSON string (`"paid now"`, supporting standard JSON escapes such as `\"`, `\\`, `\n`, `\t`, `\uXXXX`)
  a string, and a **bare word** — a run of characters with no whitespace and none of `( ) [ ] , "` (except an
  adjacent `[]` inside a field path such as `tags[]` or `order.items[].sku`) that is not a keyword and not a
  numeral — a string. Thus `status eq 42` is a number predicate, as `{"status": 42}` is, while leading-zero codes
  (`00123`) and UUIDv7 hex ids (`019...`) stay bare-word strings, and a string `"42"` is written quoted.
  Field types are not consulted at parse time, exactly as for JSON: ill-typing is refused later, by the same rule and
  the same code the JSON twin gets.
- **R2.5** Keywords (`and`, `or`, `in`, `exists`, `prefix`, `contains`, `eq`, `gt`, `gte`, `lt`, `lte`, `true`,
  `false`) match regardless of case. Field paths are as `_queryable` publishes them (`customer.email`, `tags[]`),
  case-sensitive.
- **R2.6** The protocol's caps apply unchanged: depth ≤ 8, ≤ 32 branches in a group, ≤ 64 predicates, with the same
  codes and words as the JSON forms.
- **R2.7** Two bounds on one field in one `and` group (`total gte 50 and total lt 500`) parse to one `RangePredicate`,
  the tree `{"total": {"gte": 50, "lt": 500}}` gives. A third bound, or two of one side, is refused as the JSON twin
  is.
- **R2.8** The recognised-but-unsupported operators (`not`, `ne`, `nin`, `regex`) are refused `422 shape_refused` with
  the same remedies as the JSON forms; an unknown word at operator position is refused `400 invalid_parameter` with
  *did you mean*.

### R3 — Refusals point at the text

- **R3.1** A refusal of a text `where` carries, in the error envelope (§ 3), two more keys: **`position`**, the
  0-based UTF-16 character offset into the `where` string where the offending token starts, and **`token`**, the
  offending token's text truncated to at most 80 characters. `field` is `where` as for the JSON forms. Both keys are
  absent on every other refusal.
- **R3.2** The codes are the JSON twin's: syntax (an unclosed quote, bracket or parenthesis; a missing value; mixed
  connectives) is `400 invalid_parameter`; shapes the grammar refuses are `422 shape_refused`; an unanswerable
  predicate is `422 index_required` with its remedy, as today.
- **R3.3** `message` names the token in words (*expected a value after `eq`; found `and`*). `remedy` says what would
  parse. Neither contains anything but the user's own text and the grammar's words (no internal names).

### R4 — The server says what it understood

- **R4.1** `_explain`'s response gains **`query`**: the parsed query written back as canonical JSON (`where` in the
  JSON forms — shorthand, operator object, `all`/`any` — plus `sort`, `take`, `select`, `ids` as parsed). It is the
  text's twin, and for a JSON request it is the request normalised. Tools show it so people learn the mapping; tests use
  it for R1.2.
- **R4.2** `_explain` still executes nothing and still holds no physical layout (§ 5.14). `query` is what was asked,
  canonically; the plan is how it would be answered.

### R5 — Published

- **R5.1** `_capabilities.query` gains `"whereText": true`. A client that wants to send text can check before it does.
- **R5.2** Protocol § 5.11 gains a subsection *The text form of `where`*: the grammar, the value rule (R2.4), the
  connective rule (R2.3), the fold (R2.7), the two envelope keys (R3.1), with the same examples as the JSON forms so
  each text has its twin beside it. § 3 lists `position` and `token`. § 4 shows `whereText`. § 5.14 shows `query`.
- **R5.3** The `curl` quickstart (§ 6) gains one text query beside the JSON one.

### R6 — Proven

- **R6.1** **Twins.** For every form of R2 and every example in the protocol, `QueryParser.Parse(text)` equals
  `QueryParser.Parse(jsonTwin)` by record equality on `Query`. The existing `QueryParserEquivalenceTests` are the model.
- **R6.2** Every refusal of R3 is asserted with its code, status, `position` and `token`.
- **R6.3** An integration test runs the same query as text and as JSON against a seeded stow_box and gets identical
  pages, in order, and identical `_count` and `_explain` answers (with `query` equal).
- **R6.4** The shape conformance tests pin the envelope's new keys as optional and absent on a JSON refusal; the
  `_explain` shape with `query`; `whereText` in `_capabilities`.
- **R6.5** No error body contains anything but the user's text: the hostile-input tests send a text `where` with
  quotes, braces, `</script>` and a 10 000-character line and get a refusal that echoes at most the token.

## Out of scope

- A text spelling for `sort`, `take`, `select` or the aggregate keys. They are one key each already.
- `GET …/_query?where=…` or a filter in any URL. V23 refuses it; changing that is a decision of its own, not a side
  effect of this spec (§ *Open questions* 3).
- A `WhereText(...)` overload on the .NET client's typed query. The string passes through today's raw body paths; a
  typed overload is for the client series (V73) to want. However, `Stow.Client`'s response/error DTOs
  (`StowErrorDetails.Position`/`Token`, `QueryExplainResult.Query`, `CapabilitiesInfo.Query.WhereText`) gain the
  additive optional properties for the new wire fields so `.NET` callers and `Stow.Explorer` (spec 016) receive them.
- Completions, carets, partial parsing: those are a tool's concern. 016 builds them for the Explorer on `_queryable`
  and `_explain`.
- Any change to the algebra, the planner, the executor or storage. The text form ends at the parser.

## Open questions (answered 2026-11-17)

1. **Bare words** (R2.4): *Answered: keep* (with RFC 8259 JSON number spelling so leading-zero codes and UUIDv7s stay
   strings, and full JSON escapes inside quoted strings). `status eq paid` is the point of the form; quotes cover
   spaces, reserved characters, keywords and numerals-as-strings.
2. **`and`/`or` without parentheses** (R2.3): *Answered: refuse* mixed connectives at the same level (*add
   parentheses*). The JSON has no precedence either.
3. **A query that is a URL.** *Answered: out of scope for 015.* V23 stands; `GET ?where=` is a separate decision if
   ever wanted.
4. **`query` on `_explain` always** (R4.1): *Answered: always*, for both text and JSON requests, giving one consistent
   response shape and a normalised echo.

## Rejected alternative

**A notation compiled in the Explorer (the first draft, 2026-11-01).** The Explorer would have parsed
`status = paid and (tier = gold or total >= 1000)` itself and posted the JSON. Rejected by the maintainer because it
helps one tool in one language: a CLI, a JavaScript or Java client or a shell would need a parser each, and they would
drift. The server already has the one parser that decides what a query means; the text form belongs beside it. The
first draft's objection — that a text `where` is a second grammar — did not hold: the grammar already normalises
several spellings into one tree, and the text form is one more, closed by R1.2.

## Decision proposed

**V79 — `where` has a text spelling; the server parses it.** A `where` may be written as text in the grammar's own
words (`status eq paid and (tier eq gold or total gte 1000)`). It is one more spelling of the one grammar: the boundary
parser turns it into the same tree the JSON forms give, every text has a JSON twin, and nothing below the parser knows
which arrived. No client, SDK or tool parses the text; the server does, and refuses with the position. The URL carries
no filter (V23 stands).
