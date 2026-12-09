# 015 — Design

> Requirements: [`requirements.md`](requirements.md). Changes are in `src/Stow.Engine/Query/QueryAst.cs`,
> `src/Stow.Server/Protocol` (the parser, writer, error envelope, explain), `src/Stow.Server/Hosting/CapabilitiesEndpoint.cs`,
> additive wire DTO properties in `src/Stow.Client`, `engineering/STOW-PROTOCOL.md`, `product/decisions.md`,
> `engineering/algebra.md`, and the server's tests. Nothing in the algebra, planner, executor, storage, or typed client
> query builder changes.

## 1. Where it plugs in

```
POST …/_query  { "where": "status eq paid and (tier eq gold or total gte 1000)", "take": 25 }
                               │
                QueryParser.Parse(JsonElement)                       (unchanged entry point)
                               │  "where" is a String  ─────►  WhereText.Parse(text, "where", ref leafCount)
                               │  "where" is an Object ─────►  ParseFilterObject(…)                  (today)
                               ▼
                 Filter: AllOf / AnyOf / Predicate / RangePredicate   (one tree, either way)
                               ▼
                 Query record  ──►  planner  ──►  executor  ──►  algebra (V53)      (untouched)
```

One new file, `src/Stow.Server/Protocol/WhereText.cs`, called from one new branch in `QueryParser.Parse` at the
`where` step (today's lines 281–294): `JsonValueKind.String` goes to `WhereText.Parse`; `Object` goes where it goes
today; anything else is refused as today, with the remedy now naming both spellings.

`AggregateParser` and the `_count` and `_explain` paths call `QueryParser.Parse`, so they take text with no change.

## 2. `WhereText`

```csharp
namespace Stow.Server.Protocol;

/// The text spelling of `where` (spec 015). Pure, synchronous; produces the same Filter tree ParseFilterObject does.
internal static class WhereText
{
    public static Filter Parse(string text, string path, ref int leafCount);
}
```

### 2.1 Tokens

| Token | Spelling |
|---|---|
| `LParen` `RParen` `LBracket` `RBracket` `Comma` | `( ) [ ] ,` |
| `Quoted` | `"…"` supporting RFC 8259 JSON string escapes (`\"`, `\\`, `\/`, `\b`, `\f`, `\n`, `\r`, `\t`, `\uXXXX`); an unterminated quote or invalid escape refuses at its opening `"` position |
| `Numeral` | strict RFC 8259 JSON number syntax (`-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?`), as a whole word (leading-zero words such as `00123` or `019…` UUIDv7s stay `Word`) |
| `Word` | a run of characters with no whitespace and none of `( ) [ ] , "`, allowing an adjacent `[]` inside a word when immediately preceded by word characters (so `tags[]` and `order.items[].sku` lex as single `Word`s while `in [a, b]` keeps brackets distinct) |
| `End` | |

Each token carries `Start` and `Length`. A `Word` is classified by the parser from its position: a keyword
(case-insensitive, the list of R2.5), a field path, or a bare-word string value. `true`/`false` are keywords and become
`BoolValue` at value position.

### 2.2 Grammar

```
where     := expr End
expr      := term ( 'and' term )*  |  term ( 'or' term )*         -- one connective per level (R2.3)
term      := '(' expr ')'  |  predicate
predicate := field op value
           | field 'in' '[' value ( ',' value )* ']'
           | field 'exists' ( 'true' | 'false' )
op        := 'eq' | 'gt' | 'gte' | 'lt' | 'lte' | 'prefix' | 'contains'
value     := Numeral | 'true' | 'false' | Quoted | Word
```

Recursive descent, one method per rule. An empty or whitespace-only `where` string refuses `400 invalid_parameter`
at `position: 0, token: ""` (remedy: omit `where` to match all documents, or provide a predicate). `expr` reads the
first connective and then requires every following connective at that level to be the same one; a different one refuses
at its position: *`and` and `or` cannot be mixed at one level; add parentheses*. A group of one term is the term (no
`AllOf` of one). Depth tracking increments on every `(` recursion and before building a multi-term `AllOf`/`AnyOf`
group (`depth > MaxDepth` refuses immediately with `shape_refused`), matching `ParseFilterObject`'s depth cap (`8`) and
bounding stack depth against inputs such as `((((…))))`.

### 2.3 Building the tree

- `field eq v` → `Predicate(path, Eq, v)`; likewise `prefix`, `contains`; `gt`/`gte`/`lt`/`lte` → single-sided
  `RangePredicate(path, lower, null)` or `RangePredicate(path, null, upper)`, matching `ParseFieldPredicate` for a
  single-bound operator object.
- `field in [...]` → `Predicate(path, In, ListValue)` with homogeneous scalar validation matching
  `ValidateAndConvertValue`; `field exists b` → `Predicate(path, Exists, BoolValue)` accepting only unquoted boolean
  `true`/`false`; `prefix` requires a non-empty string; `gt`/`gte`/`lt`/`lte` reject booleans.
- `and` group → `AllOf(children)`; `or` group → `AnyOf(children)`, after the fold.
- **Fold (R2.7):** within one `and` group, single-sided `RangePredicate`s on the same path with one lower (`gt`/`gte`)
  and one upper (`lt`/`lte`) bound merge into one `RangePredicate(path, Lower, Upper)` at the first bound's position —
  the same record `ParseFieldPredicate` builds for `{"total": {"gte": 50, "lt": 500}}` — and count as **1 leaf** in
  `leafCount` (not 2). Non-range predicates on the same path (`tags[] contains a and tags[] contains b`) stay separate.
  If folding reduces an `and` group to one remaining child, that child is unwrapped directly instead of wrapping in
  `AllOf([child])`. Two bounds of one side, or a third, refuse with the message and code `ParseFieldPredicate` uses for
  the same object (so the twin refuses identically).
- Values: `Numeral` → `NumberValue(decimal)` through strict decimal conversion; `Quoted` and `Word` → `StringValue`;
  keywords `true`/`false` → `BoolValue`. `eq null` has no spelling (there is no `null` keyword); a user who writes
  `status eq null` gets a bare-word string `"null"` — the `?` card in 016 and the protocol text say *use `exists false`*.
- Caps: `WhereText` shares `MaxDepth` (8), `MaxFanout` (32), `MaxLeaves` (64) and the `leafCount` reference with
  `QueryParser`, and throws the same `QueryParseException`s with the same words, at the token where the cap is crossed.
- Unsupported and unknown operators: the same two code paths `ParseOperatorName` and `CheckUnsupportedOperator` use
  (`shape_refused` with the documented remedies for `not`, `ne`, `nin`, `regex` and `$`-prefixed words;
  `invalid_parameter` with Levenshtein *did you mean* after lowercasing valid operator keywords). `CheckUnsupportedOperator`
  and `IncrementLeaves` carry optional token position and token text when invoked from `WhereText`.

**Equality with the JSON twin is by construction:** `WhereText` enforces the same operator, value, fold, and cap rules as
the JSON path and builds only the four `Filter` records. R6.1 proves it over the examples; the design makes a divergence
hard to write.

### 2.4 Positions on refusals

`QueryParseException` (`src/Stow.Engine/Query/QueryAst.cs`) gains two optional properties, `Position` (`int?`) and
`Token` (`string?`), set only by `WhereText`. Any token string stored in `Token` or interpolated into `Message` is
truncated to at most 80 characters so hostile multi-kilobyte tokens never echo in full. The server's error mapping
(`StowErrorMiddleware.cs` → `StowError`) copies them to two new optional envelope members, `position` and `token`,
serialised only when present (nulls are omitted). `field` stays `"where"` (and `Stow.Client`'s `StowErrorDetails` gains
optional `Position` and `Token` properties to read them).

## 3. `_explain` gains `query`

`QueryEndpoints`' explain handler already holds the parsed `Query` and the raw `after` token string from the request.
A new `QueryWriter.ToCanonicalJson(Query query, string? rawAfter = null)` in `Stow.Server/Protocol` writes it back:

| Tree | Canonical JSON |
|---|---|
| `Predicate(p, Eq, v)` | `{ "p": v }` (or long form if `p` collides with a reserved grammar key) |
| `Predicate(p, op, v)` | `{ "p": { "op": v } }` (or long form if `p` collides) |
| `RangePredicate(p, lo, hi)` | `{ "p": { "gte"\|"gt": lo, "lte"\|"lt": hi } }` omitting whichever bound is null (or long form if `p` collides) |
| `AllOf` / `AnyOf` | `{ "all": [ … ] }` / `{ "any": [ … ] }` |
| `sort` | `{ "field": "asc"\|"desc" }` (or long form if the sort field is named `"field"`) |
| `take`, `select`, `ids`, `after`, `explain` | as parsed (`take` included; `after` written from `rawAfter ?? query.After`; `explain: true` when set) |

Reserved filter keys for `ToCanonicalJson` fallback are `"field"`, `"operator"`, `"all"`, `"any"`, `"and"`, `"or"`,
`"ALL"`, `"ANY"`, `"AND"`, `"OR"`, case-insensitive `"not"`, `"ne"`, `"nin"`, `"regex"`, and any `"$"`-prefixed key.

Exactly the shorthand, operator-object and composition forms of § 5.11 (with long-form fallback on reserved key names);
never `and`/`or`. The explain response becomes `{ "query": {…}, "index": …, "strategy": …, "covered": …, "plan": …, "keyRange": … }`
(with `QueryExplainResult.Query` and `CapabilitiesInfo.Query` added in `Stow.Client`). `QueryWriter` is the inverse of the
parser over canonical JSON, which gives R6.1 a second check for free: `Parse(ToCanonicalJson(Parse(text))) == Parse(text)`.

## 4. `_capabilities`

`query` gains `"whereText": true`. It is a constant on this server; a client that reads it before sending text is
being polite to an older server.

## 5. Protocol document

§ 5.11 gains, after *Recursive boolean composition*:

> #### The text form of `where` (spec 015)
> `where` may be a string … [grammar as § 2.2] … Each example below is given in both spellings …

with the five predicate forms' examples rewritten as pairs:

```
{ "status": "paid" }                                   status eq paid
{ "status": "paid", "tier": "gold" }                   status eq paid and tier eq gold
{ "total": { "gte": 100 } }                            total gte 100
{ "total": { "gte": 50, "lt": 500 } }                  total gte 50 and total lt 500
{ "status": { "in": ["paid", "shipped"] } }            status in [paid, shipped]
{ "email": { "exists": false } }                       email exists false
{ "all": [ {"status":"paid"},
           { "any": [ {"tier":"gold"}, {"total":{"gte":1000}} ] } ] }
                                                       status eq paid and (tier eq gold or total gte 1000)
```

and the value rule, the connective rule, the fold and the refusal keys as R2–R3 state them. § 3's envelope gains
`position` and `token` with one line each. § 4 shows `whereText`. § 5.14's explain example gains `query`. § 6 gains
one text `curl`. A sentence under § 1 *Conventions* or at the top of § 5.11 says: *the text form is a spelling of
`where`; it appears in no URL (V23).*

## 6. Tests

`tests/Stow.Server.Tests/Query/`:

- `WhereTextTwinTests` (R6.1): a table of `(text, jsonTwin)` covering every row of § 5 plus bare words, quoted strings
  with escapes, numerals (integer, negative, decimal, exponent), booleans, nested groups to depth 8, a 32-branch group,
  64 predicates, every operator, `in` with one and many values, the fold in both orders (`gte … lt` and `lt … gte`).
  `Assert.Equal(QueryParser.Parse(json), QueryParser.Parse(textBody))` on the `Query` record, and the round trip
  through `QueryWriter`.
- `WhereTextRefusalTests` (R6.2): unterminated quote, bracket and parenthesis; missing value; mixed connectives; empty
  `in`; third bound; depth 9, 33 branches, 65 predicates; `not`, `ne`, `regex`, `$gt`; an unknown operator with its
  suggestion; `ids` with text `where`. Each asserts code, status, `field == "where"`, `position`, `token`.
- `QueryWriterTests`: canonical JSON for each tree shape; a JSON request normalises (long form → shorthand, `and` →
  `all`).

`tests/Stow.Server.IntegrationTests/`:

- `WhereTextTests` (R6.3): the seeded stow_box queried by text and by JSON: same items in order, same `next`, same
  `_count`, same `_explain` including `query`; a text refusal's envelope has `position`.
- Conformance (R6.4): `ProtocolShapeConformanceTests` pins `position`/`token` optional and absent on a JSON refusal,
  `query` on `_explain`, `whereText` on `_capabilities`.
- Hostile input (R6.5): the existing hostile-fixture tests gain a text `where` case; the refusal echoes only the token,
  cut to 80 characters.

## 7. What this design deliberately does not do

- **No types at parse time.** The parser does not read the catalogue; a text value is typed by its spelling exactly as
  a JSON literal is. Ill-typing is refused where it is refused today, with the same code. One rule for both spellings.
- **No precedence**, no symbols, no aliases, no `null` keyword, no `not`.
- **No second tree.** `WhereText` builds the four existing `Filter` records through the existing helpers.
- **No URL form** (V23). The text is a body value.
- **No client query-builder change.** The .NET client's raw body paths carry the string already and `IStowQuery<T>` is
  untouched; only response/error DTOs gain additive optional properties for the new wire fields.
- **No change to how `_explain` plans**; it only also says what it parsed.

## 8. Risks

| Risk | Answer |
|---|---|
| A bare word that is a keyword (`status eq and`) | the parser expects a value, sees a connective, refuses at its position: *expected a value after `eq`; found `and`. Quote it to use it as text.* |
| A bare word meant as a string but spelt like a numeral (`sku eq 1001` on a string field) | typed as a number, as `{"sku": 1001}` is; refused later as ill-typed with the same code and remedy the JSON gets. The protocol text and 016's `?` card say to quote it. |
| Two spellings diverge over time | `WhereText` builds through the JSON path's helpers and `QueryWriter` round-trips; R6.1 fails on the first divergence. |
| A position that misleads after the server trims or re-encodes the string | the server never alters the string: positions index the `where` value as received (UTF-16 code units, as .NET strings are), and the protocol says so. |
| Someone concatenates user input into a text `where` in application code | the protocol's text form section says in one line: build queries from literals or the typed client; if you must build text, quote every value. The .NET typed client remains the recommended path. |
