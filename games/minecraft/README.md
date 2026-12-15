# Minecraft, as a first-party game module

> Unofficial module. **NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH
> MOJANG OR MICROSOFT.** Minecraft is a trademark of Mojang Synergies AB.

This directory owns the Minecraft Java ecosystem and its startup module. The module is packaged
separately from `rl`; installing it adds the `rl minecraft` command group without changing the
launcher.

## Accounts and licensing

- A download of Minecraft game files (`instance install`, `instance repair`, and a guided `play`
  that must install) works only while a Microsoft account that owns Minecraft: Java Edition is
  selected for the instance or for the `minecraft` consumer. The Microsoft provider stores an
  account only after Minecraft Services returns that player's Minecraft profile, so the stored
  account is the durable ownership proof.
- `rl minecraft play` never creates an offline account. An offline account is an identity, not
  proof of a Minecraft licence, and cannot download game files or start the game.
- `--offline` is available only after the licensed Microsoft account signed in and is the account
  the launch resolves. It uses that account's name and UUID with no online session.
- `--demo` downloads and starts the official Minecraft demo with no account at all. The demo is the
  ordinary client in demo mode; it cannot play online and cannot use a licensed session.
- Any account provider that advertises the generic Minecraft game-session capability can launch an
  already-installed instance online through the provider-supplied session material. It is never
  the default for Minecraft and does not satisfy the official ownership gate.
- The module carries no official game logo. The status page and JSON carry the required
  non-affiliation notice.

## What the module owns

- Vanilla and loader version catalogs (Fabric, Quilt, Forge, NeoForge) and metadata resolution.
- A Prism-style component graph: ordered metadata pins, explicit version overrides (for example a
  pinned LWJGL), enable/disable without deleting a pin, and local jar components copied into
  `patches/` with optional main-class/tweaker/JVM-argument contributions. A metadata pin wins an
  exact dependency conflict on its uid; a higher order wins a `group:artifact` library collision.
  Prism instance export/import preserve metadata pins; a local component round-trips through a
  `localJar` extension on its `mmc-pack.json` entry while the jar itself ships under `patches/`.
  Prism ignores the extension and still carries the jar as an ordinary file.
- Named instances, their launch settings, Java selection and repair. `minecraft defaults` stores the
  per-game memory/window/JVM/Java defaults a new instance inherits; `instance create` can override
  any of them. `--quick-play-world` opens a saved world directly on 1.20+.
- Modrinth/CurseForge mod search and per-instance mod lifecycle.
- Server-list editing over `servers.dat` (add/list/remove, icons and unknown tags preserved). The
  platform-neutral `rl servers --game eco:minecraft` view reads every instance's saved entries
  through the same parser; a row carries the saved name and address only, with no invented players,
  latency or favorite flag.
- A reviewed `.zip` archive installer capability for the three folders the game scans for content:
  `mods`, `resourcepacks` and `shaderpacks`. The plan is read-only and hash-pinned; an apply needs
  consent, refuses an archive whose plan no longer matches, and records the installed files as
  adopted external bytes so a later pack or mod generation leaves them in place.
- Modpack inspect/import/export/update, including a Modrinth pack browser that resolves a project
  version, verifies the published `.mrpack` digest and then uses the same import path as a local
  archive. `pack install` records the Modrinth project/version identity; `pack update` resolves a
  newer compatible version from it and preserves user data. A local archive import records its
  format and digest but has no provider project to resolve. Importing into an existing instance
  refuses a Minecraft/loader mismatch instead of silently producing a crashing instance. The
  pack lifecycle keeps ordered generation history with active/previous pointers, pins a pack
  against automatic moves, lists generations, checks a remote Modrinth candidate read-only, and
  rolls back to the previous or a named generation while preserving user data.
- Full instance export/import as a Prism/MultiMC-compatible zip (`instance export` /
  `instance import`), including launch settings and user data, with launcher-managed trees omitted.
