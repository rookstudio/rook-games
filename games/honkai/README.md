# Honkai Impact 3rd

Windows HoYoPlay client (global branch) with a separate Steam edition. Rook owns discovery, mandatory-version check, read-only verification, diagnostics and screenshot index; HoYoPlay (or Steam for Steam installs) owns client files, Sophon transport and launch. `HonkaiGame.Descriptor` carries facts; behaviour lives in [`games/hoyo`](../hoyo/README.md); commands mount under `rl honkai`.

## Descriptor facts

| Fact | Value |
|---|---|
| Ecosystem id | `eco:honkai` |
| HYP `biz` / branch `game.id` | `bh3_global` / `5TIVvvcwtM` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `BH3.exe` / `BH3_Data` |
| Local version | `config.ini` `[General] game_version` (raw) |
| Optional vendor doc | `BH3_Data/app.info`, exactly two lines |
| Default roots | `%ProgramFiles%\HoYoPlay\games\Honkai Impact 3rd game`, then `%ProgramFiles%\Honkai Impact 3rd glb\Games`, then `%ProgramFiles%\Honkai Impact 3rd\Games` |
| Diagnostics | log folder `%USERPROFILE%\AppData\LocalLow\miHoYo\Honkai Impact 3rd` (newest `.log`/`.txt`), crash folder `...\Honkai Impact 3rd\Crashes`, `config.ini` |
| Screenshots | `ScreenShot` under install root |
| Steam app | `1671200` (Windows uninstall key `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671200`) |
| Env / settings | `RL_HONKAI_DIR` / `honkai` |
| User data | `%LOCALAPPDATA%Low\miHoYo\Honkai Impact 3rd` |

## Behaviour

| Step | Behaviour |
|---|---|
| Setup | `rl honkai setup --game-dir DIR` validates/persists root containing `BH3.exe`; `--clear`; `--latest-version VERSION`; `--clear-latest-version`. Discovery: explicit, modern HoYoPlay root, two legacy roots, then `RL_HONKAI_DIR`. INI reader reports `game_version`, `channel`, `sub_channel`, `cps`, `sdk_version`; `app.info` shape is a warning. |
| Update check | `rl game update check --game eco:honkai` selects `game.id == 5TIVvvcwtM` from public HYP `getGameBranches`; missing branch `CheckFailed`; mandatory (`RequiresCurrentVersion`). A Steam install short-circuits before HYP: store-owned result, no fabricated version, names `rl honkai update open --allow-launch`; Steam build never compared with HYP. |
| Verify | Checks exe (>64 KiB), `BH3_Data/`, `config.ini` readability, `game_version`, two-line `app.info`; `ChecksKind="presence"` warning; missing user-data warning; read-only. |
| Diagnose / captures | Bounded redacted diagnostics from log/crash folders + `config.ini` (`hoyo.log.*`); captures index `ScreenShot` (only present suffixes). |
| Play | `rl honkai play --allow-launch` runs launch gate and hands off to HoYoPlay or `steam://rungameid/1671200` for Steam installs; `--direct` starts `BH3.exe` (bypasses ACE/media setup) and refuses Steam installs with `honkai.steam-direct-unsupported` + next command; preview without `--allow-launch`. |
| Update open | `rl honkai update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under documented roots, or Steam client for Steam installs. `update apply` and `repair` refuse `NotOwned` and name the launcher (or Steam verify for Steam installs). |

```text
rl honkai status
rl honkai setup --game-dir DIR | --clear | --latest-version VERSION | --clear-latest-version
rl honkai play [--allow-launch [--direct]]
rl honkai update open --allow-launch
```

`rl game update list --check`/`check`/`apply`, `verify` and `repair` discover the same `IGameUpdate`/`IGameVerify` from the single `IGameStatus`. No version list (`game-update.versions-unavailable`). Diagnostics/captures use `install` instance (`rl diagnose --game eco:honkai --instance install`, `rl captures list --game eco:honkai --instance install`). Durable state: explicit directory + latest-version override in journal-backed `honkai.settings`; no game-directory writes.

Tests: `Re.Eco.HoYo.Tests` (shared INI/discovery/HYP/launcher/update/refusals/verify/diagnostics/settings) and `Re.Module.Honkai.Tests` (descriptor, conformance/routes, modern root, setup, mandatory refusal, handoffs, Steam `--direct` refusal, update open, read-only verify). No live Windows/Sophon/HoYoPlay run; automated rows use fakes.
