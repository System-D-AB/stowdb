# 019 — Design

> Requirements: [`requirements.md`](requirements.md). Planned for a release after 2.0-rc1.

## 1. Where it lives

```
clients/typescript/
├── package.json          name (open question 1), version, "type": "module", exports, engines: node >=22
├── tsconfig.json         strict, ES2023, declarations, erasable syntax only
├── src/
│   ├── index.ts          the public surface, and nothing else is exported
│   ├── client.ts         StowClient, the transport: fetch, headers, timeouts, errors
│   ├── database.ts       Database, declare
│   ├── box.ts            Box<T>: documents, batches, indexes, queryable
│   ├── query.ts          Query<T>: the builder, iteration, pages, count, explain, aggregates
│   ├── paths.ts          the type-level paths and filters (no run-time code)
│   ├── json.ts           exact numbers: parse with the source text, write with JSON.rawJSON
│   ├── errors.ts         StowError, the code union, StowConnectionError, StowOutcomeUnknownError, StowPrecisionError
│   └── admin.ts          databases, users, grants, capabilities, whoami, health
├── test/                 node:test files, run against a real server (§ 6)
├── types-test/           compiles.ts, does-not-compile/*.ts (§ 6)
└── README.md             for npm
```

- **The only dev dependency is `typescript`**, pinned as in 018 (the approved npm list). Tests use Node's own
  `node:test` and `node:assert`; nothing else is installed.
- **The build** is `tsc` to `dist/` (JavaScript and `.d.ts`). The package ships `dist/`, `README.md` and `LICENSE`.
- **`Stow.slnx` is unchanged.** A test project, `tests/Stow.Client.TypeScript.Tests`, starts the server and runs
  the suite, as 018's examples test does (§ 6).

## 2. The surface

```ts
import { StowClient, StowError } from "@stowdb/client";

interface Order {
  id: string;
  status: "open" | "paid" | "shipped";
  total: number;
  placedAt: string;                       // ISO 8601
  customer: { id: string; city: string };
  tags: string[];
  items: { sku: string; qty: number }[];
}

const stow = new StowClient({ url: process.env.STOWDB_URL!, token: process.env.STOWDB_TOKEN! });
const orders = stow.database("shop").box<Order>("orders");

const { id, revision } = await orders.insert({ status: "open", total: 149.5, /* … */ });

for await (const order of orders.query({ status: "paid", total: { gte: 100 } }).sort({ placedAt: "desc" })) {
  // every matching order, page after page, to the true end
}

const page = await orders.query({ "items[].sku": { contains: "S-1" } }).take(50).page();
const { count, exact } = await orders.query({ "customer.city": "Lund" }).count();

try {
  await orders.update(order, { revision });
} catch (e) {
  if (e instanceof StowError && e.code === "conflict") { /* read again, then decide */ }
}
```

## 3. The types that check a query (`paths.ts`)

No run-time code: only types, which the compiler erases.

```ts
// Every path of T as the wire writes it: "status", "customer.city", "tags[]", "items[].sku".
type Path<T> = …;                 // recursive over objects; an array of scalars gives "x[]", of objects "x[].y"
type At<T, P extends Path<T>> = …; // the type at a path; for an array path, the element's type

type Ops<V> =
  V extends string  ? { eq?: V; in?: V[]; gt?: V; gte?: V; lt?: V; lte?: V; prefix?: string; exists?: boolean } :
  V extends number  ? { eq?: V; in?: V[]; gt?: V; gte?: V; lt?: V; lte?: V; exists?: boolean } :
  V extends boolean ? { eq?: V; exists?: boolean } : never;

type FieldFilter<T> = { [P in Path<T>]?: At<T, P> | Ops<At<T, P>> | ArrayOps<T, P> };
type Filter<T> = FieldFilter<T> | { all: Filter<T>[] } | { any: Filter<T>[] };
```

- **The filter is the wire's `where`** (STOW-PROTOCOL.md § 5.11): the shorthand `{ field: value }`, the operator
  object, `all` and `any`. The client sends the object it is given, unchanged. There is nothing to translate, so
  there is nothing to translate wrongly.
- **`contains` is offered only on an array path**, and a range is not offered on an array, as the protocol refuses
  both (V45).
- **What the types cannot know**, the server still refuses by name: an unindexed field is `index_required` with its
  remedy. The types catch spelling and type mistakes; the closed surface (V30) stays the server's.
- **Depth.** `Path<T>` stops at five levels, so a recursive type cannot exhaust the compiler. A deeper path is written
  through `query.raw`. The limit is tested.