- The component graph contract, resolution rules, local-jar lifecycle and archive extension are
  documented in [`docs/components.md`](docs/components.md).
- World listing with level.dat metadata, export/import, restore from a timestamped backup,
  timestamped backups with retention and deletion.
- Loader updates: `instance update-loader` resolves the newest loader release compatible with an
  instance's pinned Minecraft version, or pins an exact version.
- Instance diagnostics: bounded, credential-redacted log tails and crash-report summaries,
  read-only and offline.
- Independent instance copies (files, mods, pack state, managed Java and snapshots).
- The platform deployment engine owns publisher-owned pack overrides outside user-sealed subtrees,
  pack jars under `mods/`, and the complete `mods/` set for Forge, NeoForge and LiteLoader. A
  Fabric/Quilt instance keeps its user-dropped jars: only files the launcher tracked are replaced or
  removed. It journals the file set, backs up a displaced file, verifies every write and recovers an
  interrupted run before launch. The pack and mod desired states remain intent;
  `deployment/<instance>/lockfile.json` is the file-ownership record.
- Save/config snapshots over `saves`, `config`, `screenshots`, `resourcepacks` and `shaderpacks`,
  content-store collection and the Minecraft-specific doctor probes.
- The kernel's verified-fingerprint ledger makes repeated launch/repair inspection re-stat
  unchanged files instead of re-hashing the whole install; the ledger is invalidated by every
  realm write and a metadata change forces a fresh hash.
- Account session consumption through the shared account broker. The module does not own accounts
  or provider credentials.

## Commands

