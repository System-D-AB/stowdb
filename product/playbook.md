# Playbook

How work is done on StowDB. **Every contributor follows it, human or coding agent.** The specs, the decisions, the
engineering documents and this playbook are the shared memory between contributors; nothing important lives only in a
conversation.

## 1. No code without a spec

Every unit of work, whether a feature, a fix with design impact or a refactoring, starts as a **numbered spec**:

```
product/specs/{NNN}-{spec-name}/
├── requirements.md
├── design.md
└── tasks.md
```

- `NNN` is the next zero-padded number (`001`, `002`, …). Look at `product/specs/` for the last one.
- `spec-name` is a short kebab-case description (`001-server-distribution`).
- **One spec, one concern.** Cross-reference other specs where they depend on each other.
- **A spec always has all three documents,** written in this order: requirements, then design, then tasks.

### requirements.md

What is being built, and how we will know it is right.

```markdown
# NNN — Title

> **Status:** drafted | approved | implemented (date). **Decides from:** Vnn, … **Depends on:** other specs, if any.

## Introduction
What this spec delivers and why.

## Requirements

### R1 — Title
- **R1.1** A specific, testable statement.
- **R1.2** …

## Out of scope
## Open questions
```

Requirements are **testable**: each one can be shown met or not met.

### design.md

