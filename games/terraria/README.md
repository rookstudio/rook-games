# Terraria and tModLoader through Steam

Terraria is supported only through Steam. The launcher never downloads game binaries, asks for a Steam password or starts `Terraria.exe`/`tModLoader.dll` directly. Steam owns install, updates, login session and process; the module owns the launcher surface and tModLoader's enabled-mod list.

## Discovery and commands

`Re.Steam` is game-neutral: client root (`~/.steam/steam`, `~/.local/share/Steam`, Flatpak root, `RL_STEAM_ROOT`); every library in `libraryfolders.vdf`; `appmanifest_<id>.acf` + `installdir`; `steamapps/workshop/content/<appid>` per library.

`Re.Eco.Terraria` adds apps: Terraria `105600` (`steamapps/common/Terraria`); tModLoader `1281930` (`steamapps/common/tModLoader`); saves `~/.local/share/Terraria/tModLoader`; mods `.../tModLoader/Mods`; enabled list `.../Mods/enabled.json`. tModLoader is separate but needs vanilla files; play/status require both.

```bash
rl terraria status
rl terraria install --edition tmodloader --allow-launch
rl terraria play --edition tmodloader --allow-launch
rl terraria mods list | search Calamity | install CalamityMod --allow-sources --allow-launch
rl terraria mods update --allow-sources --allow-launch | disable CalamityMod
rl terraria worlds list|rename|delete; rl terraria players list|rename|delete
rl terraria server config | server command
```

`install` opens Steam `steam://install/<appid>` (Valve-documented); Steam owns update/verify/uninstall (no fake versions). Returns when Steam accepts request, not download completion; `status` rereads manifest. Status maps Steam `StateFlags` to `not-installed`, `queued`, `installing`, `update-pending`, `installed`, `files-corrupt`, `unavailable`; accepted request never reported installed. Overview carries `installEvidence`: safe source token `steam-appmanifest`, manifest build id, last-updated time (evidence, not ownership/progress). Play result carries typed `launchOutcome`: `external-handoff` when Steam accepted, `refused` otherwise; no synthetic exit code or `managed-exit` for Terraria; previews carry no outcome.

## Mods

Search/name resolution use public tModLoader catalog `https://tmlapis.le0n.dev/1.4` (metadata only); mods can be addressed by Workshop id. Install: resolve request + `mod_references` closure; ask running Steam for `+workshop_download_item 1281930 <id> ...` (one invocation for missing items; undocumented opt-in convenience, not subscription, no auto-update); wait until item dirs contain stable `.tmod` archives with readable `TMOD` header and no temp files; write requested internal names + dependencies to `enabled.json`.

`.tmod` header carries internal name, mod version, tModLoader build; launcher reads these for listing/enabled set/shared profiles/settle check, so renamed file still lists real name and multi-build Workshop item narrows as tModLoader does (same 1.3/1.4.3/1.4.4 release stream, no newer monthly build). Truncated/unreadable header reported and never enabled.

`enabled.json` written through kernel: ecosystem declares tModLoader data root as profile writable root and seals `Worlds`/`Players`; mod command records desired enabled set, reconciliation plan writes `tModLoader/Mods/enabled.json` in place and removes stale `enabled.json.tmp`; failed/partial apply keeps pending set so retry converges. Steam install/update/process never part of plan. Downloads use Steam client pipeline: no API key/credentials/third-party host; fetched items are not subscriptions (no auto-update); `--force` re-requests item, `mods update` refreshes installed Workshop items; disabling edits `enabled.json` only, never deletes Steam content.

Catalog labels source (`network`/`cache`/`none`) + timestamp. Mirror version fields are inverted relative to names (`versions[].mod_version` is tModLoader build; `versions[].tmodloader_version` is mod version); launcher maps to meaning, reports mod version, accepts result when any build belongs to installed release stream and is not newer monthly. Installed tModLoader build read from `tModLoader.dll` informational version (`1.4.4.9+2026.1.3.3...`), never Terraria assembly version; result without metadata retained. Catalog is third-party mirror, so offline Workshop-id install is supported fallback. First tModLoader launch may download private .NET runtime; status/doctor report pending bootstrap instead of playable, play still hands to Steam; second launch refused while process visible; launcher never starts game binary. tModLoader scans every dir under `workshop/content/1281930` (not only subscriptions); restart tModLoader after enabled-set change; module refuses `enabled.json` rewrite while tModLoader runs (game overwrites on exit).

## Worlds, players, server, saves/diagnostics/captures

`worlds`/`players` list|rename|delete operate only inside tModLoader save root; names validated stems; traversal/control chars/symlinks/non-files refused; rename never overwrites. `server config` reads `serverconfig.txt` from install or data root, redacts `pass`/`password`, reports missing config/world; `server command` prints exact server script and selected state without starting (prefers platform script among shipped `.sh`/`.bat`; supervising server left to operator).

`ISaveGame` declares one `install` instance with roots `worlds` (`tModLoader/Worlds`), `players` (`tModLoader/Players`), `config` (tModLoader save root: `config.json`, `input profiles.json`, `ModConfigs`; excludes `Worlds`, `Players`, `Mods`, `Logs`, `Cache`); platform owns capture/manifests/restore confinement/retention. `IDiagnostics` declares four logs under `tModLoader-Logs` in install dir (`client.log`, `server.log`, `Natives.log`, `Launch.log`), bounded tail redacting passwords/tokens/SteamID64/home path; stable codes: JIT exception, missing required mod, hash mismatch, private-.NET bootstrap failure (last two logs exist before managed runtime, evidence for launch without `client.log`); matches tModLoader English messages. `ICaptureSource` declares Camera Mode `Captures` in save (`Terraria/tModLoader/Captures` from `Main.SavePath`), PNG only, recursive (unpacked snapshot is folder of PNG chunks); platform owns bounded index. `status` reports host target (`linux-x64`, `windows-x64`, ...), support, Workshop hint (before bootstrap: content visible only after bootstrap; after: names `workshop/content/1281930`).

Managed updates: Steam owns Workshop versions and tModLoader publishes no installed-vs-latest pair, so `content update list --game eco:terraria --check` reports count and never claims update due; explicit apply runs same `workshop_download_item` refresh as `mods update`. Game binary stays with Steam.

GUI: no Terraria-specific page; `rl commands` declarations drive generated workspace forms including network/process warnings for `--allow-sources`/`--allow-launch`/`--force`; hides platform instance/account sections (module contributes neither). Home card status-only.

## Configuration, limits, verification

- `RL_STEAM_ROOT` overrides discovery; Flatpak Steam under `~/.var/app/com.valvesoftware.Steam`, launch/download via `flatpak run com.valvesoftware.Steam`.
- Steam must run for `play` (starts client if needed; login prompt outside launcher). Status reports pid/process state and most recent remembered login from `config/loginusers.vdf` (local evidence, not current session/ownership; ownership unknown — launch refusal authoritative). Status reports DLC app ids recorded for both apps (local depot evidence, not entitlement). `doctor` reports recorded Workshop items with missing/ambiguous content and DLC ids without local mapping (local metadata only; `mods list` authoritative). Windows/macOS packaging not exercised by Linux gate.

```bash
dotnet test tests/Re.Module.Terraria.Tests
dotnet test tests/Re.Eco.Terraria.Tests
./gate.sh
```

Module suite covers parser/dispatcher/registration/share with temp multi-library Steam root, fake Steam wrapper, scripted process table; ecosystem covers Steam discovery, tModLoader state, Workshop catalog and kernel projection.
