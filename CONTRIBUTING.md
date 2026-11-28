# Contributing to Rook Games

This repository owns the official game modules. Each game is self-contained under `games/<id>/`:
ecosystem, module, tests, registry source and packaging wrapper. The launcher core must not gain a
game name, game command group or game-specific branch.

## Build and test

Use a workspace with sibling `rook`, `rook-core`, `libs/ReLib*` and `Respect.CommandLine` checkouts.
`Directory.Build.props` points at them; override the path properties for another layout.

```bash
dotnet build rook-games.slnx
dotnet test rook-games.slnx
./scripts/package-all.sh
```

`./gate.sh` is the release gate for this repository. Generated `artifacts/`, `registry.json` and
`packages/` output is not source and must not be committed.

## Adding or changing a game

- Keep the module manifest schema 2, `minHostApi` matching `ModuleContract.Version`, and the
  assembly contract stamp.
- Package through `scripts/package-game-module.sh` so host assemblies are stripped and
  provenance is recorded. Sign with `RL_MODULE_SIGNING_KEY` for a pinned release.
- Add a game README with supported commands, live limits and the child registry source.
- Do not add a dependency from the launcher base artifact to a game project.

## Commits and English

One logical change per commit, `type(scope): imperative description`. Repository content, comments,
tests and commit messages are English.
