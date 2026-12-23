# RimWorld

First-class game module without a store requirement: GOG or manual unpack suffices; Steam is used only when a library already holds app `294100`. The launcher never downloads RimWorld. Targets RimWorld 1.6 and 1.7 (Waylith). Source of truth: `src/Re.Eco.RimWorld` (paths, XML, sorting, rules, profiles, imports, launch) and `modules/Re.Module.RimWorld` (commands, status, art).

## First run and discovery

```bash
rl rimworld setup --game-dir "$HOME/GOG Games/RimWorld" \
  [--config-dir "$HOME/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios"] [--clear]
```

Discovery order (first candidate with content dir wins): explicit saved override; `RL_RIMWORLD_DIR`; known direct/GOG paths (Linux `~/GOG Games/RimWorld`, `~/Games/RimWorld`, `~/rimworld`, `~/RimWorld`, `~/.local/share/RimWorld`, `~/GOG/Games/RimWorld` + nested `game`; Windows GOG Galaxy/GOG Games/`Program Files/RimWorld`/Steam `common/RimWorld`; macOS `~/Applications/RimWorld.app`, `/Applications/RimWorld.app`, GOG + nested `game`); Steam app `294100` when a discovered library has its manifest. Content dir contains `Data` plus `Version.txt`, `Data/Version.txt` or `Data/Core`. `ContentDir`/`BundleDir` recorded separately; exe/Mods resolved from them.

Config root: Linux `$XDG_CONFIG_HOME`/`~/.config` + `/unity3d/Ludeon Studios/RimWorld by Ludeon Studios`; Windows `%USERPROFILE%/AppData/LocalLow/Ludeon Studios/RimWorld by Ludeon Studios` (or 1.7 `.../RimWorld` candidate when it has `Config/ModsConfig.xml`); macOS `~/Library/Application Support/RimWorld`. `RL_RIMWORLD_CONFIG` and `--config-dir` override. Version read from `Version.txt`/`Data/Version.txt`; compatibility uses major/minor (`1.7.5028 rev1` -> `1.7`).

## Commands and behaviour

```text
rl rimworld status
rl rimworld doctor (read-only probe; also rl doctor)
rl diagnose --game eco:rimworld --instance install [--source log --strict]
rl rimworld setup [--game-dir PATH] [--config-dir PATH] [--clear]
rl rimworld play [--allow-launch] [--sort] [--steam] [--args "..."]
rl rimworld mods list [--all] | search QUERY [--limit N] | enable|disable ids | deps [--all]
rl rimworld mods sort [--apply] [--force] | validate
rl rimworld mods import PATH [--name NAME] --yes
rl rimworld mods install ID|URL|COLLECTION [--enable] [--deps] --allow-launch
rl rimworld mods outdated [--online] | update [--online] --allow-launch | verify
rl rimworld rules list [--all] | import FILE [--user] [--overwrite] --yes
rl rimworld profiles list|save NAME [--overwrite]|apply NAME --yes|delete NAME --yes|export NAME FILE --yes|import FILE [--name NAME] [--overwrite]
rl saves/captures --game eco:rimworld ...; rl content update policy|list|apply eco:rimworld ...
```

`status` shows dir/version/source/config/mod counts/sorting rules/Workshop updates/running and reconciles `Data/<Dlc>` with Steam `InstalledDepots` `dlcappid` (missing content folder or unrecorded DLC warns; GOG/direct reports folders without fake mismatch; local facts not entitlement). Doctor reports missing install/`ModsConfig.xml`, DLC mismatches, gone Workshop content, load-order errors, updates; never walks bytes/starts Steam/writes; `mods verify` is explicit size check.

