# Minecraft parity with Prism

Capability audit, not a compatibility claim: shipped surface, platform-owned parts and deliberate gaps. "Shipped" means command exists, ecosystem is exercised by hermetic gate, and surface is named below.

## Shipped

| Area | Rook surface | Notes |
|---|---|---|
| Instances | `instance create/list/show/use/rename/delete/configure/copy/set-version/update-loader/export/import/group/note`; `defaults show/set` | Copy duplicates game dir/descriptor/mod-pack-Java-snapshot desired state (symlinks skipped). `set-version`/`update-loader` keep user data/storage root but clear install seal, requiring plan/install. Export/import moves complete Prism/MultiMC bundle with launch settings/user data, omits launcher-managed trees. Defaults store inherited memory/window/JVM/Java; explicit create/configure wins. |
| Install/repair | `instance plan/install/repair` | Governed per-file fetches with published size/digest, staged/journalled by kernel. Downloads require selected Microsoft account owning Java Edition; `--demo` is account-free exception. |
| Launch | `instance launch`, `play` | Managed/discovered/explicit Java, heap, window, fullscreen, auto-join, Quick Play singleplayer (1.20+), extra JVM args, env, pre-launch/post-exit hooks, `--offline`, `--demo`, `--detach`. Offline/demo use no session; offline still needs licensed account. ReLib describes exact `ProcessLaunchConfig`; approved command compared and started verbatim; preview exposes exe/cwd/argv. |
| Java | `java list/select/install/doctor` | Managed Mojang/Adoptium runtime reconciled through content path, promoted after apply. `java install` instance-scoped (`--instance`), refuses unneeded major before state write; launch rejects active managed generation with mismatched major. |
| Loaders | Catalog + installation | Vanilla, Fabric, Quilt, Forge, NeoForge, LiteLoader via ReLib meta sources. Native selection (legacy maps + modern standalone classifiers) in ReLib shared by plan/target. |
| Components | `component list/add/add-local/remove/enable/disable/order` | Ordered pins with root override (e.g. LWJGL replaces exact requirement), disabled pins retained, local jars under `patches/` with optional main class/tweaker/JVM args. Prism instance/pack export/import preserve pins; local jar instance-local. |
| Versions | `version list/show/refresh` | Game/loader catalogs from same meta source as install/launch; refresh proves source reachable before replacing snapshot. |
| Accounts | Shared broker | Microsoft `minecraft:java-session` is official ownership proof and only provider satisfying download/offline gate. Any provider advertising generic `minecraft:game-session` can launch installed instance online via supplied session; never default/ownership proof. Offline identities not offered by module, refused by game-file download and launch. Module consumes sessions, never owns credentials. |
| Mods | `mod search/add/list/enable/disable/remove/update` | Modrinth search; CurseForge joins with `RELIB_CURSEFORGE_API_KEY`. Planner resolves required closures/refuses conflicts. Writes need `--allow-sources` and pass exact prefixes through reconciliation/daemon submits. Forge/NeoForge/LiteLoader `mods/` is deployment-owned (update/disable/remove/emptying converge); Fabric/Quilt keeps user jars and retires tracked pack jars only. |
| Modpacks | `pack inspect/import/export/update/search/install`, `pack update` | mrpack/Prism/CurseForge import; Modrinth + keyed CurseForge discovery/install (`--provider`); deterministic mrpack/Prism/CurseForge export via sibling temp + rename after complete (existing destination requires `--replace`); Modrinth verifies exact `.mrpack` digest/size before import; import records provider identity/digest; update resolves newer compatible version from identity, applies via same path with publisher-owned overrides only, leaves old generation/provenance on failure; mismatch refused. |
| Worlds | `world list/show/export/import/backup/backups/restore/delete` | Bounded NBT reads `level.dat` (name, seed, version, game type, difficulty, hardcore, last-played); zips confined/bounded on import; restore resolves inside instance backup dir; `backup --keep N` prunes only launcher-generated names after commit; export refuses destination inside world. |
| Servers | `server list/add/remove` | Bounded NBT `servers.dat` round-trip preserving icons/unknown tags; atomic edits, address validated. |
| Resource/shader packs | `resourcepack list/add/remove/enable/disable/order`; `shaderpack list/add/remove/select/disable` | `options.txt` `resourcePacks` edited only when JSON string array (rest preserved). Shader selection writes Iris `config/iris.properties` if present else OptiFine `optionsshaders.txt`; neither guessed into existence; listing reads same file. |
| Logs/crashes | `logs list/show/follow`; `crash list/show` | Bounded tails (64 MiB decompressed budget, 64 KiB/line), level/text parsing, `--grep`/`--level`/`--cursor` incremental complete lines; credential redaction; gzip archives; crash description/time/version/cause/top frame; symlink escapes refused; no upload/network. |
| Snapshots/store | `snapshot create/list/restore/delete`; `store collect` | Content-addressed user subtrees; restore takes safety snapshot first. Collect dry-runs by default; deletes only unowned blobs. |
| Sharing | `rl share` via `MinecraftShareGame` | Instance capture becomes deterministic mrpack attachment; apply recreates shape. |

