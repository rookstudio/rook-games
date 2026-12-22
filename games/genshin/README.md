# Genshin Impact

Genshin Impact is a Windows HoYoPlay client with a global branch. Rook owns **discovery**, the
**mandatory-version check**, **read-only presence verification**, **diagnostics** and a
**screenshot index**; the official HoYoPlay launcher owns the client files, the Sophon patch
transport and the launch process.

The module is thin: `GenshinGame.Descriptor` carries every Genshin-specific fact and the behaviours
live in the shared [`games/hoyo`](../hoyo/README.md) library. The commands are mounted under
`rl genshin`; the launcher core does not reference the game.

## Verified facts

Sources: live HoYoPlay `getGameBranches`/`getGameConfigs` (`launcher_id=VYTpXlbWo8`, fetched
2026-12-11), the HoYoShade client-identification guide (`config.ini` in the game folder with
`[General] cps/game_version`) and the shared HoYoPlay games layout. The descriptor is the code
truth.

| Fact | Value |
|---|---|
| Ecosystem id | `eco:genshin` |
| HYP `biz` / branch `game.id` | `hk4e_global` / `gopR6Cufr3` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `GenshinImpact.exe` / `GenshinImpact_Data` (the CN build uses `YuanShen.exe`, which this global descriptor does not claim) |
| Local version | `config.ini` `[General] game_version` (raw; the reader is case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\Genshin Impact game` (live `installation_dir`) |
| Env override / settings namespace | `RL_GENSHIN_DIR` / `genshin` |
| User data | `%LOCALAPPDATA%Low\miHoYo\Genshin Impact` |
| Diagnostics | `output_log.txt` under `%USERPROFILE%\AppData\LocalLow\miHoYo\Genshin Impact`, `driverError.log` at the install root, and `mihoyocrash` files/folders under `%LOCALAPPDATA%\Temp`; the version document is also a source |
| Screenshots | `ScreenShot` under the install root (HYP `game_screenshot_dir`) |
| Steam app | none — Genshin ships through HoYoPlay and the Epic Games Store, not Steam |

One fact is deliberately **not** guessed: `GenshinImpact_Data/app.info` is not a verified part of
this layout with a known document format, so the descriptor declares no app-info check and
verification never looks for it.

## What rl owns

| Step | Behaviour |
|---|---|
| Setup | `rl genshin setup --game-dir DIR` validates and persists the explicit install root (the folder containing `GenshinImpact.exe`). `--clear` forgets it. Without one, discovery probes the HoYoPlay games root, then `RL_GENSHIN_DIR`. It never invents a path. |
| Local facts | The shared INI reader reports `game_version`, `channel`, `sub_channel`, `cps` and `sdk_version`. |
| Update check | `rl game update check --game eco:genshin` reads the newest global tag from the public HYP `getGameBranches` endpoint, selecting `game.id == gopR6Cufr3`. A response without that branch is a `CheckFailed` refusal. `rl genshin setup --latest-version VERSION` pins the available version durably. |
| Mandatory gate | The check is `Mandatory` and the capability declares `RequiresCurrentVersion`, so the composed launch gate blocks a stale client under the strict policy and names the fix. |
| Verify | `rl game verify --game eco:genshin` checks the executable (present and larger than 64 KiB), `GenshinImpact_Data/`, `config.ini` readability and `game_version`. It reports `ChecksKind = "presence"` and a presence-only warning; a missing user-data folder is a warning. Verification never writes. |
| Diagnose | `rl diagnose --game eco:genshin --instance install` reads the verified `output_log.txt`, `driverError.log`, crash files and `config.ini`, tails them with a byte cap and reports stable `hoyo.log.*` findings. It never launches or reaches the network. |
| Captures | `rl captures list --game eco:genshin --instance install` indexes the `ScreenShot` folder. Only image suffixes the install actually contains are declared. |
| Play | `rl genshin play --allow-launch` runs the composed launch gate and hands off to the official HoYoPlay launcher. `--direct` starts `GenshinImpact.exe` itself and bypasses HoYoPlay's anti-cheat and media setup. Without `--allow-launch` it only previews. |
| Update open | `rl genshin update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under the documented HoYoPlay roots. A missing launcher is a named refusal. |

## What the official launcher owns

Rook does **not** download, patch, repair or replace Genshin Impact files. The patch transport is
Sophon chunks, so `rl game update apply` and `rl game repair` refuse `NotOwned` and name
`rl genshin update open --allow-launch`. Opening the official launcher is the supported update path.

## Commands

```text
rl genshin status
rl genshin setup --game-dir DIR
rl genshin setup --clear
rl genshin setup --latest-version VERSION
rl genshin setup --clear-latest-version
rl genshin play [--allow-launch [--direct]]
rl genshin update open --allow-launch
```

There is no selectable version list, so `rl game versions list --game eco:genshin` answers
`game-update.versions-unavailable` honestly. Diagnostics and captures use the single
`install` instance: `rl diagnose --game eco:genshin --instance install` and
`rl captures list --game eco:genshin --instance install`.

## Durable state

Only two settings are written, each as its own journal-backed store entity under `genshin.settings`:
the explicit game directory and the latest-version override. No file in the game directory is
created or changed by a command.

## Tests

- `games/hoyo/tests/Re.Eco.HoYo.Tests` covers the shared code, including diagnostics/captures on a
  temporary install and the HYP `getGameConfigs` screenshot/log/crash parsing.
- `Re.Module.Genshin.Tests`: descriptor facts, conformance and routes, local status, setup, HYP
  branch tag, mandatory Play refusal, official-launcher hand-off, `--direct`, update open, presence
  verification, `NotOwned` apply, and the `IDiagnostics`/`ICaptureSource` registration.

No real Genshin Impact client, live Windows launch or Sophon patch was run: the automated rows use
a fake install, a fake public HYP response and a fake process starter.
