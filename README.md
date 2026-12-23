# Rook Games

Official game modules for [Rook](https://github.com/rookstudio/rook). Each game owns its ecosystem, module, tests, package and child registry in one corner; the launcher stays game-free and discovers installed modules at startup.

**Status:** pre-release. External module development is experimental. Canonical support/verification list: [`rook/docs/support-matrix.md`](https://github.com/rookstudio/rook/blob/main/docs/support-matrix.md).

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

`games/hoyo` is the shared HoYo family library, not a game. Typical Steam + BepInEx/Thunderstore games are generated data packs in `rook-modules`, not compiled modules; a compiled module is only for behaviour the shared family cannot express.

## Layout

```text
games/<game>/
  src/                 ecosystem contracts and implementation
  modules/             startup module packaged separately
  tests/               unit and module tests
  registries/<game>/   source.json plus generated registry
  scripts/             game-local packaging helpers
```

## Adding a game

Follow [`docs/adding-a-game.md`](docs/adding-a-game.md): shared module model, signed grants/placement, `IGameStatus`, product page, logo policy, packaging, registry entries, tests and release checklist. Discuss a new official game before implementing it.

## Build

Prerequisites: sibling `rook`, `rook-core` and ReLib checkouts; .NET 10; Respect.CommandLine from NuGet.

```bash
./gate.sh                 # build, test, package every game, rebuild registries
./gate.sh --game hytale   # one corner
./scripts/package-all.sh  # package without the full gate
```

Packages land in `games/<game>/artifacts/modules/` and copy into `games/<game>/registries/`; registry JSON/archives are release artifacts ignored by Git. Every module builds against host contract 5 (`minHostApi: 5`); older-contract binaries are refused before load. Version rules: [`rook-core/docs/versioning.md`](https://github.com/rookstudio/rook-core/blob/main/docs/versioning.md).

## Registries and signing

The central index is published from the `registry` branch of [rook-registry](https://github.com/rookstudio/rook-registry); format/signing/release are owned by [`registry.md`](https://github.com/rookstudio/rook-registry/blob/main/docs/registry.md) and [`RELEASING.md`](https://github.com/rookstudio/rook-registry/blob/main/RELEASING.md). Local/community indexes work with `--registry <index.json|URL>` or `RL_REGISTRY`.

Official games publish from a `games-v*` tag via `.github/workflows/release.yml` in the protected `production` environment, checking `MODULE_SIGNING_KEY` against the embedded module anchor before packaging; `scripts/check-release-custody.sh` runs in `./gate.sh`.

## License

[MPL-2.0](LICENSE) for modules and registries, CC-BY-4.0 for documentation. See [LICENSING.md](LICENSING.md).