Platform-owned (not reimplemented): download transport, consent broker, per-file verification, atomic staging, journal/recovery, process supervisor, verified-fingerprint ledger (re-stat unchanged, invalidated by realm writes); account login/refresh/secret storage/picker; terminal/JSON envelope/prompt/daemon-attach views; module trust/signatures/registry/updates.

## Missing or deliberately narrower than Prism

| Area | Gap | Why not claimed |
|---|---|---|
| OptiFine/arbitrary jars | Legacy OptiFine representable as local component (`--tweak-class optifine.OptiFineTweaker`); modern Forge OptiFine is normal mod. | Classpath/tweaker patch, not full patch-JSON interpreter; real OptiFine generation not in hermetic gate; arbitrary asset patches unmodelled. |
| Component patch JSON | No `patches/*.json` interpreter. | Local component carries understood fields; arbitrary Prism fields need versioned schema/compatibility rules instead of guessing. |
| FTB/Technic/ATLauncher/packwiz | No browser/importer. | Need provider APIs/formats; Modrinth + keyed CurseForge are shipped browsers, local mrpack/Prism/CurseForge import. |
| Log upload/mclo.gs | None. | Network egress needs consent/retention/privacy policy; reader is local/read-only. |
| Live log follow | Cursor polling + shared `LogTailReader.FollowAsync`; daemon owns streaming surface (CLI has `--cursor`/`Next cursor`). | Long-running follow needs streaming session. |
| World NBT editing | Read-only projection. | Needs full NBT writer + rollback policy; module deliberately does not write game saves. |
| Download pause/resume/speed limit | Not exposed. | Kernel can resume journaled operation; no per-transfer pause/bandwidth policy; Prism downloader more granular. |
| Screenshots viewer/skin rendering | Not in module. | Shared desktop/account modules own panes; no typed payload yet. |
| Wrapper commands/tray/Discord presence | None. | Platform/desktop features, not game ecosystem. |

## Verification

Hermetic proof is the repository gate:

```bash
cd rook-games && ./gate.sh
```

Builds every game, runs every unit suite, packages module, rebuilds child registry. Minecraft-only: `./gate.sh --game minecraft` runs both Minecraft test projects (`Re.Eco.Minecraft.Tests`, `Re.Module.Minecraft.Tests`), packages module and rebuilds registry; full gate covers other games. Ecosystem suite exercises metadata/planning/launch/archive/world/NBT/diagnostics/mod/pack planners; module suite drives command surface/daemon/sharing/netplay through real host with fake I/O. Opt-in live path: `rook/scripts/check-minecraft-live.sh` (real JVM fetch/client launch, not filesystem-only commands).
