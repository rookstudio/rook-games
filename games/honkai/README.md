# Honkai Impact 3rd

Honkai Impact 3rd is a Windows HoYoPlay client with a global branch and a separate Steam edition.
Rook owns **discovery**, the **mandatory-version check**, **read-only verification**, **diagnostics**
and a **screenshot index**; the official HoYoPlay launcher (or Steam for a Steam install) owns the
client files, the Sophon patch transport and the launch process.

The module is thin: `HonkaiGame.Descriptor` carries every HI3-specific fact and the behaviours live
in the shared [`games/hoyo`](../hoyo/README.md) library. The commands are mounted under
`rl honkai`; the launcher core does not reference the game.

## Descriptor facts

| Fact | Value |
|---|---|
| Ecosystem id | `eco:honkai` |
| HYP `biz` / branch `game.id` | `bh3_global` / `5TIVvvcwtM` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `BH3.exe` / `BH3_Data` |
| Local version | `config.ini` `[General] game_version` (raw) |
| Optional vendor document | `BH3_Data/app.info`, exactly two lines |
| Default roots | `%ProgramFiles%\HoYoPlay\games\Honkai Impact 3rd game` (modern HoYoPlay), then `%ProgramFiles%\Honkai Impact 3rd glb\Games`, then `%ProgramFiles%\Honkai Impact 3rd\Games` |
| Diagnostics | log folder `%USERPROFILE%\AppData\LocalLow\miHoYo\Honkai Impact 3rd` (newest `.log`/`.txt`), crash folder `...\Honkai Impact 3rd\Crashes`, and `config.ini` |
| Screenshots | `ScreenShot` under the install root (HYP `game_screenshot_dir`) |
| Steam app | `1671200` |
| Env override / settings namespace | `RL_HONKAI_DIR` / `honkai` |
| User data | `%LOCALAPPDATA%Low\miHoYo\Honkai Impact 3rd` |

## What rl owns

| Step | Behaviour |
|---|---|
| Setup | `rl honkai setup --game-dir DIR` validates and persists the explicit install root (the folder containing `BH3.exe`). `--clear` forgets it. Without one, discovery probes the modern HoYoPlay root, the two legacy roots, then `RL_HONKAI_DIR`. It never invents a path. |
| Local facts | The shared INI reader reports `game_version`, `channel`, `sub_channel`, `cps` and `sdk_version`. `app.info` shape is a warning, not a failure. |
| Update check | `rl game update check --game eco:honkai` reads the newest global HI3 tag from the public HYP `getGameBranches` endpoint, selecting `game.id == 5TIVvvcwtM`. A response without that branch is a `CheckFailed` refusal. `rl honkai setup --latest-version VERSION` pins the available version durably. |
| Mandatory gate | The check is `Mandatory` and the capability declares `RequiresCurrentVersion`, so the composed launch gate blocks a stale client under the strict policy and names the fix. |
| Verify | `rl game verify --game eco:honkai` checks the executable (present and larger than 64 KiB), `BH3_Data/`, `config.ini` readability, `game_version` and the two-line `app.info`. It reports `ChecksKind = "presence"` and a presence-only warning; a missing user-data folder is a warning. Verification never writes. |
| Diagnose | `rl diagnose --game eco:honkai --instance install` reads the verified log folder, crash folder and `config.ini`, tails them with a byte cap and reports stable `hoyo.log.*` findings. It never launches or reaches the network. |
| Captures | `rl captures list --game eco:honkai --instance install` indexes the `ScreenShot` folder; only suffixes the install actually contains are declared. |
| Play | `rl honkai play --allow-launch` runs the composed launch gate and hands off to the official HoYoPlay launcher, or to `steam://rungameid/1671200` for a Steam install. `--direct` starts `BH3.exe` itself and bypasses HoYoPlay's ACE/media setup; on a Steam install it refuses with `honkai.steam-direct-unsupported` and a next command. Without `--allow-launch` it only previews. |
| Update open | `rl honkai update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under the documented HoYoPlay roots, or the Steam client for a Steam install. A missing launcher is a named refusal. |

## What the official launcher owns

Rook does **not** download, patch, repair or replace Honkai Impact 3rd files. The patch transport
is Sophon chunks, so:

- `rl game update apply --game eco:honkai` always refuses with `NotOwned` and names
  `rl honkai update open --allow-launch` (after `ConfirmationRequired` / `DownloadNotAllowed` checks).
- `rl game repair --game eco:honkai` refuses with `NotOwned` and names the official launcher (or
  Steam's "Verify integrity of game files" for a Steam install).
- Opening the official launcher is the supported update path.

## Steam

A Steam install is detected through
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671200` (Windows only).
Rook reports it, never writes it, and hands launch and updates to Steam. The update check
short-circuits before any HYP request: it returns a store-owned result with no fabricated available
version and names `rl honkai update open --allow-launch`. Steam's build is never compared with the HYP global
branch.

## Commands

```text
rl honkai status
rl honkai setup --game-dir DIR
rl honkai setup --clear
rl honkai setup --latest-version VERSION
rl honkai setup --clear-latest-version
rl honkai play [--allow-launch [--direct]]
rl honkai update open --allow-launch
```

`rl game update list --check`, `rl game update check`, `rl game update apply`, `rl game verify` and
`rl game repair` discover the same `IGameUpdate`/`IGameVerify` capability from the module's single
`IGameStatus` contribution. There is no selectable version list, so `rl game versions list` answers
`game-update.versions-unavailable` honestly. Diagnostics and captures use the single `install`
instance: `rl diagnose --game eco:honkai --instance install` and
`rl captures list --game eco:honkai --instance install`.

## Durable state

Only two settings are written, each as its own journal-backed store entity under
`honkai.settings`: the explicit game directory and the latest-version override. No file in the
game directory is created or changed by a command.

## Tests

- `games/hoyo/tests/Re.Eco.HoYo.Tests`: shared INI, discovery, HYP branches/configs, launcher
  finder, update semantics (including the Steam short-circuit), refusal codes, presence verify,
  optional baseline, diagnostics/captures and per-game settings namespaces.
- `Re.Module.Honkai.Tests`: module conformance and routes, local status, the modern HoYoPlay
  discovery root, setup, mandatory Play refusal carrying the gate's `Next`, official-launcher
  hand-off, `--direct`, the Steam hand-off and `--direct` refusal, update open and read-only
  verification.

A live Windows client run, the actual Sophon patch and a real HoYoPlay installation are not
recorded; the automated rows use fake installs, a fake registry and a fake process starter.
