# Minecraft parity with Prism

This is a capability audit, not a compatibility claim. It records what the module actually owns,
what the shared platform owns, and what is still deliberately missing. A row is "shipped" only when
the command exists, the ecosystem code is exercised by the hermetic gate, and the product surface
is named below.

## Shipped

| Area | Rook surface | Notes |
|---|---|---|
| Instances | `instance create/list/show/use/rename/delete/configure/copy/set-version/update-loader`, `instance export/import`, `instance group ...`, `instance note ...`; `defaults show/set` | Copy duplicates the game directory, descriptor, mod/pack/Java desired state and snapshot manifests; symlinked entries are skipped. `set-version`/`update-loader` keep user data and the storage root but clear the install seal, so a plan/install follows. `instance export`/`instance import` move a complete Prism/MultiMC-compatible bundle with launch settings and user data; launcher-managed trees are omitted. `defaults` stores the per-game memory/window/JVM/Java values new instances inherit; an explicit create/configure value wins. |
| Install/repair | `instance plan/install/repair` | Governed per-file fetches with published size and digest, staged and journalled by the kernel. Game-file downloads require a selected Microsoft account that owns Minecraft: Java Edition; `--demo` is the explicit account-free demo exception. |
| Launch | `instance launch`, `play` | Managed/discovered/explicit Java, heap, window, fullscreen, auto-join, Quick Play singleplayer world (1.20+), extra JVM arguments, environment, pre-launch and post-exit hooks, offline identity (`--offline`), the official demo (`--demo`) and detached launches (`--detach`). Offline and demo launches use no session; offline still requires the licensed Microsoft account. ReLib describes the exact `ProcessLaunchConfig`; the approved command is compared and started verbatim, and the preview exposes the executable, working directory and argument vector. |
| Java | `java list/select/install/doctor` | Managed Mojang/Adoptium runtime install is reconciled through the same content path and promoted only after a successful apply. `java install` is instance-scoped (`--instance`), refuses a major the instance does not require before writing state, and a launch rejects an active managed generation whose major no longer matches the profile. |
| Loaders | Catalog + installation | Vanilla, Fabric, Quilt, Forge, NeoForge and LiteLoader metadata through ReLib's meta sources. Native selection (legacy maps and modern standalone classifier libraries) is ReLib's and the install plan and launch target share it. |
| Components | `component list/add/add-local/remove/enable/disable/order` | Ordered metadata pins with explicit root override (a pinned `org.lwjgl3` replaces the game's exact requirement), disabled pins retained, and local jars copied to `patches/` with optional main class, LaunchWrapper tweaker and JVM arguments. Prism instance and pack import/export preserve metadata pins; a local jar is deliberately instance-local. |
| Versions | `version list/show/refresh` | Game and loader catalogs from the same metadata source the install and launch paths use; `refresh` proves the source is reachable before replacing the governed snapshot. |
| Accounts | Shared account broker | Microsoft is the official ownership proof (`minecraft:java-session`) and the only provider that can satisfy the download and offline-launch gate. Any provider that advertises the generic Minecraft game-session capability (`minecraft:game-session`) can launch an already-installed instance online via the provider-supplied session material; it is never the Minecraft default and never ownership proof. Offline identities are not offered by this module and are refused by every game-file download and launch. The module consumes sessions and never owns provider credentials. |
| Mods | `mod search/add/list/enable/disable/remove/update` | Modrinth search; CurseForge joins with `RELIB_CURSEFORGE_API_KEY`. The desired-state planner resolves required dependency closures and refuses conflicting pins. Writes require `--allow-sources` and pass the exact prefix set through reconciliation and daemon submits. Forge/NeoForge/LiteLoader `mods/` is deployment-owned, so update/disable/remove and emptying the set converge; a Fabric/Quilt instance keeps user jars and only tracked pack jars are retired. |
| Modpacks | `pack inspect/import/export/update`, `pack search/install` | mrpack, Prism/MultiMC and CurseForge import; Modrinth and keyed CurseForge pack discovery/install (`--provider`); deterministic mrpack/Prism/CurseForge export written through a sibling temp and renamed only after the archive is complete; an existing destination is refused unless `--replace`. Modrinth discovery verifies the exact `.mrpack` digest and size before import. A successful import records the pack's provider identity and digest; `pack update` resolves a newer compatible version from that identity, applies through the same import path with publisher-owned overrides only, and leaves the old generation/provenance on failure. Importing into an existing instance refuses a Minecraft/loader mismatch before any write. |
| Worlds | `world list/show/export/import/backup/backups/restore/delete` | `level.dat` is read by a bounded NBT reader for level name, seed, version, game type, difficulty, hardcore and last-played; zips are confined and bounded on import. `world restore` resolves a backup inside the instance's backup directory; `world backup --keep N` prunes only launcher-generated names after a successful commit. Export refuses a destination inside the world. |
| Servers | `server list/add/remove` | `servers.dat` is edited through a bounded NBT round-trip that preserves icons and unknown tags; add/remove are atomic and validate the address before writing. |
| Resource packs | `resourcepack list/add/remove/enable/disable` | `options.txt` is edited only when its `resourcePacks` line is a JSON string array; the rest of the file is preserved. |
| Shader packs | `shaderpack list/add/remove/select/disable` | Selection writes Iris (`config/iris.properties`) when present, otherwise OptiFine (`optionsshaders.txt`); neither file is guessed into existence. Listing reports the selected pack from the same recognized file. |
| Logs and crashes | `logs list/show`, `crash list/show` | Bounded tails use the shared `LogTailReader` (64 MiB decompressed budget, 64 KiB per line, tail window for plain logs), parse level/text entries, support `--grep`/`--level` and a `--cursor` for incremental complete-line reads; credential-shaped values are redacted; gzip log archives, crash description/time/version/cause/top frame; symlink escapes are refused; no upload or network read. |
| Snapshots | `snapshot create/list/restore/delete` | Content-addressed capture of user-owned subtrees; a restore takes an automatic safety snapshot first. |
| Content store | `store collect` | Dry run by default; deletes only blobs no instance, pack, mod generation, managed runtime or snapshot still names. |
| Sharing | `rl share` through `MinecraftShareGame` | A captured instance becomes a deterministic mrpack attachment; apply recreates the same instance shape. |

## Platform-owned, not reimplemented here

- Download transport, consent broker, per-file verification, atomic staging, journal, recovery and
  the process supervisor live in `Re.Kernel`/`Re.Application`, not in the game module. The kernel
  also keeps a best-effort verified-fingerprint ledger: an unchanged file is re-statted, not
  re-hashed, and every realm write invalidates its row.
- Account login/refresh, secret storage and the account picker live in the account modules.
- The terminal presentation, typed JSON envelope, prompt bridge and daemon-attach views live in the
  shared product surface. Minecraft supplies facts and typed payloads.
- Module trust, signatures, registry resolution and updates live in the launcher's module manager.

## Missing or deliberately narrower than Prism

| Area | Gap | Why it is not claimed |
|---|---|---|
| OptiFine / arbitrary jar mods | Legacy jar OptiFine is representable as a local component (`add-local ... --tweak-class optifine.OptiFineTweaker`); modern Forge-based OptiFine is a normal mod. | The mechanism is a classpath/tweaker patch, not a full patch-JSON interpreter; a real OptiFine generation is not part of the hermetic gate, and a jar needing arbitrary asset patches beyond those flags is not modelled. |
| Component patch JSON | No `patches/*.json` interpreter. | A local component carries the fields this launcher understands; arbitrary Prism patch fields would need a versioned schema and compatibility rules rather than guessing. |
| FTB/Technic/ATLauncher/packwiz sources | No browser or importer. | These providers need their own APIs/formats; Modrinth and keyed CurseForge are the shipped pack browsers, with local mrpack/Prism/CurseForge import. |
| Log upload / mclo.gs | None. | Uploading a log is a network egress with its own consent, retention and privacy questions; the reader is local and read-only. |
| Live log follow | Cursor polling plus the shared `LogTailReader.FollowAsync` API. | The CLI exposes `--cursor`/`Next cursor`; a long-running follow command still needs a streaming session, so the daemon owns that surface when it arrives. |
| World NBT editing | Read-only projection. | Editing `level.dat` would need a full NBT writer and a rollback policy; Prism exposes only a few fields, and this module deliberately does not write game saves. |
| Download pause/resume/speed limit | Not exposed. | The kernel can resume a journaled operation, but there is no per-transfer pause control or bandwidth policy in the product surface. Prism's downloader is more granular. |
| Screenshots viewer, skin rendering | Not in this module. | The shared desktop surface and account modules own those panes; the Minecraft module has no typed payload for them yet. |
| Wrapper commands / tray / Discord presence | None. | Platform/desktop features, not a game ecosystem feature. |

## Verification

The hermetic proof is the repository gate:

```bash
cd rook-games && ./gate.sh
```

It builds every game, runs every unit suite, packages the module and rebuilds the child registry.
For a Minecraft-only change, `./gate.sh --game minecraft` runs both Minecraft test projects
(`Re.Eco.Minecraft.Tests` and `Re.Module.Minecraft.Tests`), then packages the module and rebuilds its
registry; the full gate additionally covers every other game. The ecosystem suite exercises the
metadata, planning, launch assembly, archive, world/NBT, diagnostics, mod and pack planners; the
module suite drives the command surface, daemon registrations, sharing and netplay seams through the
real host with fake external I/O. The opt-in live path remains `rook/scripts/check-minecraft-live.sh`;
it proves a real JVM fetch and client launch, not the filesystem-only commands.
