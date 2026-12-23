# HoYo family

Shared ecosystem and single compiled module for miHoYo/HoYoverse games on Windows: Genshin Impact, Honkai Impact 3rd, Honkai: Star Rail and Zenless Zone Zero. The launcher core references neither the games nor this library.

```text
games/hoyo/
  src/Re.Eco.HoYo/             shared family library (descriptor-driven behaviour)
  modules/Re.Module.HoYo/      one module `hoyo`: four descriptors + 16 commands
  tests/Re.Eco.HoYo.Tests/     shared library tests
  tests/Re.Module.HoYo.Tests/  module tests for all four descriptors and routes
  registries/hoyo/             one child registry (source.json + modules/hoyo.json)
  scripts/package-module.sh    packages the single `hoyo` module archive
  docs/{genshin,honkai,hsr,zzz}.md  per-game facts and behaviour
```

## Games and descriptors

| Game | Facts | Descriptor | Ecosystem | Command root | HYP `biz` / branch `game.id` | Env / settings |
|---|---|---|---|---|---|---|
| Genshin Impact | [`docs/genshin.md`](docs/genshin.md) | `GenshinGame.Descriptor` | `eco:genshin` | `genshin` | `hk4e_global` / `gopR6Cufr3` | `RL_GENSHIN_DIR` / `genshin` |
| Honkai Impact 3rd | [`docs/honkai.md`](docs/honkai.md) | `HonkaiGame.Descriptor` | `eco:honkai` | `honkai` | `bh3_global` / `5TIVvvcwtM` | `RL_HONKAI_DIR` / `honkai` |
| Honkai: Star Rail | [`docs/hsr.md`](docs/hsr.md) | `HsrGame.Descriptor` | `eco:hsr` | `hsr` | `hkrpg_global` / `4ziysqXOQ8` | `RL_HSR_DIR` / `hsr` |
| Zenless Zone Zero | [`docs/zzz.md`](docs/zzz.md) | `ZzzGame.Descriptor` | `eco:zzz` | `zzz` | `nap_global` / `U5hbdsT9W7` | `RL_ZZZ_DIR` / `zzz` |

Commands mount under `rl genshin|honkai|hsr|zzz` as `status`, `setup`, `play` and `update open` (`rl <root> ...`); update/verify/diagnose/captures use `--game eco:<title>`.

## One module, package, registry and grants

`module.json` declares one module `hoyo` (`kind: "game"`, `assembly: Re.Module.HoYo.dll`, entry `Re.Module.HoYo.HoYoModule`, `minHostApi: 5`, `packageFormat: 2`, version `0.1.0-pre`) contributing four `contributes.games` entries with roots `genshin`, `honkai`, `hsr` and `zzz`, plus the shared root `library` in `contributes.commandRoots` (a root is never declared in both). It declares the union of settings (`RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`) and 20 capabilities (`<root>:install|update|verify|play|launcher`).

`HoYoModule.Groups` exposes the four command groups and `Configure` registers every descriptor through `HoYoComposition.Register`. One signed `sandbox.grants.json` carries the union: state/cache, read roots `genshin-dir`/`honkai-dir`/`hsr-dir`/`zzz-dir`, runtime/user-config roots (`hoyoplay-dir`, `local-app-data`, `program-files`, `program-files-x86`, `user-profile`), HYP origin `sg-hyp-api.hoyoverse.com` (`/hyp/hyp-connect/api`) and the `steam-uri` launchable. One `scripts/package-module.sh` builds `Re.Module.HoYo` into the single child registry `registries/hoyo` (`source.json` + `modules/hoyo.json`). Ecosystem ids (`eco:genshin`, `eco:honkai`, `eco:hsr`, `eco:zzz`) and command roots stay per-title.

## What the library owns

