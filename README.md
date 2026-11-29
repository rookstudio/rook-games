# Rook Games

Official game modules for [Rook](https://github.com/rookstudio/rook). Each game owns its ecosystem,
module, tests, package and child registry in one "corner" of this repository; the launcher itself
stays game-free and discovers installed game modules at startup. The official registry index is published from the
`registry` branch of [rook-registry](https://github.com/rookstudio/rook-registry), and its root
index, child registries and official module manifests are signed with the embedded ECDSA P-256 key.
Install a game with the default source:

```bash
rl module registry install minecraft
```

A local or community index still works with `--registry <index.json|URL>` or `RL_REGISTRY`.

This is deliberately **one repository with independent game directories**, not a hardcoded list in
the launcher. Adding or removing a game changes this repository and its registry output, never the
launcher source. The previous per-game repositories (`rook-minecraft`, `rook-sunrise`,
`rook-terraria`, `rook-rimworld`, `rook-valheim`) are archived; their full history was imported
here under `games/<id>`.

## Layout

```
games/<game>/
  src/                    game ecosystem (public contracts + implementation)
  modules/                startup module shipped as a separate archive
  tests/                  unit and module tests
  registries/<game>/      source.json + module entry; registry.json is generated
  scripts/                game-local packaging and registry helpers
```

Each directory is self-contained enough to be moved to its own repository later without changing
the launcher. The shared `Directory.Build.props` only points at sibling launcher/SDK/ReLib
checkouts and can be overridden in CI.

## Build

Prerequisites: the sibling `rook`, `rook-core`, `Respect.CommandLine` and ReLib checkouts,
matching the local workspace, plus .NET 10.

```bash
./gate.sh                         # build + tests + package every game + rebuild registries
./scripts/package-all.sh          # package every game
./scripts/package-all.sh minecraft
dotnet test rook-games.slnx --no-build
```

Packages land in `games/<game>/artifacts/modules/` and are copied into the game's
`registries/<game>/packages/`. Registry JSON and package archives are release artifacts and are
ignored by Git.

## Current official games

| Directory | Module id | Ecosystem |
|---|---|---|
| `games/minecraft` | `minecraft` | Minecraft Java |
| `games/sunrise` | `sunrise` | Sunrise |
| `games/terraria` | `terraria` | Terraria |
| `games/rimworld` | `rimworld` | RimWorld |
| `games/valheim` | `valheim` | Valheim |

## Registries and signing

Each `registries/<game>/source.json` and generated child `registry.json` is a release artifact.
The central [rook-registry](https://github.com/rookstudio/rook-registry) index pins the published
child URL and whole-document SHA-256; it is published to the `registry` branch and signed with the
official key. Signing is optional for a local build: set `RL_MODULE_SIGNING_KEY` while packaging, or
run `scripts/sign-registry.sh <game-id> <key>` with the release key, then publish the resulting
`registry.json` plus `packages/` to a static host or release asset. Unsigned packages are accepted
only under permissive trust; the official release is not unsigned.

Account providers such as Microsoft and Ely.by are separate official modules in
[`rook-modules`](https://github.com/rookstudio/rook-modules), not games and not part of this
repository. Community publishers can still host their own opt-in registries.