## 4. Exact numbers (`json.ts`)

- **Reading.** `JSON.parse(text, reviver)` with the reviver's third argument, `context.source`, the number's exact
  text. A number is kept as a `number` when `Number(source)` prints back to the same value, so `0.1`, `149.5` and
  every safe integer pass unchanged. Otherwise, by the client's `numbers` option: refused with `StowPrecisionError`
  naming the path (the default, open question 3), kept as the source string, or as a `bigint` for an integer.
- **Writing.** `JSON.stringify` with a replacer that turns a `bigint` or a `StowDecimal` into `JSON.rawJSON(text)`, so
  the server receives the exact numeral. A `StowDecimal` is a branded string, `decimal("12345678901234567890.12")`,
  checked to be a JSON numeral when it is made.
- **Envelopes are not documents.** `revision` and `count` are read as numbers by the client itself; the option applies
  to documents only.

## 5. Writes, revisions, keys

| Call | Wire | Revision | Idempotency-Key |
|---|---|---|---|
| `insert(doc)` | `POST …/documents` | (none) | generated, or `{ idempotencyKey }` |
| `save(doc, { revision? })` | `PUT …/documents/{id}` | `If-Match` when given | generated, or given |
| `update(doc, { revision } \| { force: true })` | `PUT …/documents/{id}` | required; with `force`, none, and it is `save` | generated, or given |
| `patch(id, { set, remove, addToSet, removeFromSet }, { revision? })` | `PATCH …/documents/{id}` | `If-Match` when given | generated, or given |
| `delete(id, { revision? })` | `DELETE …/documents/{id}` | `If-Match` when given | generated, or given |
| `insertMany`, `saveMany`, `deleteMany`, `getMany` | `POST …/documents/_batch` | per document, as the protocol allows | one per batch |

- **No automatic retry of a write.** A connection that fails after the request was sent raises
  `StowOutcomeUnknownError { idempotencyKey }`. Retrying with that key applies the write at most once (V6).
- **Reads may retry** once on a connection failure before a response; this is optional and off by default in the
  first release.
- **Batch results are matched by id** (spec 009), and a batch is not a transaction (§ 5.12); the result says which
  documents succeeded.

## 6. Proof

`tests/Stow.Client.TypeScript.Tests` (xUnit), on the 018 runner:

| Test | What it does |
|---|---|
| `The_client_builds` | `npm ci` and `tsc` in `clients/typescript` |
| `The_types_hold` | `types-test/compiles.ts` compiles; each file in `types-test/does-not-compile/` fails with the expected message (`@ts-expect-error` per statement, so a statement that starts compiling fails the check) |
| `The_correctness_suite_passes` | one `StowLocal` (and one with a small `MaxPageBytes` for paging); `node --test clients/typescript/test` with `STOWDB_URL` and `STOWDB_TOKEN` |

The suite (`test/*.test.ts`) holds R8.1 and R8.2. **An outcome-unknown write** is made with a test-only `fetch` that
sends the request and then drops the response, so the server applies the write and the client never hears back.

**Mutation checks (R8.4):** each guard of R8.2 is removed in turn (the precision check, the true-end paging, the
`If-Match`, the no-resend, the key), the test named that fails, and the guard restored.

## 7. 018's examples move onto it

`examples/node/*.ts` import the client instead of calling `fetch`. `scene.ts` keeps only the example's database and
data. Two examples keep their hand-written form, because they teach the wire's trap: `writes/numbers-a-double-cannot-hold`
and `paging/short-page-is-not-the-end`. Each gains a twin on the client that shows the trap avoided.

## 8. What this design deliberately does not do

- No text form of `where`, no expression translation, no proxies that record property access.
- No cache, no session, no connection pool beyond `fetch`'s own.
- No cluster walk, no `Stow-Read-From`, no lag headers in the first release.
- No backup or restore calls.
- No browser build.

## 9. Risks

| Risk | Answer |
|---|---|
| Recursive path types slow the compiler on large models | Depth five; a type test with a twenty-field, five-level model must compile within a stated time on CI |
| The client drifts from the protocol | The error-code union and the reply types are checked against `STOW-PROTOCOL.md`'s tables by a test, as the HTTP conformance suite checks the server |
| `JSON.parse` source text and `JSON.rawJSON` change in a later Node | They are standard (ES2025 JSON.parse source text access); the precision tests run on every supported Node |
| The client is a second thing to keep correct (V73) | Thin on purpose: no translation, no session. Its suite runs in every build, from the first task |