| Piece | Behaviour |
|---|---|
| `HoYoGameDescriptor` | Only home for per-game facts: ecosystem id, HYP `biz`/branch `game.id`, region, API base, launcher id, executable, data folder, config file, optional vendor document, install-folder names, default roots, Steam app id, settings namespace, env var, user-data segments. |
| `HoYoConfig` | Tolerant INI reader: case-insensitive sections/keys, CRLF, quoted values, duplicate keys keep last, malformed lines skipped, raw versions (`x.y` accepted). |
| `HoYoVersionSource` | Public HYP client + `IArtifactSource`: `getGameBranches` selects descriptor `game.id`, returns `main.tag`; missing branch is `CheckFailed` (never regional guess). `getGameConfigs` parses launcher metadata (screenshot/log/crash facts). Metadata-only artifact (no `Download`); `getBuild` unused because Rook never downloads Sophon builds. |
| `HoYoDiscovery` | Explicit settings root first, then descriptor Program Files roots, then env var, then descriptor Steam uninstall entry. Nothing invented. |
| `HoYoInstall` | Identity via `Re.GameKit.InstallProbe` with declarative layout; `config.ini` parsing; optional vendor document. |
| `HoYoClientUpdate` | `IGameUpdate` for every title: mandatory HYP tag comparison for owned installs; Steam install short-circuits to store-owned result (`Source = steam`, no HYP request, no fabricated version) and names `rl <root> update open`; apply/repair refuse `NotOwned`; `RequiresCurrentVersion` true so strict policy blocks owned launch after failed check. |
| `HoYoClientVerify` | `IGameVerify`: structural findings (`missing`/`mismatch`/`unreadable`), `ChecksKind="presence"` with warning; optional `FileBaseline` adds file evidence; never pretends a manifest exists. |
| `HoYoDiagnostics` | `IDiagnostics`: declares HYP-verified log/crash/install files for `install` instance, bounded tails, redacts UIDs/tokens, stable `hoyo.log.*` causes; read-only, no launch/network. |
| `HoYoCaptureSource` | `ICaptureSource`: declares HYP-verified screenshot folder for `install`; only suffixes the install actually contains. |
| `HoYoLauncherFinder` | Locates `HYP.exe`/`Launcher.exe` under `RL_HOYOPLAY_DIR`, `%ProgramFiles%\HoYoPlay`, `%ProgramFiles(x86)%\HoYoPlay`, `%LOCALAPPDATA%\Programs\HoYoPlay`, `%LOCALAPPDATA%\HoYoPlay`. |
| `HoYoOperations` | Four use cases (`status`, `setup`, `play`, `update open`) + payload views. Play defaults to official launcher/Steam handoff; `--direct` starts game exe and states it bypasses HoYoPlay ACE/media setup, refusing Steam install with `<root>.steam-direct-unsupported` + next command. Composed `IGameLaunchGate` runs first; host without it falls back to `IGameUpdateGate`. |
| `HoYoComposition` | Wires graph from `HttpClient`, `IStore`, `IPlatformEnvironment`, `ModuleOptions` and optional gates; registers game contribution and plugin. |

## What the module owns

All four descriptors (`GenshinGame`, `HonkaiGame`, `HsrGame`, `ZzzGame`) and their four `[Command("re.product/<root>.<path>", ...)]` declarations per root (16 commands total) whose bodies are one-line adapters over `IHoYoOperations`; `module.json`, the single `sandbox.grants.json`, registry entry and tests. If a second game needs a branch inside the library, the fix is a descriptor member, not a game check.

## Update and launch semantics

HoYoPlay updates before starting and online services refuse stale clients, so checks are mandatory. All use Sophon/chunk transport; Rook never patches/repairs the install (`rl game update apply`/`rl game repair` refuse `NotOwned` and name launcher handoff). `CanLaunch=true`, `SupervisesProcess=false`: Play hands off to HoYoPlay or Steam, so Rook cannot supervise/report exit code; after handoff it begins an external play session watched by the known process name. Steam installs are store-owned (no HYP request/fabricated version, names `rl <root> update open`). `--direct` refuses Steam installs (`<root>.steam-direct-unsupported`) and starts the game exe only on Windows. `verify` is presence-only by design (no per-file manifest), read-only (no fetch/write).

## Tests

`games/hoyo/tests/Re.Eco.HoYo.Tests` exercises generic descriptor-driven code with a test descriptor and temporary installs (HYP branches/configs, INI, discovery, launcher finder, update semantics incl. Steam short-circuit, refusal codes, verify/diagnostics/captures, per-game settings). `games/hoyo/tests/Re.Module.HoYo.Tests` covers the single module from four game profiles: descriptor facts, conformance/routes, module group and payload metadata, local status/setup, HYP tags, mandatory Play refusals, handoffs, `--direct`, update open, presence verify, `NotOwned` apply, diagnostics/captures and guest runtime. No live Windows client/Sophon/HoYoPlay run is recorded; automated rows use fake installs, HYP responses and process starters.