```text
rl minecraft status
rl minecraft defaults show
rl minecraft defaults set [--min-memory N] [--max-memory N] [--width N] [--height N] [--fullscreen|--windowed] [--jvm-args TOKENS] [--java automatic|managed|/absolute/java]
rl minecraft component list [--instance INSTANCE]
rl minecraft component add UID COMPONENT-VERSION [--name NAME] [--order N] [--instance INSTANCE]
rl minecraft component add-local PATH [--uid local.ID] [--name NAME] [--order N] [--main-class CLASS] [--tweak-class CLASS] [--jvm-args TOKENS] [--instance INSTANCE]
rl minecraft component enable|disable UID [--instance INSTANCE]
rl minecraft component order UID N [--instance INSTANCE]
rl minecraft component remove UID [--instance INSTANCE]
rl minecraft instance create NAME --game-version VERSION [--loader fabric|quilt|forge|neoforge|liteloader --loader-version VERSION] [--group GROUP] [--notes TEXT] [--min-memory N] [--max-memory N] [--width N] [--height N] [--fullscreen|--windowed] [--jvm-args TOKENS] [--java automatic|managed|/absolute/java]
rl minecraft instance list [--group GROUP]
rl minecraft instance show INSTANCE
rl minecraft instance use INSTANCE
rl minecraft instance copy INSTANCE NAME [--select]
rl minecraft instance export INSTANCE FILE [--format prism] [--replace]
rl minecraft instance import FILE [--name NAME] [--replace]
rl minecraft instance set-version INSTANCE --game-version VERSION [--loader KIND --loader-version VERSION | --vanilla]
rl minecraft instance update-loader INSTANCE [--loader-version VERSION]
rl minecraft instance group list
rl minecraft instance group assign INSTANCE GROUP
rl minecraft instance group clear INSTANCE
rl minecraft instance group rename FROM TO
rl minecraft instance note set INSTANCE TEXT
rl minecraft instance note clear INSTANCE
rl minecraft instance configure INSTANCE [--group GROUP] [--notes TEXT] [--quick-play-world WORLD] [launch settings]
rl minecraft instance plan INSTANCE
rl minecraft instance install INSTANCE [--allow-sources all] [--demo]
rl minecraft instance launch INSTANCE [--allow-launch] [--offline] [--demo] [--demo-name NAME] [--detach] [--account ACCOUNT] [--server ADDRESS] [--port N]
rl minecraft instance repair INSTANCE [--allow-sources all] [--demo]
rl minecraft instance rename INSTANCE NAME
rl minecraft instance delete INSTANCE --yes
rl minecraft version list [--loader fabric|quilt|forge|neoforge|liteloader] [--minecraft VERSION] [--unsupported]
rl minecraft version show VERSION [--loader LOADER]
rl minecraft version refresh --allow-sources all
rl minecraft java list
rl minecraft java select INSTANCE automatic|managed|/absolute/java
rl minecraft java install MAJOR [--instance INSTANCE] [--allow-sources all]
rl minecraft java doctor [--instance INSTANCE]
rl minecraft mod search QUERY [--instance INSTANCE]
rl minecraft mod add INSTANCE PROJECT [--mod-version VERSION] --allow-sources all
rl minecraft mod list INSTANCE
rl minecraft mod enable|disable|remove INSTANCE MOD --allow-sources all
rl minecraft mod update INSTANCE [--mod MOD] --allow-sources all
rl minecraft pack inspect PATH [--allow-sources all]
rl minecraft pack import PATH [--instance INSTANCE] [--allow-sources all]
rl minecraft pack export INSTANCE PATH [--format mrpack|prism|curseforge] [--replace]
rl minecraft pack search QUERY [--provider modrinth|curseforge] [--minecraft VERSION] [--loader KIND] --allow-sources all
rl minecraft pack install PROJECT [--provider modrinth|curseforge] [--version-id ID] [--instance NAME] --allow-sources all
rl minecraft pack update INSTANCE [--version-id ID] --allow-sources all --yes
rl minecraft server list [--instance INSTANCE]
rl minecraft server add NAME ADDRESS [--port N] [--hidden] [--accept-textures] [--instance INSTANCE]
rl minecraft server remove NAME|ADDRESS --yes [--instance INSTANCE]
rl minecraft world list [--instance INSTANCE]
rl minecraft world show WORLD [--instance INSTANCE]
rl minecraft world export WORLD FILE [--instance INSTANCE]
rl minecraft world backup WORLD [--out FILE] [--keep N] [--instance INSTANCE]
rl minecraft world backups [--instance INSTANCE]
rl minecraft world import FILE [--name NAME] [--instance INSTANCE]
rl minecraft world restore BACKUP [--name NAME] [--instance INSTANCE]
rl minecraft world delete WORLD --yes [--instance INSTANCE]
rl minecraft logs list [--instance INSTANCE]
rl minecraft logs show [--file NAME] [--tail N] [--grep TEXT] [--level INFO|WARN|ERROR|DEBUG]
                        [--cursor OFFSET] [--instance INSTANCE]
rl minecraft logs follow [--file NAME] [--grep TEXT] [--level LEVEL] [--cursor OFFSET]
                        [--interval SECONDS] [--background] [--instance INSTANCE]
rl minecraft crash list [--instance INSTANCE]
rl minecraft crash show FILE [--instance INSTANCE]
rl minecraft resourcepack list|add FILE|remove NAME|enable NAME|disable NAME|order NAME --index N [--instance INSTANCE]
rl minecraft shaderpack list|add FILE|remove NAME|select NAME|disable [--instance INSTANCE]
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

# Saved servers across every instance through the neutral browser. Reads servers.dat only; it does
# not ping or connect. A selected saved row resolves to `minecraft instance launch ... --server
# ADDRESS --port PORT --allow-launch`, which keeps the override per launch.
rl servers --game eco:minecraft [--search TEXT] [--limit N]
rl minecraft store collect [--yes]
rl minecraft play [NAME] [--demo] [--offline] --yes

# Screenshots through the shared capture index: newest first, metadata only.
rl captures list --game eco:minecraft [--instance INSTANCE]
rl captures open CAPTURE_ID [--path]
rl captures share CAPTURE_ID --to DIR

