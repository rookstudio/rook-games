# Minecraft, as a first-party game module

This directory owns the Minecraft Java ecosystem and its startup module. The module is packaged
separately from `rl`; installing it adds the `rl minecraft` command group without changing the
launcher.

## What the module owns

- Vanilla and loader version catalogs (Fabric, Quilt, Forge, NeoForge) and metadata resolution.
- Named instances, their launch settings, Java selection and repair.
- Modrinth/CurseForge mod search and per-instance mod lifecycle.
- Modpack inspect/import/export and save/config snapshots.
- Content-store collection and the Minecraft-specific doctor probes.
- Account session consumption through the shared account broker. The module does not own accounts
  or provider credentials.

## Commands

```text
rl minecraft status
rl minecraft instance create NAME --game-version VERSION [--loader fabric|quilt|forge|neoforge|liteloader --loader-version VERSION]
rl minecraft instance list
rl minecraft instance show INSTANCE
rl minecraft instance use INSTANCE
rl minecraft instance plan INSTANCE
rl minecraft instance install INSTANCE [--allow-sources all]
rl minecraft instance launch INSTANCE [--allow-launch]
rl minecraft instance repair INSTANCE
rl minecraft instance rename INSTANCE NAME
rl minecraft instance delete INSTANCE --yes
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
rl minecraft pack export INSTANCE PATH [--format mrpack|prism|curseforge]
rl minecraft snapshot create [INSTANCE] [--label TEXT]
rl minecraft snapshot list [INSTANCE]
rl minecraft snapshot restore SNAPSHOT [INSTANCE] --yes
rl minecraft snapshot delete SNAPSHOT [INSTANCE] --yes
rl minecraft store collect [--apply]
rl minecraft play [NAME] --yes
```

`--allow-launch` is the explicit consent boundary for starting a game process; without it the
command describes the process and stops. Networked installs, pack imports and Java installs also
require `--allow-sources`. Run `rl minecraft <command> --help` for the full option set.

## Package

```bash
./scripts/package-module.sh
```

The script publishes the module, strips platform assemblies, writes `provenance.json`, optionally
signs when `RL_MODULE_SIGNING_KEY` is set, and writes the archive under `artifacts/modules/`. Set
`RID` (or pass `--rid`) for another runtime and `--portable`/`RL_MODULE_PORTABLE=1` to omit
`--runtime`. The manifest version drives the assembly version and the archive name; the registry
source entry must declare the same version and package filename. The module is built against module
contract 2 and declares `"minHostApi": 2`; packaging a contract-1 binary would be refused before
load.

## Known limits

- Live client and modpack behavior is verified only by the opt-in checks in
  [`docs/live.md`](docs/live.md); the hermetic gate uses fake metadata and Java.
- CurseForge search needs `RELIB_CURSEFORGE_API_KEY`; without it, use Modrinth or a direct pack.
- The official registry index is published and signed, so this game installs with
  `rl module registry install minecraft` as well as from a local archive with
  `rl module install <archive>`.
