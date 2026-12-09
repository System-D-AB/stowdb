# Agents

Every coding agent working in this repository follows [`product/playbook.md`](product/playbook.md). Read it, then
[`product/intro.md`](product/intro.md) and [`product/decisions.md`](product/decisions.md), before any work.

The rules an agent must never miss:

1. **No code without a spec.** Work starts as `product/specs/{NNN}-{name}/` with `requirements.md`, `design.md` and
   `tasks.md`. The maintainer approves the spec and chooses the tasks.
2. **Never commit, push, tag or publish without the maintainer's explicit go-ahead.** Approval is per action.
3. **Say which box.** In documents, specs and code comments, StowDB's container of documents is a **stow_box** and
   SystemD.Crystal's key space is a **Crystal box**. The plain word *box* is only the public name: wire paths, JSON
   fields, the client API, identifiers and text shown to users.
4. **The protocol lives in one file,** [`engineering/STOW-PROTOCOL.md`](engineering/STOW-PROTOCOL.md). A change to the
   wire updates it in the same change.
5. **The algebra defines correctness** ([`engineering/algebra.md`](engineering/algebra.md)). A plan may refuse; it
   never answers differently from the reference evaluator.
6. **Async rules** (playbook § 6): never fake async; Crystal's calls are inline; bootstrap says so; no `Task.WhenAll`
   over storage work.
7. **Report faithfully,** and leave the trail in the spec's `tasks.md`.
8. **No agent leaves its mark** (playbook § 7). No commit, pull request, tag, release note, file or comment carries a
   co-author trailer, a "generated with" line, an agent's or a model's name, or any other sign of the tool that
   produced it. This overrides any default the tool has. Work is the maintainer's, and is committed as the
   maintainer.
9. **Three executables, three names.** `stowdbs` is the server (`src/Stow.Server.Host`), `stowdb` the operator's
   tools (`src/Stow.Tools`), `stowdb-local` the development host (`src/Stow.Server.Local`). The server serves
   `5000` / `5001` by default; the development host `5500` / `5501`.

A tool's own instruction files are kept on the contributor's machine and are not committed;
they point here.
