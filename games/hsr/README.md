# Honkai: Star Rail

Honkai: Star Rail is a Windows HoYoPlay client with a global branch. Rook owns **discovery**, the
**mandatory-version check**, **read-only presence verification**, **diagnostics** and a
**screenshot index**; the official HoYoPlay launcher owns the client files, the Sophon patch
transport and the launch process.

The module is thin: `HsrGame.Descriptor` carries every HSR-specific fact and the behaviours live in
the shared [`games/hoyo`](../hoyo/README.md) library. The commands are mounted under `rl hsr`; the
launcher core does not reference the game.

## Verified facts

Sources: live HoYoPlay `getGameBranches`/`getGameConfigs` (`launcher_id=VYTpXlbWo8`), Starward's
generic HoYo install reader, and a public HSR manual-install guide. The full record is in the
wave-5 fact sheet; the descriptor is the code truth.

| Fact | Value |
|---|---|
| Ecosystem id | `eco:hsr` |
| HYP `biz` / branch `game.id` | `hkrpg_global` / `4ziysqXOQ8` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `StarRail.exe` / `StarRail_Data` |
| Local version | `config.ini` `[General] game_version` (raw; lowercase `[general]` occurs in the wild and the reader is case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\Star Rail Games` (confirmed by the live HYP `installation_dir`) |
| Diagnostics | `Player.log` / `output_log.txt` under `%USERPROFILE%\AppData\LocalLow\COGNOSPHERE\Star Rail`, crash files under `%LOCALAPPDATA%\Temp\COGNOSPHERE\Star Rail`, and `config.ini` |
| Screenshots | `StarRail_Data/ScreenShots` under the install root (HYP `game_screenshot_dir`) |
| Env override / settings namespace | `RL_HSR_DIR` / `hsr` |
| User data | `%LOCALAPPDATA%Low\COGNOSPHERE\Star Rail` |
| Steam app | none verified — the descriptor has no Steam app id and the Steam path is inactive |

Two facts are deliberately **not** guessed:

- `StarRail_Data/app.info` is not a verified part of the layout, so HSR declares no app-info check
  and verification never looks for it.
- No Steam edition could be verified, so there is no Steam registry key, hand-off URL or not-owned
  Steam branch for HSR. If a Steam edition appears, adding its app id to the descriptor is the
  whole change.

## What rl owns

| Step | Behaviour |
|---|---|
| Setup | `rl hsr setup --game-dir DIR` validates and persists the explicit install root (the folder containing `StarRail.exe`). `--clear` forgets it. Without one, discovery probes the HoYoPlay games root, then `RL_HSR_DIR`. It never invents a path. |
| Local facts | The shared INI reader reports `game_version`, `channel`, `sub_channel`, `cps` and `sdk_version`. |
| Update check | `rl game update check --game eco:hsr` reads the newest global HSR tag from the public HYP `getGameBranches` endpoint, selecting `game.id == 4ziysqXOQ8`. A response without that branch is a `CheckFailed` refusal. `rl hsr setup --latest-version VERSION` pins the available version durably. |
| Mandatory gate | The check is `Mandatory` and the capability declares `RequiresCurrentVersion`, so the composed launch gate blocks a stale client under the strict policy and names the fix. |
| Verify | `rl game verify --game eco:hsr` checks the executable (present and larger than 64 KiB), `StarRail_Data/`, `config.ini` readability and `game_version`. It reports `ChecksKind = "presence"` and a presence-only warning; a missing user-data folder is a warning. Verification never writes. |
| Diagnose | `rl diagnose --game eco:hsr --instance install` reads the verified `Player.log`/`output_log.txt`, crash files and `config.ini`, tails them with a byte cap and reports stable `hoyo.log.*` findings. It never launches or reaches the network. |
| Captures | `rl captures list --game eco:hsr --instance install` indexes `StarRail_Data/ScreenShots`; only image suffixes the install actually contains are declared. |
| Play | `rl hsr play --allow-launch` runs the composed launch gate and hands off to the official HoYoPlay launcher. `--direct` starts `StarRail.exe` itself and bypasses HoYoPlay's ACE/media setup. Without `--allow-launch` it only previews. |
| Update open | `rl hsr update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under the documented HoYoPlay roots. A missing launcher is a named refusal. |

## What the official launcher owns

Rook does **not** download, patch, repair or replace Honkai: Star Rail files. The patch transport is
Sophon chunks, so `rl game update apply` and `rl game repair` refuse `NotOwned` and name
`rl hsr update open --allow-launch`. Opening the official launcher is the supported update path.

## Commands

```text
rl hsr status
rl hsr setup --game-dir DIR
rl hsr setup --clear
rl hsr setup --latest-version VERSION
rl hsr setup --clear-latest-version
rl hsr play [--allow-launch [--direct]]
rl hsr update open --allow-launch
```

There is no selectable version list, so `rl game versions list --game eco:hsr` answers
`game-update.versions-unavailable` honestly. Diagnostics and captures use the single `install`
instance: `rl diagnose --game eco:hsr --instance install` and
`rl captures list --game eco:hsr --instance install`.

## Durable state

Only two settings are written, each as its own journal-backed store entity under `hsr.settings`:
the explicit game directory and the latest-version override. No file in the game directory is
created or changed by a command.

## Tests

- `games/hoyo/tests/Re.Eco.HoYo.Tests` covers the shared code, including diagnostics/captures on a
  temporary install and the HYP `getGameConfigs` screenshot/log/crash parsing.
- `Re.Module.Hsr.Tests`: descriptor facts, conformance and routes, local status, setup, HYP branch
  tag, mandatory Play refusal, official-launcher hand-off, `--direct`, update open, presence
  verification (no invented `app.info`), `NotOwned` apply, and the
  `IDiagnostics`/`ICaptureSource` registration.

No real HSR client, live Windows launch or Sophon patch was run: the automated rows use a fake
install, a fake public HYP response and a fake process starter.
