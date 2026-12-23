# Rook Games

Official game modules for [Rook](https://github.com/rookstudio/rook). Each game or shared family owns its ecosystem, module, tests, package and child registry in one corner; the launcher stays game-free and discovers installed modules at startup.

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
| Honkai Impact 3rd | `hoyo` | Automated |
| Honkai: Star Rail | `hoyo` | Automated |
| Genshin Impact | `hoyo` | Automated |
| Zenless Zone Zero | `hoyo` | Automated |

Eight compiled modules cover 11 titles: seven single-game modules (`minecraft`, `hytale`, `terraria`, `rimworld`, `ss14`, `sunrise`, `drg`) and the descriptor-driven HoYo family module `hoyo` (four `contributes.games` entries and command roots). Typical Steam + BepInEx/Thunderstore games are generated data packs in `rook-modules`, not compiled modules; a compiled module is only for behaviour the shared family cannot express.

## Layout

```text
games/<game-or-family>/
  src/                 ecosystem contracts and implementation
  modules/             startup module packaged separately
  tests/               unit and module tests
  registries/<id>/     source.json plus generated registry
  scripts/             packaging helpers
```

A compiled module normally covers one game in its own corner (`games/<game>`). A shared descriptor-driven family is one corner with one module: [`games/hoyo`](games/hoyo/README.md) holds the shared library, module `hoyo`, registry and grants union for Genshin Impact, Honkai Impact 3rd, Honkai: Star Rail and Zenless Zone Zero, with per-title facts in [`games/hoyo/docs/`](games/hoyo/docs/). `package-all.sh` skips shared directories without `modules/`.

## Adding a game

Follow [`docs/adding-a-game.md`](docs/adding-a-game.md): shared module model, signed grants/placement, `IGameStatus`, product page, logo policy, packaging, registry entries, tests and release checklist. Discuss a new official game before implementing it.

## Build

Prerequisites: sibling `rook`, `rook-core` and ReLib checkouts; .NET 10; Respect.CommandLine from NuGet.

```bash
./gate.sh                 # build, test, package every game, rebuild registries
./gate.sh --game hytale   # one single-game corner
./gate.sh --game hoyo     # unified HoYo family module (no per-title genshin/honkai/hsr/zzz corners)
./scripts/package-all.sh  # package without the full gate
```

Packages land in `games/<id>/artifacts/modules/` and regenerate `games/<id>/registries/<registry>/`; registry JSON/archives are release artifacts ignored by Git. Every module builds against host contract 5 (`minHostApi: 5`); older-contract binaries are refused before load. Version rules: [`rook-core/docs/versioning.md`](https://github.com/rookstudio/rook-core/blob/main/docs/versioning.md).

## Registries and signing

The central index is published from the `registry` branch of [rook-registry](https://github.com/rookstudio/rook-registry); format/signing/release are owned by [`registry.md`](https://github.com/rookstudio/rook-registry/blob/main/docs/registry.md) and [`RELEASING.md`](https://github.com/rookstudio/rook-registry/blob/main/RELEASING.md). Local/community indexes work with `--registry <index.json|URL>` or `RL_REGISTRY`.

Official games publish from a `games-v*` tag via `.github/workflows/release.yml` in the protected `production` environment, checking `MODULE_SIGNING_KEY` against the embedded module anchor before packaging; `scripts/check-release-custody.sh` runs in `./gate.sh`.

## License

[MPL-2.0](LICENSE) for modules and registries, CC-BY-4.0 for documentation. See [LICENSING.md](LICENSING.md).
