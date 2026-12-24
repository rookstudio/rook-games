Status: current · Owner: rook-games · Read next: [Prism compatibility](docs/parity.md)

# Minecraft, as a first-party game module

> Unofficial module. **NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.** Minecraft is a trademark of Mojang Synergies AB.

This directory owns the Minecraft Java ecosystem and startup module; the module packages separately from `rl` and adds `rl minecraft` without launcher changes. It carries no official game logo; status/JSON carry the non-affiliation notice.

In **Instances**, choose **Import** or drop a Modrinth `.mrpack`, CurseForge `.zip` or
Prism/MultiMC `.zip` on the shelf. Enter a new name. The archive supplies the game version
and loader. Importing a pack does not grant ownership of the game or sign you in.

Choose **Edit instance** on the selected instance or in its context menu. **General** sets name,
group, notes and memory. **Versions** lists components and lets you enter game and loader versions
offline or browse releases online. Prepare the instance again after changing versions.
**Java & JVM** and **Launch** set the runtime, arguments, window and startup destination.
**Worlds** imports ZIPs and copies saves without replacing existing folders. **Folders** opens
local files. Editing an instance does not make it the default.

## Accounts and licensing

- Game-file downloads (`instance install`/`repair` and guided `play` that installs) work only while a selected Microsoft account owning Minecraft: Java Edition is bound to the instance or `minecraft` consumer. The provider stores an account only after Minecraft Services returns the player's profile, so the stored account is durable ownership proof.
- `play` never creates an offline account (identity is not licence proof); `--offline` is available only after the licensed account signed in and is the account launch resolves, using name/UUID with no online session. `--demo` downloads/starts official demo with no account (ordinary client in demo mode; no online/licensed session).
- Any provider advertising generic `minecraft:game-session` can launch an installed instance online with provider session material; never the Minecraft default and never ownership proof.

## Owned surface

Vanilla/Fabric/Quilt/Forge/NeoForge metadata resolution and catalog; Prism-style component graph (ordered metadata pins, explicit overrides e.g. LWJGL, enable/disable without deleting pin, local jar components under `patches/` with main-class/tweaker/JVM args; metadata pin wins exact dependency uid conflict, higher order wins `group:artifact` library collision; Prism export/import preserves pins, local jar round-trips via `localJar` extension and ordinary file under `patches/`); named instances, launch settings, Java selection/provisioning and repair; `defaults` per-game memory/window/JVM/Java inherited by new instances; `--quick-play-world` on 1.20+.

Modrinth/CurseForge mod search and per-instance lifecycle (required dependency closure, conflict refusal, `--allow-sources` consent; Forge/NeoForge/LiteLoader own complete `mods/` set, Fabric/Quilt keep user jars and retire only tracked pack jars); Modpack inspect/import/export/update/search/install (mrpack/Prism/CurseForge import; Modrinth project-version resolution verifies `.mrpack` digest/size; provider identity recorded for `pack update`; ordered generations with active/previous pointers, pin against auto move, list generations, read-only remote candidate check, rollback while preserving user data; mismatch into existing instance refused); full Prism/MultiMC instance export/import (settings + user data, launcher-managed trees omitted).

Servers: `servers.dat` bounded NBT round-trip preserving icons/unknown tags; platform-neutral `rl servers --game eco:minecraft` reports saved rows only (no ping/connect); selected row resolves to launch `--server`/`--port`, override per launch. Content archives: reviewed `.zip` installer for `mods`, `resourcepacks`, `shaderpacks` (read-only hash-pinned plan, consent, stale-plan refusal, adopted external bytes). Worlds: list/show/export/import/backup/backups/restore/delete with bounded NBT level.dat, confined zips; backup retention; export refuses destination inside world. Save/config snapshots over `saves`, `config`, `screenshots`, `resourcepacks`, `shaderpacks`, platform save surface (`rl saves ... --game eco:minecraft`, retains newest 10 manifests, blobs until collection). Resource packs list/add/remove/enable/disable (pieces edited only when `options.txt` `resourcePacks` is a JSON string array, rest preserved); shader packs list/add/remove/select/disable (Iris `config/iris.properties` when present else OptiFine `optionsshaders.txt`; never creates guessed file). Logs/crash bounded tails with redaction, gzip archives, `--cursor`, `--grep`/`--level`; live follow via daemon (`--background`, re-attach `rl attach <id> --follow`). Captures via shared index; content update policy/apply; package of pack jars/mod overrides through deployment engine (`mods/` ownership lockfile; Fabric/Quilt user jars kept; journal/backup/verify/recovery); save/config snapshots + store collection + doctor probes; verified-fingerprint ledger (re-stats unchanged files, invalidated by realm writes/metadata change); shared account broker consumes sessions, never owns credentials. Component/archive contract in [`docs/components.md`](docs/components.md); parity matrix in [`docs/parity.md`](docs/parity.md); live proof in [`docs/live.md`](docs/live.md).

