# Terraria and tModLoader through Steam

Terraria is supported only through Steam. The launcher never downloads the game binaries,
never asks for a Steam password and never starts `Terraria.exe` or `tModLoader.dll` directly.
Steam owns installation, updates, the logged-in session and the game process; the module owns
the launcher surface and tModLoader's enabled-mod list.

## What the module discovers

`Re.Steam` is game-neutral Steam access:

- the client root (`~/.steam/steam`, `~/.local/share/Steam`, Flatpak's root, or
  `RL_STEAM_ROOT`);
- every library listed in `libraryfolders.vdf`;
- `appmanifest_<id>.acf` entries and their `installdir` paths;
- `steamapps/workshop/content/<appid>` in every library.

`Re.Eco.Terraria` adds the two app ids and tModLoader's layout:

| Item | Steam app | Local path |
|---|---|---|
| Terraria | `105600` | `steamapps/common/Terraria` |
| tModLoader | `1281930` | `steamapps/common/tModLoader` |
| tModLoader saves | - | `~/.local/share/Terraria/tModLoader` |
| tModLoader mods | - | `.../tModLoader/Mods` |
| Enabled list | - | `.../Mods/enabled.json` |

tModLoader is a separate app but needs the vanilla app files. Play and game status require both.

## Commands

```bash
rl terraria status
rl terraria install --edition tmodloader --allow-launch
rl terraria play --edition tmodloader --allow-launch
rl terraria mods list
rl terraria mods search Calamity
rl terraria mods install CalamityMod --allow-sources --allow-launch
rl terraria mods update --allow-sources --allow-launch
rl terraria mods disable CalamityMod
```

`install` opens Steam's `steam://install/<appid>` direct link (Valve uses this form in its
Steamworks documentation). Steam owns update, verify and uninstall; the launcher does not expose
fake versions of those actions. The command returns when Steam accepts the request, not when the
download finishes. `status` reads the manifest again and reports the truth. The game status maps Steam `StateFlags` to
`not-installed`, `queued`, `installing`, `update-pending`, `installed`, `files-corrupt`, or
`unavailable`; a request that Steam accepted is never reported as installed. The overview also
carries local `installEvidence`: the safe source token (`steam-appmanifest`), the manifest build id,
and its last-updated time. This is evidence, not ownership and not a progress percentage.

A Play result carries a typed `launchOutcome`: `external-handoff` when Steam accepted the request,
or `refused` when the request was not handed off. There is deliberately no synthetic exit code and
no `managed-exit` result for Terraria, because Steam owns the process. Previews carry no outcome.

## Mods

Search and name resolution use the public tModLoader catalog at
`https://tmlapis.le0n.dev/1.4` (metadata only). A mod can also be addressed by its Workshop id.
Installing:

1. resolves the request and its `mod_references` closure;
2. asks the running Steam client for
   `+workshop_download_item 1281930 <id> ...` (one invocation for all missing items). Valve does
   not document this client command: it is an explicit, opt-in convenience, not a subscription,
   and Steam will not auto-update the result;
3. waits until each item directory contains stable `.tmod` archives with a readable `TMOD`
   header and no temporary download files;
4. writes the requested internal names and dependencies to `enabled.json`.

A `.tmod` archive carries its own identity: the internal name, the mod version and the tModLoader
build that produced it. The launcher reads those three values from the header and uses them for the
listing, the enabled set, shared profiles and the settle check, so a renamed file still lists under
its real name and a Workshop item that publishes several builds is narrowed the same way tModLoader
narrows it (same 1.3/1.4.3/1.4.4 release stream, no newer monthly build). A file whose header is
truncated or unreadable is reported as an issue and is never enabled.

`enabled.json` is written through the kernel, not directly: the ecosystem declares the
tModLoader data root as the profile's writable root and seals the `Worlds` and `Players` subtrees
inside it. A mod command records the desired enabled set, then a reconciliation plan writes
`tModLoader/Mods/enabled.json` (replacing the file in place) and removes a stale
`enabled.json.tmp`. A failed or partial apply leaves the pending set recorded so a retry converges
to the same bytes. Steam's install, update and process are never part of that plan.

The download is Steam's client pipeline: no Web API key, no credentials, no third-party file
host. Items fetched this way are not Workshop subscriptions, so Steam does not auto-update them.
Pass `--force` to ask Steam to download the item again, or run `mods update` to refresh every
Workshop item already installed. Disabling a mod only edits `enabled.json`; Steam content is never
deleted by the launcher.

Catalog search labels its source (`network`, `cache`, or `none`) and timestamp. The mirror's
version fields are inverted relative to their names: `versions[].mod_version` is the tModLoader
build and `versions[].tmodloader_version` is the mod's own version (tMLAPIs maps tModLoader's
`versionsummary` `{tModLoaderVersion}:{modVersion}` onto those names in that order). The launcher
maps them to their meaning, reports the mod version, and accepts a result when any published build
belongs to the installed release stream and is not a newer monthly build. The installed tModLoader
build is read from `tModLoader.dll`'s informational version (`1.4.4.9+2026.1.3.3...`), never from
the Terraria assembly version. A result without version metadata is retained rather than silently
rejected. The catalog is still a third-party mirror, so an offline Workshop-id install is the
supported fallback.

The first tModLoader launch may download its private .NET runtime. `status` and the doctor report a
pending bootstrap instead of claiming playable; `play` still hands the launch to Steam. A second
tModLoader launch is refused while the process is visible. The launcher never starts the game
binary itself.

