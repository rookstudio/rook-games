# Genshin Impact

Windows HoYoPlay client (global branch). Rook owns discovery, mandatory-version check, read-only presence verification, diagnostics and screenshot index; the official HoYoPlay launcher owns client files, Sophon patch transport and launch. `GenshinGame.Descriptor` carries facts; behaviour lives in shared [`games/hoyo`](../hoyo/README.md); commands mount under `rl genshin`.

## Verified facts

| Fact | Value |
|---|---|
| Ecosystem id | `eco:genshin` |
| HYP `biz` / branch `game.id` | `hk4e_global` / `gopR6Cufr3` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `GenshinImpact.exe` / `GenshinImpact_Data` (CN `YuanShen.exe` not claimed) |
| Local version | `config.ini` `[General] game_version` (raw; reader case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\Genshin Impact game` |
| Env / settings | `RL_GENSHIN_DIR` / `genshin` |
| User data | `%LOCALAPPDATA%Low\miHoYo\Genshin Impact` |
| Diagnostics | `output_log.txt` under `%USERPROFILE%\AppData\LocalLow\miHoYo\Genshin Impact`, `driverError.log` at install root, `mihoyocrash` files/folders under `%LOCALAPPDATA%\Temp`; version document also a source |
| Screenshots | `ScreenShot` under install root |
| Steam app | none (HoYoPlay and Epic Games Store) |

`GenshinImpact_Data/app.info` is not a verified layout/document, so no app-info check exists.

## Behaviour

| Step | Behaviour |
|---|---|
| Setup | `rl genshin setup --game-dir DIR` validates/persists root containing `GenshinImpact.exe`; `--clear` forgets; `--latest-version VERSION` pins available version durably; `--clear-latest-version` clears. Without explicit root, discovery probes HoYoPlay games root then `RL_GENSHIN_DIR`; never invents a path. Local facts from shared INI reader (`game_version`, `channel`, `sub_channel`, `cps`, `sdk_version`). |
| Update check | `rl game update check --game eco:genshin` reads newest global tag from public HYP `getGameBranches`, selecting `game.id == gopR6Cufr3`; missing branch is `CheckFailed`. Check is `Mandatory` with `RequiresCurrentVersion`; strict launch gate blocks stale clients and names the fix. |
| Verify | `rl game verify --game eco:genshin` checks exe (present, >64 KiB), `GenshinImpact_Data/`, `config.ini` readability and `game_version`; `ChecksKind="presence"` with presence-only warning; missing user-data is warning; never writes. |
| Diagnose | `rl diagnose --game eco:genshin --instance install` reads `output_log.txt`, `driverError.log`, crash files, `config.ini` with byte-capped tails and stable `hoyo.log.*` findings; no launch/network. |
| Captures | `rl captures list --game eco:genshin --instance install` indexes `ScreenShot`; only suffixes present. |
| Play | `rl genshin play --allow-launch` runs composed launch gate and hands off to HoYoPlay; `--direct` starts `GenshinImpact.exe` and bypasses anti-cheat/media setup; preview without `--allow-launch`. `rl genshin update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under documented roots; missing launcher is named refusal. |

Rook does not download/patch/repair/replace files: `rl game update apply`/`rl game repair` refuse `NotOwned` and name `rl genshin update open --allow-launch`.

```text
rl genshin status
rl genshin setup --game-dir DIR | --clear | --latest-version VERSION | --clear-latest-version
rl genshin play [--allow-launch [--direct]]
rl genshin update open --allow-launch
```

No selectable version list (`game-update.versions-unavailable`). Durable state: only explicit game directory and latest-version override, each a journal-backed store entity under `genshin.settings`; no game-directory writes.

Tests: `games/hoyo/tests/Re.Eco.HoYo.Tests` (shared) and `Re.Module.Genshin.Tests` (descriptor facts, conformance/routes, local status, setup, HYP tag, mandatory Play refusal, handoff, `--direct`, update open, presence verify, `NotOwned` apply, diagnostics/captures). No real client/live launch/Sophon run; automated rows use fake install, HYP response and process starter.
