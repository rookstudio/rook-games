# Honkai: Star Rail

Windows HoYoPlay client (global branch). Rook owns discovery, mandatory-version check, read-only presence verification, diagnostics and screenshot index; HoYoPlay owns client files, Sophon transport and launch. `HsrGame.Descriptor` carries facts; behaviour lives in [`games/hoyo`](../hoyo/README.md); commands mount under `rl hsr`.

## Verified facts

| Fact | Value |
|---|---|
| Ecosystem id | `eco:hsr` |
| HYP `biz` / branch `game.id` | `hkrpg_global` / `4ziysqXOQ8` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `StarRail.exe` / `StarRail_Data` |
| Local version | `config.ini` `[General] game_version` (raw; lowercase `[general]` occurs; reader case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\Star Rail Games` |
| Diagnostics | `Player.log` / `output_log.txt` under `%USERPROFILE%\AppData\LocalLow\COGNOSPHERE\Star Rail`, crash files under `%LOCALAPPDATA%\Temp\COGNOSPHERE\Star Rail`, `config.ini` |
| Screenshots | `StarRail_Data/ScreenShots` under install root |
| Env / settings | `RL_HSR_DIR` / `hsr` |
| User data | `%LOCALAPPDATA%Low\COGNOSPHERE\Star Rail` |
| Steam app | none verified (Steam path inactive) |

Not guessed: `StarRail_Data/app.info` is unverified, so no app-info check; no verified Steam edition, so no Steam registry key/URL/branch (adding an app id to the descriptor would be the whole change).

## Behaviour

| Step | Behaviour |
|---|---|
| Setup | `rl hsr setup --game-dir DIR` validates/persists root containing `StarRail.exe`; `--clear`; `--latest-version VERSION`; `--clear-latest-version`. Discovery: explicit, HoYoPlay games root, then `RL_HSR_DIR`. INI reader reports `game_version`, `channel`, `sub_channel`, `cps`, `sdk_version`. |
| Update check | `rl game update check --game eco:hsr` selects `game.id == 4ziysqXOQ8` from public HYP `getGameBranches`; missing branch `CheckFailed`; mandatory (`RequiresCurrentVersion`). |
| Verify | Checks exe (>64 KiB), `StarRail_Data/`, `config.ini` readability, `game_version`; `ChecksKind="presence"` warning; missing user-data warning; read-only. |
| Diagnose / captures | Bounded redacted diagnostics from `Player.log`/`output_log.txt`, crash files + `config.ini` (`hoyo.log.*`); captures index `StarRail_Data/ScreenShots` (only present suffixes). |
| Play | `rl hsr play --allow-launch` runs launch gate and hands off to HoYoPlay; `--direct` starts `StarRail.exe` bypassing ACE/media setup; preview without `--allow-launch`. `rl hsr update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under documented roots; missing launcher is named refusal. `update apply`/`repair` refuse `NotOwned` and name update open. |

```text
rl hsr status
rl hsr setup --game-dir DIR | --clear | --latest-version VERSION | --clear-latest-version
rl hsr play [--allow-launch [--direct]]
rl hsr update open --allow-launch
```

No version list (`game-update.versions-unavailable`). Diagnostics/captures use `install` instance (`rl diagnose --game eco:hsr --instance install`, `rl captures list --game eco:hsr --instance install`). Durable state: explicit directory + latest-version override in journal-backed `hsr.settings`; no game-directory writes.

Tests: `Re.Eco.HoYo.Tests` (shared) and `Re.Module.Hsr.Tests` (descriptor, conformance/routes, local status, setup, HYP tag, mandatory Play refusal, handoff, `--direct`, update open, presence verify with no invented app.info, `NotOwned` apply, diagnostics/captures). No live client/launch/Sophon run; automated rows use fakes.
