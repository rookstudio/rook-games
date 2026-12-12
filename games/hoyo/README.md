# HoYo family

The shared ecosystem for miHoYo/HoYoverse games on Windows. It owns every behaviour that is the
same between them, and a game module contributes only a **descriptor** plus four declarative
commands. The launcher core references neither the games nor this library.

```text
games/hoyo/src/Re.Eco.HoYo   the shared family library (no module of its own)
games/honkai                 Honkai Impact 3rd  -> descriptor + commands
games/hsr                    Honkai: Star Rail   -> descriptor + commands
```

## What the library owns

| Piece | Behaviour |
|---|---|
| `HoYoGameDescriptor` | The only place a per-game fact lives: ecosystem id, HYP `biz` and branch `game.id`, region, API base, launcher id, executable, data folder, config file, optional vendor document, install-folder names, default roots, Steam app id, settings namespace, environment variable and user-data segments. |
| `HoYoConfig` | The tolerant INI reader: case-insensitive sections/keys, CRLF, quoted values, duplicate keys keep the last, malformed lines are skipped, versions stay raw (`x.y` accepted). |
| `HoYoVersionSource` | The public HYP client and an `IArtifactSource`: `getGameBranches` selects `game.id` from the descriptor and returns `main.tag`; a response without it is `CheckFailed`, never a regional guess. `getGameConfigs` parses the launcher's launch metadata. The artifact is metadata-only (no `Download`); `getBuild` is not used because Rook never downloads a Sophon build. |
| `HoYoDiscovery` | Explicit settings root first, then the descriptor's Program Files roots, then its environment variable, then the descriptor's Steam uninstall entry. Nothing is invented. |
| `HoYoInstall` | Identity through `Re.GameKit.InstallProbe` with the descriptor's declarative layout; `config.ini` parsing; optional vendor document. |
| `HoYoClientUpdate` | `IGameUpdate` for both games: mandatory HYP tag comparison, Steam never compared, apply/repair refuse `NotOwned` and name `rl <root> update open`. `RequiresCurrentVersion` is true so the strict policy can block a launch on a failed check. |
| `HoYoClientVerify` | `IGameVerify`: structural findings with `missing`/`mismatch`/`unreadable` kinds, `ChecksKind = "presence"`, warnings when only presence is checked. An optional `FileBaseline` set (recorded with `Re.GameKit.FileBaseline`) adds file evidence; the library never pretends a manifest exists. |
| `HoYoLauncherFinder` | Locates `HYP.exe`/`Launcher.exe` under `RL_HOYOPLAY_DIR`, `%ProgramFiles%\HoYoPlay`, `%ProgramFiles(x86)%\HoYoPlay`, `%LOCALAPPDATA%\Programs\HoYoPlay`, `%LOCALAPPDATA%\HoYoPlay`. |
| `HoYoOperations` | The four use cases (`status`, `setup`, `play`, `update open`) and their payload views. Play's default is a hand-off to the official launcher (or Steam); `--direct` starts the game executable and says it bypasses HoYoPlay's ACE/media setup. The composed `IGameLaunchGate` runs before either path; a host without it falls back to `IGameUpdateGate`. |
| `HoYoComposition` | Wires the graph from `HttpClient`, `IStore`, `IPlatformEnvironment`, `ModuleOptions` and the optional gates, then registers the game contribution and the plugin. |

## What a game module owns

- One descriptor (`HonkaiGame`, `HsrGame`).
- Four `[Command("re.product/<root>.<path>", ...)]` declarations whose bodies are one-line
  adapters over `IHoYoOperations`.
- `module.json`, its registry entry and its tests.

If a second game ever needs a branch inside the shared library, the fix is a descriptor member,
not a game check.

## Update and launch semantics

HoYoPlay updates a client before it starts the game and the online services refuse a stale one, so
the check is mandatory. Both games use Sophon/chunk transport; Rook never patches or repairs the
install. `rl game update apply` / `rl game repair` refuse `NotOwned` and name the launcher hand-off.

`verify` is presence-only by design: a HoYo install has no per-file manifest. Read-only means no
fetch and no write.

There is no selectable version list: the ecosystem publishes one `main` branch, so neither module
implements `IGameVersions` and `rl game versions list` honestly answers
`game-update.versions-unavailable`.

## Tests

`games/hoyo/tests/Re.Eco.HoYo.Tests` exercises the generic descriptor-driven code with a test
descriptor. Each game's module tests assert that game's descriptor facts and routes. Live values
and their sources are recorded in `wave5-hoyo-facts.md` (local research artifact) and summarized in
each game README.