# Managed mod updates through the shared policy and launch gate.
rl content update policy eco:minecraft --mode on-launch
rl content update list --game eco:minecraft --check
rl content update apply eco:minecraft --instance INSTANCE --yes
```

`logs follow` streams newly appended complete lines and redacts credentials. Without `--file` it
follows the newest source and switches to a newer log when the game rotates files; `--background`
hands the stream to the daemon, whose operation id can be re-attached with `rl attach <id> --follow`.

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
missing pieces. The repository gate runs both Minecraft suites: the ecosystem suite covers
metadata, planning, launch assembly, archives, mods and packs; the module suite drives the command
surface and daemon registrations through the real host, with fake external I/O. `--allow-launch` is
the explicit consent boundary for starting a game process; without it the command describes the
process and stops. Networked installs, mod writes, Modrinth pack search/install/update and Java
installs also require `--allow-sources`. The Microsoft ownership gate sits before every game-file
download and before any offline launch; `--demo` is the only account-free download and launch.
Run `rl minecraft <command> --help` for the full option set.

## Package

```bash
./scripts/package-module.sh
```

The script publishes the module, strips platform assemblies, writes `provenance.json`, optionally
signs when `RL_MODULE_SIGNING_KEY` is set, and writes the archive under `artifacts/modules/`. Set
`RID` (or pass `--rid`) for another runtime and `--portable`/`RL_MODULE_PORTABLE=1` to omit
`--runtime`. The manifest version drives the assembly version and the archive name; the registry
source entry must declare the same version and package filename. The module is built against module
contract 4 and declares `"minHostApi": 4`; packaging a contract-1 binary would be refused before
load.

## Known limits

- Game-file downloads and offline play require a selected Microsoft account that owns Minecraft:
  Java Edition. The module deliberately has no offline-account bootstrap; a machine with no
  licensed account can only run the official demo (`--demo`).
- Live client and modpack behavior is verified only by the opt-in checks in
  [`docs/live.md`](docs/live.md); the hermetic gate uses fake metadata and Java.
- CurseForge search needs `RELIB_CURSEFORGE_API_KEY`; without it, use Modrinth or a direct pack.
- Modpack discovery is Modrinth plus keyed CurseForge; FTB, Technic, ATLauncher and packwiz
  archives are not recognized. Only an instance installed with `pack install` records a provider
  identity that `pack update` can follow (Modrinth only).
- A Prism/MultiMC instance import handles `net.minecraft` plus the five supported loaders and
  preserves every other metadata pin (`org.lwjgl3`, custom patch uids). The
  intermediary mapping and Quilt's hashed component are reported and re-derived. A local component
  is exported with this launcher's `localJar` extension (Prism ignores the extra fields) so the
  jar and its main-class/tweaker/JVM contributions survive a round trip.
- The neutral server browser reports saved `servers.dat` rows and resolves a saved row to the
  normal instance launch command with a per-launch `--server`/`--port` override. It does not ping a
  server or show player counts; `server add/remove` remains the edit surface and the launch still
  needs the normal account and `--allow-launch` consents.
- Shared Minecraft profiles keep a game-owned payload (the mrpack attachment identity) and carry
  per-file content as a normalized manifest; consumers compare manifest entries rather than
  reading references out of the payload JSON.
- Resource packs can be selected, unselected and reordered; shader packs can be selected or
  disabled only when a recognized Iris (`config/iris.properties`) or OptiFine
  (`optionsshaders.txt`) file already exists. The launcher never creates a guessed shader options
  file.
- `instance copy` duplicates the full game directory, so a large instance takes as long as a normal
  filesystem copy. Symlinked entries are skipped rather than followed.
- World backups and world exports are ordinary zips written to the path (or the launcher data
  directory) you name; they are not deduplicated by the content store.
- The official registry index is published and signed, so this game installs with
  `rl module registry install minecraft` as well as from a local archive with
  `rl module install <archive>`.
