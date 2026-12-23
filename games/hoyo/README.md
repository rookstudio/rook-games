# HoYo family

Shared ecosystem for miHoYo/HoYoverse games on Windows. The library owns behaviour common to the family; game modules contribute only a **descriptor** plus four declarative commands. The launcher core references neither the games nor this library.

```text
games/hoyo/src/Re.Eco.HoYo   shared family library (no module of its own)
games/honkai                 Honkai Impact 3rd -> descriptor + commands
games/hsr                    Honkai: Star Rail  -> descriptor + commands
games/genshin                Genshin Impact     -> descriptor + commands
games/zzz                    Zenless Zone Zero  -> descriptor + commands
```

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

## What a game module owns

One descriptor (`GenshinGame`, `HonkaiGame`, `HsrGame`, `ZzzGame`); four `[Command("re.product/<root>.<path>", ...)]` declarations whose bodies are one-line adapters over `IHoYoOperations`; `module.json`, registry entry and tests. If a second game needs a branch inside the library, the fix is a descriptor member, not a game check.

## Update and launch semantics

HoYoPlay updates before starting and online services refuse stale clients, so checks are mandatory. All use Sophon/chunk transport; Rook never patches/repairs the install (`rl game update apply`/`rl game repair` refuse `NotOwned` and name launcher handoff). `CanLaunch=true`, `SupervisesProcess=false`: Play hands off to HoYoPlay or Steam, so Rook cannot supervise/report exit code; after handoff it begins an external play session watched by the known process name. Steam installs are store-owned (no HYP request/fabricated version, names `rl <root> update open`). `--direct` refuses Steam installs (`<root>.steam-direct-unsupported`) and starts the game exe only on Windows. `verify` is presence-only by design (no per-file manifest), read-only (no fetch/write). There is no selectable version list: one `main` branch, no `IGameVersions`; `rl game versions list` answers `game-update.versions-unavailable`.

## Tests

`games/hoyo/tests/Re.Eco.HoYo.Tests` exercises generic descriptor-driven code with a test descriptor and temporary installs (HYP branches/configs, INI, discovery, launcher finder, update semantics incl. Steam short-circuit, refusal codes, verify/diagnostics/captures, per-game settings). Each game module's tests assert its descriptor facts and routes. Live Windows client/Sophon/HoYoPlay runs are not recorded; automated rows use fake installs/HYP responses/process starter.