Diagnostics declare only existing `Player.log`: 1.6 and older `<config>/Player.log` (Windows/Linux) or `~/Library/Logs/Ludeon Studios/RimWorld by Ludeon Studios/Player.log` (macOS); 1.7 `<config>/Logs/Player.log` (prefers newest existing; never declares unfound paths). `Player-prev.log` is previous session. Bounded redacted tail; stable codes: `rimworld.mod.load-exception` (namespace), `missing-dependency`, `duplicate-package-id`, `unsupported-version`, `invalid-metadata`, `rimworld.xml.load-failure`, `memory.out-of-memory`, `gpu.initialize-failed`. Read-only.

Play previews exact native program/args; `--sort` applies clean order first (cycle/missing dependency refuses and writes nothing). Exe order: Windows `RimWorld.exe`, `RimWorldWin64.exe`, `RimWorldWin.exe`; Linux `RimWorld`, `RimWorldLinux`, `RimWorld.x86_64`, `RimWorldLinux.x86_64`; macOS `Contents/MacOS/RimWorld`, `RimWorldMac`. `--steam` hands Steam-owned install to Steam even with native exe; Steam is fallback for Steam install with no runnable exe; never launches twice.

Saves: local save set `local` roots `<config>/Saves`, `Config`, `Scenarios` (publisher-managed `Mods` excluded); platform save engine (`rl saves list|create --game eco:rimworld`), restore needs `--yes` and takes safety snapshot. Captures: `<config>/Screenshots` local root (`rl captures list|open|share --game eco:rimworld`).

Mods: `list` active by default, `--all` includes inactive; package ids case-insensitive but canonical spelling written; enable/disable immediate and reversible, game must be closed. Enabling enables installed dependencies transitively (primary `packageId` or 1.6 `alternativePackageIds`); uninstalled dependency warns with `steamWorkshopUrl` install command; disabling still-required mod reports broken dependency. `mods deps` reports missing/inactive/satisfied, requirers and install command; `--all` includes inactive. `mods sort` previews; `--apply` writes only `activeMods`; `--force` permits write with cycle/missing dep; atomic write preceded by timestamped backup under `<launcher data>/rimworld/backups`, refused while running. `mods validate` read-only counts all diagnostics. `mods import` copies dir or extracts zip into `<content>/Mods`, allows one wrapper and picks folder with `About/About.xml`; never overwrites; rejects absolute/`..`/symlink entries; `--yes` required; names reject Windows device names/trailing dots/spaces.

Sorting rules: official pinned Core, Royalty, Ideology, Biotech, Anomaly, Odyssey; extra `Data/*/About/About.xml` discovered; `brrainz.harmony` and `zetrith.prepatcher` pinned before ordinary mods; `modDependencies` + `loadAfter`/`forceLoadAfter` put named mod first; `loadBefore`/`forceLoadBefore` current first; `*ByVersion` lists (`modDependenciesByVersion`, `loadAfterByVersion`, `loadBeforeByVersion`, `incompatibleWithByVersion`, forced forms) override base for exact `v1.6`/`v1.7`; `authors`, `url`, `description` read (legacy `author` works). Community/user rules (RimPy/RimSort JSON) add `loadAfter`, `loadBefore`, `forceLoadAfter`, `forceLoadBefore`, `incompatibleWith`, `loadTop`, `loadBottom`, `isFramework`; `loadBottom` overridden by hard dependency reports conflict. Tie-break alphabetical package id. Sorter reports cycles/members, missing active deps, incompatible active pairs, unsupported versions, duplicate ids, uninstalled active ids, unused frameworks, overridden tier rules, dangling targets (soft warning; dangling `force*` edge blocks ordinary write). Content plan maps findings to neutral conflict kinds (`missing-master`, `missing-reference`, `duplicate`, `cycle`, `incompatible`, `missing`, `other`); same entries via module content-sort provider. Status shows `Load order: needs sort` until matching computed order. `LoadFolders.xml` checked against running version/active ids; active mod with no `v1.6`/`v1.7` entry or missing listed folder warns without blocking write.

Community/user rules live in `<launcher data>/rimworld/rules/` (`communityRules.json`, `userRules.json`; every `*.json` loads, user entries add edges without losing community entries); `rules list` shows installed by default; `rules import` validates before write, refuses existing without `--overwrite`, writes exact bytes through common journal; malformed file reported while others load.

