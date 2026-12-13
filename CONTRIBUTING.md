# Contributing to StowDB

Every contribution follows [`product/playbook.md`](product/playbook.md): no code without a numbered spec in
`product/specs/`, the maintainer approves the spec and chooses the tasks, and nothing is committed without the
maintainer's go-ahead.

## Repository layout

| Folder | Contents |
|---|---|
| `src/` | The server, the client, the analyzers, the Explorer, and StowDB's core: the algebra, planner, executor, layout and storage on SystemD.Crystal |
| `config/`, `scripts/` | What the server archive ships: `stowdb.json` with every setting, and the run, service and packaging scripts |
| `tests/` | Unit, integration, conformance and architecture tests, and the HTTP load harness |
| `samples/` | Runnable samples: the shop sample, an application on the .NET client (`samples/Stow.Sample.Shop`) |
| `assets/` | Logo and brand assets |
| `product/` | What StowDB is, its decisions, the playbook and the specs |
| `engineering/` | How StowDB works: the protocol, the algebra, storage, the host, observability |

## After cloning

The repository is [github.com/System-D-AB/stowdb](https://github.com/System-D-AB/stowdb):

```bash
git clone https://github.com/System-D-AB/stowdb.git
cd stowdb
git config core.hooksPath scripts/git-hooks
```

The commit hook refuses a commit message that carries a co-author trailer or a tool's "generated with" line: work
here is committed as the person who answers for it ([`product/playbook.md`](product/playbook.md) § 7).

## Build

```bash
dotnet build Stow.slnx
```

Requires the .NET 10 SDK (see `global.json`), and **Node.js 22.6 or later** for the guide's TypeScript examples, which
the test suite runs.

Three executables are built:

| Executable | Project | What it is |
|---|---|---|
| `stowdbs` | `src/Stow.Server.Host` | The server, as it is installed in production. `dotnet run --project src/Stow.Server.Host -- --validate` prints its settings; `scripts\run.ps1` runs it with `config\stowdb.json` |
| `stowdb` | `src/Stow.Tools` | The operator's tools: backup and restore |
| `stowdb-local` | `src/Stow.Server.Local` | The development host: loopback only, a well-known token. The test suites start it in-process |

`scripts\package.ps1 -Version <v> -Rid <rid>` builds a release: the server archive and the tools archive, in
`artifacts\dist\`. `scripts\pack.ps1 -Version <v>` builds the .NET client's package, `StowDB.Client`, with its
symbols package, in `artifacts\nuget\` (spec 020).

## Tests

```bash
dotnet test Stow.slnx
```

Integration tests run against a real SystemD.Crystal store in a temporary directory; no external infrastructure is
needed. The conformance suites write their reports under `artifacts/conformance/`, which is not committed.
`Stow.Server.Host.Tests` builds both release archives (two self-contained publishes) and runs the server and the tool
from them; on Windows it needs `powershell.exe`.

`Stow.Examples.Tests` runs every example of [the guide](docs/guide/README.md), in C# and in TypeScript, against a real
server, and fails when the code a guide page shows differs from the example's `// #region show`. Change an example,
then copy its region into the page; one example runs on its own with
`dotnet run --project examples/dotnet/Stow.Examples -- <name>` or `node examples/node/<name>.ts`.

`Stow.Architecture.Tests` holds the repository's shape: project and namespace names, the approved packages, which
projects may reach storage, and the async rules. A new package is a decision: add it to `Directory.Packages.props` and
to the test's approved list in the same change.

To check behaviour under load, with every answer verified:

```bash
dotnet run --project tests/Stow.LoadHarness -c Release -- http://127.0.0.1:5500 <token> report.md --ramp 10:180 --verify
```

## Releasing

A release is one version, written the same everywhere: the tag `v{version}` on `main`, the archives and the package.
For 2.0-rc1 the version is `2.0.0-rc1`.

1. Tag the release commit `v{version}` and push the tag.
2. From that commit, for each platform, `scripts\package.ps1 -Version {version} -Rid <rid>` (`win-x64`,
   `linux-x64`, `linux-arm64`, `osx-arm64`), and `scripts\pack.ps1 -Version {version}`.
3. Create the GitHub release from the tag (a pre-release for an `-rc`), and attach the eight archives.
4. Publish the package with your nuget.org API key:

   ```bash
   dotnet nuget push artifacts/nuget/StowDB.Client.{version}.nupkg --api-key <key> --source https://api.nuget.org/v3/index.json
   ```

   The symbols package beside it is pushed with it. **A published version cannot be deleted from nuget.org**, only
   unlisted: a mistake costs a version number.

## Coding style

Follow `.editorconfig` and [`product/playbook.md`](product/playbook.md) § 9. In particular: in documents and code
comments, StowDB's container of documents is a **stow_box** and SystemD.Crystal's key space is a **Crystal box**; the
plain word *box* is kept for the public name (wire paths, JSON fields, the client API).

## Protocol changes

[`engineering/STOW-PROTOCOL.md`](engineering/STOW-PROTOCOL.md) is the single definition of the wire, and the protocol
conformance tests check it against a running server in both directions. A change to an endpoint, header, request,
response or error code updates that file in the same change.