How it will be built: structure, public API, wire changes, key and Crystal box layouts, flows, error handling, dependencies,
risks, and **what the design deliberately does not do**. A design that changes the wire says how
[`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md) changes; one that changes the storage layout says
how [`../engineering/storage.md`](../engineering/storage.md) changes.

### Reuse before writing

StowDB's sibling Highway and its storage kernel SystemD.Crystal are built by the same company and solve many of the
same problems: the server host and distribution, service management, client-assisted failover, the protocol
discipline. **When a spec's mechanism exists there, its design names the source to copy and what to change, and the
implementation copies and adapts it** rather than writing anew. Copied files begin with a comment naming their origin.

### tasks.md

Ordered, small tasks, each naming the requirements it fulfils and its done criterion, with a checkbox:

```markdown
- [ ] **A1** Add the host project (R1.1). Done when `stowdbs --version` prints the storage format.
- [x] **A2** … (completed)
```

When a task is done differently from what was written, say so beside it; do not rewrite it silently. A task is ticked
only when its done criterion is met; a tick that turns out wrong is withdrawn, saying so.

## 2. Order of work

1. **Spec first.** Write the three documents.
2. **Ask before building.** The maintainer approves the spec and **chooses which tasks to implement**. Do not
   implement all tasks at once unless told to.
3. **Build** the chosen tasks, tests first where they can be.
4. **Mark tasks `- [x]`** as they are done.
5. **Update the documents in the same spec.** Each engineering document is written or updated by the spec that builds
   the thing it describes, never speculatively. The documents describe StowDB **as it is now**; where the product's
   description changes, `product/intro.md` changes with it.

## 3. Where each kind of truth lives

Each kind of truth is kept in exactly one place; restating it creates contradictions.

| Truth | Place |
|---|---|
| Why | [`decisions.md`](decisions.md) |
| The wire | [`../engineering/STOW-PROTOCOL.md`](../engineering/STOW-PROTOCOL.md) |
| What a query means | [`../engineering/algebra.md`](../engineering/algebra.md) |
| How it physically works, and what it costs | `../engineering/*.md` |
| What is being built | `specs/` |
| How to use it | [`../docs/guide/`](../docs/guide/README.md), every example run in the test suite (spec 018) |

**The protocol lives in one file.** Every endpoint, header, reply shape, error code and naming rule is defined there,
and conformance tests parse its tables against a running server in both directions. No other document restates it.
Any spec that changes an endpoint, a header or a code updates the protocol file in the same spec.

## 4. Records are amended, never rewritten

- **A decision that changes is amended by a dated addendum** under its entry in `decisions.md`, saying what changed and
  why. The original stays readable. The history of *why* is worth more than a tidy page.
- **A gap between the code and a document is either a defect or a new decision, never a silent difference.**
- **"Proposal" and "decision" are different words.** A text marked *proposed* binds nobody until the maintainer
  approves it and it is recorded as a decision.

## 5. Correctness

StowDB is a database: a defect returns wrong answers or loses data for every application built on it.

- **The algebra defines correctness.** A plan may refuse a query; it never answers differently from the reference
  evaluator. Execution tests compare plans with the evaluator; disagreements are settled by the definition, never by
  what an engine happened to return.
- **Refuse by name, never silently.** A query without a plan names the index that would answer it; a value that cannot
  be encoded is refused at write time; a stale read is refused or carries its lag.
- **Tests:** unit tests for each project; integration tests against a real SystemD.Crystal store in a temporary
  directory, with no external infrastructure; cluster tests run real server processes on loopback.
- **Conformance in both directions:** the protocol's tables against the running server, and the server's routes and
  codes against the tables.
- **Mutation checks** for anything that guards correctness: break the guard on purpose and confirm a test fails. A test
  that passes with its guard removed protects nothing.
- **Concurrency is tested at the exact interleaving,** with hooks, not hoped for with sleeps.
- **A failure that appears only under load is a finding, not noise.** Root-cause it; never just re-run it.
- **A real run:** build the server, run it, and use it over HTTP before calling a feature done. Load runs use the HTTP
  load harness with verification on, so throughput is never reported without the answers having been checked.
- **Numbers state their conditions:** durability mode, build, host, data size. No performance claim without a
  reproducible run.

## 6. Async between StowDB and storage

**Binding on every contributor.**

1. **Never fake async.** No `.Result`, `.Wait()`, `.GetAwaiter().GetResult()`, and never `Task.Run` to make a
   blocking call look asynchronous. One named exception: an `IDisposable.Dispose()` that bridges to `DisposeAsync()`;
   prefer being `IAsyncDisposable`-only.
2. **Every method on the request path that reaches storage is `async` and takes a `CancellationToken`,** through the
   whole chain, with no synchronous island in the middle.
3. **Crystal's API is synchronous native work by design** (its batches, snapshots and scans complete inline; the
   methods that yield say so). Call it **inline** inside async methods; never wrap it in `Task.Run`.
4. **Bootstrap is the one exception, and it says so.** Opening the store and creating the server's own databases run
   once before the server serves; each such synchronous call carries a comment naming why it is bootstrap. Nothing on
   the request path copies that pattern.
5. **Never claim scalability from `await`.** Embedded storage is P/Invoke: nothing to await, no threads saved. Async is
   justified by composition and cancellation.
6. **Never `Task.WhenAll` over storage work expecting parallelism:** it runs as a sequential loop. Fan-out goes
   through explicit workers; parallelism comes from the worker count.

## 7. Commits, branches, releases

- **Never commit, push, tag or publish without the maintainer's explicit go-ahead.** Approval for one action does not
  extend to the next; pushing always needs its own confirmation.
- Work on a branch named after the spec (`001-server-distribution`). Commit messages say what changed and why.
- **No tool leaves its mark.** No commit message, pull request, tag, release note, file or code comment carries a
  `Co-Authored-By` trailer, a "generated with" line, the name of an agent or a model, or any other sign of the tool
  that produced the work, whatever that tool does by default. Commits are made as the person who answers for them.
  `RepositoryGuardTests` checks the files. `scripts/git-hooks/commit-msg` refuses such a commit message; enable it once
  per clone with `git config core.hooksPath scripts/git-hooks`.
- **Publishing packages is outward-facing and irreversible:** a published version can only be unlisted. It always
  needs explicit approval.

## 8. This is a public repository

Never commit or write into any document:
- IP addresses or host names;
- names of companies, customers or deployments;
- incident reports or production traces;
- credentials, certificates, keys or tokens;
- paths to anyone's private notes or machines.

Examples use loopback addresses and made-up names. A document that needs a private decision states the fact itself.

## 9. Coding standards

- **.NET 10, C# 14,** nullable reference types on, file-scoped namespaces, implicit usings off; follow
  `.editorconfig`.
- **Say which box (V70).** StowDB's container of documents is a *box* on the API, but in every document, spec,
  decision and **code comment** it is written **`stow_box`** (plural `stow_boxes`); SystemD.Crystal's key space is a
  **Crystal box**. Never write a bare "box" there. The plain word `box` is kept only where it is the public name: wire
  paths and JSON fields, the client API, code identifiers, and text shown to users. An agent that meets a bare "box" in
  internal text corrects it.
- **Namespaces and packages** start with `Stow`. "Crystal" names only the SystemD.Crystal library and the adapter on it
  (`Stow.Storage.Crystal`).
- **SystemD.Crystal is referenced only by the storage projects** (`Stow.Storage.Kernel`, `Stow.Storage.Crystal`),
  pinned to an exact version. Never fork, vendor or submodule it. A missing capability is a request to Crystal, not a
  workaround in StowDB. Architecture tests enforce the boundary.
- **Serialization is `System.Text.Json` only,** source-generated.
- **Ids:** `Guid.CreateVersion7()` by default, emitted as 32 lowercase hex characters; the property is `Id`, never
  `_id`.
- `sealed` by default; records for immutable data.
- Every async API takes a `CancellationToken`.
- Errors a caller must handle are **typed exceptions with the way forward in the message**, mapped to the protocol's
  codes.
- Logging only through `Microsoft.Extensions.Logging`; metrics through `System.Diagnostics.Metrics` on the meter
  `Stow`.
- Testing: xUnit, FluentAssertions **7.x** (8.x is commercially licensed) and NSubstitute.

## 10. Agents

Every coding agent follows this playbook. Agent-specific notes:

- **`AGENTS.md`** at the repository root is the one agent file the repository holds; it points here. A tool's own
  instruction or steering files are kept on the contributor's machine and are not published; they point to `AGENTS.md`
  or here.
- **Agents' working files** (reviews, notes, status) are not published. What matters from them is recorded in the
  spec's `tasks.md`.
- **Agents ask, they do not assume.** When a decision belongs to the maintainer (scope, the wire, a public API, a
  storage format, anything outward-facing), the agent asks rather than picking.
- **Agents report faithfully.** A failing test is reported with its output; a skipped step is said to be skipped; a
  claim of "done" means built, tested and verified.
- **Agents leave a trail.** The spec's `tasks.md` records what was done, what was done differently and what is left, so
  the next contributor can continue without the conversation that produced it.