Workshop: `install` resolves published metadata via Valve's public file endpoint (no account/key), expands collections via public endpoint, asks running Steam to download, waits for settled `About.xml`, records resulting package id in `<launcher data>/rimworld/workshop.json` through journaled writer. Steam owns content; no subscription, third-party host or game-file write; undocumented `+workshop_download_item` opt-in, Steam may change it and won't auto-update; `--enable` adds resulting ids (including installed dependencies) after settle, refuses while running; `--deps` recursively follows declared `steamWorkshopUrl` (depth-bounded), missing without link reported. `outdated` compares recorded items with publication stamp beside downloaded copy; `--online` checks all installed Workshop mods against Valve metadata and reports newer remote `time_updated`, falling back to local answer + warning if unavailable; `update` re-downloads changed stamps and rewrites record; `update --online` same all-installed check; no text search (needs Web API key); id/collection/Community link inputs supported. `verify` walks Steam-recorded Workshop items for app `294100`, compares bytes with `appworkshop_294100.acf` `size`, reports `complete`/`incomplete`/`extra`/`missing`/`unknown` (size check not hash; read-only, no download/repair/delete; explicit, not in status). Content update commands map to this surface (`policy --mode on-launch`, `list --check`, `apply --yes`).

Profiles: JSON under `<launcher data>/rimworld/profiles/<name>.json` (`schemaVersion`, `name`, `gameVersion`, `savedAt`, `activeMods`); one safe path segment (no separators/traversal/device names/trailing dots/spaces); atomic writes, explicit overwrite; apply uses guarded `ModsConfig.xml` writer. Pre-write check refuses `gameVersion` mismatch, missing Core/DLC, required dependency missing with stable codes (`profile-version-mismatch`, `profile-missing-dlc`, `profile-missing-dependency`); missing local mod/omitted installed dependency warns and returns `missingMods`/`findings`; alternatives satisfy. Import accepts RimPy/RimSort `ModsConfig.xml`; export writes XML shape for `.xml` destination, JSON otherwise; XML export writes installed official ids into `knownExpansions` (Core + installed DLC), empty without install.

Storage/kernel: game tree borrowed; owned roots `<config>/Config` and `<launcher data>/rimworld` (profiles/rules/settings/Workshop records/ModsConfig backups); `Saves` sealed and never written. Profile/settings/rules/`ModsConfig.xml` writes are kernel plans relative to roots through platform journal; refused plan writes nothing. Profile apply also ecosystem reconcilable plan (`rl plan apply <profile> --kind eco:rimworld/install`); launch names `install:local` through shared launch workflow (detached/journalled; exe/args/env direct-launch equivalent); Steam-owned without native exe hands to Steam.

Mod sources: official `<content>/Data/<name>/About/About.xml` (canonical DLC order); local `<content>/Mods/<dir>/About/About.xml` (one nested author dir allowed); Workshop downloaded items with `About/About.xml` + `PublishedFileId.txt`. Malformed mods skipped with typed issue; duplicate ids report both paths; missing `ModsConfig.xml` created from installed official packages and preserved on later writes with unknown elements/attributes.

Limits: no SteamCMD/third-party Workshop download/game download; no Web API key/text search; no Workshop database (dependency metadata from installed `About.xml` + imported rules); no bundled community rules; never write `ModsConfig.xml`/Mods while RimWorld processes run; no sandbox; Steam optional.

## Verification

```bash
dotnet test tests/Re.Module.RimWorld.Tests
dotnet test tests/Re.Eco.RimWorld.Tests
./gate.sh --game rimworld
```

Module suite covers parser/dispatcher/module registration/share/status on temp install, temp config root and scripted process table; ecosystem covers XML, versioned metadata, alternatives, rules, load folders, sorting/cycles, profiles/XML, 1.6/1.7 discovery, Workshop collections/update checks and kernel steps.
