# Minecraft, as a first-party game module

This directory owns the Minecraft Java ecosystem and its startup module. The module is packaged
separately from `rl`; installing it adds the `rl minecraft` command group without changing the
launcher.

## What the module owns

- Vanilla and loader version catalogs (Fabric, Quilt, Forge, NeoForge) and metadata resolution.
- Named instances, their launch settings, Java selection and repair.
- Modrinth/CurseForge mod search and per-instance mod lifecycle.
- Modpack inspect/import/export, including a Modrinth pack browser that resolves a project version,
  verifies the published `.mrpack` digest and then uses the same import path as a local archive.
- World listing with level.dat metadata, export/import, timestamped backups and deletion.
- Instance diagnostics: log tails and crash-report summaries, read-only and offline.
- Independent instance copies (files, mods, pack state, managed Java and snapshots).
- The platform deployment engine owns publisher-owned pack overrides outside `mods/`,
  `shaderpacks/`, `options.txt` and user-sealed subtrees. It journals the file set, backs up a
  displaced file, verifies every write and recovers an interrupted run before launch. The pack
  desired state remains intent; `deployment/<instance>/lockfile.json` is the file-ownership record.
- Save/config snapshots, content-store collection and the Minecraft-specific doctor probes.
- Account session consumption through the shared account broker. The module does not own accounts
  or provider credentials.

## Commands

```text
rl minecraft status
rl minecraft instance create NAME --game-version VERSION [--loader fabric|quilt|forge|neoforge|liteloader --loader-version VERSION] [--group GROUP] [--notes TEXT]
rl minecraft instance list [--group GROUP]
rl minecraft instance show INSTANCE
rl minecraft instance use INSTANCE
rl minecraft instance copy INSTANCE NAME [--select]
rl minecraft instance set-version INSTANCE --game-version VERSION [--loader KIND --loader-version VERSION | --vanilla]
rl minecraft instance group list
rl minecraft instance group assign INSTANCE GROUP
rl minecraft instance group clear INSTANCE
rl minecraft instance group rename FROM TO
rl minecraft instance note set INSTANCE TEXT
rl minecraft instance note clear INSTANCE
rl minecraft instance configure INSTANCE [--group GROUP] [--notes TEXT] [launch settings]
rl minecraft instance plan INSTANCE
rl minecraft instance install INSTANCE [--allow-sources all]
rl minecraft instance launch INSTANCE [--allow-launch]
rl minecraft instance repair INSTANCE
rl minecraft instance rename INSTANCE NAME
rl minecraft instance delete INSTANCE --yes
rl minecraft version list [--loader fabric|quilt|forge|neoforge|liteloader] [--minecraft VERSION] [--unsupported]
rl minecraft version show VERSION [--loader LOADER]
rl minecraft version refresh --allow-sources all
rl minecraft java list
rl minecraft java select INSTANCE automatic|managed|/absolute/java
rl minecraft java install MAJOR [--allow-sources all]
rl minecraft java doctor [--instance INSTANCE]
rl minecraft mod search QUERY [--instance INSTANCE]
rl minecraft mod add INSTANCE PROJECT [--mod-version VERSION]
rl minecraft mod list INSTANCE
rl minecraft mod enable|disable|remove INSTANCE MOD
rl minecraft mod update INSTANCE [--mod MOD]
rl minecraft pack inspect PATH [--allow-sources all]
rl minecraft pack import PATH [--instance INSTANCE] [--allow-sources all]
rl minecraft pack export INSTANCE PATH [--format mrpack|prism|curseforge] [--replace]
rl minecraft pack search QUERY [--minecraft VERSION] [--loader KIND] --allow-sources all
rl minecraft pack install PROJECT [--version-id ID] [--instance NAME] --allow-sources all
rl minecraft world list [--instance INSTANCE]
rl minecraft world show WORLD [--instance INSTANCE]
rl minecraft world export WORLD FILE [--instance INSTANCE]
rl minecraft world backup WORLD [--out FILE] [--instance INSTANCE]
rl minecraft world backups [--instance INSTANCE]
rl minecraft world import FILE [--name NAME] [--instance INSTANCE]
rl minecraft world delete WORLD --yes [--instance INSTANCE]
rl minecraft logs list [--instance INSTANCE]
rl minecraft logs show [--file NAME] [--tail N] [--instance INSTANCE]
rl minecraft crash list [--instance INSTANCE]
rl minecraft crash show FILE [--instance INSTANCE]
rl minecraft resourcepack list|add FILE|remove NAME|enable NAME|disable NAME [--instance INSTANCE]
rl minecraft shaderpack list|add FILE|remove NAME [--instance INSTANCE]
rl minecraft snapshot create [INSTANCE] [--label TEXT]
rl minecraft snapshot list [INSTANCE]
rl minecraft snapshot restore SNAPSHOT [INSTANCE] --yes
rl minecraft snapshot delete SNAPSHOT [INSTANCE] --yes

# The same restore points through the platform-neutral save surface. Retention keeps the newest
# 10 manifests; older manifests are pruned and their blobs remain until store collection.
rl saves list --game eco:minecraft --instance INSTANCE
rl saves create --game eco:minecraft --instance INSTANCE --label TEXT
rl saves restore SNAPSHOT --game eco:minecraft --instance INSTANCE --yes
rl saves delete SNAPSHOT --game eco:minecraft --instance INSTANCE --yes
rl minecraft store collect [--apply]
rl minecraft play [NAME] --yes

# Screenshots through the shared capture index: newest first, metadata only.
rl captures list --game eco:minecraft [--instance INSTANCE]
rl captures open CAPTURE_ID [--path]
rl captures share CAPTURE_ID --to DIR

# Managed mod updates through the shared policy and launch gate.
rl content update policy eco:minecraft --mode on-launch
rl content update list --game eco:minecraft --check
rl content update apply eco:minecraft --instance INSTANCE --yes
```

