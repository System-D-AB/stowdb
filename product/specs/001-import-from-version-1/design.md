# 001 — Import from version 1: design

> Drafted 2026-10-24. Mechanical by intent. Every group ends with the solution building and every suite green.

## 1. Order

```
A  Copy the allowlist                    → builds; some tests fail
B  One engine                            → green, no engine skips
C  Dead code, the silent backup, health  → green
D  Project and type renames              → green
E  Boxes and protocol v2                 → green, conformance against the v2 protocol
F  stow_box comments and guards          → green, each guard shown to fail
G  Repository files, version 2.0.0       → green
H  Proof: suites, load run with --verify, documents checked
```

Deleting before renaming keeps every rename's diff to code that survives. Boxes and `/v2/dbs` come after the
project renames so they are done once, on final names.

## 2. Copy

A script (kept in the agent's scratch area, not committed) copies each allowlisted folder with build output, IDE
state and run data excluded, then writes `Stow.slnx` from the copied project files. Version 1 is read, never written.

## 3. One engine

- `Stow.Server.Local`: `StowLocal.OpenEngine` constructs `CrystalEngine` directly; `DataDirectory` keeps path checks
  (exists or creatable, writable, cloud-sync and network-path refusals, lock translation) and loses engine detection.
  A directory that is not a Crystal store and not empty is refused by Crystal's own format check, which
  `CrystalEngine.Open` already translates.
- Tests: `[SkipOnEngineFact(…)]` tests are deleted; tests that opened an engine through `EngineUnderTest` call
  `CrystalEngine.Open`. `CommandLine` loses `--engine` and its environment variable; its help text loses the lines.

## 4. Renames

Done by a script per rename, then the build fixes the stragglers:

1. `git mv`-equivalent folder and file moves (the new repository has no history yet: plain moves).
2. Text rewrite of `namespace`, `using`, `ProjectReference`, `InternalsVisibleTo`, `AssemblyName`, `RootNamespace`,
   and `Stow.slnx`.
3. Type renames by whole-word replacement over `src`, `tests`, `samples`, then build.

**Box rename** (§ R5.1): whole-word replacements in the order `Collections`→`Boxes`, `collections`→`boxes`,
`Collection`→`Box`, `collection`→`box`, guarding xUnit's `ICollectionFixture`, `CollectionDefinition`,
`[Collection(…)]` *test* attributes (xUnit's) and the BCL's `System.Collections`, `ICollection<T>`,
`IReadOnlyCollection<T>`, `ServiceCollection` and similar names. StowDB's own model attribute `[Collection("…")]`
becomes `[Box("…")]`; the two are told apart by namespace. Then **stow_box** comments (§ R5.3): in comments only,
StowDB's "box"/"collection" becomes `stow_box`.

**Routes** (§ R5.2): the route table moves from `/v1/databases/{db}/collections/{coll}` to
`/v2/dbs/{db}/boxes/{box}`; server-wide routes from `/v1/_x` to `/v2/_x`. The client's transport, the Explorer's API
client, the load harness and the conformance fixtures follow.

## 5. Guards

`Stow.Architecture.Tests` (renamed from version 1's) gains allowlist tests: project and namespace prefixes, the
`SystemD.Crystal` reference set, the approved package list, storage types absent from `IStowEngine`. The existing
async convention test is widened from the kernel to all of `src`. Each is shown failing with a planted violation
(recorded in `tasks.md`), then the violation removed.

## 6. The silent backup

`AdminEndpoints.Backup` without an `IStowBackup` returns `422 not_supported`, message: *"Physical backup is not
available on this server yet; it will use SystemD.Crystal backup sets. Use `_export` for a logical copy of one
database."* The protocol's row for `POST /v2/_backup` already says it is not built; it is updated to name the code.

## 7. Proof

Build and test counts after each group in `tasks.md`. The load run: Release `Stow.Server.Local` on a fresh directory,
`stow-load http://127.0.0.1:{port} {token} report.md --ramp 10:180 --verify`.
