# Rook Games

Official game modules for [Rook](https://github.com/rookstudio/rook). Each game owns its ecosystem,
module, tests, package and child registry in one self-contained corner. The launcher stays game-free
and discovers installed game modules at startup.

**Status:** pre-release. External module development is experimental. The canonical support and
verification list is [`rook/docs/support-matrix.md`](https://github.com/rookstudio/rook/blob/main/docs/support-matrix.md).

## Current compiled games

| Game | Module | Verification |
|---|---|---|
| Minecraft: Java Edition | `minecraft` | Live-tested (opt-in) |
| Hytale | `hytale` | Automated |
| Terraria | `terraria` | Automated |
| RimWorld | `rimworld` | Automated |
| Space Station 14 | `ss14` | Automated; real server checks opt-in |
| Sunrise | `sunrise` | Automated |
| Deep Rock Galactic | `drg` | Automated |
| Honkai Impact 3rd | `honkai` | Automated |
| Honkai: Star Rail | `hsr` | Automated |
| Genshin Impact | `genshin` | Automated |
| Zenless Zone Zero | `zzz` | Automated |

`games/hoyo` is the shared HoYo family library, not a game. Typical Steam + BepInEx/Thunderstore
games are generated data packs in `rook-modules`, not compiled modules here. A compiled module is
for behavior the shared family cannot express.

## Layout

```text
games/<game>/
  src/                    ecosystem contracts and implementation
  modules/                startup module packaged separately
  tests/                  unit and module tests
  registries/<game>/      source.json plus generated registry
  scripts/                game-local packaging helpers
```

## Adding a game

Follow [`docs/adding-a-game.md`](docs/adding-a-game.md): contract, `IGameStatus`, product page,
packaging, registry entries, tests and the real-logo policy. Discuss a new official game before
implementing it.

## Build

Prerequisites: sibling `rook`, `rook-core` and ReLib checkouts, .NET 10. Rook consumes
Respect.CommandLine from NuGet.

```bash
./gate.sh                 # build, test, package every game, rebuild registries
./gate.sh --game hytale   # one corner
./scripts/package-all.sh  # package without the full gate
```

Packages land in `games/<game>/artifacts/modules/` and are copied into
`games/<game>/registries/`. Registry JSON and archives are release artifacts and are ignored by Git.

Every module builds against host contract 4 (`minHostApi: 4`). An older-contract binary is refused
before load; rebuilding is part of a host contract bump. The version rules are in
[`rook-core/docs/versioning.md`](https://github.com/rookstudio/rook-core/blob/main/docs/versioning.md).

## Registries and signing

The central index is published from the `registry` branch of
[rook-registry](https://github.com/rookstudio/rook-registry). The format, signing and release
process are owned by [`rook-registry/docs/registry.md`](https://github.com/rookstudio/rook-registry/blob/main/docs/registry.md)
and [`rook-registry/RELEASING.md`](https://github.com/rookstudio/rook-registry/blob/main/RELEASING.md).
A local or community index works with `--registry <index.json|URL>` or `RL_REGISTRY`.

Official game modules are published from a `games-v*` tag by `.github/workflows/release.yml`. The
release job runs in the protected `production` environment, checks `MODULE_SIGNING_KEY` against the
embedded module anchor fingerprint before packaging, and `scripts/check-release-custody.sh` runs as
part of `./gate.sh`.

## License

[MPL-2.0](LICENSE) for modules and registries, CC-BY-4.0 for documentation. See
[LICENSING.md](LICENSING.md).