## Commands

```text
rl minecraft status | play [NAME] [--demo] [--offline] --yes
rl minecraft defaults show|set [...]
rl minecraft component list|add UID VER|add-local PATH|enable|disable|order UID N|remove UID [--instance I]
rl minecraft instance create NAME --game-version V [--loader fabric|quilt|forge|neoforge|liteloader --loader-version V] [launch settings]
rl minecraft instance list|show|use|copy|export|import|set-version|update-loader|group|note|configure|plan|install|launch|repair|rename|delete
rl minecraft version list|show|refresh
rl minecraft java list|select|install|doctor
rl minecraft mod search|add|list|enable|disable|remove|update
rl minecraft pack inspect|import|export|search|install|update
rl minecraft server list|add|remove
rl minecraft world list|show|export|backup|backups|import|restore|delete
rl minecraft logs list|show|follow; crash list|show
rl minecraft resourcepack|shaderpack list|add|remove|enable|disable|select|order
rl minecraft snapshot create|list|restore|delete
rl minecraft store collect [--yes]
rl saves list|create|restore|delete --game eco:minecraft --instance I
rl servers --game eco:minecraft [--search TEXT] [--limit N]
rl captures list|open|share --game eco:minecraft
rl content update policy|list|apply eco:minecraft
rl party host --game minecraft --yes; rl party join RLPARTY1:... --launch --yes [--instance NAME]   # optional netplay
```

`--allow-launch` is the process consent boundary (without it command describes and stops). Networked installs, mod writes, Modrinth pack search/install/update and Java installs also require `--allow-sources`. Microsoft ownership gate precedes every game-file download and offline launch; `--demo` is the only account-free download/launch. Netplay host reads LAN beacon and forwards discovered port, falling back to status-ping of local TCP listeners when multicast loopback is blocked; join launches selected instance at local proxy address. `logs follow` redacts credentials; without `--file` follows newest source and switches on rotation.

## Package and limits

`./scripts/package-module.sh` publishes, strips platform assemblies, writes `provenance.json`, signs when `RL_MODULE_SIGNING_KEY` set, writes `artifacts/modules/`; `RID`/`--rid` selects runtime, `--portable`/`RL_MODULE_PORTABLE=1` omits `--runtime`; manifest version drives assembly/archive name and registry must match; contract 5/`minHostApi: 5`; older-contract binaries refused before load.

- Downloads/offline play require selected Microsoft account owning Java Edition; no offline-account bootstrap; `--demo` only account-free path.
- Live client/modpack behaviour proven only by opt-in checks in [`docs/live.md`](docs/live.md); hermetic gate uses fake metadata/Java.
- CurseForge needs `RELIB_CURSEFORGE_API_KEY`; Modrinth or direct pack otherwise. Pack discovery: Modrinth + keyed CurseForge; FTB/Technic/ATLauncher/packwiz unrecognized; only `pack install` records provider identity `pack update` can follow.
- Prism/MultiMC import handles `net.minecraft` + five loaders and preserves other metadata pins (`org.lwjgl3`, custom patch uids); intermediary mapping and Quilt hashed component re-derived. Local component round-trips via this launcher's `localJar` extension (Prism ignores extras). No `patches/*.json` interpreter; no OptiFine jar generation in hermetic gate (representable via `add-local ... --tweak-class`).
- Neutral server browser does not ping/show players; `server add/remove` edits and launch needs normal account + consent.
- Shared profiles keep game-owned mrpack attachment identity and normalized per-file manifest.
- Resource packs selectable/reorderable; shader selection only when recognized Iris/OptiFine file exists.
- `instance copy` duplicates full game dir (symlinks skipped); world zips not deduplicated.
- Published signed official index allows `rl module registry install minecraft` or local `rl module install <archive>`.

Gates: `./gate.sh --game minecraft` runs both suites, packages, rebuilds registry; full `./gate.sh` covers all games. Ecosystem suite covers metadata/planning/launch/archives/mods/packs/worlds/NBT/diagnostics; module suite drives commands/daemon/sharing/netplay through real host with fake I/O. Opt-in live: `rook/scripts/check-minecraft-live.sh`.
