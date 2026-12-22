# Zenless Zone Zero

Zenless Zone Zero is a Windows HoYoPlay client with a global branch. Rook owns **discovery**, the
**mandatory-version check**, **read-only presence verification**, **diagnostics** and a
**screenshot index**; the official HoYoPlay launcher owns the client files, the Sophon patch
transport and the launch process.

The module is thin: `ZzzGame.Descriptor` carries every ZZZ-specific fact and the behaviours live in
the shared [`games/hoyo`](../hoyo/README.md) library. The commands are mounted under `rl zzz`; the
launcher core does not reference the game.

## Verified facts

Sources: live HoYoPlay `getGameBranches`/`getGameConfigs` (`launcher_id=VYTpXlbWo8`, fetched
2026-12-11), a published ZZZ uninstall record that lists the installed tree under
`%ProgramFiles%\HoYoPlay\games\ZenlessZoneZero Game` including `config.ini`, and the HoYoShade
client-identification guide (`config.ini` with `[General] cps/game_version`). The descriptor is the
code truth.

| Fact | Value |
|---|---|
| Ecosystem id | `eco:zzz` |
| HYP `biz` / branch `game.id` | `nap_global` / `U5hbdsT9W7` |
| Launcher id | `VYTpXlbWo8` |
| Executable / data folder | `ZenlessZoneZero.exe` / `ZenlessZoneZero_Data` |
| Local version | `config.ini` `[General] game_version` (raw; the reader is case-insensitive) |
| Default root | `%ProgramFiles%\HoYoPlay\games\ZenlessZoneZero Game` |
| Diagnostics | log folder `%USERPROFILE%\AppData\LocalLow\miHoYo\ZenlessZoneZero` (newest `.log`/`.txt`), crash folder `%LOCALAPPDATA%\Temp\miHoYo\ZenlessZoneZero\Crashes`, and `config.ini` |
| Screenshots | `ScreenShot` under the install root (HYP `game_screenshot_dir`) |
| Env override / settings namespace | `RL_ZZZ_DIR` / `zzz` |
| User data | not claimed as a generic root: the `LocalLow` company folder differs between global and CN builds. Diagnostics reads HYP's global log folder read-only. |
| Steam app | none — Steam ships the game since 2026-06-17, but the Steam library layout and uninstall key are unverified, so the shared Steam path stays inactive |

Two facts are deliberately **not** guessed:

- `ZenlessZoneZero_Data/app.info` exists in a published install listing, but the two-line document
  format the verifier enforces is documented only for Honkai Impact 3rd. The descriptor declares no
  app-info check rather than failing healthy installs.
- The Microsoft Store build does not use HoYoPlay at all (its launcher is the storefront), which is
  why discovery never claims a Microsoft Store path.

## What rl owns

| Step | Behaviour |
|---|---|
| Setup | `rl zzz setup --game-dir DIR` validates and persists the explicit install root (the folder containing `ZenlessZoneZero.exe`). `--clear` forgets it. Without one, discovery probes the HoYoPlay games root, then `RL_ZZZ_DIR`. It never invents a path. |
| Local facts | The shared INI reader reports `game_version`, `channel`, `sub_channel`, `cps` and `sdk_version`. |
| Update check | `rl game update check --game eco:zzz` reads the newest global tag from the public HYP `getGameBranches` endpoint, selecting `game.id == U5hbdsT9W7`. A response without that branch is a `CheckFailed` refusal. `rl zzz setup --latest-version VERSION` pins the available version durably. |
| Mandatory gate | The check is `Mandatory` and the capability declares `RequiresCurrentVersion`, so the composed launch gate blocks a stale client under the strict policy and names the fix. |
| Verify | `rl game verify --game eco:zzz` checks the executable (present and larger than 64 KiB), `ZenlessZoneZero_Data/`, `config.ini` readability and `game_version`. It reports `ChecksKind = "presence"` and a presence-only warning. Verification never writes. |
| Diagnose | `rl diagnose --game eco:zzz --instance install` reads the verified log folder, crash folder and `config.ini`, tails them with a byte cap and reports stable `hoyo.log.*` findings. It never launches or reaches the network. |
| Captures | `rl captures list --game eco:zzz --instance install` indexes the `ScreenShot` folder; only suffixes the install actually contains are declared. |
| Play | `rl zzz play --allow-launch` runs the composed launch gate and hands off to the official HoYoPlay launcher. `--direct` starts `ZenlessZoneZero.exe` itself and bypasses HoYoPlay's anti-cheat and media setup. Without `--allow-launch` it only previews. |
| Update open | `rl zzz update open --allow-launch` starts `HYP.exe`/`Launcher.exe` under the documented HoYoPlay roots. A missing launcher is a named refusal. |

## What the official launcher owns

Rook does **not** download, patch, repair or replace Zenless Zone Zero files. The patch transport
is Sophon chunks, so `rl game update apply` and `rl game repair` refuse `NotOwned` and name
`rl zzz update open --allow-launch`. Opening the official launcher is the supported update path.

## Commands

```text
rl zzz status
rl zzz setup --game-dir DIR
rl zzz setup --clear
rl zzz setup --latest-version VERSION
rl zzz setup --clear-latest-version
rl zzz play [--allow-launch [--direct]]
rl zzz update open --allow-launch
```

There is no selectable version list, so `rl game versions list --game eco:zzz` answers
`game-update.versions-unavailable` honestly. Diagnostics and captures use the single `install`
instance: `rl diagnose --game eco:zzz --instance install` and
`rl captures list --game eco:zzz --instance install`.

## Durable state

Only two settings are written, each as its own journal-backed store entity under `zzz.settings`: the
explicit game directory and the latest-version override. No file in the game directory is created or
changed by a command.

## Tests

- `games/hoyo/tests/Re.Eco.HoYo.Tests` covers the shared code, including diagnostics/captures on a
  temporary install and the HYP `getGameConfigs` screenshot/log/crash parsing.
- `Re.Module.Zzz.Tests`: descriptor facts, conformance and routes, local status, setup, HYP branch
  tag, mandatory Play refusal, official-launcher hand-off, `--direct`, update open, presence
  verification, `NotOwned` apply, and the `IDiagnostics`/`ICaptureSource` registration.

No real Zenless Zone Zero client, live Windows launch or Sophon patch was run: the automated rows
use a fake install, a fake public HYP response and a fake process starter.
