# Zenless Zone Zero

Windows HoYoPlay client (global branch). Rook owns discovery, mandatory-version check, read-only presence verification, diagnostics and screenshot index; HoYoPlay owns client files, Sophon transport and launch. `ZzzGame.Descriptor` carries facts; behaviour lives in [`games/hoyo`](../hoyo/README.md); commands mount under `rl zzz`.

## Verified facts

| Fact | Value |
|---|---|
| Ecosystem id | `eco:zzz` |
| HYP `biz` / branch `game.id` | `nap_global` / `U5hbdsT9W7` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `ZenlessZoneZero.exe` / `ZenlessZoneZero_Data` |
| Local version | `config.ini` `[General] game_version` (raw; reader case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\ZenlessZoneZero Game` |
| Diagnostics | log folder `%USERPROFILE%\AppData\LocalLow\miHoYo\ZenlessZoneZero` (newest `.log`/`.txt`), crash folder `%LOCALAPPDATA%\Temp\miHoYo\ZenlessZoneZero\Crashes`, `config.ini` |
| Screenshots | `ScreenShot` under install root |
| Env / settings | `RL_ZZZ_DIR` / `zzz` |
| User data | no generic root claimed (LocalLow company folder differs between global/CN); diagnostics reads HYP global log folder read-only |
| Steam app | none claimed (Steam ships since 2026-06-17, but library layout/uninstall key unverified; shared Steam path inactive) |

Not guessed: `ZenlessZoneZero_Data/app.info` exists in a published listing but its two-line format is documented only for Honkai Impact 3rd, so no app-info check; Microsoft Store build does not use HoYoPlay, so no store path claimed.

## Behaviour

| Step | Behaviour |
|---|---|
| Setup | `rl zzz setup --game-dir DIR` validates/persists root containing `ZenlessZoneZero.exe`; `--clear`; `--latest-version VERSION`; `--clear-latest-version`. Discovery: explicit, HoYoPlay games root, then `RL_ZZZ_DIR`. INI reader reports `game_version`, `channel`, `sub_channel`, `cps`, `sdk_version`. |
| Update check | `rl game update check --game eco:zzz` selects `game.id == U5hbdsT9W7` from public HYP `getGameBranches`; missing branch `CheckFailed`; mandatory (`RequiresCurrentVersion`). |
| Verify | Checks exe (>64 KiB), `ZenlessZoneZero_Data/`, `config.ini` readability, `game_version`; `ChecksKind="presence"` warning; read-only. |
| Diagnose / captures | Bounded redacted diagnostics from log/crash folders + `config.ini` (`hoyo.log.*`); captures index `ScreenShot` (only present suffixes). |
| Play | `rl zzz play --allow-launch` runs launch gate and hands off to HoYoPlay; `--direct` starts `ZenlessZoneZero.exe` bypassing anti-cheat/media setup; preview without `--allow-launch`. `rl zzz update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under documented roots; missing launcher is named refusal. `update apply`/`repair` refuse `NotOwned` and name update open. |

```text
rl zzz status
rl zzz setup --game-dir DIR | --clear | --latest-version VERSION | --clear-latest-version
rl zzz play [--allow-launch [--direct]]
rl zzz update open --allow-launch
```

No version list (`game-update.versions-unavailable`). Diagnostics/captures use `install` instance (`rl diagnose --game eco:zzz --instance install`, `rl captures list --game eco:zzz --instance install`). Durable state: explicit directory + latest-version override in journal-backed `zzz.settings`; no game-directory writes.

Tests: `Re.Eco.HoYo.Tests` (shared) and `Re.Module.Zzz.Tests` (descriptor, conformance/routes, local status, setup, HYP tag, mandatory Play refusal, handoff, `--direct`, update open, presence verify, `NotOwned` apply, diagnostics/captures). No live client/launch/Sophon run; automated rows use fakes.
