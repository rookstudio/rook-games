# Rook Games

Official game modules for [Rook](https://github.com/rookstudio/rook). Each game owns its ecosystem,
module, tests, package and child registry in one "corner" of this repository; the launcher itself
stays game-free and discovers installed game modules at startup.

> **Project status: active development.** Rook and its game integrations are early-stage. The
> first-party modules here are the supported examples, but live client checks remain partial.
> External module development is experimental and not a supported workflow yet. Read
> [`rook/STATUS.md`](https://github.com/rookstudio/rook/blob/main/STATUS.md) and the
> [support matrix](https://github.com/rookstudio/rook/blob/main/docs/support-matrix.md) before
> relying on a compatibility or support claim.

The official registry index is published from the
`registry` branch of [rook-registry](https://github.com/rookstudio/rook-registry). The root index and
child registries use the registry signing key; official module manifests use the separate module
anchor. Install a game with the default source:

```bash
rl module registry install minecraft
```

A local or community index still works with `--registry <index.json|URL>` or `RL_REGISTRY`.

This is deliberately **one repository with independent game directories**, not a hardcoded list in
the launcher. Adding or removing a game changes this repository and its registry output, never the
launcher source. The previous per-game repositories (`rook-minecraft`, `rook-sunrise`,
`rook-terraria`, `rook-rimworld`, `rook-valheim`) are archived; their full history was imported
here under `games/<id>`.

Typical Steam + BepInEx + Thunderstore games do **not** get a directory here and do not get a
hand-written manifest. They are generated data packs inside the single `recipes` module: every
Thunderstore game with a Steam app, a BepInEx 5/6 or recursive MelonLoader loader, an executable
and a data folder is emitted by `rook-modules/tools/Re.Tool.EcosystemSync` from the pinned
ecosystem snapshot, and `rl recipe catalog` lists every Thunderstore game with its support state. Do not add or edit a
generated `packs/<id>.json`; refresh the supply with
`rook-modules/scripts/ecosystem-refresh.sh` or add a reviewed entry to
`rook-modules/modules/Re.Module.Recipes/catalog/overrides.json`.

A game gets a compiled module only when it needs behavior the shared family cannot express
(Minecraft Java, Hytale, SS14, a dedicated server protocol, a launcher-specific installer, a native
launch path that is not a closed primitive, classic MelonLoader install rules, or another loader
family such as Shimloader/Northstar). Valheim and R.E.P.O. are curated packs on that path.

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

## Adding a game

Follow [`docs/adding-a-game.md`](docs/adding-a-game.md): contract, `IGameStatus`, the product fetch
page, packaging, registry entries, tests and the real-logo policy. A game page must ship its own
32 by 32 logo; the renderer never invents block letters from the game name.

## Build

Prerequisites: the sibling `rook`, `rook-core`, `Respect.CommandLine`
([repository](https://github.com/Hoxiee/Respect.CommandLine)) and ReLib checkouts, matching the
local workspace, plus .NET 10.

```bash
./gate.sh                         # build + tests + package every game + rebuild registries
./gate.sh --game hytale           # one corner while iterating: its tests, package and registry
./scripts/package-all.sh          # package every game
./scripts/package-all.sh minecraft
dotnet test rook-games.slnx --no-build
```

Packages land in `games/<game>/artifacts/modules/` and are copied into the game's
`registries/<game>/packages/`. Registry JSON and package archives are release artifacts and are
ignored by Git.

Packaging is RID-specific for `linux-x64` by default. Set `RID=<rid>` (or pass `--rid <rid>`) to
target another runtime, and pass `--portable` (or `RL_MODULE_PORTABLE=1`) to omit `--runtime` for a
portable package. The archive name and the module assembly version come from the game's `module.json`;
packaging fails if the registry source entry declares a different version or package filename.

Every game module builds against host contract 3 (`ModuleContract.Version` 3; packages version
0.1.0-pre, assembly 3.0.0.0) and declares `"minHostApi": 3`. The loader reads the assembly's
`Re.Module.Contracts` PE reference before load and checks the stamp after load; an older-contract
binary is refused at admission, so rebuilding a game is part of a host contract bump, not an
optional cleanup.

A game that works without the account module uses manifest schema 2 `afterOptional: ["accounts"]`
instead of a required `after` edge. The loader orders the game after accounts when present, ignores
the hint when absent, and still reports a cycle. Hytale is the first user of that shape.

## Current official games

The integration level for every module here is **native**. Verification is not uniform:
Minecraft has an opt-in live client journey; the others have automated module/host coverage and
leave a real client or service run unverified. The per-game detail is in
[`rook/docs/support-matrix.md`](https://github.com/rookstudio/rook/blob/main/docs/support-matrix.md).

| Directory | Module id | Ecosystem | Verification |
|---|---|---|---|
| `games/hytale` | `hytale` | Hytale (offline and official) | Automated; live service unverified |
| `games/minecraft` | `minecraft` | Minecraft Java | Live-tested (opt-in) |
| `games/sunrise` | `sunrise` | Sunrise | Automated; live client unverified |
| `games/terraria` | `terraria` | Terraria | Automated; live client unverified |
| `games/rimworld` | `rimworld` | RimWorld | Automated; live client unverified |
| `games/ss14` | `ss14` | Space Station 14 | Automated; real server checks opt-in |
| `games/drg` | `drg` | Deep Rock Galactic | Automated; live client unverified |

## Unofficial modules

`unofficial/` holds local-only experiments that are deliberately outside the official catalogue and
the registry. They are not supported release artifacts. The first entry is
[`unofficial/hytale-offline`](unofficial/hytale-offline/README.md): a separate local-auth Hytale
module used for client testing without an account. The official `games/hytale` module remains the
account-only path and never patches the client.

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

## License

[MPL-2.0](LICENSE) for the modules and registries, CC-BY-4.0 for documentation. Third-party
notices remain in each game directory. See [LICENSING.md](LICENSING.md).
