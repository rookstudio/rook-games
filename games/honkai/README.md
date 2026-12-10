# Honkai Impact 3rd

Honkai Impact 3rd is a Windows HoYoPlay client with a global branch and a separate Steam
edition. Rook owns **discovery**, the **mandatory-version check** and **read-only verification**;
the official HoYoPlay launcher (or Steam for a Steam install) owns the client files, the Sophon
patch transport and the launch process.

The commands live in `Re.Module.Honkai` and are mounted under `rl honkai`; the launcher core does
not reference the game. The ecosystem in `Re.Eco.Honkai` is independently testable and never
downloads a client.

## What rl owns

| Step | Behaviour |
|---|---|
| Setup | `rl honkai setup --game-dir DIR` validates and persists the explicit install root (the folder containing `BH3.exe`). `--clear` forgets it. Without one, discovery probes `%ProgramFiles%\Honkai Impact 3rd glb\Games`, then `%ProgramFiles%\Honkai Impact 3rd\Games`, then `RL_HONKAI_DIR`. It never invents a path. |
| Local facts | `config.ini` `[General]` is read tolerantly: case-insensitive keys, CRLF, quoted values, duplicate keys keep the last value. `game_version` is kept raw, including a two-part `x.y`. `channel`, `sub_channel`, `cps` and `sdk_version` are reported as facts. `BH3_Data/app.info` is expected to have two lines; a mismatch is a warning, not a failure. |
| Update check | `rl game update check --game eco:honkai` reads the newest global HI3 tag from the public HYP `getGameBranches` endpoint, selecting `game.id == 5TIVvvcwtM` (`bh3_global`). A response without that branch is a `CheckFailed` refusal, never a guessed regional branch. `rl honkai setup --latest-version VERSION` pins the available version durably and bypasses the request. |
| Mandatory gate | The check is `Mandatory`: the official launcher updates before it starts the game, and online services refuse a stale client. `rl honkai play --allow-launch` calls the platform gate first and refuses with the gate's next command when the client is stale. |
| Verify | `rl game verify --game eco:honkai` checks the executable (present and larger than 64 KiB), `BH3_Data/`, `config.ini` readability, the presence of `game_version`, and the two-line `app.info`. A missing user-data folder is a warning because the game creates it on first launch. Verification never writes. |
| Play | `rl honkai play --allow-launch` starts `BH3.exe` on a Windows native install, or hands off to `steam://rungameid/1671200` for a Steam install. Without `--allow-launch` it only describes the process and does not run the network gate. |
| Update open | `rl honkai update open` starts `HYP.exe` or `Launcher.exe` under the documented HoYoPlay roots (`RL_HOYOPLAY_DIR`, `%ProgramFiles%\HoYoPlay`, `%ProgramFiles(x86)%\HoYoPlay`, `%LOCALAPPDATA%\Programs\HoYoPlay`, `%LOCALAPPDATA%\HoYoPlay`). For a Steam install it opens the Steam client instead. When neither exists the command refuses with a named reason. |

## What the official launcher owns

Rook does **not** download, patch, repair or replace Honkai Impact 3rd files. The patch transport
is Sophon chunks (the `asb` chunk set alone is roughly 32 GB), so:

- `rl game update apply --game eco:honkai` always refuses with `NotOwned` and names
  `rl honkai update open`. It refuses `ConfirmationRequired` and `DownloadNotAllowed` first when the
  caller omitted those grants.
- `rl game repair --game eco:honkai` refuses with `NotOwned` and names the official launcher (or
  Steam's "Verify integrity of game files" for a Steam install).
- Opening the official launcher is the supported update path. Its own progress UI applies the patch
  before it starts the game.

## Steam

A Steam install is detected through
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671200` (Windows only). It is a
separate account universe: Rook reports it, never writes it, and hands launch and updates to
Steam. Steam's build is not compared with the HYP global branch, so a Steam install is not blocked
by a version Rook cannot authoritatively compare.

## Commands

```text
rl honkai status
rl honkai setup --game-dir DIR
rl honkai setup --clear
rl honkai setup --latest-version VERSION
rl honkai setup --clear-latest-version
rl honkai play [--allow-launch]
rl honkai update open
```

`rl game update list --check`, `rl game update check`, `rl game update apply`, `rl game verify` and
`rl game repair` discover the same `IGameUpdate`/`IGameVerify` capability from the module's single
`IGameStatus` contribution.

## Durable state

Only two settings are written, each as its own journal-backed store entity under
`honkai.settings`: the explicit game directory and the latest-version override. No file in the
game directory is created or changed by a command; verification is read-only.

## Tests

- `Re.Eco.Honkai.Tests`: INI edge cases, discovery acceptance/rejection, default and environment
  probing, Steam detection, HYP branch mapping and refusal, mandatory semantics, refusal codes and
  verify findings.
- `Re.Module.Honkai.Tests`: real module host conformance, the four routes, local status, setup,
  the mandatory Play refusal carrying the gate's `Next`, native and Steam hand-offs, update open,
  and read-only verification.

A live Windows client run, the actual Sophon patch and a real HoYoPlay installation are not
recorded; the automated rows use fake installs, a fake registry and a fake process starter.