tModLoader scans every directory under `workshop/content/1281930`, not only subscribed items, so
downloaded items become available on the next tModLoader start. Restart tModLoader after changing
the enabled set. The module refuses to rewrite `enabled.json` while a tModLoader process is
running, because the game would overwrite the change on exit.

## Local worlds, players and the server

`rl terraria worlds list|rename|delete` and `rl terraria players list|rename|delete` operate only
inside the tModLoader save root. Names are validated stems; traversal, control characters, symlinks
and non-file entries are refused. A rename never overwrites an existing world or player.

`rl terraria server config` reads `serverconfig.txt` from the tModLoader install or its data root,
redacts `pass`/`password`, and reports a missing config or world explicitly. `rl terraria server
command` prints the exact server script and whether a build is selected; it does not start the
server. tModLoader ships both `start-tModLoaderServer.sh` and `start-tModLoaderServer.bat`, so the
platform's script is preferred and the other is a fallback. Starting and supervising a server is
deliberately left to the operator until a server-owned lifecycle exists.

## Save snapshots, diagnostics and captures

The game contribution also exposes the platform's save, diagnostic and capture capabilities from
the same `eco:terraria` registration; there is no second game identity.

- `ISaveGame` declares one instance, `install`, with three roots: `worlds`
  (`tModLoader/Worlds`), `players` (`tModLoader/Players`) and `config` (the tModLoader save root,
  which holds `config.json`, `input profiles.json` and `ModConfigs`). `Worlds`, `Players`, `Mods`,
  `Logs` and `Cache` are excluded from the config root because another root owns them or they are
  generated. The platform owns capture, manifests, restore confinement and retention; the adapter
  only states the verified boundary. List and restore worlds/players under the same save root.
- `IDiagnostics` declares the four logs tModLoader writes under `tModLoader-Logs` in the install
  directory: `client.log`, `server.log`, `Natives.log` and `Launch.log`. Reads use a bounded tail
  and redact passwords, tokens, SteamID64 values and the user's home path. Findings are stable
  codes: a JIT exception, a missing required mod, a hash mismatch, and a private-.NET bootstrap
  failure. The last two logs exist before the managed runtime starts, so they are the evidence for
  a launch that never produced `client.log`. Rules match tModLoader's English messages.
- `ICaptureSource` declares Camera Mode's `Captures` folder inside the tModLoader save
  (`Terraria/tModLoader/Captures`, because the game derives it from `Main.SavePath`). Only `.png`
  is declared, and the scan is recursive because an unpacked snapshot is a folder of PNG chunks.
  The platform owns the bounded index; the launcher never reads image bytes.

`status` also reports the host target (`linux-x64`, `windows-x64`, ...), whether it is supported, and
a Workshop hint. On a pending first launch the hint says Workshop content becomes visible only after
tModLoader completes its bootstrap; after that it names `workshop/content/1281930`.

## Managed updates

Rook schedules nothing for Terraria mods, and says so instead of guessing:

```text
rl content update list --game eco:terraria --check
rl content update apply eco:terraria --yes
```

Steam owns the Workshop item versions and tModLoader publishes no installed-vs-latest pair, so the
check reports how many Workshop mods exist and never claims an update is due. An explicit apply
runs the same `workshop_download_item` refresh as `rl terraria mods update`. The game binary stays
with Steam.

## GUI

The desktop shell needs no Terraria-specific page. `rl commands` exposes the declarations and
the generated game workspace renders the forms, including the network/process warnings attached
to `--allow-sources`, `--allow-launch`, and `--force`. The workspace hides the platform instance
and account sections because the module declares that it contributes neither. A typical path:

`Home -> Terraria -> Open game -> Commands -> terraria mods install -> CalamityMod,
--allow-sources, --allow-launch -> Run with live log`.

The home card is status-only: there are no launcher-managed instances or launcher accounts
because Steam owns installation, launch, and identity. A reconnect can list retained transport
operations and attach to their replay through Tools -> Transport operations.

## Configuration and limitations

- `RL_STEAM_ROOT` points discovery at a non-default Steam client directory.
- Flatpak Steam is discovered under `~/.var/app/com.valvesoftware.Steam`; launch and download
  commands go through `flatpak run com.valvesoftware.Steam`.
- Steam must be running for `play`; the command starts the client if necessary, but a client
  login prompt is outside the launcher. `status` reports the pid-file/process state as
  `Steam client: Running (pid ...)` or a stale/missing diagnostic. It also reports the most recent
  remembered login from `config/loginusers.vdf` as local evidence (`Steam session: Last Steam
  login: ...`); this is not proof of the current session or ownership. Ownership stays unknown:
  local Steam files describe installation and login, not licenses or family sharing, so a launch
  refusal remains the authoritative ownership signal.
- `status` reports the DLC app ids Steam records for both apps. They are local depot evidence, not
  an entitlement check.
- The module's `doctor` probe reports recorded tModLoader Workshop items whose content directory is
  gone, malformed or ambiguous mod files, and DLC ids that have no local content mapping. It reads
  local metadata only; `rl terraria mods list` remains the authoritative mod listing.
- Windows and macOS packaging are not exercised by this repository's Linux gate.

## Verification

The module suite runs the shipping parser, dispatcher, module registration and share adapter against
a temporary multi-library Steam root, a fake Steam wrapper and a scripted process table:

```bash
dotnet test tests/Re.Module.Terraria.Tests
```

The ecosystem suite covers Steam discovery, tModLoader state, the Workshop catalog and kernel
projection. The repository gate runs both plus every other module suite:

```bash
dotnet test tests/Re.Eco.Terraria.Tests
./gate.sh
```