With the optional `netplay` provider installed, Minecraft contributes a LAN adapter:

```text
rl party host --game minecraft --yes
rl party join RLPARTY1:... --launch --yes [--instance NAME]
```

`host` reads the in-game LAN beacon and forwards the discovered port. If a VPN or virtual adapter
blocks the multicast loopback, it falls back to a Minecraft status ping of the host's local TCP
listeners. `join --launch` starts the selected instance at the local proxy address, so no manual
address entry is needed.

See [`docs/parity.md`](docs/parity.md) for the capability matrix against Prism and the deliberately
missing pieces. The repository gate runs the ecosystem suite and the module suite
(`Re.Module.Minecraft.Tests`), which drives the command surface, daemon registrations, sharing and
netplay seams through the real host. `--allow-launch` is the explicit consent boundary for starting a game process; without it the
command describes the process and stops. Networked installs, Modrinth pack search/install and Java
installs also require `--allow-sources`. Run `rl minecraft <command> --help` for the full option set.

## Package

```bash
./scripts/package-module.sh
```

The script publishes the module, strips platform assemblies, writes `provenance.json`, optionally
signs when `RL_MODULE_SIGNING_KEY` is set, and writes the archive under `artifacts/modules/`. Set
`RID` (or pass `--rid`) for another runtime and `--portable`/`RL_MODULE_PORTABLE=1` to omit
`--runtime`. The manifest version drives the assembly version and the archive name; the registry
source entry must declare the same version and package filename. The module is built against module
contract 3 and declares `"minHostApi": 3`; packaging a contract-1 binary would be refused before
load.

## Known limits

- Live client and modpack behavior is verified only by the opt-in checks in
  [`docs/live.md`](docs/live.md); the hermetic gate uses fake metadata and Java.
- CurseForge search needs `RELIB_CURSEFORGE_API_KEY`; without it, use Modrinth or a direct pack.
- Modpack discovery is Modrinth-only. A CurseForge pack remains a local-file import.
- Resource packs can be selected and unselected because that is one JSON line in `options.txt`;
  shader packs are listed, added and removed, but not selected, because Iris and OptiFine disagree
  about their options file.
- `instance copy` duplicates the full game directory, so a large instance takes as long as a normal
  filesystem copy. Symlinked entries are skipped rather than followed.
- World backups and world exports are ordinary zips written to the path (or the launcher data
  directory) you name; they are not deduplicated by the content store.
- The official registry index is published and signed, so this game installs with
  `rl module registry install minecraft` as well as from a local archive with
  `rl module install <archive>`.
