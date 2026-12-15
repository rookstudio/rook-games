# Contributing to Rook Games

This repository owns the official game modules. Each game is self-contained under `games/<id>/`:
ecosystem, module, tests, registry source and packaging wrapper. The launcher core must not gain a
game name, game command group or game-specific branch.

Rook is in active development and the module host contract is stabilizing. A first-party game
module is the supported example, not a compatibility guarantee for external modules. Read
[`rook/STATUS.md`](https://github.com/rookstudio/rook/blob/main/STATUS.md) before relying on a
version as a long-term surface promise.

## Contributions at this stage

| Kind of contribution | Current policy |
|---|---|
| Reproducible game bug reports | Welcome. |
| Live compatibility testing | Welcome; record the game, loader, platform and result. |
| Documentation fixes | Welcome. |
| Fixes to an existing game module | Welcome; open an issue first if the change crosses a shared contract. |
| A new compiled game module | Discuss before implementing. Most Steam + BepInEx + Thunderstore games belong in `rook-modules`' data packs, not here. |
| Shared contract or SDK changes | Discuss first; they need a recorded decision and an ADR. |
| Large architectural pull requests | Discuss first. |

External module development is experimental. The repository accepts first-party game integrations,
not a promise to maintain or ship a third-party module.

## Build and test

Use a workspace with sibling `rook`, `rook-core` and `libs/ReLib*` checkouts.
`Directory.Build.props` points at them; override the path properties for another layout.
Rook consumes Respect.CommandLine from NuGet at the version pinned in its
`Directory.Packages.props`.

```bash
dotnet build rook-games.slnx
dotnet test rook-games.slnx
./scripts/package-all.sh
```

`./gate.sh` is the release gate for this repository. Generated `artifacts/`, `registry.json` and
`packages/` output is not source and must not be committed.

## Adding or changing a game

- Keep the module manifest schema 1, `minHostApi` matching `ModuleContract.Version`, and the
  assembly contract stamp.
- Package through `scripts/package-game-module.sh` so host assemblies are stripped and
  provenance is recorded. Sign with `RL_MODULE_SIGNING_KEY` for a pinned release.
- Add a game README with supported commands, live limits and the child registry source.
- Do not add a dependency from the launcher base artifact to a game project.

## Commits and English

One logical change per commit, `type(scope): imperative description`. Repository content, comments,
tests and commit messages are English.
